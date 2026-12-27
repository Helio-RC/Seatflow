#!/usr/bin/env python3
"""stage_web_pages.py 单元测试（pytest + tmp_path）。

只验证暂存脚本自身的校验与文件操作，不依赖真实构建产物。
"""

import sys
from pathlib import Path

import pytest

SCRIPTS_DIR = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(SCRIPTS_DIR / "ci"))

import stage_web_pages  # noqa: E402

# 必需入口文件（与脚本保持一致；缺失任何一项都应失败）
REQUIRED_CONTENT = {
    "index.html": b"<html></html>",
    "sw.js": b"// sw",
    "manifest.webmanifest": b"{}",
    "404.html": b"<html>404</html>",
    "robots.txt": b"Disallow:",
    "_headers": b"/*",
    "_framework/dotnet.js": b"// js",
}


def write_file(path: Path, content: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content)


def make_wwwroot(tmp_path: Path) -> Path:
    """生成一个满足全部校验的最小 wwwroot（含合法指纹的 wasm 与 dat）。"""
    wwwroot = tmp_path / "wwwroot"
    for relative, content in REQUIRED_CONTENT.items():
        write_file(wwwroot / relative, content)
    write_file(wwwroot / "_framework" / "dotnet.native.0123456789.wasm", b"wasm")
    write_file(wwwroot / "_framework" / "SeatFlow.abcdef0123.dat", b"dat")
    return wwwroot


def run_stage(wwwroot: Path, out: Path, *extra: str) -> int:
    return stage_web_pages.main(
        ["--wwwroot", str(wwwroot), "--out", str(out), *extra]
    )


def staged_files(out: Path) -> dict:
    return {
        path.relative_to(out).as_posix(): path
        for path in out.rglob("*")
        if path.is_file()
    }


def stage_marker(out: Path) -> Path:
    return out.parent / f".{out.name}.seatflow-stage"


def test_skips_compressed_and_map_suffixes_case_insensitively(tmp_path, capsys):
    wwwroot = make_wwwroot(tmp_path)
    write_file(wwwroot / "index.html.br", b"br")
    write_file(wwwroot / "sw.js.gz", b"gz")
    write_file(wwwroot / "_framework" / "dotnet.js.map", b"map")
    write_file(wwwroot / "APP.CSS.BR", b"BR")
    write_file(wwwroot / "MAIN.JS.GZ", b"GZ")
    write_file(wwwroot / "x.MAP", b"MAP")
    write_file(wwwroot / "assets" / "app.css", b"css")
    out = tmp_path / "web-pages"

    assert run_stage(wwwroot, out) == 0

    files = staged_files(out)
    assert "index.html" in files
    assert files["assets/app.css"].read_bytes() == b"css"
    assert not any(
        name.lower().endswith((".br", ".gz", ".map")) for name in files
    )
    assert not (out / "index.html.br").exists()
    assert "已跳过: 6" in capsys.readouterr().out
    # 成功后不应残留临时暂存目录
    assert not any(".staging-" in path.name for path in tmp_path.iterdir())


def test_normal_copy_prints_summary(tmp_path, capsys):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"

    assert run_stage(wwwroot, out) == 0
    captured = capsys.readouterr()

    files = staged_files(out)
    total_bytes = sum(path.stat().st_size for path in files.values())
    assert len(files) == 9
    assert f"文件数: {len(files)}" in captured.out
    assert f"总字节: {total_bytes}" in captured.out
    assert "最大文件:" in captured.out
    assert "已跳过: 0" in captured.out
    assert captured.err == ""
    # 嵌套相对路径保留，内容与源一致
    assert files["_framework/dotnet.js"].read_bytes() == b"// js"
    assert files["_framework/dotnet.native.0123456789.wasm"].read_bytes() == b"wasm"


def test_missing_required_files_fails_and_lists_them(tmp_path, capsys):
    wwwroot = make_wwwroot(tmp_path)
    (wwwroot / "robots.txt").unlink()
    (wwwroot / "_headers").unlink()
    out = tmp_path / "web-pages"

    assert run_stage(wwwroot, out) != 0
    captured = capsys.readouterr()
    assert "必需文件缺失" in captured.err
    assert "robots.txt" in captured.err
    assert "_headers" in captured.err
    assert not out.exists()


