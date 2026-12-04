# Developer Guide

This guide provides essential information for developers working on the Thabit Translator project.

## Project Structure

The repository is organized into two primary components:

- **`src/core/`**: The core Python pipeline (`thabit-translator`).
  - Handles downloading, extracting, translating, and transcribing subtitles.
  - Managed via `pyproject.toml`.
- **`src/jellyfin-plugin/`**: A .NET assembly that integrates the core pipeline into Jellyfin.
  - Provides a UI in the Jellyfin dashboard and automated background tasks.

## Development Environments

### CLI Development (Python)

The core pipeline is a Python project. Use `pipx` for development or manual venv management.

**Requirements:**
- Python 3.9+
- **Podman** (for `test-pipx.sh` packaging tests)

**Installing for development:**
```bash
# From the repository root
pip install -e core/
```

**Running the CLI:**
```bash
# From the repository root
python3 core/thabit_translator/__main__.py --help
```

**Testing the CLI packaging:**
```bash
cd src/core
./test-pipx.sh
```
*Note: This script uses **Podman** to build and test the PyPI distribution in a clean environment (requires `Dockerfile.pipx-test` and `test-pipx.sh`).*

### Jellyfin Plugin Development (.NET)

The plugin is a .NET project designed to run within the Jellyfin ecosystem.

**Requirements:**
- .NET 9.0 SDK
- Podman & `podman-compose` (for integration testing)

**Running integration tests:**
The integration test automates building the plugin zip, installing it into a local Jellyfin config volume, and starting an official Jellyfin container to verify everything works.

```bash
cd src/jellyfin-plugin
./test.sh      # Starts the full development loop
./test-stop.sh # Stops the test instance
```

*Note: These scripts use **Podman** and include `:Z` SELinux labels for volume mounting.*

## Automated Testing Workflows

### 1. Python Packaging Test (`src/core/test-pipx.sh`)
This script uses a Podman container to:
1. Build the source distribution (sdist) and wheel.
2. Run `twine check` on the artifacts.
3. Install the resulting wheel into a container-local `pipx` environment.
4. Execute smoke tests (help command, config creation, and module entry) to ensure the package is valid and functional.

### 2. Jellyfin Plugin Integration Test (`src/jellyfin-plugin/test.sh`)
This script uses `podman-compose` to:
1. Build the plugin using `Dockerfile.builder` (.NET 9 SDK + `jprm`).
2. Bundle the build into a `.zip` artifact.
3. Unpack the zip into a local `jf-config/plugins/` directory (simulating a manual install).
4. Spin up an official `jellyfin/jellyfin:latest` container.
5. Poll the Jellyfin API to ensure the server is up.
6. Verify the plugin is correctly loaded by checking the Jellyfin logs for `Loaded plugin: Thabit Translator`.

## Configuration

The tool uses an INI-style configuration file: `thabit_translator.conf`.

- **CLI:** Looks for configuration in:
  1. `$THABIT_CONFIG` environment variable.
  2. `core/thabit_translator.conf` (in the source tree).
  3. `~/.config/thabit/thabit_translator.conf`.
- **Jellyfin Plugin:** The plugin always passes an explicit path via the `-c` argument to the CLI, ensuring settings are read from the plugin's data folder.

A template is available at `src/core/thabit_translator/thabit_translator.conf.template`.

## Updating the Vosk model list

The speech-to-text model names live in
`core/thabit_translator/core/speech_to_text.py` and must match the official
catalog. The list changes over time (models get renamed, replaced or removed),
so re-check it **before every release and whenever an STT download 404s**.

The catalog is:
<https://github.com/alphacep/vosk-space/blob/master/models.md>

Procedure:

1. Open the catalog and note the current model folder name for every language
   you support. The download URL is always
   `https://alphacephei.com/vosk/models/<model>.zip` (see `_download_model()`),
   so the folder name in the catalog must equal the name in this repository.
2. Compare the catalog with `SUPPORTED_LANGUAGES` — that dict is the model
   **downloaded by default** for each language code, including locale aliases
   (`en`, `en_US`, `en-GB`, …). Replace missing or stale names here first.
3. Compare `MODEL_PREFERENCE` — that dict ranks models that are already cached,
   most accurate first. It never triggers a download, but it lets a larger
   user-downloaded model win over the small default. Keep the default from
   `SUPPORTED_LANGUAGES` somewhere in its language list, and remove names that
   no longer exist in the catalog.
4. Keep the aliases consistent: every key in `SUPPORTED_LANGUAGES` should
   normalize to the same language as its `MODEL_PREFERENCE` bucket
   (`en_US`, `en-US`, `en_UK` all use the `en` list). `_MODEL_CODE_ALIASES`
   (`cn` → `zh`, `vn` → `vi`, `kz` → `kk`) exists because Vosk uses a few
   non-ISO folder prefixes; update it only when the catalog introduces one.
5. Update the size table in `README.md` if a default model changed, and record
   the refresh in the release notes/changelog.
6. Verify without downloading a model:
   ```bash
   python3 -m thabit_translator --info        # shows the default model for the source language
   python3 - <<'PY'
   import sys; sys.path.insert(0, "core/thabit_translator")
   from core.speech_to_text import SUPPORTED_LANGUAGES, MODEL_PREFERENCE
   for code, model in SUPPORTED_LANGUAGES.items():
       bucket = MODEL_PREFERENCE.get(code.split("_")[0].split("-")[0], [])
       assert model in bucket, (code, model, bucket)
   print("model mappings consistent")
   PY
   ```

`--info` also lists the models already cached under
`~/.cache/thabit_translator/vosk_models/` with a valid/invalid flag and size, so
you can confirm a download without starting a transcription.

## Important Notes

- **ML Stack Bootstrap:** The first run of the CLI or the plugin will download approximately 1.6 GB of machine learning models (Argos Translate, Vosk, PyTorch CPU, ffsubsync). This is handled automatically to keep the initial installation lightweight.
- **Subtitle sync:** downloaded subtitles that were not an exact file-hash match are aligned with `ffsubsync` (`core/sync.py`) and named `.synced`/`.nosync`. The wrapper never raises: a failure keeps the original timing and tags the file. Test it without a provider by calling `sync_subtitle()` on a known-offset SRT, or inject a small fake `ffsubsync` module for the success/failure branches.
- **SELinux:** When using Podman, volume mounts in `podman-compose.yml` use the `:Z` flag to ensure correct SELinux labeling for rootless operation.
- **Environment Variables:**
  - `UID`/`GID`: Used by testing scripts to set correct file ownership for bind mounts.
  - `MEDIA_ROOT`: Overrides the default `./media-test` directory used by integration tests.
  - `THABIT_CONFIG`: Overrides the default configuration file path.
