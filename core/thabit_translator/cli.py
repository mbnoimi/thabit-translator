#!/usr/bin/env python3
"""
Thabit Translator - CLI (TUI)
"""
import argparse
import sys
import os
import shlex

from core.paths import (
    format_output_path,
    normalize_language_code,
    resolve_input_path,
)

class TermColors:
    RESET = "\033[0m"
    BOLD = "\033[1m"
    DIM = "\033[2m"
    ITALIC = "\033[3m"
    UNDERLINE = "\033[4m"
    GREEN = "\033[92m"
    YELLOW = "\033[93m"
    BLUE = "\033[94m"
    MAGENTA = "\033[95m"
    CYAN = "\033[96m"
    RED = "\033[91m"
    GRAY = "\033[90m"

def print_header():
    banner = f"""
{TermColors.CYAN}╔═══════════════════════════════════════════════════════════════╗
║      {TermColors.BOLD}Thabit Translator & Extractor{TermColors.RESET}{TermColors.CYAN}                     ║
║                 {TermColors.DIM}CPU-Optimized Edition{TermColors.RESET}{TermColors.CYAN}                      ║
╚═══════════════════════════════════════════════════════════════════════╝{TermColors.RESET}
"""
    print(banner)

def print_step(step_num, total, description, status=None):
    indent = "  "
    checkbox = f"{TermColors.BLUE}[{step_num}/{total}]{TermColors.RESET}"
    if status == "done":
        checkbox = f"{TermColors.GREEN}[✓]{TermColors.RESET}"
    elif status == "running":
        checkbox = f"{TermColors.YELLOW}[…]{TermColors.RESET}"
    elif status == "error":
        checkbox = f"{TermColors.RED}[✗]{TermColors.RESET}"
    
    if status == "running":
        print(f"{indent}{checkbox} {TermColors.YELLOW}{description}...{TermColors.RESET}")
    elif status:
        print(f"{indent}{checkbox} {description} {TermColors.DIM}({status}){TermColors.RESET}")
    else:
        print(f"{indent}{checkbox} {description}")

def print_path(path, label=None):
    if label:
        print(f"  {TermColors.GRAY}├─{TermColors.RESET} {label}: {TermColors.CYAN}{path}{TermColors.RESET}")
    else:
        print(f"  {TermColors.GRAY}├─{TermColors.RESET} {TermColors.CYAN}{path}{TermColors.RESET}")

def print_keyval(key, value, indent=2):
    print(f"{' '*indent}{TermColors.GRAY}{key}:{TermColors.RESET} {value}")

def print_success(message):
    print(f"{TermColors.GREEN}✓ {message}{TermColors.RESET}")

def print_error(message):
    print(f"{TermColors.RED}✗ {message}{TermColors.RESET}")

def print_warn(message):
    print(f"{TermColors.YELLOW}⚠ {message}{TermColors.RESET}")

def print_info(message):
    print(f"{TermColors.BLUE}ℹ {message}{TermColors.RESET}")

def print_sep():
    print(f"{TermColors.DIM}{'─' * 60}{TermColors.RESET}")

def route_translate(args):
    from core.config import load_config, default_source_language, default_target_language
    from core.translate import translate_srt
    config = load_config(args.config)
    src_lang = args.src or default_source_language(config)
    tgt_lang = args.tgt or default_target_language(config)
    args.input = resolve_input_path(args.input)
    output_path = format_output_path(args.input, tgt_lang, ai=True)
    print_step(1, 1, "Translating subtitles", "running")
    translate_srt(args.input, output_path, src_lang, tgt_lang)
    print_step(1, 1, "Translating subtitles", "done")
    print_path(output_path, "Output")

def route_extract(args):
    from core.config import load_config, default_source_language
    from core.extract import list_embedded_subs, extract_subtitles
    args.video = resolve_input_path(args.video)
    config = load_config(args.config)
    lang_hint = args.src or default_source_language(config)
    
    print_step(1, 1, "Extracting subtitles", "running")
    if args.list:
        print_info(f"Scanning: {args.video}")
        list_embedded_subs(args.video)
    else:
        result = extract_subtitles(args.video, args.stream, lang_hint)
        print_step(1, 1, "Extracting subtitles", "done")
        if result:
            print_path(result, "Extracted")
    print_keyval("Language hint", lang_hint)

