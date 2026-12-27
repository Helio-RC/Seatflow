#!/usr/bin/env python3
"""CI 冒烟校验：验证本次 Cloudflare Pages Direct Upload 部署。

WASM 在线版迁到 Pages 后，部署地址是本次随机生成的 `*.pages.dev` 子域（之后由人工
Bulk Redirect 到自定义域），因此不能打固定的 `seatflow-online.pages.dev`。本脚本
只校验本次部署 URL，且不跟随重定向、不做任何网络写操作、不含任何 Cloudflare 令牌。

校验点:
  - /                    200、text/html、X-Robots-Tag: noindex、
                         X-Frame-Options: DENY、X-Content-Type-Options: nosniff、
                         Cache-Control: no-cache
  - /sw.js               200、Cache-Control: no-cache
  - /_framework/dotnet.js 200、Cache-Control: no-cache、不能是 HTML
  - /manifest.webmanifest 200、application/manifest+json、Cache-Control: no-cache
  - 一个带指纹的 .wasm    200、application/wasm、immutable + max-age=31536000、
                         启用压缩时必须返回 Content-Encoding
  - 一个带指纹的 .dat    若产物中存在：200、application/wasm（触发 Cloudflare 自动压缩）、
                         immutable + max-age=31536000、启用压缩时必须返回 Content-Encoding
  - /robots.txt          200 且内容含 Disallow
  - 缺失路径与 .br 副本   必须 404（确认没有上传预压缩副本）

任一响应返回 403/429 视为 Cloudflare 对 runner 的挑战：打印警告并以 0 退出，
避免把防护拦截误报成部署失败。仅当挑战发生前还没有任何真实失败项时才跳过；
挑战前已有失败项时仍按失败退出。

用法:
  python3 scripts/ci/verify_web_pages.py \
    --base-url "$DEPLOYMENT_URL" --build-dir web-pages --wait-seconds 90
"""

import argparse
import http.client
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass
from email.message import Message
from pathlib import Path
from typing import Optional

DEFAULT_WAIT_SECONDS = 90
REQUEST_TIMEOUT_SECONDS = 20
POLL_INTERVAL_SECONDS = 2
MAX_BODY_BYTES = 2 * 1024 * 1024
PROBE_MIN_BYTES = 1024

# 线上固定别名：不能拿来冒烟（必须用本次部署的随机地址），自定义域同理
PRODUCTION_ALIAS_HOST = "seatflow-online.pages.dev"
CHALLENGE_STATUSES = {403, 429}

MISSING_PATH = "/_framework/__missing__.wasm"
PRELOADED_COPY_PATH = "/_framework/dotnet.js.br"
ROBOTS_PATH = "/robots.txt"
WASM_PROBE_ACCEPT_ENCODING = "gzip, br, zstd"
ALLOWED_ENCODINGS = {"br", "gzip", "zstd"}
HTML_TYPES = {"text/html", "application/xhtml+xml"}

FINGERPRINT_WASM_RE = re.compile(r"\.[a-z0-9]{10}\.wasm$")
FINGERPRINT_DAT_RE = re.compile(r"\.[a-z0-9]{10}\.dat$")
IMMUTABLE_MAX_AGE_RE = re.compile(r"(?:^|[,\s])max-age=31536000(?:$|[,\s])", re.IGNORECASE)
USER_AGENT = "SeatFlow-CI-WebVerifier/1.0"


class VerificationError(Exception):
    """参数/本地产物错误，直接以非零退出。"""


class ChallengeDetected(Exception):
    """Cloudflare 对 runner 发起挑战（403/429），按约定视为跳过而非失败。"""

    def __init__(self, url: str, status: int):
        super().__init__(f"{url} → HTTP {status}")
        self.url = url
        self.status = status


@dataclass
class Response:
    """一次 HTTP 响应的最小快照（不保留连接；wasm 不读响应体）。"""

    status: Optional[int] = None
    headers: Optional[Message] = None
    body: bytes = b""
    error: Optional[str] = None