@pytest.mark.parametrize(
    "bad_relative",
    [
        "_framework/dotnet.native.wasm",  # 无指纹
        "_framework/SeatFlow.dat",  # 无指纹 dat
        "_framework/dotnet.native.ABCDEFGHIJ.wasm",  # 大写不算合法指纹
    ],
)
def test_fingerprint_guard_rejects_unhashed_wasm_and_dat(
    tmp_path, bad_relative, capsys
):
    wwwroot = make_wwwroot(tmp_path)
    write_file(wwwroot / bad_relative, b"bad")
    out = tmp_path / "web-pages"

    assert run_stage(wwwroot, out) != 0
    captured = capsys.readouterr()
    assert "指纹守卫失败" in captured.err
    assert bad_relative in captured.err
    assert "immutable" in captured.err
    assert not out.exists()


def test_fingerprint_guard_accepts_valid_hashed_wasm_and_dat(tmp_path):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"

    assert run_stage(wwwroot, out) == 0
    assert (out / "_framework" / "dotnet.native.0123456789.wasm").exists()
    assert (out / "_framework" / "SeatFlow.abcdef0123.dat").exists()


def test_file_count_limit(tmp_path, monkeypatch, capsys):
    wwwroot = make_wwwroot(tmp_path)
    count = len([path for path in wwwroot.rglob("*") if path.is_file()])
    out = tmp_path / "web-pages"

    monkeypatch.setattr(stage_web_pages, "MAX_FILES", count - 1)
    assert run_stage(wwwroot, out) != 0
    assert "文件总数超过上限" in capsys.readouterr().err
    assert not out.exists()

    # 恰好等于上限应通过
    monkeypatch.setattr(stage_web_pages, "MAX_FILES", count)
    assert run_stage(wwwroot, out) == 0
    assert (out / "index.html").exists()


def test_file_size_limit(tmp_path, monkeypatch, capsys):
    wwwroot = make_wwwroot(tmp_path)
    big = wwwroot / "_framework" / "big.0123456789.dat"
    write_file(big, b"x" * 64)
    out = tmp_path / "web-pages"

    monkeypatch.setattr(stage_web_pages, "MAX_FILE_BYTES", 32)
    assert run_stage(wwwroot, out) != 0
    assert "单文件大小超过上限" in capsys.readouterr().err
    assert not out.exists()

    # 恰好等于上限应通过（≤ 而非 <）
    monkeypatch.setattr(stage_web_pages, "MAX_FILE_BYTES", 64)
    assert run_stage(wwwroot, out) == 0
    assert (out / "_framework" / "big.0123456789.dat").exists()


def test_non_empty_out_without_clean_fails(tmp_path, capsys):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"
    write_file(out / "stale.txt", b"stale")

    assert run_stage(wwwroot, out) != 0
    captured = capsys.readouterr()
    assert "输出目录非空" in captured.err
    assert "--clean" in captured.err
    # 失败不应改动已有输出目录
    assert (out / "stale.txt").read_bytes() == b"stale"
    assert not (out / "index.html").exists()


def test_non_empty_out_with_clean_succeeds(tmp_path):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"
    write_file(out / "stale.txt", b"stale")
    stage_marker(out).write_text("marker", encoding="utf-8")

    assert run_stage(wwwroot, out, "--clean") == 0
    assert not (out / "stale.txt").exists()
    assert (out / "index.html").exists()


def test_clean_works_when_output_does_not_exist(tmp_path):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"

    assert run_stage(wwwroot, out, "--clean") == 0
    assert (out / "index.html").exists()
    assert stage_marker(out).is_file()


def test_non_empty_out_with_clean_requires_owner_marker(tmp_path, capsys):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"
    write_file(out / "stale.txt", b"stale")

    assert run_stage(wwwroot, out, "--clean") != 0
    captured = capsys.readouterr()
    assert "归属标记" in captured.err
    assert "拒绝用 --clean 清理" in captured.err
    assert (out / "stale.txt").read_bytes() == b"stale"
    assert not (out / "index.html").exists()


