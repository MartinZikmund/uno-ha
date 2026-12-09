"""App discovery and installation. No Home Assistant imports, so it stays easy to test."""

from __future__ import annotations

from dataclasses import dataclass
import json
from pathlib import Path, PurePosixPath
import shutil
import stat
import uuid
import zipfile

from .const import APP_MANIFEST, APP_NAME_RE, MAX_EXTRACTED_BYTES


class InvalidAppError(ValueError):
    """Raised when an app name or bundle is not acceptable."""


@dataclass(frozen=True, slots=True)
class UnoApp:
    """An installed app folder."""

    name: str
    title: str
    icon: str
    panel: bool
    require_admin: bool
    card_height: str
    keep_alive: bool = True

    def as_dict(self) -> dict[str, object]:
        """Serialize for the websocket API."""
        return {
            "name": self.name,
            "title": self.title,
            "icon": self.icon,
            "panel": self.panel,
            "require_admin": self.require_admin,
            "card_height": self.card_height,
            "keep_alive": self.keep_alive,
        }


def validate_app_name(name: str) -> str:
    """Return the name if it is a safe folder/URL segment, else raise."""
    if not APP_NAME_RE.fullmatch(name):
        raise InvalidAppError(
            f"Invalid app name {name!r}: use lowercase letters, digits, '-' or '_'"
        )
    return name


def load_app(app_dir: Path) -> UnoApp | None:
    """Read one app folder; None if it does not look like an app."""
    if not APP_NAME_RE.fullmatch(app_dir.name) or not (app_dir / "index.html").is_file():
        return None

    manifest: dict[str, object] = {}
    manifest_path = app_dir / APP_MANIFEST
    if manifest_path.is_file():
        try:
            loaded = json.loads(manifest_path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            loaded = {}
        if isinstance(loaded, dict):
            manifest = loaded

    def text(key: str, default: str) -> str:
        value = manifest.get(key)
        return value if isinstance(value, str) and value else default

    def flag(key: str, default: bool) -> bool:
        value = manifest.get(key)
        return value if isinstance(value, bool) else default

    return UnoApp(
        name=app_dir.name,
        title=text("title", app_dir.name),
        icon=text("icon", "mdi:application"),
        panel=flag("panel", True),
        require_admin=flag("require_admin", False),
        card_height=text("card_height", "400px"),
        keep_alive=flag("keep_alive", True),
    )


def scan_apps(root: Path) -> dict[str, UnoApp]:
    """Find all installed apps under root."""
    if not root.is_dir():
        return {}
    apps: dict[str, UnoApp] = {}
    for child in sorted(root.iterdir()):
        if child.is_dir() and (app := load_app(child)) is not None:
            apps[app.name] = app
    return apps


def resolve_app_file(root: Path, app: str, rel_path: str) -> Path | None:
    """Map a request path to a file inside the app folder, refusing escapes."""
    try:
        validate_app_name(app)
    except InvalidAppError:
        return None
    app_dir = (root / app).resolve()
    candidate = (app_dir / rel_path).resolve() if rel_path else app_dir
    if candidate != app_dir and app_dir not in candidate.parents:
        return None
    if candidate.is_dir():
        candidate = candidate / "index.html"
    return candidate if candidate.is_file() else None


def _safe_member_path(name: str) -> PurePosixPath:
    normalized = name.replace("\\", "/")
    path = PurePosixPath(normalized)
    if (
        not normalized
        or normalized.startswith("/")
        or ":" in path.parts[0]
        or any(part == ".." for part in path.parts)
    ):
        raise InvalidAppError(f"Unsafe path in archive: {name!r}")
    return path


def install_app_zip(root: Path, app: str, zip_path: Path) -> UnoApp:
    """Extract a bundle zip into root/app, replacing any previous version atomically-ish."""
    validate_app_name(app)
    root.mkdir(parents=True, exist_ok=True)

    try:
        archive = zipfile.ZipFile(zip_path)
    except zipfile.BadZipFile as err:
        raise InvalidAppError("Upload is not a valid zip archive") from err

    staging = root / f".staging-{app}-{uuid.uuid4().hex}"
    try:
        with archive:
            members = archive.infolist()
            total = 0
            for info in members:
                _safe_member_path(info.filename)
                if stat.S_ISLNK(info.external_attr >> 16):
                    raise InvalidAppError(f"Symlinks are not allowed: {info.filename!r}")
                total += info.file_size
                if total > MAX_EXTRACTED_BYTES:
                    raise InvalidAppError("Archive expands beyond the size limit")

            names = {str(_safe_member_path(i.filename)) for i in members}
            if "index.html" not in names:
                raise InvalidAppError("Archive must contain index.html at its root")

            staging.mkdir()
            for info in members:
                target = staging / _safe_member_path(info.filename)
                if info.is_dir():
                    target.mkdir(parents=True, exist_ok=True)
                    continue
                target.parent.mkdir(parents=True, exist_ok=True)
                with archive.open(info) as src, target.open("wb") as dst:
                    shutil.copyfileobj(src, dst)

        app_dir = root / app
        old = root / f".old-{app}-{uuid.uuid4().hex}"
        if app_dir.exists():
            app_dir.rename(old)
        staging.rename(app_dir)
        shutil.rmtree(old, ignore_errors=True)
    finally:
        shutil.rmtree(staging, ignore_errors=True)

    loaded = load_app(root / app)
    assert loaded is not None
    return loaded


def remove_app(root: Path, app: str) -> bool:
    """Delete an installed app. Returns False if it did not exist."""
    validate_app_name(app)
    app_dir = root / app
    if not app_dir.is_dir():
        return False
    trash = root / f".old-{app}-{uuid.uuid4().hex}"
    app_dir.rename(trash)
    shutil.rmtree(trash, ignore_errors=True)
    return True