class _NoRedirectHandler(urllib.request.HTTPRedirectHandler):
    """禁止跟随重定向：3xx 原样返回，由校验逻辑判定为不符合期望。"""

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def build_opener() -> urllib.request.OpenerDirector:
    return urllib.request.build_opener(_NoRedirectHandler())


def fetch(
    opener: urllib.request.OpenerDirector,
    url: str,
    *,
    accept_encoding: Optional[str] = None,
    read_body: bool = False,
) -> Response:
    """发起一次 GET 并只读取需要的响应体；不自动解压、不跟随重定向。"""
    headers = {"User-Agent": USER_AGENT}
    if accept_encoding is not None:
        headers["Accept-Encoding"] = accept_encoding
    request = urllib.request.Request(url, headers=headers, method="GET")
    try:
        response = opener.open(request, timeout=REQUEST_TIMEOUT_SECONDS)
    except urllib.error.HTTPError as error:
        body = b""
        if read_body:
            try:
                body = error.read(MAX_BODY_BYTES)
            except (OSError, http.client.HTTPException):
                body = b""
        headers_obj = error.headers
        error.close()
        return Response(status=error.code, headers=headers_obj, body=body)
    except (urllib.error.URLError, OSError) as error:
        reason = getattr(error, "reason", error)
        return Response(error=str(reason))

    with response:
        try:
            # wasm 等大文件只取头部后立即关闭，绝不在内存里读取/解压
            body = response.read(MAX_BODY_BYTES) if read_body else b""
        except (OSError, http.client.HTTPException) as error:
            # open() 成功但读取响应体时连接中断/超时，同样按连接错误返回，
            # 让根路径重试等上层逻辑有机会处理，而不是抛出 traceback。
            return Response(error=f"读取响应体失败: {error}")
        return Response(status=response.status, headers=response.headers, body=body)


def request_checked(
    opener: urllib.request.OpenerDirector,
    url: str,
    *,
    accept_encoding: Optional[str] = None,
    read_body: bool = False,
) -> Response:
    """请求并在命中 403/429 时抛出挑战信号。"""
    response = fetch(
        opener, url, accept_encoding=accept_encoding, read_body=read_body
    )
    if response.error is None and response.status in CHALLENGE_STATUSES:
        raise ChallengeDetected(url, response.status)
    return response


def header_value(headers: Optional[Message], name: str) -> str:
    if headers is None:
        return ""
    value = headers.get(name)
    return value or ""


def media_type(value: str) -> str:
    """取 Content-Type 的媒体类型部分并小写化（忽略分号参数）。"""
    return value.split(";", 1)[0].strip().lower()


def normalize_base_url(value: str) -> str:
    """校验并规范化部署地址：必须是本次随机 *.pages.dev，不接受固定别名/自定义域。"""
    parsed = urllib.parse.urlsplit(value.strip())
    if parsed.scheme not in ("http", "https") or not parsed.hostname:
        raise VerificationError(f"--base-url 不是合法的 http(s) 地址: {value!r}")
    if parsed.path not in ("", "/") or parsed.query or parsed.fragment:
        raise VerificationError(f"--base-url 必须是不带路径/查询/片段的站点根地址: {value!r}")
    host = parsed.hostname.lower()
    if not host.endswith(".pages.dev"):
        raise VerificationError(
            f"--base-url 必须是本次部署的 *.pages.dev 地址（不接受线上自定义域）: {host}"
        )
    if host == PRODUCTION_ALIAS_HOST:
        raise VerificationError(
            f"--base-url 不能是固定别名 {PRODUCTION_ALIAS_HOST}，"
            "请由 workflow 传入本次部署的随机 *.pages.dev 地址"
        )
    return f"{parsed.scheme}://{parsed.netloc}"


def join_url(base_url: str, path: str) -> str:
    return base_url + "/" + urllib.parse.quote(path.lstrip("/"), safe="/")


