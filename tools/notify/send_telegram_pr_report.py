#!/usr/bin/env python3
"""Send a concise 10-20 line Pull Request & CI report to Telegram.

Reads PR metadata and CI job statuses from environment variables provided by
GitHub Actions so untrusted PR text is never interpolated into shell scripts.
Uses only Python's standard library and skips cleanly if secrets are unset.
"""

from __future__ import annotations

import argparse
import html
import json
import os
import re
import sys
import urllib.error
import urllib.request

TELEGRAM_MAX_CHARS = 3950

STATUS_BADGES = {
    "success": "✅ Pass",
    "failure": "❌ Fail",
    "cancelled": "⚠️ Cancelled",
    "skipped": "⏭️ Skipped",
}


def format_status(result: str) -> str:
    normalized = (result or "").strip().lower()
    return STATUS_BADGES.get(normalized, f"ℹ️ {result or 'unknown'}")


def overall_banner(build_result: str, sql_result: str) -> tuple[str, str]:
    results = {build_result.strip().lower(), sql_result.strip().lower()}
    if results == {"success"}:
        return "✅", "CI Xanh — Sẵn sàng review"
    if "failure" in results:
        return "❌", "CI Lỗi — Cần kiểm tra"
    return "⚠️", "CI Hoàn tất (có cảnh báo)"


def clean_pr_body_to_html(body: str, max_chars: int = 2400) -> str:
    """Convert PR Markdown summary into clean, safe Telegram HTML."""
    raw = (body or "").replace("\r\n", "\n").strip()
    if not raw:
        return "<i>(PR chưa có mô tả chi tiết)</i>"

    lines: list[str] = []
    blank_run = 0
    for line in raw.split("\n"):
        stripped = line.strip()
        if not stripped:
            blank_run += 1
            if blank_run <= 1 and lines:
                lines.append("")
            continue
        blank_run = 0

        heading_match = re.match(r"^#{1,6}\s+(.*)$", stripped)
        if heading_match:
            heading_text = html.escape(heading_match.group(1).strip())
            lines.append(f"<b>{heading_text}</b>")
            continue

        bullet_match = re.match(r"^[-*]\s+(.*)$", stripped)
        if bullet_match:
            item_text = format_inline_markdown(bullet_match.group(1).strip())
            lines.append(f"• {item_text}")
            continue

        lines.append(format_inline_markdown(stripped))

    rendered = "\n".join(lines).strip()
    if len(rendered) > max_chars:
        rendered = truncate_html_safely(rendered, max_chars)
    return rendered


def format_inline_markdown(text: str) -> str:
    """Escape HTML and preserve inline `code` and **bold** without misnested tags."""
    parts = re.split(r"(`[^`]+`)", text)
    rendered: list[str] = []
    for part in parts:
        if len(part) >= 2 and part.startswith("`") and part.endswith("`"):
            rendered.append(f"<code>{html.escape(part[1:-1])}</code>")
        else:
            escaped = html.escape(part)
            escaped = re.sub(r"\*\*([^*]+)\*\*", r"<b>\1</b>", escaped)
            rendered.append(escaped)
    return "".join(rendered)


def truncate_html_safely(text: str, max_chars: int) -> str:
    """Truncate on line boundaries so HTML tags are never split mid-tag."""
    kept: list[str] = []
    total = 0
    suffix = "\n<i>… (rút gọn — bấm Xem PR để đọc đầy đủ)</i>"
    budget = max(200, max_chars - len(suffix))
    for line in text.split("\n"):
        addition = len(line) + (1 if kept else 0)
        if total + addition > budget:
            break
        kept.append(line)
        total += addition
    return ("\n".join(kept).rstrip() + suffix) if kept else suffix.lstrip()


