#!/usr/bin/env python3
"""verify_pages_project.py 单元测试（pytest、离线、不访问真实 Cloudflare）。"""

import io
import json
import sys
import urllib.error
from email.message import Message
from pathlib import Path

import pytest

SCRIPTS_DIR = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(SCRIPTS_DIR / "ci"))

import verify_pages_project  # noqa: E402


class FakeResponse:
    def __init__(self, payload: dict):
        self._data = json.dumps(payload).encode("utf-8")

    def read(self, size: int = -1) -> bytes:
        return self._data[:size] if size >= 0 else self._data

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc, traceback):
        return False


def success_payload(**result_overrides):
    result = {
        "production_branch": "main",
        "source": None,
    }
    result.update(result_overrides)
    return {"success": True, "result": result, "errors": []}


@pytest.mark.parametrize(
    ("value", "expected"),
    [
        (None, "https://api.cloudflare.com/client/v4"),
        ("", "https://api.cloudflare.com/client/v4"),
        ("   ", "https://api.cloudflare.com/client/v4"),
        ("https://api.cloudflare.com", "https://api.cloudflare.com/client/v4"),
        ("https://api.cloudflare.com/", "https://api.cloudflare.com/client/v4"),
        (
            "https://api.cloudflare.com/client/v4",
            "https://api.cloudflare.com/client/v4",
        ),
        (
            "https://proxy.example.test",
            "https://proxy.example.test/client/v4",
        ),
        (
            "api.cloudflare.com",
            "https://api.cloudflare.com/client/v4",
        ),
    ],
)
def test_normalize_api_base(value, expected):
    assert verify_pages_project.normalize_api_base(value) == expected


@pytest.mark.parametrize("value", ["ftp://example.test", "https://", "http:///nohost"])
def test_normalize_api_base_rejects_invalid_scheme_or_host(value):
    with pytest.raises(ValueError):
        verify_pages_project.normalize_api_base(value)


def test_fetch_project_uses_account_project_and_bearer(monkeypatch):
    requests = []
    payload = success_payload()

    def fake_urlopen(request, timeout=None):
        requests.append(request)
        return FakeResponse(payload)

    monkeypatch.setattr(
        verify_pages_project.urllib.request, "urlopen", fake_urlopen
    )
    result = verify_pages_project.fetch_project(
        "https://api.cloudflare.com/client/v4",
        "acc-123",
        "token-value",
        "seatflow-online",
    )

    assert result == payload
    assert requests[0].full_url == (
        "https://api.cloudflare.com/client/v4/accounts/acc-123/"
        "pages/projects/seatflow-online"
    )
    headers = {key.lower(): value for key, value in requests[0].header_items()}
    assert headers["authorization"] == "Bearer token-value"
    assert headers["content-type"] == "application/json"


def test_fetch_project_reports_missing_project(monkeypatch):
    error_body = io.BytesIO(b'{"success":false,"errors":[{"code":1000}]}')

    def fake_urlopen(request, timeout=None):
        raise urllib.error.HTTPError(
            request.full_url,
            404,
            "Not Found",
            Message(),
            error_body,
        )

    monkeypatch.setattr(
        verify_pages_project.urllib.request, "urlopen", fake_urlopen
    )
    with pytest.raises(verify_pages_project.ProjectCheckError, match="不存在"):
        verify_pages_project.fetch_project(
            "https://api.cloudflare.com/client/v4",
            "acc-123",
            "token-value",
            "seatflow-online",
        )


def test_validate_project_accepts_direct_upload_main():
    verify_pages_project.validate_project(
        success_payload(), "seatflow-online"
    )


def test_validate_project_rejects_wrong_production_branch():
    payload = success_payload(production_branch="preview")
    with pytest.raises(verify_pages_project.ProjectCheckError, match="必须为 'main'"):
        verify_pages_project.validate_project(payload, "seatflow-online")


def test_validate_project_rejects_git_integration():
    payload = success_payload(source={"type": "github"})
    with pytest.raises(verify_pages_project.ProjectCheckError, match="不是 Direct Upload"):
        verify_pages_project.validate_project(payload, "seatflow-online")


def test_validate_project_rejects_unsuccessful_response():
    payload = {"success": False, "errors": [{"message": "denied"}]}
    with pytest.raises(verify_pages_project.ProjectCheckError, match="denied"):
        verify_pages_project.validate_project(payload, "seatflow-online")


def test_validate_project_rejects_non_object_payload():
    with pytest.raises(verify_pages_project.ProjectCheckError, match="JSON 对象"):
        verify_pages_project.validate_project([], "seatflow-online")


def test_main_writes_normalized_api_base_output(
    monkeypatch, tmp_path, capsys
):
    written = []

    def fake_urlopen(request, timeout=None):
        written.append(request)
        return FakeResponse(success_payload())

    output = tmp_path / "github-output"
    output.write_text("", encoding="utf-8")
    monkeypatch.setattr(
        verify_pages_project.urllib.request, "urlopen", fake_urlopen
    )
    monkeypatch.setenv("CF_ACCOUNT_ID", "acc-123")
    monkeypatch.setenv("CF_PAGES_API_TOKEN", "token-value")
    monkeypatch.setenv("CF_API_BASE", "https://api.cloudflare.com/")
    monkeypatch.setenv("GITHUB_OUTPUT", str(output))

    rc = verify_pages_project.main(["--project", "seatflow-online"])

    assert rc == 0
    assert (
        "api_base=https://api.cloudflare.com/client/v4"
        in output.read_text(encoding="utf-8")
    )
    assert "token-value" not in capsys.readouterr().out
    assert written


