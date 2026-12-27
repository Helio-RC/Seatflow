#!/usr/bin/env python3
"""verify_web_pages.py 单元测试（pytest、离线、不访问真实 Cloudflare）。

全部通过假 opener 注入响应；不使用真实网络，也不读取任何 Cloudflare 令牌。
"""

import io
import sys
import urllib.error
import urllib.parse
from email.message import Message
from pathlib import Path

import pytest

SCRIPTS_DIR = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(SCRIPTS_DIR / "ci"))

import verify_web_pages  # noqa: E402

BASE_URL = "https://abc123.seatflow-online.pages.dev"


class FakeTime:
    """可推进的时钟替身，避免真实 sleep 与不确定等待。"""

    def __init__(self, start: float = 1000.0):
        self.now = start

    def monotonic(self) -> float:
        return self.now

    def sleep(self, seconds: float) -> None:
        self.now += seconds


class FakeResponse:
    """urllib 响应对象的最小替身（支持 with/read/close）。"""

    def __init__(self, status: int, headers: Message, body: bytes):
        self.status = status
        self.headers = headers
        self._body = io.BytesIO(body)

    def read(self, size: int = -1) -> bytes:
        return self._body.read(size)

    def close(self) -> None:
        self._body.close()

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc, traceback):
        self.close()
        return False


def make_headers(items: dict) -> Message:
    message = Message()
    for key, value in items.items():
        message[key] = value
    return message


class FakeOpener:
    """opener 替身：handler 按 URL 返回 (status, headers, body) 或抛异常。"""

    def __init__(self, handler):
        self.handler = handler
        self.requests = []

    def open(self, request, timeout=None):
        self.requests.append(request.full_url)
        status, headers, body = self.handler(request.full_url)
        message = make_headers(headers or {})
        if status >= 400:
            raise urllib.error.HTTPError(
                request.full_url,
                status,
                f"fake HTTP {status}",
                message,
                io.BytesIO(body),
            )
        return FakeResponse(status, message, body)


def make_build_dir(tmp_path: Path) -> Path:
    """生成一个带指纹 wasm 与一个带指纹 dat 的最小暂存目录。"""
    build_dir = tmp_path / "web-pages"
    framework = build_dir / "_framework"
    framework.mkdir(parents=True)
    (framework / "dotnet.native.0123456789.wasm").write_bytes(b"x" * 2048)
    (framework / "icudt_CJK.abcdef0123.dat").write_bytes(b"x" * 2048)
    return build_dir


def test_normalize_base_url_accepts_random_deployment_url():
    assert verify_web_pages.normalize_base_url(BASE_URL) == BASE_URL
    assert verify_web_pages.normalize_base_url(BASE_URL + "/") == BASE_URL


@pytest.mark.parametrize(
    "url",
    [
        "https://seatflow-online.pages.dev",  # 固定别名
        "https://online.seatflow.work",  # 线上自定义域
        "https://abc123.seatflow-online.pages.dev/deploy",  # 带路径
        "https://abc123.seatflow-online.pages.dev/?x=1",  # 查询串
        "https://abc123.seatflow-online.pages.dev/#frag",  # 片段
        "http://localhost:8000",  # 非 *.pages.dev
        "not-a-url",
    ],
)
def test_normalize_base_url_rejects_alias_custom_domain_and_paths(url):
    with pytest.raises(verify_web_pages.VerificationError):
        verify_web_pages.normalize_base_url(url)


def test_select_probe_wasm_picks_smallest_fingerprinted_over_1kb(tmp_path):
    build_dir = tmp_path / "web-pages"
    framework = build_dir / "_framework"
    framework.mkdir(parents=True)
    (framework / "tiny.wasm").write_bytes(b"x" * 100)  # 无指纹但最小
    (framework / "small.0123456789.wasm").write_bytes(b"x" * 500)  # 带指纹但 ≤1KB
    (framework / "medium.abcdef0123.wasm").write_bytes(b"x" * 2000)
    (framework / "large.0123456789.wasm").write_bytes(b"x" * 5000)

    assert verify_web_pages.select_probe_wasm(build_dir) == (
        "_framework/medium.abcdef0123.wasm"
    )


def test_select_probe_wasm_falls_back_to_smallest_fingerprinted(tmp_path):
    build_dir = tmp_path / "web-pages"
    framework = build_dir / "_framework"
    framework.mkdir(parents=True)
    (framework / "tiny.wasm").write_bytes(b"x" * 50)
    (framework / "hashed.0123456789.wasm").write_bytes(b"x" * 100)

    # 没有 >1KB 的带指纹 wasm 时，退回最小的带指纹文件
    assert verify_web_pages.select_probe_wasm(build_dir) == (
        "_framework/hashed.0123456789.wasm"
    )