def test_marker_write_failure_keeps_existing_output(
    tmp_path, monkeypatch, capsys
):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"
    write_file(out / "keep.txt", b"keep")
    marker = stage_marker(out)
    marker.write_text("old marker", encoding="utf-8")
    original_write_text = Path.write_text

    def fail_marker_temp(self, *args, **kwargs):
        if self.name.startswith(".web-pages.seatflow-stage.tmp-"):
            raise OSError("simulated marker write failure")
        return original_write_text(self, *args, **kwargs)

    monkeypatch.setattr(Path, "write_text", fail_marker_temp)

    assert run_stage(wwwroot, out, "--clean") != 0
    captured = capsys.readouterr()
    assert "写入暂存产物失败" in captured.err
    assert (out / "keep.txt").read_bytes() == b"keep"
    assert marker.read_text(encoding="utf-8") == "old marker"
    assert not list(tmp_path.glob(".web-pages.seatflow-stage.tmp-*"))
    assert not list(tmp_path.glob(".web-pages.staging-*"))


def test_stage_writes_owner_marker_outside_output(tmp_path):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"

    assert run_stage(wwwroot, out) == 0

    marker = stage_marker(out)
    assert marker.is_file()
    assert "stage_web_pages.py" in marker.read_text(encoding="utf-8")
    assert not (out / marker.name).exists()
    assert list(out.rglob("*.seatflow-stage")) == []


def test_oserror_is_reported_without_traceback(
    tmp_path, monkeypatch, capsys
):
    wwwroot = make_wwwroot(tmp_path)
    out = tmp_path / "web-pages"

    def fail_collect(path):
        raise OSError("simulated IO failure")

    monkeypatch.setattr(stage_web_pages, "collect_source_files", fail_collect)

    assert run_stage(wwwroot, out) == 1
    captured = capsys.readouterr()
    assert "暂存失败" in captured.err
    assert "simulated IO failure" in captured.err


def test_dangerous_output_paths_rejected(tmp_path, monkeypatch, capsys):
    wwwroot = make_wwwroot(tmp_path)

    # 与 wwwroot 相同
    assert run_stage(wwwroot, wwwroot, "--clean") != 0
    assert "不能与 wwwroot 相同" in capsys.readouterr().err
    assert (wwwroot / "index.html").exists()

    # 位于 wwwroot 内
    inside = wwwroot / "nested"
    assert run_stage(wwwroot, inside, "--clean") != 0
    assert "不能位于 wwwroot 内" in capsys.readouterr().err
    assert not inside.exists()

    # 包含 wwwroot
    assert run_stage(wwwroot, tmp_path, "--clean") != 0
    assert "不能包含 wwwroot" in capsys.readouterr().err
    assert (wwwroot / "index.html").exists()

    # 当前工作目录
    work = tmp_path / "work"
    work.mkdir()
    monkeypatch.chdir(work)
    assert run_stage(wwwroot, Path("."), "--clean") != 0
    assert "当前工作目录" in capsys.readouterr().err
    assert work.exists()


def test_root_output_dir_rejected_directly(tmp_path):
    wwwroot = make_wwwroot(tmp_path)
    root = Path(Path.cwd().anchor)
    # 根目录总是包含 wwwroot（跨盘符时由根目录专项检查兜底），必须拒绝
    with pytest.raises(stage_web_pages.StageError):
        stage_web_pages.validate_output_dir(root, wwwroot)


def test_top_level_output_dir_rejected_directly(tmp_path):
    wwwroot = make_wwwroot(tmp_path)
    # 文件系统顶层目录（如 /tmp、/home）同样属于危险输出位置
    top_level = Path(Path.cwd().anchor) / "seatflow-danger-test"
    with pytest.raises(stage_web_pages.StageError, match="顶层目录"):
        stage_web_pages.validate_output_dir(top_level, wwwroot)


def test_validation_failure_keeps_existing_output(tmp_path, capsys):
    wwwroot = make_wwwroot(tmp_path)
    (wwwroot / "robots.txt").unlink()
    out = tmp_path / "web-pages"
    write_file(out / "keep.txt", b"keep")

    # 即使带 --clean，校验失败也不得删除/改动旧产物
    assert run_stage(wwwroot, out, "--clean") != 0
    assert "必需文件缺失" in capsys.readouterr().err
    assert (out / "keep.txt").read_bytes() == b"keep"
    assert not (out / "index.html").exists()
