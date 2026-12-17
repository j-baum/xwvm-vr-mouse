#!/usr/bin/env python3
"""Export Codex and/or Antigravity session .jsonl files into a merged Markdown log.

Usage:
    python3 tools/export_chat.py <session1.jsonl> [session2.jsonl ...]

Rebuilds .chat-history/history.md sorted chronologically by UTC turn timestamp
(User prompts and final Assistant responses only; no tool calls or reasoning).
"""

from __future__ import annotations

import json
import os
import re
import sys
from datetime import datetime, timezone
from pathlib import Path


REPO_ROOT = Path(__file__).resolve().parent.parent
OUTPUT_DIR = REPO_ROOT / ".chat-history"
HISTORY_FILE = OUTPUT_DIR / "history.md"

TOOL_BADGES = {
    "Codex": "🟢",
    "Antigravity": "🟣",
}

MAX_USER_CHARS = 5000
KEEP_EDGE_CHARS = 2500

CODEX_BOILERPLATE_PREFIXES = (
    "<environment_context>",
    "<permissions instructions>",
    "<collaboration_mode>",
    "<user_instructions>",
    "<INSTRUCTIONS>",
    "<turn_aborted>",
    "# AGENTS.md instructions",
)


def resolve_input_path(raw: str) -> Path:
    """Resolve a path across Windows and WSL (handles ~ and C:\\... in WSL)."""
    text = raw.strip().strip('"').strip("'")
    if os.name != "nt":
        m = re.match(r"^([A-Za-z]):[\\/](.*)$", text)
        if m:
            drive = m.group(1).lower()
            rest = m.group(2).replace("\\", "/")
            text = f"/mnt/{drive}/{rest}"
        elif "\\" in text and not Path(text).exists():
            text = text.replace("\\", "/")
    return Path(text).expanduser().resolve()


def session_key_for(src: Path, fmt: str) -> str:
    """Derive a readable per-session label for the summary header."""
    if fmt == "Antigravity" and src.name in ("transcript.jsonl", "transcript_full.jsonl"):
        parts = src.parts
        if ".system_generated" in parts:
            idx = parts.index(".system_generated")
            if idx > 0:
                return f"antigravity-{parts[idx - 1]}"
    return f"{fmt.lower()}-{src.stem}"


def normalize_utc_timestamp(ts: str | None) -> tuple[str, str]:
    """Return (sortable_iso_utc, display_utc) for an ISO-8601 timestamp string."""
    if not ts:
        return "", ""
    raw = ts.strip()
    try:
        dt = datetime.fromisoformat(raw.replace("Z", "+00:00"))
        if dt.tzinfo is None:
            dt = dt.replace(tzinfo=timezone.utc)
        else:
            dt = dt.astimezone(timezone.utc)
        return dt.strftime("%Y-%m-%dT%H:%M:%S.%fZ"), dt.strftime("%Y-%m-%d %H:%M UTC")
    except ValueError:
        return raw, raw


def format_model_label(model: str | None, effort: str | None = None) -> str:
    """Format model name with optional hyphenated reasoning effort (e.g. gpt-5.3-codex-high)."""
    m = (model or "").strip()
    e = (effort or "").strip().lower()
    if not m:
        return ""
    if e and not m.lower().endswith(f"-{e}"):
        return f"{m}-{e}"
    return m


def extract_codex_model_info(payload: dict[str, object], current_model: str, current_effort: str) -> tuple[str, str]:
    """Extract model and reasoning effort from Codex turn_context / session_meta payloads."""
    model = current_model
    effort = current_effort

    raw_model = payload.get("model")
    if isinstance(raw_model, str) and raw_model.strip():
        model = raw_model.strip()

    for key in ("effort", "reasoning_effort"):
        val = payload.get(key)
        if isinstance(val, str) and val.strip():
            effort = val.strip()

    collab = payload.get("collaboration_mode")
    if isinstance(collab, dict):
        settings = collab.get("settings")
        if isinstance(settings, dict):
            cm = settings.get("model")
            if isinstance(cm, str) and cm.strip():
                model = cm.strip()
            ce = settings.get("reasoning_effort") or settings.get("effort")
            if isinstance(ce, str) and ce.strip():
                effort = ce.strip()

    return model, effort