def test_main_missing_secret_fails_before_request(monkeypatch, tmp_path, capsys):
    called = False

    def fake_urlopen(request, timeout=None):
        nonlocal called
        called = True
        raise AssertionError("不应发起网络请求")

    monkeypatch.setattr(
        verify_pages_project.urllib.request, "urlopen", fake_urlopen
    )
    monkeypatch.setenv("GITHUB_OUTPUT", str(tmp_path / "out"))
    monkeypatch.delenv("CF_ACCOUNT_ID", raising=False)
    monkeypatch.delenv("CF_PAGES_API_TOKEN", raising=False)

    rc = verify_pages_project.main(["--project", "seatflow-online"])
    captured = capsys.readouterr()

    assert rc == 1
    assert "CF_ACCOUNT_ID" in captured.err
    assert "CF_PAGES_API_TOKEN" in captured.err
    assert "缺少 Secret" in captured.err
    assert not called


def test_main_reports_wrong_branch(monkeypatch, capsys):
    def fake_urlopen(request, timeout=None):
        return FakeResponse(success_payload(production_branch="preview"))

    monkeypatch.setattr(
        verify_pages_project.urllib.request, "urlopen", fake_urlopen
    )
    monkeypatch.setenv("CF_ACCOUNT_ID", "acc-123")
    monkeypatch.setenv("CF_PAGES_API_TOKEN", "token-value")

    rc = verify_pages_project.main(["--project", "seatflow-online"])

    assert rc == 1
    assert "必须为 'main'" in capsys.readouterr().err


def test_fetch_project_reports_non_404_http_error(monkeypatch):
    body = io.BytesIO(b'{"success":false,"errors":[{"message":"forbidden"}]}')

    def fake_urlopen(request, timeout=None):
        raise urllib.error.HTTPError(
            request.full_url, 500, "Server Error", Message(), body
        )

    monkeypatch.setattr(
        verify_pages_project.urllib.request, "urlopen", fake_urlopen
    )
    with pytest.raises(
        verify_pages_project.ProjectCheckError, match="HTTP 500"
    ):
        verify_pages_project.fetch_project(
            "https://api.cloudflare.com/client/v4",
            "acc-123",
            "token-value",
            "seatflow-online",
        )


def test_fetch_project_reports_connection_error(monkeypatch):
    def fake_urlopen(request, timeout=None):
        raise urllib.error.URLError("connection refused")

    monkeypatch.setattr(
        verify_pages_project.urllib.request, "urlopen", fake_urlopen
    )
    with pytest.raises(
        verify_pages_project.ProjectCheckError, match="connection refused"
    ):
        verify_pages_project.fetch_project(
            "https://api.cloudflare.com/client/v4",
            "acc-123",
            "token-value",
            "seatflow-online",
        )


def test_fetch_project_reports_non_json_response(monkeypatch):
    class RawResponse:
        def read(self, size=-1):
            return b"not-json"

        def __enter__(self):
            return self

        def __exit__(self, exc_type, exc, traceback):
            return False

    monkeypatch.setattr(
        verify_pages_project.urllib.request,
        "urlopen",
        lambda request, timeout=None: RawResponse(),
    )
    with pytest.raises(verify_pages_project.ProjectCheckError):
        verify_pages_project.fetch_project(
            "https://api.cloudflare.com/client/v4",
            "acc-123",
            "token-value",
            "seatflow-online",
        )


def test_main_reports_invalid_api_base_without_request(monkeypatch, capsys):
    called = False

    def fake_urlopen(request, timeout=None):
        nonlocal called
        called = True
        return FakeResponse(success_payload())

    monkeypatch.setattr(
        verify_pages_project.urllib.request, "urlopen", fake_urlopen
    )
    monkeypatch.setenv("CF_ACCOUNT_ID", "acc-123")
    monkeypatch.setenv("CF_PAGES_API_TOKEN", "token-value")
    monkeypatch.setenv("CF_API_BASE", "ftp://example.test")

    rc = verify_pages_project.main(["--project", "seatflow-online"])

    assert rc == 1
    assert "不是合法的 http(s) 基址" in capsys.readouterr().err
    assert not called


def test_main_reports_github_output_write_failure(monkeypatch, tmp_path, capsys):
    monkeypatch.setattr(
        verify_pages_project.urllib.request,
        "urlopen",
        lambda request, timeout=None: FakeResponse(success_payload()),
    )
    monkeypatch.setenv("CF_ACCOUNT_ID", "acc-123")
    monkeypatch.setenv("CF_PAGES_API_TOKEN", "token-value")
    monkeypatch.setenv("GITHUB_OUTPUT", str(tmp_path / "missing" / "out"))

    rc = verify_pages_project.main(["--project", "seatflow-online"])

    assert rc == 1
    assert "GITHUB_OUTPUT" in capsys.readouterr().err