def route_download(args):
    from providers import download_subtitle, download_subtitle_by_id
    from core.config import load_config, default_target_language
    from core.prompts import assume_yes
    from core.sync import sync_subtitle
    args.video = resolve_input_path(args.video)
    config = load_config(args.config)
    lang = args.tgt or default_target_language(config)
    provider_list = [args.provider.strip()] if args.provider else None
    
    print_step(1, 1, "Downloading subtitles", "running")
    print_keyval("Language", lang)
    if args.query:
        print_keyval("Query", args.query)
    if args.provider:
        print_keyval("Provider", args.provider)
    if args.subtitle_id:
        print_keyval("Subtitle ID", args.subtitle_id)
    print_keyval("ffsubsync", "enabled" if getattr(args, "ffsubsync", False) else "disabled")
    
    result = None
    info = None
    
    if args.subtitle_id and args.provider:
        # Download specific subtitle by ID
        from providers import download_subtitle_by_id
        result = download_subtitle_by_id(
            args.video,
            config,
            lang,
            args.provider,
            args.subtitle_id,
        )
    else:
        # Normal auto-selection flow
        info = download_subtitle(
            args.video,
            config,
            lang,
            args.query,
            not args.no_hash,
            provider_list,
            select_index=args.select,
            auto_select=args.auto_select,
            interactive=not assume_yes(),
            with_info=True,
        )
        result = info.path if info else None
    
    use_ffsubsync = getattr(args, "ffsubsync", False) or config["settings"].get("use_ffsubsync", False)
    if result and (info is None or not info.hash_match):
        result = sync_subtitle(
            args.video,
            result,
            lang,
            verbose=bool(config["settings"].get("verbose")),
            enabled=use_ffsubsync,
        ).path
    print_step(1, 1, "Downloading subtitles", "done" if result else "error")
    if result:
        print_path(result, "Downloaded")

def route_stt(args):
    from core.speech_to_text import generate_srt_from_speech
    from core.translate import translate_srt
    from core.config import load_config, default_source_language
    from core.prompts import confirm_stt
    args.video = resolve_input_path(args.video)
    config = load_config(args.config)
    lang = args.src or default_source_language(config)
    lang = lang.strip().strip('"').strip("'")

    output_srt = format_output_path(args.video, lang, ai=True)

    print_step(1, 2, "Speech-to-Text", "running")
    print_keyval("Input", args.video)
    print_keyval("Language", lang)
    if args.model:
        print_keyval("Model", args.model)
    if args.max_duration:
        print_keyval("Max duration", f"{args.max_duration}s")
    if args.max_chars:
        print_keyval("Max chars", str(args.max_chars))

    run, _ = confirm_stt(args.video, policy="ask", tag="STT")
    if not run:
        print_step(1, 2, "Speech-to-Text", "skipped")
        return

    success = generate_srt_from_speech(
        args.video, output_srt, lang=lang, model_name=args.model,
        max_duration_sec=args.max_duration, max_chars=args.max_chars,
        split_on_pause=args.split_pause, config=config
    )
    print_step(1, 2, "Speech-to-Text", "done" if success else "error")

    if success:
        print_path(output_srt, "Generated")

    if success and args.tgt:
        if normalize_language_code(args.tgt) == normalize_language_code(lang):
            # Already in the requested language; keep the Vosk output as the result.
            print_path(output_srt, "Output")
            return
        print_step(2, 2, f"Translating to {args.tgt}", "running")
        final_srt = format_output_path(args.video, args.tgt, ai=True)
        src_lang_clean = lang.split("_")[0].split("-")[0]
        translate_srt(output_srt, final_srt, src_lang_clean, args.tgt)
        print_step(2, 2, f"Translating to {args.tgt}", "done")
        print_path(final_srt, "Output")
    elif success:
        print_path(output_srt, "Output")

def route_auto(args):
    from core.auto_workflow import run_auto_mode
    from core.config import load_config
    args.input = resolve_input_path(args.input)
    config = load_config(args.config)

    print_step(1, 4, "Auto mode", "running")
    print_keyval("Input", args.input)
    if args.tgt:
        print_keyval("Target", args.tgt)
    if args.src:
        print_keyval("Source", args.src)
    if args.provider:
        print_keyval("Provider", args.provider)
    if args.subtitle_id:
        print_keyval("Subtitle ID", args.subtitle_id)
    print_keyval("ffsubsync", "enabled" if getattr(args, "ffsubsync", False) else "disabled")

    result = run_auto_mode(
        args.input,
        config_path=args.config,
        target_lang=args.tgt,
        source_lang=args.src,
        verbose=bool(config["settings"].get("verbose", False)),
        force=getattr(args, "force", False),
        stt=getattr(args, "stt", "ask"),
        use_ffsubsync=getattr(args, "ffsubsync", False) or config["settings"].get("use_ffsubsync", False),
        provider=args.provider,
        subtitle_id=args.subtitle_id,
    )

    if result:
        print_step(1, 4, "Auto mode", "done")
        print_path(result, "Output")
    else:
        print_step(1, 4, "Auto mode", "error")
        print_error("No subtitle produced")

