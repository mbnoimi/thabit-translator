# Thabit Translator

A CPU-only subtitle automation tool: download, extract, translate and transcribe
subtitles from any video file.

The name honours [Thābit ibn Qurra](https://en.wikipedia.org/wiki/Th%C4%81bit_ibn_Qurra)
(826–901), the Harranian polymath who translated and corrected Greek mathematical
and astronomical works into Arabic — a fitting namesake for a tool that carries
subtitles across languages.

It ships in **two** forms:

1. **CLI** — `core/`, the pipeline itself. Install it with
   [pipx](https://pipx.pypa.io/) from [PyPI](https://pypi.org/project/thabit-translator/),
   or run it straight from a checkout.
2. **Jellyfin 10.11+ plugin** — `jellyfin-plugin/`, a .NET assembly that runs that same
   pipeline as a subprocess. It works on the stock `jellyfin/jellyfin:latest` image (Docker or Podman): when
   the server has no system Python, the plugin downloads a pinned portable one itself.

All commands below run from the repository root (`git clone … && cd thabit-translator`).

## Contents

- [Features](#features)
- [Installation](#installation)
  - [CLI with pipx](#cli-with-pipx)
  - [Jellyfin plugin](#jellyfin-plugin)
  - [From source](#from-source)
- [Usage](#usage)
- [Configuration](#configuration)
- [Supported languages](#supported-languages)
- [Output files](#output-files)
- [Troubleshooting](#troubleshooting)
- [License](#license)
- [Support](#support)

## Features

- **Download** subtitles (OpenSubtitles, SubDL, SubSource) with file-hash / structured
  episode search and a relevance guard
- **Sync** non-hash downloads to the video with ffsubsync, tagging the result
  `.synced` or `.nosync` so its timing is obvious
- **Translate** subtitles between 16+ languages using Argos Translate
- **Extract** embedded subtitle tracks from video files (FFmpeg)
- **Transcribe** speech to text using Vosk (opt-in — it is hours of CPU)
- **Auto mode** — one command runs the whole chain (download → extract →
  translate → STT) on a single file or a whole folder
- **Jellyfin integration** — a subtitle provider in the per-item download menu, a
  scheduled task that fills in missing subtitles, a configuration page and
  `GET /ThabitTranslator/status`

Everything is CPU-only: the first run installs a CPU-only PyTorch build and the
subtitle-sync tooling (~1.6 GB total, once).

## Installation

### CLI with pipx

Requirements: Ubuntu/Debian-family Linux, `python3` (3.9+), `python3-venv`, `ffmpeg`.

```bash
pipx install thabit-translator

thabit-translator --help
```

Notes:

- The **first run** downloads the ML stack (Argos, Vosk, CPU-only torch,
  ffsubsync, ~1.6 GB) into a per-app virtual environment — this is the same
  bootstrap the source checkout and the Jellyfin plugin use, and it repairs
  itself on later runs.
- On first run the config is created at
  `~/.config/thabit/thabit_translator.conf` — add your provider API keys there
  (see [Configuration](#configuration)).
- `pipx` never touches your system Python; upgrade with
  `pipx upgrade thabit-translator`.

### Jellyfin plugin

Two ways to install a release:

**A. Through this project's plugin repository (recommended)** — in Jellyfin
(Dashboard → Plugins → Repositories → **+**), add the repository and install
from the catalog:

1. **Repository URL:** `https://raw.githubusercontent.com/mbnoimi/thabit-translator/main/manifest.json`
2. Dashboard → Plugins → **Catalog** → search **Thabit Translator** → **Install**
3. **Restart** Jellyfin (Installed → *Thabit Translator* → Restart)

This `manifest.json` is the plugin-repository catalog this project publishes: it
is committed to `main` automatically by the release workflow, points its
`sourceUrl` at the tagged GitHub release zip, and carries that zip's MD5 as
`checksum` — Jellyfin verifies both on install and on updates, so a version
bump only needs a `git tag v<version>` push.

**B. Manual copy** — unzip the release zip into the server's plugin directory and
restart:

```bash
mkdir -p  <config>/plugins/Jellyfin.Plugin.ThabitTranslator
unzip thabit-translator-plugin_<version>.zip -d <config>/plugins/Jellyfin.Plugin.ThabitTranslator
```

`<config>` is `/config` for the official container image,
`/var/lib/jellyfin/plugins` for the deb/rpm packages. Jellyfin discovers plugins
from *directories* containing the assembly — a loose `.zip` is not picked up.

The official container image (Docker or Podman) works as-is: install the plugin (A or B), restart,
and the pipeline supplies whatever the image lacks itself (see the table).

Runtime requirements for A and B:

| Requirement | Notes |
|---|---|
| Jellyfin ≥ 10.11 | `targetAbi 10.11.0.0` |
| Linux x86_64 or arm64 | the automatic Python bootstrap ships glibc builds for those two |
| Ubuntu/Debian-family `/etc/os-release` | the library's own system check insists on it |
| Writable plugin data folder | `library/`, `runtime/`, `.venv_thabit/`, `thabit_translator.conf`, `staging/`, `home/` live there |
| Network on plugin startup | the portable Python (~35 MB, once) and the ML stack (~1.6 GB, once) are downloaded once each |

No host packages to install. When the server has no `python3` — the official
image has none — the plugin downloads a pinned, SHA-256-verified portable CPython
into its data folder (`runtime/`) and uses that; set the interpreter path on the
config page instead if you prefer a system python (`python3 -m venv` must work —
Debian: install `python3-venv`). `ffmpeg`/`ffprobe` need no PATH setup either:
the official image keeps them only under `/usr/lib/jellyfin-ffmpeg/`, and the
pipeline finds them there automatically (works identically on Docker and Podman).

The DLL carries the whole Python library with it (extracted into the plugin data
folder on load), and the plugin automatically creates the venv and installs
everything else on startup. The **Prepare runtime** button remains available to
retry preparation manually.

### From source

```bash
git clone https://github.com/mbnoimi/thabit-translator.git
cd thabit-translator

python3 core/thabit_translator/__main__.py --help     # venv bootstraps itself on first run
# equivalently, from core/:
python3 -m thabit_translator --help
```

The shared venv lives at `.venv_thabit` in the repository root: every run
verifies it and installs whatever is missing, so a partial venv repairs itself
instead of crashing with `ModuleNotFoundError`. Delete `.venv_thabit` to rebuild
from scratch.

## Usage

Modes: `auto`, `translate`, `extract`, `download`, `stt` (or no argument for the
interactive menu). The examples below use the pipx-installed command; from a
checkout, replace `thabit-translator` with `python3 -m thabit_translator`
(run from `core/`).

| Mode | Purpose | Input |
|------|---------|-------|
| `auto` | Download → extract → translate → STT fallback | file **or folder** |
| `translate` | Convert an existing SRT to another language | `.srt` file |
| `extract` | List / extract embedded subtitle streams | single video |
| `download` | Fetch subtitles from providers | single video |
| `stt` | Generate subtitles from speech | single video |

Two flags work with every mode:

- `-y, --yes` answers every interactive question with **yes** — the STT
  confirmation and the provider candidate picker. An explicit `--stt no` is an
  instruction, not a question, so it still wins; use `--stt yes` when you want
  STT without the prompt in a script (this is what the Jellyfin plugin does).
- `--info` prints a read-only setup summary (version, Python, config path,
  languages, provider key presence, cached Vosk models, ffmpeg) and exits. It
  never starts the ML bootstrap or creates a config file, so it also works on a
  fresh machine. Example:

  ```text
  Thabit Translator - current setup
  ============================================================

  Runtime
  ------------------------------------------------------------
    Version               : 0.0.6.0
    Python                : 3.12.3 (/usr/bin/python3)
    Platform              : Ubuntu 24.04.1 LTS

  Configuration
  ------------------------------------------------------------
    Config file           : /home/you/.config/thabit/thabit_translator.conf
    Source language       : en
    Target language       : ar
    Verbose               : true

  Providers
  ------------------------------------------------------------
    OpenSubtitles         : key configured
    SubDL                 : key not configured
  ```

### Auto mode (recommended)

```bash
# Any video, or an existing subtitle file (subtitle in = just translate it)
thabit-translator auto "movie.mp4"
thabit-translator auto "movie.srt" -t fr

# Custom target language (default comes from config)
thabit-translator auto "movie.mp4" -t ar

# A folder - season, whole show, or a movies folder (recursive batch)
thabit-translator auto "/path/to/Show/Season 01"
thabit-translator auto "/path/to/Show"             # every season
thabit-translator auto "/path/to/Show" --force     # redo files that already have one
```

**Auto mode flow:**

1. Try downloading a subtitle in the target language (hash → query, all providers)
   — a non-hash download is aligned with ffsubsync and tagged `.synced`/`.nosync`
2. Try extracting embedded subtitles from the video
3. Try downloading an English subtitle as fallback → sync it if it was not a
   hash match → translate
4. Reuse an existing SRT beside the video (detect its language from the name) → translate
5. Use Vosk STT as last resort → translate

**Input resolution:** if the given path does not exist, the tool matches the real
file in the same folder and works with that instead (`Monk - S01E3.mp4` →
`Monk - S01E03.mp4`). Applies to all five modes.

**Output naming:** the subtitle name always mirrors the source file exactly —
`Monk - S01E03.mp4` produces `Monk - S01E03.ar.srt`, never a name derived from a
mistyped input path. Anything written by Argos or Vosk carries the **AI marker**
before the language code, so machine-made files are easy to spot and replace:
`Monk - S01E03.AI.ar.srt` (translated) or `Monk - S01E03.AI.en.srt` (Vosk
transcript). Downloaded and embedded subtitles keep the plain name.

**Downloaded subtitles and sync tags:** only an exact OpenSubtitles file-hash
match is guaranteed to share the video's timing; that one keeps the plain name
(`movie.ar.srt`) and is not re-synced. A title/query, SubDL or SubSource result is
release-approximate, so it is aligned with [ffsubsync](https://github.com/smacke/ffsubsync)
against the video:

- alignment verified → `movie.synced.ar.srt`
- ffsubsync unavailable or unable to verify → the original timing is kept and the
  file is named `movie.nosync.ar.srt`, with the reason in a warning

Both names are treated as finished subtitles, so a folder re-run skips them.
Translated output from a synced source is still `movie.AI.ar.srt`.

**Folder mode (batch):** every video in the folder is processed in sorted order
and each subtitle is written next to its video:

- Videos that already have a valid `<name>.<lang>.srt`, `<name>.AI.<lang>.srt`,
  `<name>.synced.<lang>.srt` or `<name>.nosync.<lang>.srt` are **skipped**, so an
  interrupted run can simply be re-run and continues where it stopped
- `--force` re-processes files that already have a subtitle
- Hidden files and files whose name contains `sample` are ignored
- One failing video never aborts the batch — it is reported in the summary
- Ends with a summary: `[AUTO] Folder done: 12 ok, 1 skipped, 0 failed`
- `extract`, `download` and `stt` remain single-file only

**Never blocks on input:** no provider call can stall a batch. When several
candidates match, `auto` takes option 1 instead of prompting — only the
`download` command asks you to pick, and only when stdin is a terminal. Add
`-y/--yes` to accept every question automatically.

**STT asks first:** when the providers have nothing (or are blocked), the file
has no embedded track, the English download failed and there is no reusable SRT
beside the video, `auto` stops before transcribing, because STT is by far the
slowest step:

```
Start STT? [y]es  [n]o/skip  [a]lways for this run:
```

`--stt ask` (default) prompts on a terminal, `--stt yes` never asks (the right
choice for a subprocess caller such as the Jellyfin plugin), `--stt no` never
runs STT, and `-y/--yes` answers the prompt with yes. With no terminal to ask and
no explicit `-y`/`--stt yes`, the video is skipped with a message instead of
hanging, and folder mode counts those as `STT-declined`:

```
[AUTO] Folder done: 12 ok, 3 skipped, 1 STT-declined, 0 failed
```

The same prompt appears in `stt` mode (there it is the only question), so a
scripted STT run should pass `-y` or run on a terminal.

**Existing subtitles are reused first:** before asking about STT, auto mode looks
for an SRT beside the video, reads its language from the filename
(`Episode.en.srt`, `Episode.AI.ar.srt`, `Episode.ara.srt`, …), and translates it
with Argos when it is not already the target language. That avoids transcribing
a video that already has usable subtitles.

**The Vosk transcript is kept:** `Episode.AI.en.srt` stays on disk after Argos
writes `Episode.AI.ar.srt`, so a later run can retranslate it instead of spending
minutes or hours on STT again. When the spoken language already is the target,
the transcript itself is the final output.

### Episode search is structured, not textual

`Monk - S01E12` is not a title any provider indexes. `auto` resolves the series
once (`query=Monk, type=episode` → `parent_imdb_id`, cached per show name, so a
124-video folder pays for one lookup) and asks for that exact season/episode;
when the API knows no such episode it widens to the whole season and lets the
name filter pick the release labelled `S01E12` — OpenSubtitles files some
episodes off by one (its S01E13 entry is the file released as `Monk.S01E12...`).
SubDL gets `type=tv` with `season_number`/`episode_number` instead of a
movie-name search, which is what its "can't find movie or tv" error was about.

**Wrong-title protection:** a result must really be your episode. Names are
parsed with **guessit** (what subliminal/bazarr use), so `S01E12`, `1x12`,
`Season 1 Episode 12` and scene releases all mean the same episode, and plain
movie names carry no code at all. A candidate is rejected when its own name
carries a different code, when the API's season/episode metadata says something
else and the name adds nothing, or when nothing identifies it and it did not
come from an exact file-hash match. Rejections are logged as `dropped N
result(s) for a different episode`, and a provider whose search comes back
empty is queried once instead of repeating the same search for every candidate
index.

### Provider limits and quota handling

**OpenSubtitles** allows ~20 downloads/day per account; when that runs out the
workflow falls back to Vosk STT for **every remaining video, folder mode
included** — correct but slow, so prefer one season per run. On HTTP 406
(`remaining: 0`) it is skipped until the response's `reset_time` (usually 23:59
UTC) and **re-enabled automatically**, so a batch crossing the reset keeps
working. Every mention names the cause — your *account's* limit, not "no
subtitles":

```
[WARN] OpenSubtitles: your account hit its daily download limit (20/day), reset Sun 02:59 +03
[AUTO] OpenSubtitles is over your account's daily download limit until Sun 02:59 +03 - it may already have this subtitle
[INFO] OpenSubtitles skipped: your account's daily download limit until Sun 02:59 +03 - trying: subdl, subsource
```

**SubDL**'s free plan allows 2,000 searches/day but only **50 downloads/day** (an
`api_key`-less link is capped at 300/day per IP instead), so a SubDL 429 is nearly
always that download quota. The tool names which, drops the provider for the run,
and picks it up again when the limit's window expires:

```
[WARN] SubDL: your account's daily download limit is spent (50 downloads/day on the free plan)
[INFO] subdl skipped: your account's daily download limit is spent (50 downloads/day on the free plan) - trying: subsource
```

A short `Retry-After` (≤30s) is waited out and retried once; expired windows are
re-checked; missing/rejected credentials are reported once as a setup problem; API
keys are masked in logged URLs; and each reason prints **once per run**. Only
OpenSubtitles does file-hash lookup, so SubDL and SubSource are asked **once** per
video (the old "retry by query" pass repeated the identical request).

### Other modes

```bash
# Translate: name the output; the AI marker is inserted before the language
thabit-translator translate input.srt output.ar.srt -s en -t ar   # -> output.AI.ar.srt
thabit-translator translate movie.srt french.srt -t fr            # -> french.AI.fr.srt

# Extract embedded subtitles (list first, then pick the stream index)
thabit-translator extract "movie.mp4" -l
thabit-translator extract "movie.mp4"          # first stream
thabit-translator extract "movie.mp4" -s 2     # specific stream
thabit-translator extract "movie.mp4" --src en # language hint for untagged streams

# Download from providers
thabit-translator download "movie.mp4" -t ar
thabit-translator download "movie.mp4" -t ar -q "Movie Title 2024"   # custom query
thabit-translator download "movie.mp4" -t ar -p opensubtitles         # one provider
thabit-translator download "movie.mp4" -t ar --select 0               # pick by index

# Speech to text
thabit-translator stt "movie.mp4" -s en
thabit-translator stt "movie.mp4" -s en -t fr
thabit-translator stt "movie.mp4" -s en -m vosk-model-en-us-0.22-lgraph -t ar --max-duration 5.0 --max-chars 60
```

- `download` searches by file hash first, then falls back to a filename query;
  `--no-hash` skips the hash lookup, `--no-auto` disables auto-pick (use with
  `--select N`)
- The Vosk model for STT is downloaded on first use (English is ~128 MB; other
  languages are typically ~30–140 MB) and cached in
  `~/.cache/thabit_translator/vosk_models/`

Running with **no arguments** opens an interactive prompt (`thabit>`): type the
same commands as above but without `thabit-translator`, `?` reprints the menu,
`q` quits.

## Configuration

Provider API keys and defaults live in one INI file. Lookup order:

1. `$THABIT_CONFIG` (explicit path — also what any `-c/--config` argument does)
2. `core/thabit_translator.conf` (source checkout, next to the package)
3. `~/.config/thabit/thabit_translator.conf`
4. `~/.thabit_translator.conf`

The first file that exists wins. If **none** exists (fresh pipx install), the
shipped template is copied to `~/.config/thabit/thabit_translator.conf` on first
run — that is the file to edit. Create it manually from
`core/thabit_translator/thabit_translator.conf.template` when working from
a checkout:

```ini
[opensubtitles]
api_key = YOUR_API_KEY
username = your_username
password = your_password
default_language = ar
user_agent = ThabitTranslator v1.0

[subdl]
api_key = YOUR_SUBDL_KEY

[subsource]
api_key = YOUR_SUBSOURCE_KEY

[settings]
default_source_lang = "en"
default_target_lang = "ar"
verbose = true
cache_dir = "~/.cache/thabit_translator"

[providers]
enabled = opensubtitles,subdl,subsource
```

`default_source_lang` and `default_target_lang` are used by `translate`,
`download`, `stt` and `auto` whenever the matching `-s/--src` or `-t/--tgt`
flag is omitted. `[opensubtitles] default_language` remains a fallback for the
target language when `default_target_lang` is not set.

Get API keys from:

- **OpenSubtitles**: https://www.opensubtitles.com/ (free account)
- **SubDL**: https://subdl.com/
- **SubSource**: https://subsource.net/

Without keys the pipeline falls back to embedded tracks (and STT in auto mode).

### Jellyfin plugin settings

Dashboard → Plugins → Thabit Translator, or directly
`http://localhost:8096/web/ConfigurationPage?name=Thabit%20Translator` (admin
session cookie or `X-Emby-Token` required — the page name is the plugin name,
*not* the C# namespace).

| Setting | Default | Notes |
|---|---|---|
| OpenSubtitles / SubDL / SubSource keys | empty | rendered into `thabit_translator.conf`; without them the pipeline falls back to embedded tracks |
| Source language | `en` | language the produced subtitle is in |
| Enabled providers | all three | |
| Automatic sweep target languages | `ar` | comma-separated fallback for libraries without their own "Download subtitles in these languages" setting; manual downloads choose the target in Jellyfin's dialog |
| STT policy | `ask` | `no` skips, `yes` runs Vosk, `ask` only asks when a terminal exists — a scheduled run never has one, so it skips (see `core/auto_mode.md`) |
| Auto task | enabled, max 0 (unlimited) | languages can be narrowed per library by that library's own "Download subtitles in these languages" |

Saving the settings regenerates `thabit_translator.conf` immediately; every run
re-writes it too, so a change never needs a restart. Status for debugging:

```sh
curl -H "X-Emby-Token: $TOKEN" http://localhost:8096/ThabitTranslator/status
 # {"Loaded":true,"DataFolder":…,"TargetLanguages":"ar","PythonPath":"python3",
 #  "PythonAvailable":true,"PythonDetail":"Python 3.13.5 at python3","VenvReady":true,
 #  "LibraryPath":…,"LibraryExtracted":true,"IsBusy":false,…}
```

## Supported languages

### Translation (Argos Translate)

| Code | Language | Code | Language |
|------|---------|------|---------|
| en | English | ar | Arabic |
| fr | French | de | German |
| es | Spanish | it | Italian |
| pt | Portuguese | ru | Russian |
| zh | Chinese | ja | Japanese |
| ko | Korean | tr | Turkish |
| nl | Dutch | pl | Polish |
| uk | Ukrainian | | |

### Speech recognition (Vosk)

| Code | Model | Size |
|------|-------|------|
| en, en_US, en_GB | vosk-model-en-us-0.22-lgraph | ~128MB |
| en_IN | vosk-model-small-en-in-0.4 | ~36MB |
| ar, ar_SA | vosk-model-ar-mgb2-0.4 | ~318MB |
| fr, fr_FR | vosk-model-small-fr-0.22 | ~41MB |
| de, de_DE | vosk-model-small-de-0.15 | ~45MB |
| es, es_ES | vosk-model-small-es-0.42 | ~39MB |
| ru, ru_RU | vosk-model-small-ru-0.22 | ~45MB |
| pt, pt_BR | vosk-model-small-pt-0.3 | ~31MB |
| tr, tr_TR | vosk-model-small-tr-0.3 | ~35MB |
| zh, zh_CN | vosk-model-small-cn-0.22 | ~42MB |
| ja, ja_JP | vosk-model-small-ja-0.22 | ~48MB |
| ko, ko_KR | vosk-model-small-ko-0.22 | ~82MB |
| it, it_IT | vosk-model-small-it-0.22 | ~48MB |
| nl, nl_NL | vosk-model-small-nl-0.22 | ~39MB |
| pl, pl_PL | vosk-model-small-pl-0.22 | ~50MB |
| uk, uk_UA | vosk-model-small-uk-v3-small | ~140MB |

## Output files

Subtitles are saved next to the input, with the base name matching the source
exactly (including zero padding):

```
movie.mp4    → movie.ar.srt          (downloaded Arabic subtitle, exact hash match)
movie.mp4    → movie.synced.ar.srt   (downloaded Arabic subtitle, ffsubsync-verified)
movie.mp4    → movie.nosync.ar.srt   (downloaded Arabic subtitle, sync unavailable)
video.mkv    → video.en.srt          (extracted English subtitle)
movie.mp4    → movie.AI.ar.srt       (Argos translation)
video.mkv    → video.AI.en.srt       (Vosk transcript)
subtitle.srt → subtitle.AI.fr.srt    (French translation)
```

## Troubleshooting

### CLI

| Symptom | Fix |
|---|---|
| `ModuleNotFoundError: No module named '...'` | the venv was skipped/incomplete — the bootstrap fixes it on the next run; if not, `rm -rf .venv_thabit` and rerun |
| Missing essential system tools | `sudo apt install ffmpeg mkvtoolnix` (mkvtoolnix recommended for MKV) |
| Download fails or returns empty file | the tool retries by query, walks several results, validates downloads, then falls back to embedded tracks or STT |
| Folder run slows to a crawl after ~20 files | OpenSubtitles' ~20/day account quota ran out; every remaining video falls back to STT (minutes–hours each). Stop (Ctrl+C) and re-run later — videos with a valid `<name>.<lang>.srt`, `<name>.AI.<lang>.srt`, `<name>.synced.<lang>.srt` or `<name>.nosync.<lang>.srt` are skipped, so the batch resumes |
| Downloaded subtitle ends in `.nosync.<lang>.srt` | ffsubsync was unavailable or could not verify the alignment, so the original timing was kept. Install/repair the venv (`rm -rf .venv_thabit` then rerun) if you expected sync; the file is still usable |
| STT is slow / first run slow | first run downloads the selected Vosk model (see the size table above, cached afterwards in `~/.cache/thabit_translator/vosk_models/`) or, on a fresh install, the ~1.6 GB ML stack |
| Extraction fails | install mkvtoolnix for better MKV support |
| PyPI install cannot reach the CPU torch index | the bootstrap falls back to PyPI automatically (larger download) |

### Jellyfin plugin

| Symptom | Cause / fix |
|---|---|
| Plugin installed but nothing runs, red banner "Python was not found" | press **Prepare runtime** on the config page — it downloads the portable Python automatically; or install `python3` + `python3-venv` / set the interpreter path. The status API's `PythonDetail` says what was tried |
| No system python and no network | the portable Python needs one download (~35 MB from GitHub) — for fully offline servers install `python3` + `python3-venv` and set the interpreter path |
| `ConfigurationPage` → 404 | wrong `name=`: use `Thabit Translator` (the page name), not the C# namespace |
| 401 on API calls | `Authorization: MediaBrowser Token="<token>", Client=…, DeviceId=…, Version=…` — a *bare* `Token=` header is rejected |
| "no API key configured" warnings | settings are empty; paste the keys on the config page |
| First run takes many minutes | normal: the venv bootstrap downloads ~1.6 GB once; use **Prepare runtime** to do it deliberately |
| `STT skipped (no terminal to ask …)` | expected: STT policy is `ask` and a subprocess has no TTY; set the policy to `yes` to transcribe anyway |

## License

Licensed under the GNU Lesser General Public License v3.0 only
(LGPL-3.0-only) — see [LICENSE](https://github.com/mbnoimi/thabit-translator/blob/main/LICENSE).
Copyright (C) 2024-2026 mbnoimi.

## Support

- GitHub: https://github.com/mbnoimi/thabit-translator
- PyPI: https://pypi.org/project/thabit-translator/
- Issues: https://github.com/mbnoimi/thabit-translator/issues