def _select_probe(
    build_dir: Path,
    suffix: str,
    fingerprint_re: re.Pattern,
    *,
    required: bool,
) -> Optional[str]:
    """从本地暂存产物里挑选用于 MIME/压缩校验的小资源。

    依次优先：带 10 位指纹且大于 1024 字节中最小的 → 带指纹中最小的
    → 大于 1024 字节中最小的 → 全部中最小的。required=False 时缺失返回 None。
    """
    if not build_dir.is_dir():
        raise VerificationError(f"--build-dir 目录不存在: {build_dir}")
    framework = build_dir / "_framework"
    if not framework.is_dir():
        raise VerificationError(f"暂存产物缺少 _framework 目录: {build_dir}")
    candidates = [
        path
        for path in framework.rglob("*")
        if path.is_file() and path.suffix.lower() == suffix
    ]
    if not candidates:
        if required:
            raise VerificationError(f"暂存产物中未找到 {suffix} 文件: {framework}")
        return None
    fingerprinted = [
        path for path in candidates if fingerprint_re.search(path.name)
    ]
    above_min = [path for path in fingerprinted if path.stat().st_size > PROBE_MIN_BYTES]
    pool = (
        above_min
        or fingerprinted
        or [path for path in candidates if path.stat().st_size > PROBE_MIN_BYTES]
        or candidates
    )
    chosen = min(pool, key=lambda path: path.stat().st_size)
    return chosen.relative_to(build_dir).as_posix()


def select_probe_wasm(build_dir: Path) -> str:
    """挑选用于 MIME/压缩校验的小 wasm（必须存在）。"""
    selected = _select_probe(
        build_dir, ".wasm", FINGERPRINT_WASM_RE, required=True
    )
    assert selected is not None
    return selected


def select_probe_dat(build_dir: Path) -> Optional[str]:
    """挑选一个 .dat 用于压缩校验；产物中没有 .dat 时返回 None。

    .NET WASM 的 ICU 数据通常是 `icudt_*.dat`，在 _headers 中声明为
    application/wasm 以触发 Cloudflare 的 Brotli 自动压缩（见 wwwroot/_headers）。
    """
    return _select_probe(build_dir, ".dat", FINGERPRINT_DAT_RE, required=False)


class Report:
    """收集通过/失败项，最后输出明细摘要。"""

    def __init__(self):
        self.passed = 0
        self.failures = []

    def ok(self, message: str) -> None:
        self.passed += 1
        print(f"  ✓ {message}")

    def fail(self, message: str) -> None:
        self.failures.append(message)
        print(f"  ✗ {message}")


def expect_status(report: Report, path: str, response: Response, expected: int) -> bool:
    if response.error is not None:
        report.fail(f"{path}: 请求失败（{response.error}）")
        return False
    if response.status != expected:
        report.fail(f"{path}: 期望 HTTP {expected}，实际 HTTP {response.status}")
        return False
    report.ok(f"{path}: HTTP {expected}")
    return True


def check_root(report: Report, response: Response) -> None:
    if not expect_status(report, "/", response, 200):
        return

    content_type = header_value(response.headers, "Content-Type")
    if media_type(content_type) == "text/html":
        report.ok(f"/ Content-Type 为 text/html（实际: {content_type}）")
    else:
        report.fail(
            f"/ Content-Type 期望 text/html，实际为 {content_type or '（缺失）'}"
        )

    robots_tag = header_value(response.headers, "X-Robots-Tag")
    if "noindex" in robots_tag.lower():
        report.ok(f"/ X-Robots-Tag 含 noindex（实际: {robots_tag}）")
    else:
        report.fail(
            f"/ X-Robots-Tag 期望含 noindex，实际为 {robots_tag or '（缺失）'}"
        )

    frame_options = header_value(response.headers, "X-Frame-Options")
    if frame_options.strip().upper() == "DENY":
        report.ok(f"/ X-Frame-Options 为 DENY（实际: {frame_options}）")
    else:
        report.fail(
            f"/ X-Frame-Options 期望 DENY，实际为 {frame_options or '（缺失）'}"
        )

    nosniff = header_value(response.headers, "X-Content-Type-Options")
    if nosniff.strip().lower() == "nosniff":
        report.ok(f"/ X-Content-Type-Options 为 nosniff（实际: {nosniff}）")
    else:
        report.fail(
            f"/ X-Content-Type-Options 期望 nosniff，实际为 {nosniff or '（缺失）'}"
        )

    cache_control = header_value(response.headers, "Cache-Control")
    if "no-cache" in cache_control.lower():
        report.ok(f"/ Cache-Control 含 no-cache（实际: {cache_control}）")
    else:
        report.fail(
            f"/ Cache-Control 期望含 no-cache，实际为 {cache_control or '（缺失）'}"
        )

    body_text = response.body.decode("utf-8", "replace")
    if "avalonia-splash" in body_text:
        report.ok("/ 响应内容含 avalonia-splash")
    else:
        report.fail("/ 响应内容未找到 avalonia-splash（入口 HTML 可能不是预期产物）")