def route_search(args):
    from providers import search_subtitles
    from core.config import load_config, default_target_language
    import json
    
    args.video = resolve_input_path(args.video)
    config = load_config(args.config)
    lang = args.tgt or default_target_language(config)
    provider_list = [args.provider.strip()] if args.provider else None
    
    print_step(1, 1, "Searching subtitles", "running")
    print_keyval("Video", args.video)
    print_keyval("Language", lang)
    if args.query:
        print_keyval("Query", args.query)
    if args.provider:
        print_keyval("Provider", args.provider)
    if args.no_hash:
        print_keyval("Hash lookup", "disabled")
    
    results = search_subtitles(
        args.video,
        config,
        lang,
        args.query,
        not args.no_hash,
        provider_list,
    )
    
    print_step(1, 1, "Searching subtitles", "done")
    
    if not results:
        print_info("No subtitles found")
        return
    
    if args.json:
        output = []
        for r in results:
            output.append({
                "provider": r.provider,
                "subtitle_id": r.subtitle_id,
                "language": r.language,
                "release": r.release,
                "rating": r.rating,
                "downloads": r.download_count,
                "fps": r.fps,
                "hearing_impaired": r.hearing_impaired,
                "trusted": r.from_trusted,
                "machine_translated": r.machine_translated,
                "upload_date": r.upload_date,
            })
        print(json.dumps(output, indent=2))
    else:
        print(f"\nFound {len(results)} subtitle(s):")
        for i, r in enumerate(results):
            provider_name = r.provider.capitalize()
            if r.provider == "opensubtitles":
                provider_name = "OpenSubtitles"
            elif r.provider == "subdl":
                provider_name = "SubDL"
            elif r.provider == "subsource":
                provider_name = "SubSource"
            
            tags = []
            if r.hearing_impaired:
                tags.append("[HI]")
            if r.machine_translated:
                tags.append("[MT]")
            if r.from_trusted:
                tags.append("[Trusted]")
            tag_str = " ".join(tags)
            
            print(f"  {i+1}. [{provider_name}] {r.release}")
            print(f"     ID: {r.subtitle_id}")
            if r.rating > 0:
                print(f"     ★ {r.rating:F1} | ↓ {r.download_count} | {r.fps} FPS {tag_str}")
            else:
                print(f"     ↓ {r.download_count} | {r.fps} FPS {tag_str}")
        
        print(f"\nUse --provider and --subtitle-id with 'download' or 'auto' to select one.")

def print_help_menu():
    print(f"""
{TermColors.BOLD}USAGE:{TermColors.RESET}
  {TermColors.CYAN}thabit-translator{TermColors.RESET} <command> [options]

{TermColors.BOLD}COMMANDS:{TermColors.RESET}
  {TermColors.GREEN}translate{TermColors.RESET}     Translate existing SRT files
  {TermColors.GREEN}extract{TermColors.RESET}     Extract embedded subtitles from video
  {TermColors.GREEN}download{TermColors.RESET}   Download subtitles from providers
  {TermColors.GREEN}stt{TermColors.RESET}        Speech-to-text (generate SRT from audio)
  {TermColors.GREEN}auto{TermColors.RESET}        Full automated workflow
  {TermColors.GREEN}search{TermColors.RESET}      Search for available subtitles without downloading

{TermColors.BOLD}EXAMPLES:{TermColors.RESET}
  {TermColors.YELLOW}# Translate subtitles{TermColors.RESET}
  {TermColors.GRAY}translate input.srt output.srt -t ar{TermColors.RESET}

  {TermColors.YELLOW}# Extract embedded subtitles{TermColors.RESET}
  {TermColors.GRAY}extract movie.mp4 -l{TermColors.RESET}

  {TermColors.YELLOW}# Download subtitles{TermColors.RESET}
  {TermColors.GRAY}download movie.mp4 -t ar -q "Movie Title"{TermColors.RESET}

  {TermColors.YELLOW}# Full auto mode (recommended){TermColors.RESET}
  {TermColors.GRAY}auto movie.mp4 -t ar{TermColors.RESET}

  {TermColors.YELLOW}# Search for available subtitles{TermColors.RESET}
  {TermColors.GRAY}search movie.mp4 -t ar{TermColors.RESET}

{TermColors.BOLD}OPTIONS:{TermColors.RESET}
  {TermColors.CYAN}-y, --yes{TermColors.RESET}   Answer yes to every question (STT and provider prompts)
  {TermColors.CYAN}--info{TermColors.RESET}      Show the current installation summary and exit
  {TermColors.CYAN}?{TermColors.RESET}           Show this help menu
  {TermColors.CYAN}q, quit{TermColors.RESET}      Exit the application

{TermColors.BOLD}GET HELP:{TermColors.RESET}
  {TermColors.CYAN}translate -h{TermColors.RESET}
  {TermColors.CYAN}extract -h{TermColors.RESET}
  {TermColors.CYAN}download -h{TermColors.RESET}
  {TermColors.CYAN}stt -h{TermColors.RESET}
  {TermColors.CYAN}auto -h{TermColors.RESET}
  {TermColors.CYAN}search -h{TermColors.RESET}
""")


