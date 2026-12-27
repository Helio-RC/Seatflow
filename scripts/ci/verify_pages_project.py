#!/usr/bin/env python3
"""发布前校验 Cloudflare Pages Direct Upload 项目。

由 .github/workflows/publish-web.yml 在构建前调用，避免项目不存在或类型不符时
浪费一次完整的 WASM 构建。凭据由环境变量注入：

  CF_ACCOUNT_ID      仓库级 secret
  CF_PAGES_API_TOKEN Environment PAGES 的环境级 secret（Cloudflare Pages: Edit）
  CF_API_BASE        可选；裸域名、带 /client/v4 的完整基址或空值均可

成功时把归一化后的 API 基址写入 GITHUB_OUTPUT 的 api_base，供后续 Wrangler
部署步骤通过 CLOUDFLARE_API_BASE_URL 使用。不输出任何凭据值。

用法:
  python3 scripts/ci/verify_pages_project.py --project seatflow-online
"""

import argparse
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request

DEFAULT_API_BASE = "https://api.cloudflare.com"


class ProjectCheckError(Exception):
    """Pages 项目预检失败。"""


def normalize_api_base(value: str | None) -> str:
    """兼容裸域名、尾部斜杠与已带 /client/v4 的完整基址；无 scheme 时补 https://。"""
    raw = (value or "").strip() or DEFAULT_API_BASE
    if "://" not in raw:
        raw = f"https://{raw}"
    parsed = urllib.parse.urlsplit(raw)
    if parsed.scheme not in ("http", "https") or not parsed.netloc:
        raise ValueError(f"CF_API_BASE 不是合法的 http(s) 基址: {value!r}")
    base = raw.rstrip("/")
    if not base.endswith("/client/v4"):
        base += "/client/v4"
    return base


def fetch_project(
    api_base: str, account_id: str, token: str, project: str
) -> dict:
    """读取 Pages 项目；HTTP/网络/JSON 错误统一转为 ProjectCheckError。"""
    url = f"{api_base}/accounts/{account_id}/pages/projects/{project}"
    try:
        request = urllib.request.Request(
            url,
            headers={
                "Authorization": f"Bearer {token}",
                "Content-Type": "application/json",
            },
        )
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        if error.code == 404:
            raise ProjectCheckError(
                f"Cloudflare Pages 项目 {project} 不存在。"
                f"请先在 Cloudflare Dashboard 创建 Pages 项目 {project}（Direct Upload）。"
            ) from error
        detail = ""
        try:
            payload = json.loads(error.read().decode("utf-8"))
            detail = json.dumps(payload.get("errors", payload), ensure_ascii=False)
        except Exception:
            detail = ""
        raise ProjectCheckError(
            f"查询 Pages 项目 {project} 失败：HTTP {error.code} {detail}".rstrip()
        ) from error
    except (urllib.error.URLError, OSError, ValueError) as error:
        raise ProjectCheckError(f"查询 Pages 项目 {project} 失败：{error}") from error


def validate_project(payload: dict, project: str) -> None:
    """校验预检响应：success、Direct Upload（source 为空）、production branch = main。"""
    if not isinstance(payload, dict):
        raise ProjectCheckError(f"查询 Pages 项目 {project} 失败：响应不是 JSON 对象")
    if not payload.get("success"):
        errors = json.dumps(payload.get("errors", []), ensure_ascii=False)
        raise ProjectCheckError(f"查询 Pages 项目 {project} 失败：{errors}")

    result = payload.get("result")
    if not isinstance(result, dict):
        result = {}
    production_branch = result.get("production_branch")
    if production_branch != "main":
        raise ProjectCheckError(
            f"Cloudflare Pages 项目 {project} 的 production branch 为 "
            f"{production_branch!r}，必须为 'main'。\n"
            "  Direct Upload 项目请用 Cloudflare API PATCH "
            f"/accounts/<ACCOUNT_ID>/pages/projects/{project} "
            "把 production_branch 改为 main（Dashboard 不提供该设置）。"
        )
    if result.get("source"):
        raise ProjectCheckError(
            f"Cloudflare Pages 项目 {project} 不是 Direct Upload 项目"
            f"（source={result.get('source')}）。"
        )


def append_github_output(name: str, value: str) -> None:
    """追加单个步骤输出；GITHUB_OUTPUT 未设置时（本地手动运行）静默跳过。"""
    output_path = os.environ.get("GITHUB_OUTPUT")
    if not output_path:
        return
    try:
        with open(output_path, "a", encoding="utf-8") as output:
            output.write(f"{name}={value}\n")
    except OSError as error:
        raise ProjectCheckError(f"写入 GITHUB_OUTPUT 失败：{error}") from error


def check_project(
    api_base: str, account_id: str, token: str, project: str
) -> None:
    payload = fetch_project(api_base, account_id, token, project)
    validate_project(payload, project)
    print(
        f"✓ Cloudflare Pages 项目 {project} 已存在，"
        "Direct Upload，production branch = main。"
    )


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(
        description="发布前校验 Cloudflare Pages Direct Upload 项目"
    )
    parser.add_argument("--project", required=True, help="Pages 项目名")
    args = parser.parse_args(argv)

    missing = [
        name
        for name in ("CF_ACCOUNT_ID", "CF_PAGES_API_TOKEN")
        if not os.environ.get(name)
    ]
    if missing:
        print(
            f"✗ 缺少 Secret：{', '.join(missing)}"
            "（请在 GitHub Environment PAGES 配置 CF_PAGES_API_TOKEN，"
            "并确认仓库级 CF_ACCOUNT_ID 存在）",
            file=sys.stderr,
        )
        return 1

    account_id = os.environ["CF_ACCOUNT_ID"]
    token = os.environ["CF_PAGES_API_TOKEN"]
    try:
        api_base = normalize_api_base(os.environ.get("CF_API_BASE"))
        check_project(api_base, account_id, token, args.project)
        append_github_output("api_base", api_base)
    except (ProjectCheckError, ValueError) as error:
        print(f"✗ {error}", file=sys.stderr)
        return 1

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
