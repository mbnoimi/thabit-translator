"""Read-only ``--info`` summary sheet.

Nothing here may start the ML bootstrap, download anything, or create a config
file: the command exists to inspect an existing installation cheaply.
"""
import json
import os
import platform
import re
import shutil
import subprocess
import sys
from datetime import datetime, timezone
from importlib import metadata, util
from pathlib import Path

from core.config import load_config, resolve_config_path


def package_version():
    """Best-effort installed/checkout version without importing heavy modules."""
    try:
        return metadata.version("thabit-translator")
    except metadata.PackageNotFoundError:
        pass

    here = Path(__file__).resolve()
    candidates = (here.parents[2] / "pyproject.toml", here.parents[3] / "metadata.conf")
    for path in candidates:
        try:
            text = path.read_text(encoding="utf-8")
        except OSError:
            continue
        match = re.search(r'^\s*version\s*=\s*"?([^"\s]+)"?\s*$', text, re.MULTILINE)
        if match:
            return match.group(1)
    return "unknown"


def _os_pretty_name():
    try:
        with open("/etc/os-release", encoding="utf-8") as handle:
            data = {}
            for line in handle:
                if "=" in line:
                    key, value = line.rstrip().split("=", 1)
                    data[key] = value.strip('"')
        return data.get("PRETTY_NAME") or data.get("NAME") or platform.platform()
    except OSError:
        return platform.platform()


def _row(key, value, width=22):
    print(f"  {key:<{width}}: {value}")


def _section(title):
    print()
    print(title)
    print("-" * 60)


def _configured(value):
    return bool(str(value or "").strip().strip('"').strip("'"))


def _human_size(size):
    value = float(size)
    for unit in ("B", "KB", "MB", "GB"):
        if value < 1024 or unit == "GB":
            return f"{value:.0f} {unit}" if unit == "B" else f"{value:.1f} {unit}"
        value /= 1024
    return f"{value:.1f} GB"


def _dir_size(path):
    total = 0
    for root, _dirs, files in os.walk(path):
        for name in files:
            try:
                total += os.path.getsize(os.path.join(root, name))
            except OSError:
                pass
    return total


def _tool_version(name):
    path = shutil.which(name)
    if not path:
        return "not found"
    try:
        result = subprocess.run(
            [path, "-version"], capture_output=True, text=True, timeout=5
        )
        output = (result.stdout or result.stderr or "").strip().splitlines()
        detail = output[0] if output else "version unknown"
        return f"{path} ({detail})"
    except (OSError, subprocess.SubprocessError):
        return path


def _module_available(name):
    try:
        return util.find_spec(name) is not None
    except (ImportError, ValueError):
        return False


def _token_status():
    """Describe the cached OpenSubtitles token without revealing it."""
    path = os.path.expanduser("~/.cache/thabit_translator/opensubtitles_token.json")
    if not os.path.exists(path):
        return "no cached token"
    try:
        with open(path, encoding="utf-8") as handle:
            data = json.load(handle)
        expires_at = float(data.get("expires_at", 0) or 0)
        if expires_at <= 0:
            return "cached (expiry unknown)"
        when = datetime.fromtimestamp(expires_at, tz=timezone.utc).astimezone()
        if expires_at > datetime.now(timezone.utc).timestamp():
            return f"cached, valid until {when:%Y-%m-%d %H:%M %Z}"
        return f"cached but expired ({when:%Y-%m-%d %H:%M %Z})"
    except (OSError, ValueError, TypeError):
        return "cached (unreadable)"


def print_info(config_path=None):
    """Print the current installation summary. Returns nothing."""
    path = resolve_config_path(config_path)
    config = load_config(path, create=False, announce=False)
    exists = bool(path and os.path.exists(path))

    settings = config.get("settings", {})
    source = str(settings.get("default_source_lang", "en") or "en")
    target = str(
        config.get("opensubtitles", {}).get("default_language")
        or settings.get("default_target_lang", "ar")
        or "ar"
    )

    print()
    print("Thabit Translator - current setup")
    print("=" * 60)

    _section("Runtime")
    _row("Version", package_version())
    _row("Python", f"{platform.python_version()} ({sys.executable})")
    _row("Platform", _os_pretty_name())
    package_dir = os.path.dirname(os.path.abspath(__file__))
    # info.py sits in thabit_translator/core/, one level below app.py: three
    # levels up is src/ (checkout) or the plugin data folder.
    base_dir = os.path.realpath(os.path.join(package_dir, "..", "..", ".."))
    venv_dir = os.path.join(base_dir, ".venv_thabit")
    in_foreign_venv = os.path.realpath(sys.prefix) != os.path.realpath(sys.base_prefix)
    if in_foreign_venv:
        _row("Virtual env", sys.prefix)
    else:
        state = "ready" if os.path.exists(venv_dir) else "not created"
        _row("Managed venv", f"{venv_dir} ({state})")

    _section("Configuration")
    if exists:
        _row("Config file", path)
    elif path:
        _row("Config file", f"{path} (not found; built-in defaults)")
    else:
        _row("Config file", "(none found; built-in defaults)")
    _row("Source language", source)
    _row("Target language", target)
    _row("Verbose", "true" if settings.get("verbose") else "false")
    _row("Cache directory", settings.get("cache_dir") or "~/.cache/thabit_translator")

    _section("Providers")
    _row("Enabled", config.get("providers", {}).get("enabled", ""))
    opensubtitles = config.get("opensubtitles", {})
    _row(
        "OpenSubtitles",
        "key configured" if _configured(opensubtitles.get("api_key")) else "key not configured",
    )
    _row(
        "  credentials",
        "username/password configured"
        if _configured(opensubtitles.get("username")) and _configured(opensubtitles.get("password"))
        else "username/password missing",
    )
    _row("  token cache", _token_status())
    _row("SubDL", "key configured" if _configured(config.get("subdl", {}).get("api_key")) else "key not configured")
    _row("SubSource", "key configured" if _configured(config.get("subsource", {}).get("api_key")) else "key not configured")

    _section("Speech to text (Vosk)")
    try:
        from core.speech_to_text import (
            SUPPORTED_LANGUAGES,
            get_model_cache_dir,
            list_cached_models,
        )
    except Exception as exc:  # pragma: no cover - defensive, module is stdlib-only
        _row("Status", f"unavailable ({exc})")
    else:
        model = (
            SUPPORTED_LANGUAGES.get(source)
            or SUPPORTED_LANGUAGES.get(source.lower())
            or SUPPORTED_LANGUAGES.get(source.replace("-", "_").split("_")[0])
            or "unknown"
        )
        _row(f"Default model ({source})", model)
        cache_dir = get_model_cache_dir(config)
        _row("Model cache", str(cache_dir))
        cached = list_cached_models(config)
        if cached:
            total = sum(_dir_size(cache_dir / name) for name, _valid in cached)
            _row("Cached models", f"{len(cached)} ({_human_size(total)})")
            for name, valid in cached:
                size = _human_size(_dir_size(cache_dir / name))
                state = "valid" if valid else "invalid"
                print(f"    - {name} ({state}, {size})")
        else:
            _row("Cached models", "none (downloaded on first STT use)")

    _section("Libraries")
    _row("Argos Translate", "available" if _module_available("argostranslate") else "not installed in this interpreter")
    _row("Vosk", "available" if _module_available("vosk") else "not installed in this interpreter")
    _row("PyTorch", "available" if _module_available("torch") else "not installed in this interpreter")

    _section("Tools")
    _row("ffmpeg", _tool_version("ffmpeg"))
    _row("ffprobe", _tool_version("ffprobe"))
    print()