@pytest.mark.parametrize("failure", [404, 503, "connection"])
def test_wait_for_root_retries_until_ready(monkeypatch, failure):
    monkeypatch.setattr(verify_web_pages, "time", FakeTime())
    attempts = {"count": 0}

    def handler(url):
        assert url == BASE_URL + "/"
        attempts["count"] += 1
        if attempts["count"] == 1:
            if failure == "connection":
                raise urllib.error.URLError("connection refused")
            return failure, {}, b""
        return 200, {"Content-Type": "text/html"}, b"ok"

    opener = FakeOpener(handler)
    report = verify_web_pages.Report()

    response = verify_web_pages.wait_for_root(opener, BASE_URL, 5, report)

    assert response is not None
    assert response.status == 200
    assert attempts["count"] == 2
    assert report.failures == []


@pytest.mark.parametrize("failure", [404, 503, "connection"])
def test_wait_for_root_times_out(monkeypatch, failure):
    monkeypatch.setattr(verify_web_pages, "time", FakeTime())
    attempts = {"count": 0}

    def handler(url):
        attempts["count"] += 1
        if failure == "connection":
            raise urllib.error.URLError("connection refused")
        return failure, {}, b""

    opener = FakeOpener(handler)
    report = verify_web_pages.Report()

    # wait_seconds=3、重试间隔 2s：t=1000 失败→sleep 2→t=1002 失败→sleep 1→t=1003 超时
    response = verify_web_pages.wait_for_root(opener, BASE_URL, 3, report)

    assert response is None
    assert attempts["count"] == 3
    assert len(report.failures) == 1
    assert "未就绪" in report.failures[0]


@pytest.mark.parametrize("status", [302, 400, 401])
def test_wait_for_root_returns_immediately_for_non_retryable_status(
    monkeypatch, status
):
    monkeypatch.setattr(verify_web_pages, "time", FakeTime())
    attempts = {"count": 0}

    def handler(url):
        attempts["count"] += 1
        return status, {}, b""

    opener = FakeOpener(handler)
    report = verify_web_pages.Report()

    response = verify_web_pages.wait_for_root(opener, BASE_URL, 5, report)

    assert response is not None
    assert response.status == status
    assert attempts["count"] == 1
    assert report.failures == []


@pytest.mark.parametrize("status", [403, 429])
def test_wait_for_root_raises_challenge(monkeypatch, status):
    monkeypatch.setattr(verify_web_pages, "time", FakeTime())
    attempts = {"count": 0}

    def handler(url):
        attempts["count"] += 1
        return status, {}, b""

    opener = FakeOpener(handler)
    report = verify_web_pages.Report()

    with pytest.raises(verify_web_pages.ChallengeDetected) as excinfo:
        verify_web_pages.wait_for_root(opener, BASE_URL, 5, report)

    assert excinfo.value.status == status
    assert attempts["count"] == 1


def run_main_with_handler(monkeypatch, tmp_path, handler) -> int:
    """用假 opener 运行 main；不产生真实网络请求。"""
    monkeypatch.setattr(verify_web_pages, "build_opener", lambda: FakeOpener(handler))
    monkeypatch.setattr(verify_web_pages, "time", FakeTime())
    build_dir = make_build_dir(tmp_path)
    return verify_web_pages.main(
        [
            "--base-url",
            BASE_URL,
            "--build-dir",
            str(build_dir),
            "--wait-seconds",
            "5",
        ]
    )


def test_main_challenge_without_prior_failures_exits_zero(
    monkeypatch, tmp_path, capsys
):
    rc = run_main_with_handler(
        monkeypatch, tmp_path, lambda url: (429, {}, b"")
    )
    captured = capsys.readouterr()

    assert rc == 0
    assert "挑战" in captured.err
    assert "::warning::" in captured.out
    assert "冒烟校验失败" not in captured.out


def test_main_challenge_after_real_failures_exits_nonzero(
    monkeypatch, tmp_path, capsys
):
    def handler(url):
        if url == BASE_URL + "/":
            # 根路径 200 但 Content-Type 错误且缺少 splash：形成真实失败项
            return (
                200,
                {
                    "Content-Type": "text/plain",
                    "X-Robots-Tag": "noindex",
                    "Cache-Control": "no-cache",
                },
                b"no splash here",
            )
        if url == BASE_URL + "/sw.js":
            # 后续检查遇到 Cloudflare 挑战
            return 429, {}, b""
        raise AssertionError(f"unexpected request: {url}")

    rc = run_main_with_handler(monkeypatch, tmp_path, handler)
    captured = capsys.readouterr()

    assert rc != 0
    assert "挑战" in captured.err
    assert "冒烟校验失败" in captured.out
    # 既有失败项（期望 text/html / 缺少 avalonia-splash）出现在摘要中
    assert "Content-Type" in captured.out
    assert "avalonia-splash" in captured.out


