"""Shared interactive prompts for the CLI and auto workflow.

The process-wide ``--yes`` flag lives here so every question (STT confirmation,
provider candidate selection) can honour it without threading an argument
through the call stack.
"""
import os
import sys

_ASSUME_YES = False


def set_assume_yes(value):
    """Set the process-wide "answer yes" policy (the -y/--yes flag)."""
    global _ASSUME_YES
    _ASSUME_YES = bool(value)


def assume_yes():
    """True when the caller asked for every question to be answered yes."""
    return _ASSUME_YES


def confirm_stt(video_path, policy="ask", always=False, *, tag="AUTO", intro=None):
    """Ask whether to start speech-to-text.

    ``policy`` is the --stt value: "no" always skips, "yes" always runs, and
    "ask" prompts on a terminal. ``always`` is the per-run state set by an
    earlier "a" answer. Returns ``(run, always_now)`` where ``always_now`` is
    True only when this answer selected "always for this run".

    There is no terminal to ask on a subprocess, so "ask" skips instead of
    hanging; -y/--yes or --stt yes forces it.
    """
    name = os.path.basename(str(video_path))
    policy = (policy or "ask").strip().lower()

    def _skip(reason):
        print(f"[{tag}] STT skipped ({reason}): {name}")
        return False, False

    if policy == "no":
        return _skip("--stt no")
    if policy == "yes" or always or assume_yes():
        return True, False
    if not sys.stdin.isatty():
        return _skip("no terminal to ask (use --stt yes or -y to force it)")

    if intro:
        print(intro)
    while True:
        try:
            print(
                "Start STT? [y]es  [n]o/skip  [a]lways for this run: ",
                end="",
                flush=True,
            )
            answer = input().strip().lower()
        except (EOFError, KeyboardInterrupt):
            print()
            return _skip("cancelled")
        if answer in ("y", "yes"):
            return True, False
        if answer in ("", "n", "no"):
            return _skip("declined")
        if answer in ("a", "always", "all"):
            return True, True
        print("Please answer y, n or a.")