def extract_content_text(content: object) -> str:
    if isinstance(content, str):
        return content.strip()
    if isinstance(content, list):
        chunks: list[str] = []
        for item in content:
            if isinstance(item, dict):
                t = item.get("text")
                if isinstance(t, str) and t.strip():
                    chunks.append(t.strip())
        return "\n\n".join(chunks).strip()
    return ""


def strip_antigravity_user_wrapper(text: str) -> str:
    m = re.search(r"<USER_REQUEST>\s*(.*?)\s*</USER_REQUEST>", text, re.DOTALL)
    return m.group(1).strip() if m else text.strip()


def format_blockquote(text: str) -> str:
    return "\n".join(f"> {line}" if line else ">" for line in text.splitlines())


def truncate_user_text(text: str) -> str:
    """Keep head and tail of oversized user messages (e.g. pasted logs)."""
    if len(text) <= MAX_USER_CHARS:
        return text
    head = text[:KEEP_EDGE_CHARS].rstrip()
    tail = text[-KEEP_EDGE_CHARS:].lstrip()
    omitted = len(text) - len(head) - len(tail)
    return f"{head}\n\n[... truncated {omitted:,} chars ...]\n\n{tail}"


def make_turn(seq: int, role: str, raw_ts: str | None, text: str, model: str = "") -> dict[str, object]:
    ts_sort, ts_display = normalize_utc_timestamp(raw_ts)
    turn: dict[str, object] = {
        "seq": seq,
        "role": role,
        "ts_sort": ts_sort,
        "ts_display": ts_display,
        "text": text,
    }
    if model:
        turn["model"] = model
    return turn