def check_sw(report: Report, response: Response) -> None:
    if not expect_status(report, "/sw.js", response, 200):
        return
    cache_control = header_value(response.headers, "Cache-Control")
    if "no-cache" in cache_control.lower():
        report.ok(f"/sw.js Cache-Control 含 no-cache（实际: {cache_control}）")
    else:
        report.fail(
            f"/sw.js Cache-Control 期望含 no-cache，实际为 {cache_control or '（缺失）'}"
        )


def check_dotnet_js(report: Report, response: Response) -> None:
    if not expect_status(report, "/_framework/dotnet.js", response, 200):
        return
    cache_control = header_value(response.headers, "Cache-Control")
    if "no-cache" in cache_control.lower():
        report.ok(
            f"/_framework/dotnet.js Cache-Control 含 no-cache（实际: {cache_control}）"
        )
    else:
        report.fail(
            "/_framework/dotnet.js Cache-Control 期望含 no-cache，"
            f"实际为 {cache_control or '（缺失）'}"
        )
    content_type = header_value(response.headers, "Content-Type")
    current_type = media_type(content_type)
    if not current_type:
        report.fail("/_framework/dotnet.js Content-Type 缺失（期望 JavaScript，不能是 HTML）")
    elif current_type in HTML_TYPES:
        report.fail(
            f"/_framework/dotnet.js 返回了 HTML（Content-Type: {content_type}）"
        )
    else:
        report.ok(f"/_framework/dotnet.js 不是 HTML（Content-Type: {content_type}）")


def check_manifest(report: Report, response: Response) -> None:
    if not expect_status(report, "/manifest.webmanifest", response, 200):
        return
    content_type = header_value(response.headers, "Content-Type")
    if media_type(content_type) == "application/manifest+json":
        report.ok(
            f"/manifest.webmanifest Content-Type 为 application/manifest+json"
            f"（实际: {content_type}）"
        )
    else:
        report.fail(
            "/manifest.webmanifest Content-Type 期望 application/manifest+json，"
            f"实际为 {content_type or '（缺失）'}"
        )
    cache_control = header_value(response.headers, "Cache-Control")
    if "no-cache" in cache_control.lower():
        report.ok(
            f"/manifest.webmanifest Cache-Control 含 no-cache（实际: {cache_control}）"
        )
    else:
        report.fail(
            "/manifest.webmanifest Cache-Control 期望含 no-cache，"
            f"实际为 {cache_control or '（缺失）'}"
        )


def check_immutable_asset(report: Report, path: str, response: Response) -> None:
    """校验带指纹的 _framework 资源：MIME、immutable 缓存与自动压缩。

    .wasm 与 ICU .dat 都在 _headers 中声明为 application/wasm；
    .dat 的 MIME 声明是为了命中 Cloudflare 的 Brotli 自动压缩白名单。
    """
    if not expect_status(report, path, response, 200):
        return
    content_type = header_value(response.headers, "Content-Type")
    if media_type(content_type) == "application/wasm":
        report.ok(f"{path} Content-Type 为 application/wasm（实际: {content_type}）")
    else:
        report.fail(
            f"{path} Content-Type 期望 application/wasm，"
            f"实际为 {content_type or '（缺失）'}"
        )
    cache_control = header_value(response.headers, "Cache-Control")
    if "immutable" in cache_control.lower():
        report.ok(f"{path} Cache-Control 含 immutable（实际: {cache_control}）")
    else:
        report.fail(
            f"{path} Cache-Control 期望含 immutable，"
            f"实际为 {cache_control or '（缺失）'}"
        )
    if IMMUTABLE_MAX_AGE_RE.search(cache_control):
        report.ok(f"{path} Cache-Control 含 max-age=31536000（实际: {cache_control}）")
    else:
        report.fail(
            f"{path} Cache-Control 期望含 max-age=31536000，"
            f"实际为 {cache_control or '（缺失）'}"
        )
    encoding_header = header_value(response.headers, "Content-Encoding")
    encodings = {
        token.strip().lower()
        for token in encoding_header.split(",")
        if token.strip()
    }
    if encodings & ALLOWED_ENCODINGS:
        report.ok(f"{path} 已压缩（Content-Encoding: {encoding_header}）")
    else:
        report.fail(
            f"{path} 期望返回 br/gzip/zstd 压缩（Content-Encoding），"
            f"实际为 {encoding_header or '（缺失）'}"
        )


