#!/usr/bin/env python3
"""静态站点关键文件约束测试：_headers 规则与 404.html 回链。

不连接 Cloudflare；真正的响应头行为由部署后的 verify_web_pages.py 冒烟验证。
"""

from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parents[2]
WWWROOT = REPO_ROOT / "src" / "SeatFlow.Browser" / "wwwroot"


def parse_headers(path: Path):
    """解析 Pages _headers 的简单块格式，返回 (规则头, 卸载头集合)。"""
    rules = {}
    detached = {}
    current = None
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if not raw.startswith((" ", "\t")):
            current = line
            rules.setdefault(current, {})
            detached.setdefault(current, set())
            continue
        assert current is not None, f"_headers 头部行出现在规则之前: {raw!r}"
        if line.startswith("!"):
            detached[current].add(line[1:].strip().lower())
            continue
        name, value = line.split(":", 1)
        rules[current][name.strip().lower()] = value.strip()
    return rules, detached


@pytest.fixture(scope="module")
def headers():
    return parse_headers(WWWROOT / "_headers")


def test_global_security_and_cache_headers(headers):
    rules, detached = headers
    global_headers = rules["/*"]
    assert "noindex" in global_headers["x-robots-tag"]
    assert global_headers["x-content-type-options"] == "nosniff"
    assert global_headers["x-frame-options"] == "DENY"
    assert global_headers["cache-control"] == "no-cache"
    assert "access-control-allow-origin" in detached["/*"]
    assert "cache-control" in detached["/*"]


def test_fingerprinted_asset_mime_and_immutable_rules(headers):
    rules, detached = headers
    assert rules["/*.wasm"]["content-type"] == "application/wasm"
    assert rules["/manifest.webmanifest"]["content-type"] == "application/manifest+json"
    for path in ("/_framework/*.wasm", "/_framework/*.dat"):
        assert "cache-control" in detached[path]
        cache_control = rules[path]["cache-control"]
        assert "immutable" in cache_control
        assert "max-age=31536000" in cache_control


def test_dat_mime_is_compressible_application_wasm(headers):
    rules, _ = headers
    # Cloudflare 自动压缩白名单包含 application/wasm、不包含 application/octet-stream。
    assert rules["/_framework/*.dat"]["content-type"] == "application/wasm"


def test_404_page_links_back_to_site_root():
    html = (WWWROOT / "404.html").read_text(encoding="utf-8")
    assert 'href="/"' in html
    assert "noindex" in html