def get_input_loop(parser):
    while True:
        try:
            user_input = input(f"\n{TermColors.CYAN}thabit>{TermColors.RESET} ").strip()
        except EOFError:
            print()
            break

        if not user_input:
            continue

        if user_input.lower() in ("q", "quit", "exit"):
            print(f"{TermColors.GRAY}Goodbye!{TermColors.RESET}")
            break

        if user_input == "?":
            print_header()
            print_sep()
            print_help_menu()
            print_sep()
            continue

        cmd_parts = shlex.split(user_input)
        sys.argv = ["thabit-translator"] + cmd_parts
        try:
            args = parser.parse_args()
        except SystemExit:
            continue

        _apply_yes(args)

        if getattr(args, "info", False):
            from core.info import print_info
            print_info()
            continue

        if args.mode == "translate":
            route_translate(args)
        elif args.mode == "extract":
            route_extract(args)
        elif args.mode == "download":
            route_download(args)
        elif args.mode == "stt":
            route_stt(args)
        elif args.mode == "auto":
            route_auto(args)


def _add_yes_flag(parser):
    """Add -y/--yes to a parser or subparser with a non-conflicting dest."""
    parser.add_argument(
        "-y", "--yes",
        dest="assume_yes_sub",
        action="store_true",
        help="Answer yes to every question (STT and provider prompts)",
    )


def _apply_yes(args):
    """Propagate -y/--yes, whether it appeared before or after the command."""
    from core.prompts import set_assume_yes
    set_assume_yes(
        bool(getattr(args, "assume_yes", False))
        or bool(getattr(args, "assume_yes_sub", False))
    )