def build_message() -> str:
    repo = os.environ.get("REPO_NAME", "Supplier_Selection_Decision_Support_System")
    pr_number = os.environ.get("PR_NUMBER", "?")
    pr_title = os.environ.get("PR_TITLE", "(Không có tiêu đề)")
    pr_branch = os.environ.get("PR_HEAD_REF", "unknown")
    pr_author = os.environ.get("PR_AUTHOR", "unknown")
    pr_url = os.environ.get("PR_URL", "")
    run_url = os.environ.get("RUN_URL", "")
    build_result = os.environ.get("BUILD_RESULT", "unknown")
    sql_result = os.environ.get("SQL_RESULT", "unknown")
    pr_body = os.environ.get("PR_BODY", "")

    icon, summary_label = overall_banner(build_result, sql_result)

    header_lines = [
        f"{icon} <b>[Antigravity Report] PR #{html.escape(str(pr_number))}: {html.escape(pr_title)}</b>",
        f"<i>{html.escape(summary_label)}</i>",
        "",
        f"• Repo: <code>{html.escape(repo)}</code>",
        f"• Nhánh: <code>{html.escape(pr_branch)}</code> (by <code>{html.escape(pr_author)}</code>)",
        f"• Build &amp; Unit Tests: {format_status(build_result)}",
        f"• SQL Server &amp; DR: {format_status(sql_result)}",
        "",
        "━━━━━━━━━━━━━━",
    ]
    header = "\n".join(header_lines)

    footer_links: list[str] = []
    if pr_url:
        footer_links.append(f'<a href="{html.escape(pr_url, quote=True)}">Xem PR &amp; Merge</a>')
    if run_url:
        footer_links.append(f'<a href="{html.escape(run_url, quote=True)}">Xem CI Logs</a>')
    footer = ("\n\n" + "  •  ".join(footer_links)) if footer_links else ""

    body_budget = max(500, TELEGRAM_MAX_CHARS - len(header) - len(footer) - 2)
    body_html = clean_pr_body_to_html(pr_body, max_chars=body_budget)

    return f"{header}\n{body_html}{footer}"


def _post_telegram(token: str, payload: dict[str, object]) -> dict[str, object]:
    url = f"https://api.telegram.org/bot{token}/sendMessage"
    request = urllib.request.Request(
        url,
        data=json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(request, timeout=15) as response:
        body = response.read().decode("utf-8", errors="replace")
        return json.loads(body)


def send_telegram_message(token: str, chat_id: str, message_html: str) -> None:
    payload: dict[str, object] = {
        "chat_id": chat_id,
        "text": message_html,
        "parse_mode": "HTML",
        "disable_web_page_preview": True,
    }
    try:
        data = _post_telegram(token, payload)
    except urllib.error.HTTPError as exc:
        err_body = exc.read().decode("utf-8", errors="replace")
        if exc.code == 400:
            # Fallback to plain text if Telegram rejects HTML entities.
            plain_text = html.unescape(re.sub(r"<[^>]+>", "", message_html))[:TELEGRAM_MAX_CHARS]
            fallback_payload: dict[str, object] = {
                "chat_id": chat_id,
                "text": plain_text,
                "disable_web_page_preview": True,
            }
            data = _post_telegram(token, fallback_payload)
        else:
            # Never print request URL because it contains the bot token.
            raise RuntimeError(f"Telegram HTTP {exc.code}: {err_body}") from None
    except urllib.error.URLError as exc:
        raise RuntimeError(f"Telegram network error: {exc.reason}") from None

    if not data.get("ok"):
        raise RuntimeError(f"Telegram API returned ok=false: {data.get('description', 'unknown error')}")
    print(f"Telegram report sent successfully (message_id={data.get('result', {}).get('message_id')}).")


def main() -> int:
    parser = argparse.ArgumentParser(description="Send Pull Request CI report to Telegram.")
    parser.add_argument("--dry-run", action="store_true", help="Print formatted HTML payload without sending.")
    args = parser.parse_args()

    message_html = build_message()
    if args.dry_run:
        print(message_html)
        print(f"\n--- Length: {len(message_html)} chars ---")
        return 0

    token = os.environ.get("TELEGRAM_BOT_TOKEN", "").strip()
    chat_id = os.environ.get("TELEGRAM_CHAT_ID", "").strip()
    if not token or not chat_id:
        print("TELEGRAM_BOT_TOKEN or TELEGRAM_CHAT_ID is not configured; skipping Telegram notification.")
        return 0

    send_telegram_message(token, chat_id, message_html)
    return 0


if __name__ == "__main__":
    sys.exit(main())
