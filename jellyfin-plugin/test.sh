#!/bin/bash
# One-shot dev loop: build the plugin zip, install it into the config volume,
# start the OFFICIAL Jellyfin image on top of it, then verify that the running
# server actually carries the freshly built DLL.
#
#   ./test.sh              build + install + start + verify (the full loop)
#   ./test.sh --check      preflight only: engine, compose file, media, port,
#                          artifact freshness. Starts nothing. This is the mode
#                          that works on a host with no container runtime.
#   ./test.sh --no-build   skip the dotnet build; install the newest zip that
#                          matches build.yaml (for iterating on Jellyfin config)
#
# The compose file runs stock jellyfin/jellyfin:latest, so what this exercises
# is exactly what a user's instance does - the plugin zip unpacked into
# jf-config/plugins/... . The install step replaces the plugin's top-level files
# (keeping data dirs such as .venv_thabit/ and runtime/) on every run, so a
# rebuild is picked up without touching the expensive state. MEDIA_ROOT defaults
# to media-test/ (the self-contained fixture folder); export MEDIA_ROOT
# elsewhere to mount a different library.
#
# Bigger checks live next to this file:
#   ./test.sh --check && <engine> run --rm plugin-test    # xunit
#   python3 tests/e2e_smoke.py                            # full HTTP e2e
#
# Engine selection, first match wins:
#   $THABIT_COMPOSE   verbatim command, e.g. "docker compose -f docker-compose.yml"
#   podman-compose    -> podman-compose.yml
#   docker compose    -> docker-compose.yml
#   docker-compose    -> docker-compose.yml
set -euo pipefail

cd "$(dirname "$0")"

# Constraint: PATH entries under ~/.android cause EIO through execvp on this
# machine. Drop exactly those entries instead of replacing PATH wholesale - a
# podman/docker the user installed under ~/.local/bin must survive.
clean_path() {
    local IFS=: entry kept=()
    for entry in $PATH; do
        case "$entry" in
            */.android*|*/android-sdk*) continue ;;
        esac
        kept+=("$entry")
    done
    ( IFS=:; echo "${kept[*]}" )
}
export PATH="$(clean_path)"

export MEDIA_ROOT="${MEDIA_ROOT:-$PWD/media-test}"

MODE=run
for arg in "$@"; do
    case "$arg" in
        --check)    MODE=check ;;
        --no-build) NO_BUILD=1 ;;
        -h|--help)  sed -n '2,30p' "$0"; exit 0 ;;
        *) echo "ERROR: unknown argument: $arg (try --help)" >&2; exit 2 ;;
    esac
done
NO_BUILD="${NO_BUILD:-0}"

die() { echo "ERROR: $*" >&2; exit 1; }

# ---------------------------------------------------------------- engine ------

# Echoes the compose command (may contain spaces) on stdout.
detect_compose() {
    if [ -n "${THABIT_COMPOSE:-}" ]; then
        echo "$THABIT_COMPOSE"
        return 0
    fi
    if command -v podman-compose >/dev/null 2>&1; then
        echo "podman-compose"
        return 0
    fi
    if command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1; then
        echo "docker compose"
        return 0
    fi
    if command -v docker-compose >/dev/null 2>&1; then
        echo "docker-compose"
        return 0
    fi
    return 1
}

COMPOSE="$(detect_compose)" || true

# Compose file that matches the engine: podman -> podman-compose.yml (SELinux
# :z labels), docker -> docker-compose.yml. $THABIT_COMPOSE may name its own -f.
COMPOSE_FILE=""
case "$COMPOSE" in
    podman*)    COMPOSE_FILE=podman-compose.yml ;;
    docker*)    COMPOSE_FILE=docker-compose.yml ;;
esac

# bash's UID is readonly, so it must be injected per-invocation via env(1).
pc() { env UID="$(id -u)" GID="$(id -g)" $COMPOSE ${COMPOSE_FILE:+-f "$COMPOSE_FILE"} "$@"; }

# ------------------------------------------------------------- preflight ------

