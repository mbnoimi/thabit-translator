"""Align downloaded subtitles to the video with ffsubsync.

Only subtitles that were *not* an exact file-hash match need this: their timing
comes from a different release and can be offset by seconds. The result is
tagged so a later run (and the user) can see what happened:

    Episode.synced.ar.srt   ffsubsync verified the alignment
    Episode.nosync.ar.srt   sync failed/unavailable; original timing kept

The wrapper never raises for an ffsubsync problem: a usable subtitle is always
returned, just tagged ``nosync`` when the alignment could not be verified.
"""
import contextlib
import io
import os
import re
import signal
import tempfile
import threading
from dataclasses import dataclass
from typing import Optional

from core.paths import (
    NOSYNC_TAG,
    SYNCED_TAG,
    SYNC_TAGS,
    format_output_path,
)

# A full-file sync is the accurate default. The cap only stops a pathological
# run (corrupt stream, ffmpeg hang) from blocking the queue forever.
SYNC_TIMEOUT_SECONDS = 15 * 60

_TIMESTAMP_RE = re.compile(
    r"\d{1,2}:\d{2}:\d{2}[,.]\d{1,3}\s*-->\s*\d{1,2}:\d{2}:\d{2}[,.]\d{1,3}"
)


@dataclass(frozen=True)
class SyncResult:
    """Outcome of a sync attempt. ``status`` is synced, nosync or skipped."""

    path: str
    status: str
    reason: str = ""
    offset_seconds: Optional[float] = None


def _looks_like_srt(path: str) -> bool:
    """Cheap validity check: non-empty and at least one SRT timestamp arrow."""
    try:
        if not os.path.isfile(path) or os.path.getsize(path) == 0:
            return False
        with open(path, "r", encoding="utf-8", errors="replace") as handle:
            return bool(_TIMESTAMP_RE.search(handle.read(200000)))
    except OSError:
        return False


def _existing_tag(path: str) -> str:
    stem = os.path.splitext(os.path.basename(path))[0]
    for token in re.split(r"[._\-\s]+", stem):
        if token.lower() in SYNC_TAGS:
            return token.lower()
    return ""


def _remove(path: str) -> None:
    try:
        if path and os.path.exists(path):
            os.remove(path)
    except OSError:
        pass


@contextlib.contextmanager
def _quiet(enabled: bool):
    """Swallow ffsubsync's progress output unless verbose is on."""
    if enabled:
        yield
        return
    sink = io.StringIO()
    with contextlib.redirect_stdout(sink), contextlib.redirect_stderr(sink):
        yield


@contextlib.contextmanager
def _time_limit(seconds: int):
    """Interrupt a hung sync on the main thread; no-op where unsupported."""
    if (
        not seconds
        or not hasattr(signal, "SIGALRM")
        or threading.current_thread() is not threading.main_thread()
    ):
        yield
        return

    def _expired(_signum, _frame):
        raise TimeoutError(f"ffsubsync exceeded {seconds}s")

    previous = signal.signal(signal.SIGALRM, _expired)
    signal.setitimer(signal.ITIMER_REAL, seconds)
    try:
        yield
    finally:
        signal.setitimer(signal.ITIMER_REAL, 0)
        signal.signal(signal.SIGALRM, previous)


def _run_ffsubsync(video_path: str, subtitle_path: str, output_path: str):
    """Run ffsubsync's Python API and return its result mapping."""
    from ffsubsync import ffsubsync as engine

    parser = engine.make_parser()
    args = parser.parse_args([video_path, "-i", subtitle_path, "-o", output_path])
    return engine.run(args)


def _finalize_nosync(
    subtitle_path: str, lang: str, reason: str, verbose: bool
) -> SyncResult:
    """Keep the original timing but tag the file so the state is visible."""
    final = format_output_path(subtitle_path, lang, sync_tag=NOSYNC_TAG)
    if os.path.exists(final) and _looks_like_srt(final):
        # A previous run already produced a good nosync file; do not clobber it.
        if os.path.abspath(final) != os.path.abspath(subtitle_path):
            _remove(subtitle_path)
    else:
        try:
            os.replace(subtitle_path, final)
        except OSError as exc:
            print(f"[WARN] ffsubsync: could not tag {os.path.basename(subtitle_path)}: {exc}")
            return SyncResult(subtitle_path, "nosync", reason)

    name = os.path.basename(final)
    print(f"[WARN] ffsubsync could not verify {name}: {reason} -> tagged nosync")
    if verbose:
        print(f"[INFO] ffsubsync: kept original timing as {final}")
    return SyncResult(final, "nosync", reason)


