#!/usr/bin/env python3
"""暂存 Cloudflare Pages Direct Upload 的静态产物。

WASM 在线版改由 Pages 直接托管：Pages 会自动压缩 wasm/js/css，因此只上传未压缩
文件，跳过 `.br`、`.gz`、`.map`，避免重复对象与陈旧预压缩副本。

职责:
  1. 从 --wwwroot 递归收集文件，跳过后缀（大小写不敏感）.br/.gz/.map
  2. 校验必需入口、_framework 指纹、文件数与单文件大小上限
  3. 安全处理 --out：非空默认拒绝，危险路径一律拒绝，仅 --clean 允许清理
  4. 全部校验通过后才落盘：先写入同级临时目录，复制成功后再替换输出目录
     （旧目录存在时先移除再改名，并非原子交换）；校验失败保留旧输出
  5. --clean 只清理带本脚本归属标记的旧输出；标记写在输出目录旁（不随上传）
  6. 输出文件数、总字节数、最大文件等摘要

用法:
  python3 scripts/ci/stage_web_pages.py --wwwroot web-out/wwwroot --out web-pages --clean
"""

import argparse
import os
import re
import shutil
import sys
import tempfile
from pathlib import Path

# 需要跳过的预压缩/映射产物（大小写不敏感）
SKIP_SUFFIXES = (".br", ".gz", ".map")

# Pages 站点必须存在的入口文件（相对 wwwroot，POSIX 路径）
REQUIRED_FILES = (
    "index.html",
    "sw.js",
    "manifest.webmanifest",
    "404.html",
    "robots.txt",
    "_headers",
    "_framework/dotnet.js",
)

# Pages Direct Upload 硬限制（可被测试覆盖模块级常量）
MAX_FILES = 20000
MAX_FILE_BYTES = 25 * 1024 * 1024  # 25 MiB

# 与 verify_web_pages.py 的 FINGERPRINT_*_RE、sw.js 的 FINGERPRINTED 及文档约定一致：
# _framework 下带内容指纹的 .wasm/.dat 文件名契约：
# immutable 缓存（Cache-Control: max-age=31536000, immutable）依赖文件名里的 10 位指纹
FINGERPRINT_RE = re.compile(r"\.[a-z0-9]{10}\.(wasm|dat)$")


class StageError(Exception):
    """暂存失败（校验不通过或 IO 失败），由 main 统一转为非零退出。"""


def _is_relative_to(path: Path, parent: Path) -> bool:
    """判断 path 是否等于或位于 parent 之下（两者均已 resolve）。"""
    try:
        path.relative_to(parent)
        return True
    except ValueError:
        return False


def validate_output_dir(out: Path, wwwroot: Path) -> Path:
    """校验并返回 resolve 后的输出目录；拒绝会误删构建产物或系统的路径。"""
    out_resolved = out.expanduser().resolve()
    wwwroot_resolved = wwwroot.expanduser().resolve()

    if out_resolved == wwwroot_resolved:
        raise StageError(f"输出目录不能与 wwwroot 相同: {out_resolved}")
    if _is_relative_to(out_resolved, wwwroot_resolved):
        raise StageError(f"输出目录不能位于 wwwroot 内: {out_resolved}")
    if _is_relative_to(wwwroot_resolved, out_resolved):
        raise StageError(f"输出目录不能包含 wwwroot（清理时会误删构建产物）: {out_resolved}")

    cwd = Path.cwd().resolve()
    home = Path.home().resolve()
    root = Path(out_resolved.anchor)
    if out_resolved == root:
        raise StageError(f"拒绝使用文件系统根目录作为输出目录: {out_resolved}")
    if out_resolved == home:
        raise StageError(f"拒绝使用用户主目录作为输出目录: {out_resolved}")
    if out_resolved.parent == root:
        raise StageError(f"拒绝使用文件系统顶层目录作为输出目录: {out_resolved}")
    if out_resolved == cwd:
        raise StageError(f"拒绝使用当前工作目录作为输出目录: {out_resolved}")
    if _is_relative_to(cwd, out_resolved):
        raise StageError(f"输出目录是当前工作目录的祖先，拒绝清理: {out_resolved}")
    return out_resolved


def collect_source_files(wwwroot: Path):
    """递归收集待上传文件，返回 ({相对 POSIX 路径: 本地路径}, 跳过数量)。"""
    if not wwwroot.is_dir():
        raise StageError(f"wwwroot 目录不存在: {wwwroot}")
    files = {}
    skipped = 0
    for path in sorted(wwwroot.rglob("*")):
        if not path.is_file():
            continue
        relative = path.relative_to(wwwroot).as_posix()
        if relative.lower().endswith(SKIP_SUFFIXES):
            skipped += 1
            continue
        files[relative] = path
    return files, skipped