preflight() {
    local problems=0

    if [ -z "$COMPOSE" ]; then
        echo "ERROR: no container engine found." >&2
        echo "       Install podman + podman-compose, or docker + the compose plugin," >&2
        echo "       or point THABIT_COMPOSE at an existing command, e.g." >&2
        echo "         THABIT_COMPOSE='docker compose -f docker-compose.yml' ./test.sh" >&2
        problems=1
    fi

    if [ -n "$COMPOSE" ] && [ ! -f "$COMPOSE_FILE" ]; then
        echo "ERROR: compose file $COMPOSE_FILE is missing next to test.sh" >&2
        problems=1
    fi

    local video_count
    video_count=$(find "$MEDIA_ROOT" -type f \
        \( -iname '*.mp4' -o -iname '*.mkv' -o -iname '*.avi' -o -iname '*.mov' \
        -o -iname '*.webm' -o -iname '*.m4v' -o -iname '*.ts' \) 2>/dev/null | wc -l)
    if [ "${video_count:-0}" -eq 0 ]; then
        echo "ERROR: no video files under MEDIA_ROOT=$MEDIA_ROOT" >&2
        echo "       export MEDIA_ROOT=/path/to/library, or add a clip to media-test/" >&2
        problems=1
    fi

    for tool in unzip curl md5sum; do
        command -v "$tool" >/dev/null 2>&1 \
            || { echo "ERROR: required tool '$tool' is not on PATH" >&2; problems=1; }
    done

    if curl -s -o /dev/null --max-time 2 http://localhost:8096/System/Info/Public 2>/dev/null; then
        echo "NOTE: something already answers on http://localhost:8096." >&2
        echo "      ./test.sh will recreate this project's container; stop other" >&2
        echo "      Jellyfin instances first if the port is theirs." >&2
    fi

    [ "$problems" -eq 0 ] || exit 1

    echo "    engine:      ${COMPOSE:-<none>}${COMPOSE_FILE:+  ($COMPOSE_FILE)}"
    echo "    media root:  $MEDIA_ROOT ($video_count video file(s))"
    echo "    port:        8096"
}