def sync_subtitle(
    video_path: str,
    subtitle_path: str,
    lang: str,
    verbose: bool = False,
    timeout_seconds: int = SYNC_TIMEOUT_SECONDS,
    enabled: bool = True,
) -> SyncResult:
    """Sync ``subtitle_path`` to ``video_path`` and return the tagged result.

    Hash-matched downloads must not call this. Failures are reported as
    ``status="nosync"`` with the original file tagged, never as an exception.
    When ``enabled=False``, the original subtitle is returned unchanged.
    """
    subtitle_path = os.path.abspath(os.path.expanduser(str(subtitle_path)))
    video_path = os.path.abspath(os.path.expanduser(str(video_path)))

    if not os.path.isfile(subtitle_path):
        return SyncResult(subtitle_path, "skipped", "subtitle not found")

    existing = _existing_tag(subtitle_path)
    if existing:
        return SyncResult(subtitle_path, "skipped", f"already tagged {existing}")

    # If ffsubsync is disabled, return the original subtitle unchanged
    if not enabled:
        return SyncResult(subtitle_path, "skipped", "ffsubsync disabled")

    if not os.path.isfile(video_path):
        return _finalize_nosync(subtitle_path, lang, "video file not found", verbose)

    try:
        import ffsubsync  # noqa: F401
    except Exception as exc:
        return _finalize_nosync(
            subtitle_path, lang, f"ffsubsync unavailable ({exc})", verbose
        )

    folder = os.path.dirname(subtitle_path) or "."
    handle, temp_path = tempfile.mkstemp(
        prefix=".thabit-sync-", suffix=".srt", dir=folder
    )
    os.close(handle)
    _remove(temp_path)  # let ffsubsync create it

    result = None
    failure = ""
    try:
        with _time_limit(timeout_seconds), _quiet(verbose):
            result = _run_ffsubsync(video_path, subtitle_path, temp_path)
    except TimeoutError as exc:
        failure = str(exc)
    except (Exception, SystemExit) as exc:
        failure = f"{type(exc).__name__}: {exc}"

    try:
        if not failure:
            retval = 1
            successful = False
            offset = None
            if isinstance(result, dict):
                try:
                    retval = int(result.get("retval", 1))
                except (TypeError, ValueError):
                    retval = 1
                successful = bool(result.get("sync_was_successful"))
                try:
                    offset = float(result.get("offset_seconds"))
                except (TypeError, ValueError):
                    offset = None

            if retval != 0 or not successful:
                failure = f"ffsubsync reported no reliable alignment (retval={retval})"
            elif not _looks_like_srt(temp_path):
                failure = "ffsubsync produced no valid SRT"

            if not failure:
                final = format_output_path(
                    subtitle_path, lang, sync_tag=SYNCED_TAG
                )
                try:
                    if os.path.exists(final) and _looks_like_srt(final):
                        # Do not overwrite a previously verified file.
                        _remove(temp_path)
                        if os.path.abspath(final) != os.path.abspath(subtitle_path):
                            _remove(subtitle_path)
                    else:
                        os.replace(temp_path, final)
                        if os.path.abspath(final) != os.path.abspath(subtitle_path):
                            _remove(subtitle_path)
                except OSError as exc:
                    failure = f"could not write {os.path.basename(final)}: {exc}"
                else:
                    detail = f" (offset {offset:+.2f}s)" if offset is not None else ""
                    if verbose:
                        print(
                            f"[INFO] ffsubsync: synced {os.path.basename(subtitle_path)}"
                            f"{detail} -> {os.path.basename(final)}"
                        )
                    return SyncResult(final, "synced", offset_seconds=offset)

        _remove(temp_path)
        return _finalize_nosync(
            subtitle_path, lang, failure or "unknown sync failure", verbose
        )
    finally:
        _remove(temp_path)
