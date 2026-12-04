import os
import re
from pathlib import Path
from typing import Optional, Tuple

VIDEO_EXTENSIONS = {
    ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v",
    ".mpg", ".mpeg", ".ts",
}
SUBTITLE_EXTENSIONS = {".srt", ".ass", ".ssa", ".sub", ".vtt"}
MEDIA_EXTENSIONS = VIDEO_EXTENSIONS | SUBTITLE_EXTENSIONS

# Marker for subtitles produced by the AI steps (Argos translation or Vosk STT).
# It sits before the language code: "Episode.AI.ar.srt".
AI_TAG = "AI"

# Sync markers for downloaded subtitles that were not an exact file-hash match.
# They sit before the language code: "Episode.synced.ar.srt".
SYNCED_TAG = "synced"
NOSYNC_TAG = "nosync"
SYNC_TAGS = frozenset({SYNCED_TAG, NOSYNC_TAG})

_ISO3_TO_ISO2 = {
    "ara": "ar", "deu": "de", "eng": "en", "spa": "es", "fra": "fr",
    "ita": "it", "jpn": "ja", "kor": "ko", "nld": "nl", "pol": "pl",
    "por": "pt", "rus": "ru", "tur": "tr", "ukr": "uk", "zho": "zh",
    "ces": "cs", "cze": "cs", "dan": "da", "ell": "el", "gre": "el",
    "eus": "eu", "baq": "eu", "fas": "fa", "per": "fa", "fin": "fi",
    "gle": "ga", "iri": "ga", "glg": "gl", "heb": "he", "hin": "hi",
    "hrv": "hr", "hun": "hu", "hye": "hy", "arm": "hy", "ind": "id",
    "kat": "ka", "geo": "ka", "lit": "lt", "lav": "lv", "mkd": "mk",
    "mac": "mk", "msa": "ms", "may": "ms", "mya": "my", "bur": "my",
    "nor": "no", "nob": "nb", "nno": "nn", "ron": "ro", "rum": "ro",
    "slk": "sk", "slo": "sk", "slv": "sl", "sqi": "sq", "alb": "sq",
    "srp": "sr", "swe": "sv", "tgl": "tl", "fil": "tl", "tha": "th",
    "urd": "ur", "vie": "vi",
}

# ISO-639-1 (two-letter) codes, used to recognise "<name>.<lang>.srt".
_ISO2_CODES = frozenset(
    """
    aa ab ae af ak am an ar as av ay az ba be bg bi bm bn bo br bs ca ce ch
    co cr cs cu cv cy da de dv dz ee el en eo es et eu fa ff fi fj fo fr fy
    ga gd gl gn gu gv ha he hi ho hr ht hu hy hz ia id ie ig ii ik io is it
    iu ja jv ka kg ki kj kk kl km kn ko kr ks ku kv kw ky la lb lg li ln lo
    lt lu lv mg mh mi mk ml mn mr ms mt my na nb nd ne ng nl nn no nr nv ny
    oc oj om or os pa pi pl ps pt qu rm rn ro ru rw sa sc sd se sg si sk sl
    sm sn so sq sr ss st su sv sw ta te tg th ti tk tl tn to tr ts tt tw ty
    ug uk ur uz ve vi vo wa wo xh yi yo za zh zu
    """.split()
)

_LANGUAGE_NAMES = {
    "arabic": "ar", "chinese": "zh", "dutch": "nl", "english": "en",
    "french": "fr", "german": "de", "hebrew": "he", "hindi": "hi",
    "italian": "it", "japanese": "ja", "korean": "ko", "polish": "pl",
    "portuguese": "pt", "russian": "ru", "spanish": "es", "turkish": "tr",
    "ukrainian": "uk",
}


def normalize_language_code(value: Optional[str]) -> str:
    """Return a two-letter language code, or "" when the value is not a language."""
    token = str(value or "").strip().replace("-", "_").split("_")[0].lower()
    if not token:
        return ""
    if token in _ISO3_TO_ISO2:
        return _ISO3_TO_ISO2[token]
    if token in _LANGUAGE_NAMES:
        return _LANGUAGE_NAMES[token]
    if token in _ISO2_CODES:
        return token
    return ""


def subtitle_language(path: str) -> str:
    """Language encoded in a subtitle filename ("Show.S01E01.en.srt" -> "en")."""
    stem = os.path.splitext(os.path.basename(str(path)))[0]
    tokens = [token for token in re.split(r"[._\-\s]+", stem) if token]
    tokens = [
        token
        for token in tokens
        if token.upper() != AI_TAG and token.lower() not in SYNC_TAGS
    ]
    for token in reversed(tokens[-2:]):
        code = normalize_language_code(token)
        if code:
            return code
    return ""


def _subtitle_base(path: str) -> Tuple[str, str]:
    """Split a subtitle path into (folder, base) with metadata/language suffixes removed."""
    folder, name = os.path.split(str(path))
    stem = os.path.splitext(name)[0]
    parts = stem.split(".")
    changed = False

    while len(parts) > 1:
        if normalize_language_code(parts[-1]):
            parts.pop()
            changed = True
        elif parts[-1].upper() == AI_TAG:
            parts.pop()
            changed = True
        elif parts[-1].lower() in SYNC_TAGS:
            parts.pop()
            changed = True
        else:
            break

    return folder, ".".join(parts) if changed else stem


