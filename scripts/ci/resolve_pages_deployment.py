#!/usr/bin/env python3
"""从 Wrangler 的 JSONL 输出中解析本次 Cloudflare Pages production 部署 URL。

工作流在部署前会删除旧的 JSONL，因此这里只信任本次 Wrangler 进程写出的
`pages-deploy-detailed` 记录，不读取 Pages API 的部署列表，也不使用
`canonical_deployment` 作为回滚基线。校验通过后把 url / deployment_id 写入
GITHUB_OUTPUT，供后续冒烟步骤使用。

用法:
  python3 scripts/ci/resolve_pages_deployment.py \
    --jsonl "$WRANGLER_OUTPUT_FILE_PATH" \
    --project "$PAGES_PROJECT" \
    --commit-sha "$COMMIT_SHA"
"""

import argparse
import json
import os
import sys
import urllib.parse
from dataclasses import dataclass

DEPLOYMENT_RECORD_TYPE = "pages-deploy-detailed"


class DeploymentError(Exception):
    """Wrangler 输出不可用或不是本次 production 部署。"""


@dataclass(frozen=True)
class Deployment:
    url: str
    deployment_id: str
    commit_hash: str


def _dict_value(value) -> dict:
    return value if isinstance(value, dict) else {}


def parse_deployment(
    text: str, project: str, expected_commit: str = ""
) -> Deployment:
    """解析最后一条 pages-deploy-detailed 记录并校验 production/main/项目/commit。"""
    records = []
    for line in text.splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            record = json.loads(line)
        except json.JSONDecodeError:
            continue
        if isinstance(record, dict) and record.get("type") == DEPLOYMENT_RECORD_TYPE:
            records.append(record)
    if not records:
        raise DeploymentError(
            "Wrangler 输出中没有 pages-deploy-detailed 记录，无法确定本次部署 URL。"
        )

    record = records[-1]
    environment = record.get("environment")
    production_branch = record.get("production_branch")
    url = record.get("url")
    if environment != "production" or production_branch != "main" or not url:
        raise DeploymentError(
            "本次 Wrangler 输出不是 main 的 production 部署："
            f"environment={environment!r}, "
            f"production_branch={production_branch!r}, url={url!r}"
        )
    if record.get("pages_project") != project:
        raise DeploymentError(
            f"Wrangler 输出的项目 {record.get('pages_project')!r} "
            f"与预期 {project!r} 不一致"
        )

    trigger = _dict_value(record.get("deployment_trigger"))
    metadata = _dict_value(trigger.get("metadata"))
    commit_hash = str(metadata.get("commit_hash") or "")
    if commit_hash and expected_commit and commit_hash != expected_commit:
        raise DeploymentError(
            f"部署的 commit {commit_hash} 与本次 CI commit {expected_commit} 不一致"
        )

    deployment_url = str(url).rstrip("/")
    parsed = urllib.parse.urlsplit(deployment_url)
    host = (parsed.hostname or "").lower()
    if (
        parsed.scheme != "https"
        or parsed.path
        or parsed.query
        or parsed.fragment
        or not host.endswith(f".{project}.pages.dev")
    ):
        raise DeploymentError(
            f"部署 URL 形态异常：{deployment_url!r}"
            f"（必须是 https://<id>.{project}.pages.dev）"
        )

    return Deployment(
        url=deployment_url,
        deployment_id=str(record.get("deployment_id") or ""),
        commit_hash=commit_hash,
    )


def append_github_output(name: str, value: str) -> None:
    output_path = os.environ.get("GITHUB_OUTPUT")
    if not output_path:
        raise DeploymentError(
            "未设置 GITHUB_OUTPUT，无法向后续步骤传递部署 URL。"
        )
    try:
        with open(output_path, "a", encoding="utf-8") as output:
            output.write(f"{name}={value}\n")
    except OSError as error:
        raise DeploymentError(f"写入 GITHUB_OUTPUT 失败：{error}") from error


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(
        description="从 Wrangler JSONL 解析本次 Pages production 部署 URL"
    )
    parser.add_argument("--jsonl", required=True, help="WRANGLER_OUTPUT_FILE_PATH")
    parser.add_argument("--project", required=True, help="Pages 项目名")
    parser.add_argument(
        "--commit-sha", default="", help="本次 CI commit（校验 Wrangler 输出）"
    )
    args = parser.parse_args(argv)

    try:
        with open(args.jsonl, encoding="utf-8") as handle:
            text = handle.read()
    except (OSError, UnicodeDecodeError) as error:
        print(
            f"✗ 无法读取 Wrangler 输出文件 {args.jsonl}: {error}",
            file=sys.stderr,
        )
        return 1

    try:
        deployment = parse_deployment(text, args.project, args.commit_sha)
        if not deployment.commit_hash:
            print(
                "⚠ Wrangler 输出未包含 commit_hash，继续使用本次 production 部署 URL。"
            )
        append_github_output("url", deployment.url)
        append_github_output("deployment_id", deployment.deployment_id)
    except DeploymentError as error:
        print(f"✗ {error}", file=sys.stderr)
        return 1

    print(
        f"✓ 本次 production 部署：{deployment.deployment_id}，URL: {deployment.url}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
