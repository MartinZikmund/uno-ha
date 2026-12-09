"""Constants for the Uno Platform Apps integration."""

from __future__ import annotations

import re
from typing import Final

DOMAIN: Final = "uno_ha"

APPS_DIR_NAME: Final = "uno_ha"
APP_MANIFEST: Final = "uno-ha.json"
APP_NAME_RE: Final = re.compile(r"^[a-z0-9][a-z0-9_-]{0,62}$")

APPS_URL: Final = "/uno_ha/apps"
STATIC_URL: Final = "/uno_ha/static"
UPLOAD_URL: Final = "/api/uno_ha/apps"
PANEL_ELEMENT: Final = "uno-app-panel"
PANEL_URL_PREFIX: Final = "uno-"

MAX_UPLOAD_BYTES: Final = 512 * 1024 * 1024
MAX_EXTRACTED_BYTES: Final = 2 * 1024 * 1024 * 1024

# Content-addressed bundle files: package_<hash>/... and _framework/<name>.<10-char hash>.<ext>
IMMUTABLE_PATH_RE: Final = re.compile(r"^(package_[0-9a-f]+/|_framework/[^/]+\.[a-z0-9]{10}\.[a-z0-9]+$)")
IMMUTABLE_CACHE: Final = "public, max-age=31536000, immutable"