def format_output_path(
    input_path: str,
    lang: str,
    suffix: str = "srt",
    ai: bool = False,
    sync_tag: Optional[str] = None,
) -> str:
    """Build the output name beside the input.

    Subtitle inputs lose their existing language/metadata suffixes, so
    translating "Episode.en.srt" produces "Episode.AI.ar.srt" rather than
    "Episode.en.AI.ar.srt". `ai=True` adds the Argos/Vosk marker; `sync_tag`
    adds "synced"/"nosync" for a downloaded subtitle that was checked by
    ffsubsync ("Episode.synced.ar.srt"). If both are set the AI tag comes first.
    """
    if sync_tag is not None and sync_tag not in SYNC_TAGS:
        raise ValueError(f"unknown sync tag: {sync_tag!r}")

    extension = Path(str(input_path)).suffix.lower()
    if extension in SUBTITLE_EXTENSIONS:
        folder, base = _subtitle_base(input_path)
        base_path = os.path.join(folder, base) if folder else base
    else:
        base_path = os.path.splitext(str(input_path))[0]

    tags = []
    if ai:
        tags.append(AI_TAG)
    if sync_tag:
        tags.append(sync_tag)
    tag = "".join(f".{part}" for part in tags)
    return f"{base_path}{tag}.{lang}.{suffix}"


def find_existing_subtitle(
    video_path: str, target_lang: str = "", source_lang: str = ""
) -> Tuple[Optional[str], str]:
    """Find an SRT beside `video_path` and report its language.

    Prefers a file already in the target language, then the configured source
    language, then English, then any recognised language. Files with an unknown
    language suffix are ignored because translating them would be guesswork.
    """
    video = Path(str(video_path))
    stem = video.stem
    if not stem:
        return None, ""

    try:
        entries = list(video.parent.iterdir())
    except OSError:
        return None, ""

    target = normalize_language_code(target_lang)
    source = normalize_language_code(source_lang)
    candidates = []

    for entry in entries:
        if not entry.is_file() or entry.suffix.lower() != ".srt":
            continue
        name = entry.name
        if not name.lower().startswith(stem.lower()):
            continue
        remainder = name[len(stem):]
        if not remainder.startswith("."):
            continue

        # Only inspect the suffix after the video stem: "It.srt" is the subtitle
        # for the movie "It", not an Italian track.
        suffix = os.path.splitext(remainder)[0]
        tokens = [token for token in re.split(r"[._\-\s]+", suffix) if token]
        tokens = [
            token
            for token in tokens
            if token.upper() != AI_TAG and token.lower() not in SYNC_TAGS
        ]
        language = ""
        for token in reversed(tokens[-2:]):
            language = normalize_language_code(token)
            if language:
                break
        if not language:
            continue
        candidates.append((str(entry), language))

    if not candidates:
        return None, ""

    def rank(item: Tuple[str, str]):
        path, language = item
        if target and language == target:
            priority = 0
        elif source and language == source:
            priority = 1
        elif language == "en":
            priority = 2
        else:
            priority = 3
        return priority, path.lower()

    return min(candidates, key=rank)


def _normalize_stem(stem: str) -> str:
    """Case/punctuation-insensitive stem with leading zeros stripped from numbers.

    'Monk - S01E03' and 'Monk - S01E3' both normalize to 'monks1e3'.
    """
    compact = re.sub(r"[^0-9a-z]+", "", stem.lower())
    return re.sub(r"\d+", lambda m: str(int(m.group(0))), compact)


def resolve_input_path(path: Optional[str], verbose: bool = True) -> Optional[str]:
    """Return an existing file path for `path`.

    If `path` itself does not exist, look in the same folder for a media file
    whose name normalizes to the same thing (`Monk - S01E3.mp4` ->
    `Monk - S01E03.mp4`). Outputs are always named after the real file, never
    after a mistyped one.
    """
    if not path:
        return path

    expanded = os.path.expanduser(path)
    if os.path.exists(expanded):
        return expanded

    requested = Path(expanded)
    folder = requested.parent if str(requested.parent) else Path(".")
    if not folder.is_dir():
        if verbose:
            print(f"[WARN] Input not found: {path}")
        return path

    want = _normalize_stem(requested.stem)
    try:
        entries = list(folder.iterdir())
    except OSError:
        if verbose:
            print(f"[WARN] Input not found: {path}")
        return path

    candidates = [
        entry
        for entry in entries
        if entry.is_file()
        and entry.suffix.lower() in MEDIA_EXTENSIONS
        and _normalize_stem(entry.stem) == want
    ]
    if not candidates:
        if verbose:
            print(f"[WARN] Input not found: {path}")
        return path

    def sort_key(candidate: Path):
        return (
            candidate.suffix.lower() != requested.suffix.lower(),
            len(candidate.name),
            candidate.name.lower(),
        )

    chosen = sorted(candidates, key=sort_key)[0]
    if verbose:
        print(f"[INFO] Input not found: {path}")
        print(f"[INFO] Using existing file: {chosen}")
    return str(chosen)