def test_select_probe_dat_returns_none_when_absent(tmp_path):
    build_dir = tmp_path / "web-pages"
    framework = build_dir / "_framework"
    framework.mkdir(parents=True)
    (framework / "dotnet.native.0123456789.wasm").write_bytes(b"x" * 2048)

    assert verify_web_pages.select_probe_dat(build_dir) is None


def test_select_probe_dat_picks_fingerprinted_file(tmp_path):
    build_dir = tmp_path / "web-pages"
    framework = build_dir / "_framework"
    framework.mkdir(parents=True)
    (framework / "tiny.dat").write_bytes(b"x" * 50)
    (framework / "icudt_CJK.abcdef0123.dat").write_bytes(b"x" * 2048)

    assert verify_web_pages.select_probe_dat(build_dir) == (
        "_framework/icudt_CJK.abcdef0123.dat"
    )


def test_fetch_read_body_error_becomes_response_error():
    class BrokenReadResponse(FakeResponse):
        def read(self, size=-1):
            raise OSError("forced body read failure")

    class BrokenOpener:
        def open(self, request, timeout=None):
            return BrokenReadResponse(200, make_headers({}), b"")

    response = verify_web_pages.fetch(
        BrokenOpener(), BASE_URL + "/", read_body=True
    )

    assert response.status is None
    assert response.error is not None
    assert "读取响应体失败" in response.error


def test_check_root_stops_after_status_mismatch():
    report = verify_web_pages.Report()
    verify_web_pages.check_root(
        report,
        verify_web_pages.Response(
            status=500, headers=make_headers({}), body=b""
        ),
    )

    assert len(report.failures) == 1
    assert "期望 HTTP 200" in report.failures[0]


def test_check_root_requires_x_frame_and_nosniff_headers():
    report = verify_web_pages.Report()
    response = verify_web_pages.Response(
        status=200,
        headers=make_headers(
            {
                "Content-Type": "text/html; charset=utf-8",
                "X-Robots-Tag": "noindex, nofollow",
                "Cache-Control": "no-cache",
            }
        ),
        body=b"<html>avalonia-splash</html>",
    )

    verify_web_pages.check_root(report, response)

    assert any("X-Frame-Options" in item for item in report.failures)
    assert any("X-Content-Type-Options" in item for item in report.failures)


def valid_handler(url: str):
    path = urllib.parse.urlsplit(url).path
    root_headers = {
        "Content-Type": "text/html; charset=utf-8",
        "X-Robots-Tag": "noindex, nofollow",
        "X-Frame-Options": "DENY",
        "X-Content-Type-Options": "nosniff",
        "Cache-Control": "no-cache",
    }
    if path == "/":
        return 200, root_headers, b"<html>avalonia-splash</html>"
    if path == "/sw.js":
        return 200, {"Content-Type": "text/javascript", "Cache-Control": "no-cache"}, b""
    if path == "/_framework/dotnet.js":
        return 200, {"Content-Type": "text/javascript", "Cache-Control": "no-cache"}, b""
    if path == "/manifest.webmanifest":
        return (
            200,
            {
                "Content-Type": "application/manifest+json",
                "Cache-Control": "no-cache",
            },
            b"{}",
        )
    if path in (
        "/_framework/dotnet.native.0123456789.wasm",
        "/_framework/icudt_CJK.abcdef0123.dat",
    ):
        return (
            200,
            {
                "Content-Type": "application/wasm",
                "Cache-Control": "public, max-age=31536000, immutable",
                "Content-Encoding": "br",
            },
            b"",
        )
    if path in (verify_web_pages.MISSING_PATH, verify_web_pages.PRELOADED_COPY_PATH):
        return 404, {}, b""
    if path == verify_web_pages.ROBOTS_PATH:
        return 200, {"Content-Type": "text/plain"}, b"Disallow: /\n"
    raise AssertionError(f"unexpected request: {url}")


def test_main_happy_path_includes_dat_compression(monkeypatch, tmp_path, capsys):
    rc = run_main_with_handler(monkeypatch, tmp_path, valid_handler)
    captured = capsys.readouterr()

    assert rc == 0
    assert "探测 dat: /_framework/icudt_CJK.abcdef0123.dat" in captured.out
    assert "冒烟校验通过" in captured.out
    assert "Content-Encoding: br" in captured.out
