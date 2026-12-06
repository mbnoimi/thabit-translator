#!/bin/bash
# Shut the test instance down safely: graceful SIGTERM with enough grace time
# for Jellyfin to flush its database and finish writing, then confirm the
# container really reached `exited`.
#
#   ./test-stop.sh           stop the test instance
#   ./test-stop.sh --check   report what would be stopped; changes nothing
#
# Nothing is deleted: jf-config/, jf-cache/ and media-test/ are bind mounts and
# keep all state (library DB, accounts, the installed plugin, produced .srt
# files). A stop in the middle of a subtitle job can at worst leave a stale
# staging folder under jf-config/ - the pipeline never writes into the media
# folder itself, and the next run rebuilds staging from scratch.
#
# Bring it back with:   ./test.sh            (rebuild + recreate, the full loop)
# or quickly with:      <engine> start jellyfin
#
# Engine detection is identical to test.sh (keep the two in lockstep):
#   $THABIT_COMPOSE, podman-compose, docker compose, docker-compose.
#
# The jellyfin service runs as root (UID 0) inside the container. In rootless
# Podman/Docker this maps to the host user via user namespace, so the bind-
# mounted jf-config/ and jf-cache/ are writable without explicit chown.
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

MODE=run
for arg in "$@"; do
    case "$arg" in
        --check)   MODE=check ;;
        -h|--help) sed -n '2,22p' "$0"; exit 0 ;;
        *) echo "ERROR: unknown argument: $arg (try --help)" >&2; exit 2 ;;
    esac
done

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

# The container engine itself (podman or docker), used for inspect. Empty when
# only a compose wrapper exists.
detect_engine() {
    case "$COMPOSE" in
        podman*)    command -v podman >/dev/null 2>&1 && echo podman ;;
        docker*)    command -v docker >/dev/null 2>&1 && echo docker ;;
    esac
}
ENGINE="$(detect_engine || true)"

# Compose file that matches the engine (see test.sh).
COMPOSE_FILE=""
case "$COMPOSE" in
    podman*)    COMPOSE_FILE=podman-compose.yml ;;
    docker*)    COMPOSE_FILE=docker-compose.yml ;;
esac

pc() { env UID="$(id -u)" GID="$(id -g)" $COMPOSE ${COMPOSE_FILE:+-f "$COMPOSE_FILE"} "$@"; }

# No engine at all is not an error for a stop script: exit 0 so it can never
# fail a session that simply has nothing running here.
if [ -z "$COMPOSE" ]; then
    echo "No container runtime found (podman/docker). If Jellyfin runs some other"
    echo "way on this host, stop it yourself; nothing was touched."
    exit 0
fi

if [ "$MODE" = check ]; then
    echo "    engine:      $COMPOSE${COMPOSE_FILE:+  ($COMPOSE_FILE)}"
    cid=$(pc ps -aq jellyfin 2>/dev/null | head -n1 || true)
    if [ -z "$cid" ]; then
        echo "    container:   none (nothing to stop)"
    else
        state=$("$ENGINE" inspect -f '{{.State.Status}}' "$cid" 2>/dev/null || echo unknown)
        echo "    container:   $cid (state: $state)"
    fi
    echo
    echo "OK (--check) - nothing was stopped."
    exit 0
fi

cid=$(pc ps -aq jellyfin 2>/dev/null | head -n1 || true)
if [ -z "$cid" ]; then
    # Fall back to a name probe so a container started by an older run (or by
    # hand) is still found.
    cid=$("$ENGINE" ps -q --filter name=jellyfin 2>/dev/null | head -n1 || true)
fi
if [ -z "$cid" ]; then
    echo "Nothing to stop: this compose project has no Jellyfin container."
    exit 0
fi

state=$("$ENGINE" inspect -f '{{.State.Status}}' "$cid")
if [ "$state" != "running" ]; then
    echo "Already stopped: container state is '$state'."
    exit 0
fi

echo "==> stopping Jellyfin (SIGTERM, 30s grace to flush the database)"
if ! pc stop -t 30 jellyfin; then
    echo "ERROR: $COMPOSE stop failed" >&2
    exit 1
fi

state=$("$ENGINE" inspect -f '{{.State.Status}}' "$cid")
exit_code=$("$ENGINE" inspect -f '{{.State.ExitCode}}' "$cid")
if [ "$state" != "exited" ]; then
    echo "ERROR: container is '$state', expected 'exited'" >&2
    exit 1
fi
if [ "$exit_code" != "0" ]; then
    echo "WARNING: stopped, but exit code was $exit_code (grace period may have been too short)" >&2
fi

echo "    state: exited (code $exit_code) - state preserved in jf-config/, media-test/"
echo "OK - test instance stopped. Restart with ./test.sh or '$COMPOSE start jellyfin'."