def build_parser():
    parser = argparse.ArgumentParser(
        description="Thabit Translator & Extractor (CPU-Only)",
        add_help=True,
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    parser.add_argument(
        "-y", "--yes",
        dest="assume_yes",
        action="store_true",
        help="Answer yes to every question (STT and provider prompts)",
    )
    parser.add_argument(
        "--info",
        action="store_true",
        help="Show the current installation summary (version, languages, config, caches) and exit",
    )
    subparsers = parser.add_subparsers(dest="mode", required=False)

    p_translate = subparsers.add_parser("translate", help="Translate an existing SRT file")
    _add_yes_flag(p_translate)
    p_translate.add_argument("input", help="Input SRT file path")
    p_translate.add_argument("output", help="Output SRT file path")
    p_translate.add_argument("-s", "--src", default=None, help="Source language code (default: from config)")
    p_translate.add_argument("-t", "--tgt", default=None, help="Target language code (default: from config)")
    p_translate.add_argument("-c", "--config", default=None, help="Config file path")

    p_extract = subparsers.add_parser("extract", help="List or extract embedded subtitles from video")
    _add_yes_flag(p_extract)
    p_extract.add_argument("video", help="Video file path")
    p_extract.add_argument("-l", "--list", action="store_true", help="List embedded subtitle streams")
    p_extract.add_argument("-s", "--stream", type=int, default=None, help="Stream index to extract (0-based)")
    p_extract.add_argument("--src", default=None, help="Source language hint for extraction")
    p_extract.add_argument("-c", "--config", default=None, help="Config file path")

    p_download = subparsers.add_parser("download", help="Download subtitles from online providers")
    _add_yes_flag(p_download)
    p_download.add_argument("video", help="Video file path")
    p_download.add_argument("-t", "--tgt", default=None, help="Target language for download (falls back to config)")
    p_download.add_argument("-q", "--query", default=None, help="Search query for providers")
    p_download.add_argument("--no-hash", action="store_true", help="Skip file hash lookup")
    p_download.add_argument("-p", "--provider", default=None, help="Provider: opensubtitles, subdl, subsource")
    p_download.add_argument("--select", type=int, default=None, help="Select subtitle by index (0-based)")
    p_download.add_argument("--auto", dest="auto_select", action="store_true", default=True, help="Auto-select best subtitle (default)")
    p_download.add_argument("--no-auto", dest="auto_select", action="store_false", help="Disable auto-selection")
    p_download.add_argument("--ffsubsync", action="store_true", default=False, help="Enable ffsubsync alignment for non-hash downloads (default: off)")
    p_download.add_argument("-c", "--config", default=None, help="Config file path")

    p_stt = subparsers.add_parser("stt", help="Generate subtitles from video speech (AI STT)")
    _add_yes_flag(p_stt)
    p_stt.add_argument("video", help="Video file path")
    p_stt.add_argument("-s", "--src", default=None, help="Source language for STT (default: from config)")
    p_stt.add_argument("-m", "--model", default=None, help="Specific Vosk model name")
    p_stt.add_argument("-t", "--tgt", default=None, help="Target language for post-STT translation")
    p_stt.add_argument("--max-duration", type=float, default=7.0, help="Max subtitle duration in seconds (default: 7.0)")
    p_stt.add_argument("--max-chars", type=int, default=80, help="Max characters per subtitle line (default: 80)")
    p_stt.add_argument("--split-pause", type=float, default=0.8, help="Pause threshold in seconds to split subtitles (default: 0.8)")
    p_stt.add_argument("-c", "--config", default=None, help="Config file path")

    p_auto = subparsers.add_parser("auto", help="Auto mode: full workflow (video/subtitle/folder -> download/extract/translate/STT)")
    _add_yes_flag(p_auto)
    p_auto.add_argument("input", help="Input video file, subtitle file, or folder (folders are processed recursively)")
    p_auto.add_argument("-t", "--tgt", default=None, help="Target language (default: from config)")
    p_auto.add_argument("-s", "--src", default=None, help="Source language hint (default: from config)")
    p_auto.add_argument("-c", "--config", default=None, help="Config file path")
    p_auto.add_argument("--force", action="store_true", help="Folder mode: re-process files that already have a valid subtitle")
    p_auto.add_argument("--stt", choices=["ask", "yes", "no"], default="ask",
                        help="When nothing can produce a subtitle (providers blocked/empty, no embedded track): "
                             "ask (default, prompts on a terminal), yes (run STT), no (skip the video)")
    p_auto.add_argument("--ffsubsync", action="store_true", default=False, help="Enable ffsubsync alignment for non-hash downloads (default: off)")
    p_auto.add_argument("--provider", default=None, help="Specific provider: opensubtitles, subdl, subsource (default: auto)")
    p_auto.add_argument("--subtitle-id", default=None, help="Provider-specific subtitle ID to download (default: auto-select)")

    p_search = subparsers.add_parser("search", help="Search for available subtitles from providers without downloading")
    _add_yes_flag(p_search)
    p_search.add_argument("video", help="Video file path")
    p_search.add_argument("-t", "--tgt", default=None, help="Target language (default: from config)")
    p_search.add_argument("-q", "--query", default=None, help="Search query (default: from filename)")
    p_search.add_argument("--no-hash", action="store_true", help="Skip file hash lookup")
    p_search.add_argument("-p", "--provider", default=None, help="Provider: opensubtitles, subdl, subsource (default: all enabled)")
    p_search.add_argument("-c", "--config", default=None, help="Config file path")
    p_search.add_argument("--json", action="store_true", help="Output results as JSON")

    return parser


def main(show_header=True):
    # First run: materialise ~/.config/thabit/thabit_translator.conf from the
    # shipped template so there is always a file to put settings into, even when
    # the first command is --help or the no-argument menu. Skipped when the
    # caller passes -c/--config or sets THABIT_CONFIG (the Jellyfin plugin).
    from core.config import ensure_user_config

    # app.main() already printed the banner before it bootstrapped the venv,
    # so its normal path passes show_header=False to avoid a duplicate.
    if show_header:
        print_header()
        print_sep()

    ensure_user_config()

    if len(sys.argv) == 1:
        print_help_menu()
        print_sep()
        parser = build_parser()
        get_input_loop(parser)
        return

    parser = build_parser()
    args = parser.parse_args()
    _apply_yes(args)

    if getattr(args, "info", False):
        from core.info import print_info
        print_info()
        return

    if args.mode == "translate":
        route_translate(args)
    elif args.mode == "extract":
        route_extract(args)
    elif args.mode == "download":
        route_download(args)
    elif args.mode == "stt":
        route_stt(args)
    elif args.mode == "auto":
        route_auto(args)
    elif args.mode == "search":
        route_search(args)

    print_sep()


if __name__ == "__main__":
    main()