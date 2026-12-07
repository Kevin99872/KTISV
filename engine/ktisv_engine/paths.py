"""快取與設定檔位置。"""

from __future__ import annotations

import os
import sys

APP_NAME = "KTISV"


def app_data_dir() -> str:
    override = os.environ.get("KTISV_DATA_DIR")
    if override:
        base = override
    elif os.name == "nt":
        base = os.path.join(os.environ.get("LOCALAPPDATA",
                                           os.path.expanduser("~")), APP_NAME)
    elif sys.platform == "darwin":
        base = os.path.join(os.path.expanduser("~"), "Library",
                            "Application Support", APP_NAME)
    else:
        # XDG:有設 XDG_DATA_HOME 就用它。資料夾名稱與前端一致(見 AppPaths.cs)。
        data_home = os.environ.get("XDG_DATA_HOME") or os.path.join(
            os.path.expanduser("~"), ".local", "share")
        base = os.path.join(data_home, APP_NAME)
    os.makedirs(base, exist_ok=True)
    return base


def cache_dir(*parts: str) -> str:
    path = os.path.join(app_data_dir(), "cache", *parts)
    os.makedirs(path, exist_ok=True)
    return path


def settings_path() -> str:
    return os.path.join(app_data_dir(), "settings.json")
