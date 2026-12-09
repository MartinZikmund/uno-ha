"""HTTP views: serve app bundles and accept admin uploads."""

from __future__ import annotations

from collections.abc import Awaitable, Callable
from http import HTTPStatus
from pathlib import Path
import tempfile

from aiohttp import web

from homeassistant.components.http import HomeAssistantView
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import Unauthorized

from .apps import InvalidAppError, install_app_zip, remove_app, resolve_app_file, validate_app_name
from .const import APPS_URL, IMMUTABLE_CACHE, IMMUTABLE_PATH_RE, MAX_UPLOAD_BYTES, UPLOAD_URL

CONTENT_TYPES = {
    ".wasm": "application/wasm",
    ".js": "text/javascript",
    ".mjs": "text/javascript",
    ".json": "application/json",
    ".dll": "application/octet-stream",
    ".dat": "application/octet-stream",
    ".blat": "application/octet-stream",
    ".pdb": "application/octet-stream",
    ".webcil": "application/octet-stream",
}

AppsChanged = Callable[[], Awaitable[None]]


class AppFilesView(HomeAssistantView):
    """Serve files of installed apps. Public, like /local, so iframes can load them."""

    url = APPS_URL + "/{app}/{path:.*}"
    name = "uno_ha:app_files"
    requires_auth = False

    def __init__(self, root: Path) -> None:
        """Initialize."""
        self._root = root

    async def get(self, request: web.Request, app: str, path: str) -> web.StreamResponse:
        """Serve one file (index.html for folders)."""
        hass: HomeAssistant = request.app["hass"]
        file = await hass.async_add_executor_job(resolve_app_file, self._root, app, path)
        if file is None:
            raise web.HTTPNotFound
        # Fingerprinted files never change; everything else (index.html, uno-config.js) must revalidate.
        cache = IMMUTABLE_CACHE if IMMUTABLE_PATH_RE.match(path) else "no-cache"
        headers = {"Cache-Control": cache}
        if content_type := CONTENT_TYPES.get(file.suffix.lower()):
            headers["Content-Type"] = content_type
        return web.FileResponse(file, headers=headers)


class AppRootRedirectView(HomeAssistantView):
    """Redirect /uno_ha/apps/<app> to the folder URL so relative asset paths resolve."""

    url = APPS_URL + "/{app}"
    name = "uno_ha:app_root"
    requires_auth = False

    async def get(self, request: web.Request, app: str) -> web.StreamResponse:
        """Redirect."""
        try:
            validate_app_name(app)
        except InvalidAppError as err:
            raise web.HTTPNotFound from err
        raise web.HTTPFound(f"{APPS_URL}/{app}/")


class AppUploadView(HomeAssistantView):
    """Admin-only install/replace/delete of an app bundle (zip body)."""

    url = UPLOAD_URL + "/{app}"
    name = "api:uno_ha:app_upload"

    def __init__(self, root: Path, on_change: AppsChanged) -> None:
        """Initialize."""
        self._root = root
        self._on_change = on_change

    async def post(self, request: web.Request, app: str) -> web.Response:
        """Install or replace an app from a zip body."""
        if not request["hass_user"].is_admin:
            raise Unauthorized
        try:
            validate_app_name(app)
        except InvalidAppError as err:
            return self.json_message(str(err), HTTPStatus.BAD_REQUEST)

        hass: HomeAssistant = request.app["hass"]
        tmp = await hass.async_add_executor_job(_new_temp_file)
        try:
            out = await hass.async_add_executor_job(tmp.open, "wb")
            try:
                size = 0
                async for chunk in request.content.iter_chunked(1024 * 1024):
                    size += len(chunk)
                    if size > MAX_UPLOAD_BYTES:
                        return self.json_message("Upload too large", HTTPStatus.REQUEST_ENTITY_TOO_LARGE)
                    await hass.async_add_executor_job(out.write, chunk)
            finally:
                await hass.async_add_executor_job(out.close)
            try:
                installed = await hass.async_add_executor_job(install_app_zip, self._root, app, tmp)
            except InvalidAppError as err:
                return self.json_message(str(err), HTTPStatus.BAD_REQUEST)
        finally:
            await hass.async_add_executor_job(tmp.unlink, True)

        await self._on_change()
        return self.json({"app": installed.as_dict(), "url": f"{APPS_URL}/{app}/"})

    async def delete(self, request: web.Request, app: str) -> web.Response:
        """Remove an app."""
        if not request["hass_user"].is_admin:
            raise Unauthorized
        hass: HomeAssistant = request.app["hass"]
        try:
            removed = await hass.async_add_executor_job(remove_app, self._root, app)
        except InvalidAppError as err:
            return self.json_message(str(err), HTTPStatus.BAD_REQUEST)
        if not removed:
            return self.json_message("App not found", HTTPStatus.NOT_FOUND)
        await self._on_change()
        return self.json({"removed": app})


def _new_temp_file() -> Path:
    handle = tempfile.NamedTemporaryFile(prefix="uno_ha_", suffix=".zip", delete=False)
    handle.close()
    return Path(handle.name)
