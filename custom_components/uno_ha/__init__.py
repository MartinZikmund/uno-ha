"""Uno Platform Apps: host Uno Platform WebAssembly apps as panels and cards."""

from __future__ import annotations

from dataclasses import dataclass, field
import json
from pathlib import Path
from typing import Any

import voluptuous as vol

from homeassistant.components import frontend, panel_custom, websocket_api
from homeassistant.components.http import StaticPathConfig
from homeassistant.config_entries import ConfigEntry
from homeassistant.core import HomeAssistant, callback
from homeassistant.helpers import config_validation as cv

from .apps import UnoApp, scan_apps
from .const import APPS_DIR_NAME, APPS_URL, DOMAIN, PANEL_ELEMENT, PANEL_URL_PREFIX, STATIC_URL
from .http import AppFilesView, AppRootRedirectView, AppUploadView

FRONTEND_DIR = Path(__file__).parent / "frontend"
VERSION = json.loads((Path(__file__).parent / "manifest.json").read_text(encoding="utf-8"))["version"]
MODULE_URL = f"{STATIC_URL}/uno-ha.js?v={VERSION}"

CONFIG_SCHEMA = cv.config_entry_only_config_schema(DOMAIN)


@dataclass
class UnoHaData:
    """Runtime state shared by views, websocket commands and the entry."""

    root: Path
    apps: dict[str, UnoApp] = field(default_factory=dict)
    panels: set[str] = field(default_factory=set)
    entry_loaded: bool = False


async def async_setup(hass: HomeAssistant, config: dict[str, Any]) -> bool:
    """Register routes once; views cannot be unregistered, so they live for the process."""
    data = UnoHaData(root=Path(hass.config.path(APPS_DIR_NAME)))
    hass.data[DOMAIN] = data

    async def on_change() -> None:
        if data.entry_loaded:
            await async_refresh_apps(hass)

    hass.http.register_view(AppFilesView(data.root))
    hass.http.register_view(AppRootRedirectView())
    hass.http.register_view(AppUploadView(data.root, on_change))
    await hass.http.async_register_static_paths(
        [StaticPathConfig(STATIC_URL, str(FRONTEND_DIR), cache_headers=False)]
    )
    websocket_api.async_register_command(hass, ws_list_apps)
    return True


async def async_setup_entry(hass: HomeAssistant, entry: ConfigEntry) -> bool:
    """Expose apps as panels and load the card module."""
    data: UnoHaData = hass.data[DOMAIN]
    await hass.async_add_executor_job(lambda: data.root.mkdir(parents=True, exist_ok=True))
    frontend.add_extra_js_url(hass, MODULE_URL)
    data.entry_loaded = True
    await async_refresh_apps(hass)
    return True


async def async_unload_entry(hass: HomeAssistant, entry: ConfigEntry) -> bool:
    """Remove panels and the card module."""
    data: UnoHaData = hass.data[DOMAIN]
    data.entry_loaded = False
    frontend.remove_extra_js_url(hass, MODULE_URL)
    _remove_panels(hass, data)
    data.apps = {}
    return True


async def async_refresh_apps(hass: HomeAssistant) -> None:
    """Rescan the apps folder and sync sidebar panels."""
    data: UnoHaData = hass.data[DOMAIN]
    data.apps = await hass.async_add_executor_job(scan_apps, data.root)
    _remove_panels(hass, data)
    for app in data.apps.values():
        if not app.panel:
            continue
        url_path = PANEL_URL_PREFIX + app.name
        await panel_custom.async_register_panel(
            hass,
            frontend_url_path=url_path,
            webcomponent_name=PANEL_ELEMENT,
            sidebar_title=app.title,
            sidebar_icon=app.icon,
            module_url=MODULE_URL,
            embed_iframe=False,
            require_admin=app.require_admin,
            config={"app": app.name, "url": f"{APPS_URL}/{app.name}/", "keep_alive": app.keep_alive},
        )
        data.panels.add(url_path)


@callback
def _remove_panels(hass: HomeAssistant, data: UnoHaData) -> None:
    for url_path in data.panels:
        frontend.async_remove_panel(hass, url_path, warn_if_unknown=False)
    data.panels.clear()


@websocket_api.websocket_command({vol.Required("type"): "uno_ha/apps"})
@callback
def ws_list_apps(
    hass: HomeAssistant, connection: websocket_api.ActiveConnection, msg: dict[str, Any]
) -> None:
    """List installed apps (used by the card editor and stub config)."""
    data: UnoHaData = hass.data[DOMAIN]
    connection.send_result(
        msg["id"],
        [
            {**app.as_dict(), "url": f"{APPS_URL}/{app.name}/"}
            for app in data.apps.values()
            if connection.user.is_admin or not app.require_admin
        ],
    )