def validate_files(files: dict, max_files: int, max_file_bytes: int) -> None:
    """在复制前完成全部校验；任何不满足都抛 StageError 且不触碰输出目录。"""
    missing = [name for name in REQUIRED_FILES if name not in files]
    if missing:
        raise StageError(
            f"必需文件缺失（{len(missing)} 个）: {', '.join(missing)}"
        )

    if len(files) > max_files:
        raise StageError(f"文件总数超过上限: {len(files)} > {max_files}")

    # 指纹守卫：immutable 缓存规则假设文件名内含 10 位指纹
    unhashed = []
    for relative in sorted(files):
        lower = relative.lower()
        if not lower.startswith("_framework/"):
            continue
        if not lower.endswith((".wasm", ".dat")):
            continue
        name = relative.rsplit("/", 1)[-1]
        if not FINGERPRINT_RE.search(name):
            unhashed.append(relative)
    if unhashed:
        details = "\n".join(f"  - {relative}" for relative in unhashed[:20])
        more = f"\n  ... 其余 {len(unhashed) - 20} 个" if len(unhashed) > 20 else ""
        raise StageError(
            "指纹守卫失败：以下 _framework 下的 .wasm/.dat 文件名不含 10 位小写字母数字指纹，"
            "基于文件名的 immutable 缓存规则假设失效:\n"
            f"{details}{more}"
        )

    oversized = []
    for relative in sorted(files):
        size = files[relative].stat().st_size
        if size > max_file_bytes:
            oversized.append((relative, size))
    if oversized:
        details = ", ".join(f"{relative} ({size} 字节)" for relative, size in oversized[:5])
        more = f" 等 {len(oversized)} 个" if len(oversized) > 5 else ""
        raise StageError(
            f"单文件大小超过上限 {max_file_bytes} 字节: {details}{more}"
        )


def _check_output_target(out: Path, clean: bool) -> None:
    """输出目录已存在时的安全策略：非空默认报错，仅 --clean 允许清理。"""
    if not out.exists():
        return
    if not out.is_dir():
        raise StageError(f"输出路径已存在但不是目录: {out}")
    if not any(out.iterdir()):
        return
    if not clean:
        raise StageError(
            f"输出目录非空: {out}（确认清理旧产物请显式传入 --clean）"
        )
    if not _stage_marker_path(out).is_file():
        raise StageError(
            f"输出目录非空但缺少本脚本的归属标记 {_stage_marker_path(out)}，"
            f"拒绝用 --clean 清理: {out}（请人工确认后删除该目录，或改用新的输出路径）"
        )


def _stage_marker_path(out: Path) -> Path:
    """暂存输出的归属标记：与输出目录同级，不会被上传到 Pages。"""
    return out.parent / f".{out.name}.seatflow-stage"


def _stage_files(out: Path, files: dict, clean: bool, skipped: int) -> None:
    """先复制到同级临时目录，复制成功后再替换输出目录，避免留下半成品。"""
    _check_output_target(out, clean)
    out.parent.mkdir(parents=True, exist_ok=True)
    staging = Path(tempfile.mkdtemp(prefix=f".{out.name}.staging-", dir=out.parent))
    marker = _stage_marker_path(out)
    marker_tmp = out.parent / f".{out.name}.seatflow-stage.tmp-{os.getpid()}"
    try:
        for relative in sorted(files):
            target = staging / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(files[relative], target)
        # 替换前先写临时归属标记，避免旧输出已删、新输出已就位后才发现标记写入失败
        marker_tmp.write_text(
            "由 scripts/ci/stage_web_pages.py 创建；--clean 仅清理带此标记的输出目录。\n",
            encoding="utf-8",
        )
        # 校验与复制都已成功后才移除旧输出；先 rmtree 再 rename，并非原子交换
        if out.exists():
            # 到这里校验已全部通过；--clean 才允许删除旧的非空目录
            shutil.rmtree(out)
        staging.rename(out)
        marker_tmp.replace(marker)
    except Exception as error:
        shutil.rmtree(staging, ignore_errors=True)
        marker_tmp.unlink(missing_ok=True)
        raise StageError(f"写入暂存产物失败: {error}") from error

    total_bytes = sum(path.stat().st_size for path in files.values())
    largest_relative, largest_path = max(
        files.items(), key=lambda item: item[1].stat().st_size
    )
    largest_size = largest_path.stat().st_size
    print(f"✓ 暂存完成: {out}")
    print(f"  文件数: {len(files)}")
    print(f"  总字节: {total_bytes} ({total_bytes / 1048576:.2f} MiB)")
    print(f"  最大文件: {largest_relative} ({largest_size} 字节)")
    print(f"  已跳过: {skipped} 个 .br/.gz/.map 文件")


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(
        description="暂存 Cloudflare Pages Direct Upload 产物（跳过 .br/.gz/.map）"
    )
    parser.add_argument("--wwwroot", required=True, help="构建产出的 wwwroot 目录")
    parser.add_argument("--out", required=True, help="暂存输出目录（供 Direct Upload 使用）")
    parser.add_argument(
        "--clean",
        action="store_true",
        help="允许清理已存在且非空的输出目录（默认拒绝）",
    )
    args = parser.parse_args(argv)

    try:
        wwwroot = Path(args.wwwroot).expanduser().resolve()
        out = validate_output_dir(Path(args.out), wwwroot)
        files, skipped = collect_source_files(wwwroot)
        validate_files(files, max_files=MAX_FILES, max_file_bytes=MAX_FILE_BYTES)
        _stage_files(out, files, args.clean, skipped)
        return 0
    except StageError as error:
        print(f"✗ {error}", file=sys.stderr)
        return 1
    except OSError as error:
        print(f"✗ 暂存失败（{type(error).__name__}）: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