def parse_jsonl(path: Path) -> tuple[str, list[dict[str, object]]]:
    """Stream-parse a Codex or Antigravity .jsonl file.

    Returns (detected_format, [turn_dict, ...]).
    """
    ag_turns: list[dict[str, object]] = []

    codex_model = ""
    codex_effort = ""

    codex_event_turns: list[dict[str, object]] = []
    pending_event_asst: tuple[str | None, str, str] | None = None

    codex_item_turns: list[dict[str, object]] = []
    pending_item_asst: tuple[str | None, str, str] | None = None

    def current_codex_label() -> str:
        return format_model_label(codex_model, codex_effort)

    def flush_event_asst() -> None:
        nonlocal pending_event_asst
        if pending_event_asst is not None:
            raw_ts, msg, model_label = pending_event_asst
            codex_event_turns.append(make_turn(len(codex_event_turns), "Assistant", raw_ts, msg, model_label))
            pending_event_asst = None

    def flush_item_asst() -> None:
        nonlocal pending_item_asst
        if pending_item_asst is not None:
            raw_ts, msg, model_label = pending_item_asst
            codex_item_turns.append(make_turn(len(codex_item_turns), "Assistant", raw_ts, msg, model_label))
            pending_item_asst = None

    with path.open("r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            line = line.strip()
            if not line:
                continue
            try:
                obj = json.loads(line)
            except json.JSONDecodeError:
                continue
            if not isinstance(obj, dict):
                continue

            rec_type = obj.get("type")

            # --- Antigravity transcript.jsonl ---
            if rec_type == "USER_INPUT" and obj.get("source", "USER_EXPLICIT") == "USER_EXPLICIT":
                text = strip_antigravity_user_wrapper(str(obj.get("content", "")))
                if text:
                    ag_turns.append(make_turn(len(ag_turns), "User", obj.get("created_at"), text))
                continue

            if rec_type == "PLANNER_RESPONSE":
                if not obj.get("tool_calls"):
                    text = str(obj.get("content", "")).strip()
                    if text:
                        model_label = format_model_label(
                            obj.get("model") if isinstance(obj.get("model"), str) else None,
                            obj.get("reasoning_effort") if isinstance(obj.get("reasoning_effort"), str) else None,
                        )
                        ag_turns.append(make_turn(len(ag_turns), "Assistant", obj.get("created_at"), text, model_label))
                continue

            # --- Codex model / effort tracking ---
            if rec_type in ("turn_context", "session_meta"):
                payload = obj.get("payload")
                if isinstance(payload, dict):
                    codex_model, codex_effort = extract_codex_model_info(payload, codex_model, codex_effort)
                continue

            raw_ts = obj.get("timestamp")

            # --- Codex event_msg (preferred; excludes injected system boilerplate) ---
            if rec_type == "event_msg":
                payload = obj.get("payload")
                if not isinstance(payload, dict):
                    continue
                ptype = payload.get("type")
                if ptype == "user_message":
                    flush_event_asst()
                    raw_msg = payload.get("message")
                    msg = raw_msg.strip() if isinstance(raw_msg, str) else ""
                    if msg:
                        codex_event_turns.append(make_turn(len(codex_event_turns), "User", raw_ts, msg))
                elif ptype == "agent_message":
                    if payload.get("phase") == "commentary":
                        continue
                    raw_msg = payload.get("message")
                    msg = raw_msg.strip() if isinstance(raw_msg, str) else ""
                    if msg:
                        pending_event_asst = (raw_ts, msg, current_codex_label())
                elif ptype == "item_completed":
                    item = payload.get("item")
                    if not isinstance(item, dict):
                        continue
                    itype = item.get("type")
                    if itype == "UserMessage":
                        flush_event_asst()
                        msg = extract_content_text(item.get("content"))
                        if msg:
                            codex_event_turns.append(make_turn(len(codex_event_turns), "User", raw_ts, msg))
                    elif itype == "AgentMessage":
                        if item.get("phase") == "commentary":
                            continue
                        msg = extract_content_text(item.get("content"))
                        if msg:
                            pending_event_asst = (raw_ts, msg, current_codex_label())
                elif ptype in ("task_complete", "turn_complete"):
                    if pending_event_asst is None:
                        raw_last = payload.get("last_agent_message")
                        msg = raw_last.strip() if isinstance(raw_last, str) else ""
                        if msg:
                            pending_event_asst = (raw_ts, msg, current_codex_label())
                    flush_event_asst()
                continue

            # --- Codex response_item / legacy message (fallback if no event_msg) ---
            item = obj.get("payload") if rec_type == "response_item" else obj
            if isinstance(item, dict) and item.get("type") == "message":
                role = item.get("role")
                if role == "user":
                    text = extract_content_text(item.get("content"))
                    if text and not text.startswith(CODEX_BOILERPLATE_PREFIXES):
                        flush_item_asst()
                        codex_item_turns.append(make_turn(len(codex_item_turns), "User", raw_ts, text))
                elif role == "assistant":
                    if item.get("phase") == "commentary":
                        continue
                    text = extract_content_text(item.get("content"))
                    if text:
                        pending_item_asst = (raw_ts, text, current_codex_label())

    flush_event_asst()
    flush_item_asst()

    if ag_turns:
        return "Antigravity", ag_turns
    if codex_event_turns:
        return "Codex", codex_event_turns
    if codex_item_turns:
        return "Codex", codex_item_turns
    return "Unknown", []


def write_merged_history(
    parsed_sessions: list[tuple[str, str, list[dict[str, object]]]],
) -> tuple[int, int, int]:
    """Merge parsed sessions chronologically into .chat-history/history.md.

    Returns (user_count, assistant_count, char_count).
    """
    sessions_summary: list[dict[str, object]] = []
    merged_turns: list[tuple[str, str, int, str, str, str, str, str]] = []

    for session_key, fmt, turns in parsed_sessions:
        last_ts_sort = ""
        last_ts_display = ""
        first_display = ""
        last_display = ""
        u_count = 0
        a_count = 0

        for idx, turn in enumerate(turns):
            role = str(turn.get("role", ""))
            text = str(turn.get("text", "")).strip()
            if not text:
                continue
            ts_sort = str(turn.get("ts_sort", "")) or last_ts_sort
            ts_display = str(turn.get("ts_display", "")) or last_ts_display
            if ts_sort:
                last_ts_sort = ts_sort
            if ts_display:
                last_ts_display = ts_display
                if not first_display:
                    first_display = ts_display
                last_display = ts_display

            seq = int(turn.get("seq", idx))
            model = str(turn.get("model", "")).strip()
            if role == "User":
                u_count += 1
            elif role == "Assistant":
                a_count += 1

            merged_turns.append((ts_sort, session_key, seq, fmt, role, ts_display, model, text))

        sessions_summary.append({
            "session_key": session_key,
            "format": fmt,
            "first": first_display or "unknown",
            "last": last_display or "unknown",
            "users": u_count,
            "assistants": a_count,
        })

    merged_turns.sort(key=lambda item: (item[0], item[1], item[2]))
    sessions_summary.sort(key=lambda s: str(s["first"]))

    lines: list[str] = [
        "# Chat History",
        "",
        f"Merged chronologically by UTC turn timestamp from {len(sessions_summary)} session(s):",
        "",
    ]
    for s in sessions_summary:
        badge = TOOL_BADGES.get(str(s["format"]), "⚪")
        lines.append(
            f"- {badge} **{s['format']}** (`{s['session_key']}`): "
            f"{s['first']} -> {s['last']} "
            f"({s['users']} prompts, {s['assistants']} responses)"
        )
    lines.extend(["", "---", ""])

    for _, _, _, fmt, role, ts_display, model, text in merged_turns:
        ts_part = f" · `{ts_display}`" if ts_display else ""
        if role == "User":
            lines.append(f"🔵 **You**{ts_part}")
            lines.append("")
            lines.append(format_blockquote(truncate_user_text(text)))
            lines.append("")
        else:
            badge = TOOL_BADGES.get(fmt, "⚪")
            model_part = f" (`{model}`)" if model else ""
            lines.append(f"{badge} **{fmt}**{model_part}{ts_part}")
            lines.append("")
            lines.append(text)
            lines.append("")

    content = "\n".join(lines).rstrip() + "\n"
    OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
    HISTORY_FILE.write_text(content, encoding="utf-8", newline="\n")

    total_users = sum(1 for item in merged_turns if item[4] == "User")
    total_assts = sum(1 for item in merged_turns if item[4] == "Assistant")
    return total_users, total_assts, len(content)


def main() -> int:
    if len(sys.argv) < 2:
        print("Usage: python3 tools/export_chat.py <session1.jsonl> [session2.jsonl ...]", file=sys.stderr)
        return 1

    parsed_sessions: list[tuple[str, str, list[dict[str, object]]]] = []
    seen_paths: set[Path] = set()

    for raw in sys.argv[1:]:
        src = resolve_input_path(raw)
        if src in seen_paths:
            continue
        seen_paths.add(src)

        if not src.is_file():
            print(f"File not found: {src}", file=sys.stderr)
            return 1

        fmt, turns = parse_jsonl(src)
        if not turns:
            print(f"No conversation messages found in: {src}", file=sys.stderr)
            continue

        session_key = session_key_for(src, fmt)
        parsed_sessions.append((session_key, fmt, turns))
        sess_users = sum(1 for t in turns if t["role"] == "User")
        sess_assts = sum(1 for t in turns if t["role"] == "Assistant")
        print(f"Loaded:  {fmt} ({session_key}) — {sess_users} prompts, {sess_assts} responses")

    if not parsed_sessions:
        print("No sessions contained conversation messages.", file=sys.stderr)
        return 1

    total_users, total_assts, chars = write_merged_history(parsed_sessions)
    size_kb = HISTORY_FILE.stat().st_size / 1024
    est_tokens = chars // 4

    print(f"Output:  {HISTORY_FILE}")
    print(f"Total:   {len(parsed_sessions)} session(s), {total_users} prompts, {total_assts} responses")
    print(f"Size:    {size_kb:.1f} KB (~{est_tokens:,} tokens)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