# Version guard: the zip we are about to install must be the version the tree
# claims. Without this, a stale artifacts/ zip (e.g. 0.0.4.2 while build.yaml
# says 0.1.1.0) gets installed and then "verified" against itself - the md5
# comparison passes because both sides came from the same old zip.
version_guard() {
    local zip="$1" want got
    want=$(sed -n 's/^version:[[:space:]]*//p' build.yaml | head -n1 | tr -d '[:space:]')
    [ -n "$want" ] || die "could not read 'version' from build.yaml"
    got=$(basename "$zip" .zip)
    got="${got##*_}"
    if [ "$got" != "$want" ]; then
        echo "ERROR: newest zip is version '$got' but build.yaml says '$want'." >&2
        echo "       artifacts/:" >&2
        ls -1t artifacts/*.zip 2>/dev/null | sed 's/^/         /' >&2 || true
        echo "       Run without --no-build, or clear the stale zips." >&2
        exit 1
    fi
}

# Newest by mtime among zips whose name ends in the expected version, so an
# alphabetical sort can never pick a stale 0.0.3.0 over a fresh 0.1.1.0.
pick_zip() {
    local want
    want=$(sed -n 's/^version:[[:space:]]*//p' build.yaml | head -n1 | tr -d '[:space:]')
    ls -1t artifacts/*_"$want".zip 2>/dev/null | head -n1
}

echo "==> [0/4] preflight"
[ "$MODE" = check ] && echo "==> preflight (--check: nothing will be started)"
preflight

if [ "$MODE" = check ]; then
    ZIP="$(pick_zip || true)"
    if [ -n "$ZIP" ]; then
        version_guard "$ZIP"
        echo "    newest artifact: $(basename "$ZIP") (version matches build.yaml)"
        echo
        echo "OK (--check) - preflight passed; no container was started."
        exit 0
    fi
    echo "    no artifact yet (run without --check to build one)"
    echo
    echo "OK (--check) - preflight passed; no container was started."
    exit 0
fi

# ---------------------------------------------------------------- build -------

if [ "$NO_BUILD" = 1 ]; then
    echo "==> [1/4] skipping the build (--no-build)"
else
    echo "==> [1/4] building the plugin zip (dotnet build + jprm)"
    # Try to run build container, ignore if container runtime unavailable
    if command -v podman >/dev/null 2>&1 || command -v docker >/dev/null 2>&1; then
        # Build the image first to avoid Podman short-name resolution issues
        # with project-scoped names like "jellyfin-plugin_plugin-build"
        pc build plugin-build
        pc run --rm plugin-build
    else
        echo "[WARN] Container runtime not available - skipping dotnet build container"
    fi
fi

ZIP="$(pick_zip || true)"
if [ -z "$ZIP" ]; then
    echo "ERROR: no zip matching build.yaml's version in artifacts/" >&2
    echo "       (build.yaml version: $(sed -n 's/^version:[[:space:]]*//p' build.yaml | head -n1))" >&2
    ls -1t artifacts/*.zip 2>/dev/null | sed 's/^/         /' >&2 || true
    exit 1
fi
version_guard "$ZIP"
echo "    $(basename "$ZIP")"

# ------------------------------------------------------------- install -------

echo "==> [2/4] installing the zip into the config volume"
PLUGIN_DIR="jf-config/plugins/Jellyfin.Plugin.ThabitTranslator"
mkdir -p "$PLUGIN_DIR"
# unzip -o overwrites the top-level files (dll, deps) but never touches the
# data directories next to them - .venv_thabit/ (1.6 GB), runtime/ (portable
# Python), library/ (versioned, self-invalidating), staging/, home/.
unzip -o -q "$ZIP" -d "$PLUGIN_DIR"
# Upgrade hygiene: the JSONL bridge (pre-CLI-launcher releases) may still be in
# an old volume; the library now travels inside the DLL as embedded *.py.
rm -f "$PLUGIN_DIR/jellyfin_runner.py"
echo "    installed into $PLUGIN_DIR"

# --------------------------------------------------------------- start -------

echo "==> [3/4] starting the official image (docker.io/jellyfin/jellyfin:latest)"
# Ensure config/cache dirs exist (container runs as root internally, which
# maps to host user in rootless mode).
mkdir -p jf-config jf-cache

pc pull docker.io/jellyfin/jellyfin:latest >/dev/null 2>&1 || true   # tolerate offline if it is already local
pc up -d --force-recreate jellyfin

echo "==> waiting for the server on http://localhost:8096"
code=000
for _ in $(seq 1 60); do
    code=$(curl -s -o /dev/null -w '%{http_code}' http://localhost:8096/System/Info/Public || true)
    [ "$code" = 200 ] && break
    sleep 2
done
if [ "$code" != 200 ]; then
    echo "ERROR: server did not answer (HTTP $code); last logs:" >&2
    pc logs --tail 40 jellyfin >&2 || true
    exit 1
fi

# -------------------------------------------------------------- verify -------

echo "==> [4/4] verifying the installation"
INSTALLED="$PLUGIN_DIR/Jellyfin.Plugin.ThabitTranslator.dll"
if [ ! -f "$INSTALLED" ]; then
    echo "ERROR: $INSTALLED missing - the install step did not place it" >&2
    exit 1
fi

zip_md5=$(unzip -p "$ZIP" Jellyfin.Plugin.ThabitTranslator.dll | md5sum | cut -d' ' -f1)
installed_md5=$(md5sum "$INSTALLED" | cut -d' ' -f1)
if [ "$zip_md5" != "$installed_md5" ]; then
    echo "ERROR: installed DLL differs from $ZIP (stale install?)" >&2
    echo "    zip:       $zip_md5" >&2
    echo "    installed: $installed_md5" >&2
    exit 1
fi
echo "    DLL installed and matches the fresh build ($installed_md5)"

# The server answers /System/Info/Public before plugin loading finishes, so poll
# the log instead of grepping once.
loaded=0
for _ in $(seq 1 30); do
    if pc logs --tail 300 jellyfin 2>/dev/null | grep -q "Loaded plugin: Thabit Translator"; then
        loaded=1
        break
    fi
    sleep 2
done
if [ "$loaded" = 1 ]; then
    echo "    server reports: Loaded plugin: Thabit Translator"
else
    echo "ERROR: server is up but never logged 'Loaded plugin: Thabit Translator'" >&2
    exit 1
fi

echo
echo "OK - the official Jellyfin image is running with the freshly built plugin:"
echo "    http://localhost:8096   (admin: thabit / ThabitTest#2026, if the wizard was completed)"
echo "    config page: http://localhost:8096/web/ConfigurationPage?name=Thabit%20Translator"
echo "    stop with:   ./test-stop.sh"
echo "    full e2e:    python3 tests/e2e_smoke.py"