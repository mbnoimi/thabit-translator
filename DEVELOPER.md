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

## Important Notes

- **ML Stack Bootstrap:** The first run of the CLI or the plugin will download approximately 1.6 GB of machine learning models (Argos Translate, Vosk, PyTorch CPU). This is handled automatically to keep the initial installation lightweight.
- **SELinux:** When using Podman, volume mounts in `podman-compose.yml` use the `:Z` flag to ensure correct SELinux labeling for rootless operation.
- **Environment Variables:**
  - `UID`/`GID`: Used by testing scripts to set correct file ownership for bind mounts.
  - `MEDIA_ROOT`: Overrides the default `./media-test` directory used by integration tests.
  - `THABIT_CONFIG`: Overrides the default configuration file path.
