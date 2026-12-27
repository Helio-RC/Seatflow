#!/usr/bin/env python3
"""resolve_pages_deployment.py 单元测试（pytest、离线、不访问 Cloudflare）。"""

import json
import sys
from pathlib import Path

import pytest

SCRIPTS_DIR = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(SCRIPTS_DIR / "ci"))

import resolve_pages_deployment  # noqa: E402

PROJECT = "seatflow-online"
DEPLOYMENT_URL = "https://a8d32799.seatflow-online.pages.dev"
COMMIT = "db90c8a3a027370fb9537d1e3d0fbd4e38ed17e4"


def make_record(**overrides) -> dict:
    record = {
        "type": "pages-deploy-detailed",
        "pages_project": PROJECT,
        "deployment_id": "a8d32799-57e1-481b-8495-a6fd8b08cdc4",
        "url": DEPLOYMENT_URL,
        "environment": "production",
        "production_branch": "main",
        "deployment_trigger": {"metadata": {"commit_hash": COMMIT}},
    }
    record.update(overrides)
    return record


def write_jsonl(path: Path, *lines: str) -> Path:
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return path


def test_parse_deployment_uses_last_detailed_record():
    before = make_record(
        deployment_id="old", url="https://old.seatflow-online.pages.dev"
    )
    after = make_record(
        deployment_id="new", url="https://new.seatflow-online.pages.dev"
    )
    text = "\n".join(
        [
            json.dumps({"type": "pages-deploy-start"}),
            "not-json",
            json.dumps(before),
            json.dumps(after),
        ]
    )

    deployment = resolve_pages_deployment.parse_deployment(text, PROJECT, COMMIT)

    assert deployment.deployment_id == "new"
    assert deployment.url == "https://new.seatflow-online.pages.dev"
    assert deployment.commit_hash == COMMIT


def test_parse_deployment_requires_detailed_record():
    with pytest.raises(resolve_pages_deployment.DeploymentError, match="没有"):
        resolve_pages_deployment.parse_deployment(
            json.dumps({"type": "pages-deploy-start"}), PROJECT, COMMIT
        )


@pytest.mark.parametrize(
    "overrides",
    [
        {"environment": "preview"},
        {"production_branch": "preview"},
        {"pages_project": "other-project"},
        {"deployment_trigger": {"metadata": {"commit_hash": "deadbeef"}}},
    ],
)
def test_parse_deployment_rejects_wrong_deployment(overrides):
    text = json.dumps(make_record(**overrides))
    with pytest.raises(resolve_pages_deployment.DeploymentError):
        resolve_pages_deployment.parse_deployment(text, PROJECT, COMMIT)


def test_parse_deployment_allows_missing_commit_hash():
    text = json.dumps(make_record(deployment_trigger={}))
    deployment = resolve_pages_deployment.parse_deployment(text, PROJECT, COMMIT)

    assert deployment.commit_hash == ""
    assert deployment.url == DEPLOYMENT_URL


@pytest.mark.parametrize(
    "url",
    [
        "http://a8d32799.seatflow-online.pages.dev",
        "https://example.com",
        "https://seatflow-online.pages.dev",
        "https://a8d32799.seatflow-online.pages.dev/path",
        "https://a8d32799.seatflow-online.pages.dev/?q=1",
        "https://a8d32799.seatflow-online.pages.dev/#frag",
        "https://a8d32799.seatflow-online.pages.dev.evil.test",
    ],
)
def test_parse_deployment_rejects_invalid_urls(url):
    text = json.dumps(make_record(url=url))
    with pytest.raises(resolve_pages_deployment.DeploymentError, match="URL 形态"):
        resolve_pages_deployment.parse_deployment(text, PROJECT, COMMIT)


def test_main_writes_outputs(monkeypatch, tmp_path, capsys):
    jsonl = write_jsonl(tmp_path / "wrangler.jsonl", json.dumps(make_record()))
    output = tmp_path / "github-output"
    output.write_text("", encoding="utf-8")
    monkeypatch.setenv("GITHUB_OUTPUT", str(output))

    rc = resolve_pages_deployment.main(
        [
            "--jsonl",
            str(jsonl),
            "--project",
            PROJECT,
            "--commit-sha",
            COMMIT,
        ]
    )

    assert rc == 0
    assert f"url={DEPLOYMENT_URL}\n" in output.read_text(encoding="utf-8")
    assert (
        "deployment_id=a8d32799-57e1-481b-8495-a6fd8b08cdc4"
        in output.read_text(encoding="utf-8")
    )
    assert "本次 production 部署" in capsys.readouterr().out


def test_main_warns_when_commit_hash_missing(monkeypatch, tmp_path, capsys):
    jsonl = write_jsonl(
        tmp_path / "wrangler.jsonl",
        json.dumps(make_record(deployment_trigger={})),
    )
    output = tmp_path / "github-output"
    output.write_text("", encoding="utf-8")
    monkeypatch.setenv("GITHUB_OUTPUT", str(output))

    rc = resolve_pages_deployment.main(
        ["--jsonl", str(jsonl), "--project", PROJECT, "--commit-sha", COMMIT]
    )

    assert rc == 0
    assert "未包含 commit_hash" in capsys.readouterr().out


def test_main_returns_nonzero_when_output_file_missing(
    monkeypatch, tmp_path, capsys
):
    monkeypatch.delenv("GITHUB_OUTPUT", raising=False)
    rc = resolve_pages_deployment.main(
        ["--jsonl", str(tmp_path / "missing.jsonl"), "--project", PROJECT]
    )

    assert rc == 1
    assert "无法读取" in capsys.readouterr().err


def test_main_requires_github_output(monkeypatch, tmp_path, capsys):
    jsonl = write_jsonl(tmp_path / "wrangler.jsonl", json.dumps(make_record()))
    monkeypatch.delenv("GITHUB_OUTPUT", raising=False)

    rc = resolve_pages_deployment.main(
        ["--jsonl", str(jsonl), "--project", PROJECT]
    )

    assert rc == 1
    assert "GITHUB_OUTPUT" in capsys.readouterr().err


def test_main_reports_non_utf8_jsonl(monkeypatch, tmp_path, capsys):
    jsonl = tmp_path / "wrangler.jsonl"
    jsonl.write_bytes(b"\xff\xfe\x00")
    monkeypatch.setenv("GITHUB_OUTPUT", str(tmp_path / "github-output"))

    rc = resolve_pages_deployment.main(
        ["--jsonl", str(jsonl), "--project", PROJECT]
    )

    assert rc == 1
    assert "无法读取" in capsys.readouterr().err