def check_wasm(report: Report, path: str, response: Response) -> None:
    check_immutable_asset(report, path, response)


def check_dat(report: Report, path: str, response: Response) -> None:
    check_immutable_asset(report, path, response)


def check_missing(report: Report, path: str, response: Response) -> None:
    expect_status(report, path, response, 404)


def check_robots(report: Report, response: Response) -> None:
    if not expect_status(report, ROBOTS_PATH, response, 200):
        return
    body_text = response.body.decode("utf-8", "replace")
    if "Disallow" in body_text:
        report.ok(f"{ROBOTS_PATH} 内容含 Disallow")
    else:
        report.fail(f"{ROBOTS_PATH} 内容未找到 Disallow")


def wait_for_root(
    opener: urllib.request.OpenerDirector,
    base_url: str,
    wait_seconds: int,
    report: Report,
) -> Optional[Response]:
    """轮询根路径直到就绪。

    在 wait_seconds 内重试连接错误、5xx 与 404（首次部署 URL 可能短暂 404）；
    200 视为就绪返回；3xx 与其他 4xx 立即返回，交由后续断言报告失败；
    403/429 仍作为 Cloudflare 对 runner 的挑战信号。超时记为失败。
    """
    url = join_url(base_url, "/")
    deadline = time.monotonic() + max(wait_seconds, 0)
    while True:
        response = fetch(opener, url, accept_encoding="identity", read_body=True)
        if response.error is None and response.status in CHALLENGE_STATUSES:
            raise ChallengeDetected(url, response.status)
        if response.error is None and response.status == 200:
            return response
        # 3xx 与其他 4xx（403/429 已在上面处理）不重试，直接交给后续断言判失败
        if response.error is None and response.status < 500 and response.status != 404:
            return response
        reason = response.error or f"HTTP {response.status}"
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            report.fail(f"/: 根路径在 {wait_seconds} 秒内未就绪（最后错误: {reason}）")
            return None
        print(f"  … 根路径尚未就绪（{reason}），等待 {min(POLL_INTERVAL_SECONDS, remaining):.0f} 秒后重试")
        time.sleep(min(POLL_INTERVAL_SECONDS, remaining))


