import os
import sys
import configparser


def _possible_config_paths():
    """The ordered config lookup the CLI and the auto-workflow use.

    Packaged installs (pipx, or any caller that wants to own the config) point
    THABIT_CONFIG at their own file: next to the installed package the file
    would be root-owned or absent. Unset, behaviour is unchanged - a source
    checkout still finds core/thabit_translator.conf first.
    """
    paths = []
    env_conf = os.environ.get('THABIT_CONFIG')
    if env_conf:
        paths.append(env_conf)
    paths += [
        # ../.. from this file = the checkout's core/ (where
        # thabit_translator.conf sits). Under pipx this lands in
        # site-packages/ and simply does not exist, so the search
        # continues with the per-user paths below.
        os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'thabit_translator.conf'),
        os.path.expanduser('~/.config/thabit/thabit_translator.conf'),
        os.path.expanduser('~/.thabit_translator.conf'),
    ]
    return paths


def _argv_config_path():
    """The -c/--config value on the command line, if any.

    app.py needs the config's verbosity before the CLI parses its arguments, so
    this mirrors what argparse will resolve later without importing the CLI.
    """
    args = sys.argv[1:]
    for index, arg in enumerate(args):
        if arg in ('-c', '--config') and index + 1 < len(args):
            return args[index + 1]
        if arg.startswith('--config='):
            return arg.split('=', 1)[1]
    return None


def resolve_config_path(config_path=None):
    """Return the config file that would be used, without creating one.

    An explicit path is returned even when it does not exist yet (the caller may
    be about to create it). Otherwise the first existing file in the normal
    lookup order wins, or None when the built-in defaults apply.
    """
    explicit = config_path or _argv_config_path()
    if explicit:
        return explicit
    for path in _possible_config_paths():
        if os.path.exists(path):
            return path
    return None


def config_verbose(config_path=None):
    """Read [settings] verbose without creating a file or printing anything.

    Used by the entry point to decide whether bootstrap/system-check messages
    are allowed before the banner is shown. Missing or malformed configs mean
    quiet (False), matching load_config()'s built-in default.
    """
    path = resolve_config_path(config_path)
    if not path or not os.path.exists(path):
        return False
    try:
        parser = configparser.ConfigParser()
        parser.read(path, encoding='utf-8')
        if parser.has_option('settings', 'verbose'):
            return parser.getboolean('settings', 'verbose')
    except (configparser.Error, ValueError, OSError):
        pass
    return False


def _create_default_config():
    """Copy the shipped template to ~/.config/thabit/ on first run.

    Returns the created path, or None when the template is unavailable or the
    user's config directory is not writable - load_config() then simply falls
    back to the built-in defaults, exactly as before.
    """
    package_dir = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    template = os.path.join(package_dir, 'thabit_translator.conf.template')
    if not os.path.exists(template):
        return None
    target = os.path.expanduser('~/.config/thabit/thabit_translator.conf')
    try:
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(template, encoding='utf-8') as src:
            content = src.read()
        if os.path.exists(target):
            return None
        with open(target, 'w', encoding='utf-8') as dst:
            dst.write(content)
        print(f"[INFO] Created your settings file: {target}")
        print("[INFO] Edit it to add your provider API keys, languages and cache preferences.")
        return target
    except OSError as e:
        print(f"[WARN] Could not create config {target}: {e}")
        return None


def ensure_user_config():
    """Materialise the per-user config on first run so there is always a file
    to edit, even when the first command only prints help or opens the menu.

    Creates ~/.config/thabit/thabit_translator.conf from the shipped template
    only when no config exists anywhere yet. Callers that already decide their
    own config location are left untouched: an explicit -c/--config argument
    (what the Jellyfin plugin always passes) and a THABIT_CONFIG environment
    variable both suppress creation. Returns the created path, or None.
    """
    if any(arg in ("-c", "--config") or arg.startswith("--config=") for arg in sys.argv[1:]):
        return None
    if os.environ.get('THABIT_CONFIG'):
        return None
    if any(os.path.exists(path) for path in _possible_config_paths()):
        return None
    return _create_default_config()


def load_config(config_path=None, create=True, announce=True):
    """Load configuration from .conf file with defaults.

    ``create=False`` is for read-only callers (``--info``): when no config
    exists it returns the built-in defaults instead of creating the user file.
    ``announce=False`` suppresses the "Loaded config from" line.
    """
    default_config = {
        'opensubtitles': {
            'api_key': '',
            'username': '',
            'password': '',
            'default_language': 'ar',
            'user_agent': 'ThabitTranslator v1.0'
        },
        'subdl': {'api_key': ''},
        'subsource': {'api_key': ''},
        'settings': {
            'default_source_lang': 'en',
            # Empty means "not configured": default_target_language() then
            # falls back to [opensubtitles] default_language, then Arabic.
            'default_target_lang': '',
            'verbose': False,
            'cache_dir': os.path.expanduser('~/.cache/thabit_translator'),
            'use_ffsubsync': False,
            'last_folder': None,
            'media_library_paths': ''
        },
        'providers': {'enabled': 'opensubtitles,subdl,subsource'}
    }
    
    if config_path is None:
        config_path = None
        for path in _possible_config_paths():
            if os.path.exists(path):
                config_path = path
                break
        if config_path is None and create:
            # First run on a machine without any config (typical pipx install):
            # materialise the shipped template so there is a documented file to
            # put provider API keys into. Skipped whenever a path was given
            # explicitly (-c), which is what the Jellyfin plugin always does.
            config_path = _create_default_config()

    if config_path and os.path.exists(config_path):
        try:
            config = configparser.ConfigParser()
            config.read(config_path, encoding='utf-8')
            for section in default_config:
                if config.has_section(section):
                    for key in default_config[section]:
                        if config.has_option(section, key):
                            if isinstance(default_config[section][key], bool):
                                default_config[section][key] = config.getboolean(section, key)
                            else:
                                val = config.get(section, key).strip().strip('"').strip("'")
                                if val.startswith('~'):
                                    val = os.path.expanduser(val)
                                default_config[section][key] = val
            if announce and default_config['settings'].get('verbose'):
                print(f"[INFO] Loaded config from: {config_path}")
        except Exception as e:
            print(f"[WARN] Failed to parse config: {e}. Using defaults.")
    default_config['_config_path'] = config_path
    return default_config


def default_source_language(config):
    """Source language for modes that did not get an explicit flag.

    ``[settings] default_source_lang`` is authoritative; English is the
    built-in fallback when the key is missing or blank.
    """
    value = config.get('settings', {}).get('default_source_lang')
    value = str(value or '').strip().strip('"').strip("'")
    return value or 'en'


def default_target_language(config):
    """Target language for modes that did not get an explicit flag.

    ``[settings] default_target_lang`` is authoritative, then the legacy
    ``[opensubtitles] default_language``, then Arabic.
    """
    value = (
        config.get('settings', {}).get('default_target_lang')
        or config.get('opensubtitles', {}).get('default_language')
        or ''
    )
    value = str(value).strip().strip('"').strip("'")
    return value or 'ar'


def extract_imdb_id(text):
    import re
    match = re.search(r'tt(\d{7,8})', text)
    return f"tt{match.group(1)}" if match else None