def verify_deployment(
    report: Report,
    opener: urllib.request.OpenerDirector,
    base_url: str,
    wasm_relative: str,
    dat_relative: Optional[str],
    wait_seconds: int,
) -> None:
    """按顺序执行全部校验；失败记录进 report，挑战信号向上抛。"""
    print(f"验证本次 Pages 部署: {base_url}")
    print(f"探测 wasm: /{wasm_relative}")
    if dat_relative:
        print(f"探测 dat: /{dat_relative}")

    root_response = wait_for_root(opener, base_url, wait_seconds, report)
    if root_response is None:
        return
    check_root(report, root_response)

    check_sw(
        report,
        request_checked(
            opener,
            join_url(base_url, "/sw.js"),
            accept_encoding="identity",
            read_body=False,
        ),
    )
    check_dotnet_js(
        report,
        request_checked(
            opener,
            join_url(base_url, "/_framework/dotnet.js"),
            accept_encoding="identity",
            read_body=False,
        ),
    )
    check_manifest(
        report,
        request_checked(
            opener,
            join_url(base_url, "/manifest.webmanifest"),
            accept_encoding="identity",
            read_body=False,
        ),
    )
    probe_path = "/" + wasm_relative
    check_wasm(
        report,
        probe_path,
        request_checked(
            opener,
            join_url(base_url, wasm_relative),
            accept_encoding=WASM_PROBE_ACCEPT_ENCODING,
            read_body=False,
        ),
    )
    if dat_relative:
        check_dat(
            report,
            "/" + dat_relative,
            request_checked(
                opener,
                join_url(base_url, dat_relative),
                accept_encoding=WASM_PROBE_ACCEPT_ENCODING,
                read_body=False,
            ),
        )
    check_missing(
        report,
        MISSING_PATH,
        request_checked(
            opener,
            join_url(base_url, MISSING_PATH),
            accept_encoding="identity",
            read_body=False,
        ),
    )
    check_missing(
        report,
        PRELOADED_COPY_PATH,
        request_checked(
            opener,
            join_url(base_url, PRELOADED_COPY_PATH),
            accept_encoding="identity",
            read_body=False,
        ),
    )
    check_robots(
        report,
        request_checked(
            opener,
            join_url(base_url, ROBOTS_PATH),
            accept_encoding="identity",
            read_body=True,
        ),
    )


def print_summary(report: Report) -> int:
    print()
    if report.failures:
        print(f"✗ 冒烟校验失败：{len(report.failures)} 项不通过（通过 {report.passed} 项）")
        for failure in report.failures:
            print(f"  - {failure}")
        return 1
    print(f"✓ 冒烟校验通过：{report.passed} 项检查全部通过")
    return 0


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(
        description="校验本次 Cloudflare Pages Direct Upload 部署（只读，无网络写操作）"
    )
    parser.add_argument(
        "--base-url",
        required=True,
        help="本次部署的随机 *.pages.dev 地址（不要传固定别名或线上自定义域）",
    )
    parser.add_argument(
        "--build-dir",
        required=True,
        help="本地暂存产物目录（用于挑选带指纹 wasm/dat 做 MIME/压缩校验）",
    )
    parser.add_argument(
        "--wait-seconds",
        type=int,
        default=DEFAULT_WAIT_SECONDS,
        help=f"等待根路径就绪的最长秒数（默认 {DEFAULT_WAIT_SECONDS}）",
    )
    args = parser.parse_args(argv)

    report = Report()
    try:
        base_url = normalize_base_url(args.base_url)
        wasm_relative = select_probe_wasm(Path(args.build_dir))
        dat_relative = select_probe_dat(Path(args.build_dir))
        opener = build_opener()
        verify_deployment(
            report, opener, base_url, wasm_relative, dat_relative, args.wait_seconds
        )
    except ChallengeDetected as challenge:
        warning = (
            f"⚠ 警告：检测到 Cloudflare 对 runner 的挑战（{challenge.url} → HTTP {challenge.status}）。"
            "这是防护拦截而非部署失败。"
        )
        print(warning, file=sys.stderr)
        if report.failures:
            # 挑战发生前已有真实失败项：不能按挑战跳过，必须以非零退出
            print(
                "  但挑战发生前已有真实失败项，不按挑战跳过处理；以下输出已有失败摘要。",
                file=sys.stderr,
            )
            print(
                f"::warning::Cloudflare 挑战（HTTP {challenge.status}）发生前已有失败项，"
                "冒烟校验按失败处理。"
            )
            print_summary(report)
            return 1
        print(
            f"  挑战前已完成 {report.passed} 项检查且无真实失败项，"
            "按约定跳过剩余冒烟校验并以成功退出。",
            file=sys.stderr,
        )
        print(
            f"::warning::Cloudflare 对 runner 发起挑战（HTTP {challenge.status}），"
            "在无既有失败的情况下跳过 Pages 冒烟校验。"
        )
        return 0
    except VerificationError as error:
        print(f"✗ {error}", file=sys.stderr)
        return 1
    return print_summary(report)


if __name__ == "__main__":
    raise SystemExit(main())
