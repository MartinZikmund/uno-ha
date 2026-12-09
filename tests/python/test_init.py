"""Integration tests: setup, panels, file serving and the upload endpoint."""

from __future__ import annotations

from pathlib import Path

import pytest
from pytest_homeassistant_custom_component.common import MockConfigEntry

from homeassistant.components.frontend import DATA_PANELS
from homeassistant.core import HomeAssistant
from homeassistant.setup import async_setup_component

from custom_components.uno_ha.const import DOMAIN

from .conftest import make_zip


@pytest.fixture
def apps_root(hass: HomeAssistant, tmp_path: Path) -> Path:
    hass.config.config_dir = str(tmp_path)
    root = Path(hass.config.path("uno_ha"))
    (root / "demo").mkdir(parents=True)
    (root / "demo" / "index.html").write_text("<html>demo</html>")
    (root / "demo" / "app.wasm").write_bytes(b"\0asm")
    (root / "demo" / "_framework").mkdir()
    (root / "demo" / "_framework" / "dotnet.native.kmc5vva60a.wasm").write_bytes(b"\0asm")
    (root / "demo" / "_framework" / "dotnet.js").write_text("x")
    (root / "demo" / "package_1dc16d39").mkdir()
    (root / "demo" / "package_1dc16d39" / "uno-bootstrap.js").write_text("x")
    (root / "demo" / "uno-ha.json").write_text('{"title": "Demo App", "icon": "mdi:star"}')
    (root / "cardonly").mkdir()
    (root / "cardonly" / "index.html").write_text("<html>card</html>")
    (root / "cardonly" / "uno-ha.json").write_text('{"panel": false, "keep_alive": false}')
    (Path(hass.config.path()) / "secret.yaml").write_text("token: nope")
    return root


@pytest.fixture
async def setup_integration(hass: HomeAssistant, apps_root: Path) -> MockConfigEntry:
    assert await async_setup_component(hass, "http", {})
    entry = MockConfigEntry(domain=DOMAIN)
    entry.add_to_hass(hass)
    assert await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()
    return entry


async def test_config_flow_creates_single_entry(hass: HomeAssistant) -> None:
    result = await hass.config_entries.flow.async_init(DOMAIN, context={"source": "user"})
    result = await hass.config_entries.flow.async_configure(result["flow_id"], {})
    assert result["type"] == "create_entry"

    again = await hass.config_entries.flow.async_init(DOMAIN, context={"source": "user"})
    assert again["type"] == "abort"


async def test_registers_panels_for_panel_apps(hass: HomeAssistant, setup_integration) -> None:
    panels = hass.data[DATA_PANELS]

    assert "uno-demo" in panels
    assert "uno-cardonly" not in panels
    panel = panels["uno-demo"]
    assert panel.sidebar_title == "Demo App"
    assert panel.sidebar_icon == "mdi:star"
    assert panel.config["url"] == "/uno_ha/apps/demo/"
    assert panel.config["_panel_custom"]["name"] == "uno-app-panel"


async def test_unload_removes_panels(hass: HomeAssistant, setup_integration) -> None:
    assert await hass.config_entries.async_unload(setup_integration.entry_id)

    assert "uno-demo" not in hass.data[DATA_PANELS]


async def test_serves_app_files_without_auth(hass: HomeAssistant, setup_integration, hass_client_no_auth) -> None:
    client = await hass_client_no_auth()

    index = await client.get("/uno_ha/apps/demo/")
    wasm = await client.get("/uno_ha/apps/demo/app.wasm")
    redirect = await client.get("/uno_ha/apps/demo", allow_redirects=False)

    assert index.status == 200
    assert await index.text() == "<html>demo</html>"
    assert wasm.headers["Content-Type"] == "application/wasm"
    assert redirect.status == 302
    assert redirect.headers["Location"] == "/uno_ha/apps/demo/"


@pytest.mark.parametrize(
    "path",
    [
        "/uno_ha/apps/demo/%2e%2e/%2e%2e/secret.yaml",
        "/uno_ha/apps/demo/..%2f..%2fsecret.yaml",
        "/uno_ha/apps/%2e%2e/secret.yaml",
        "/uno_ha/apps/demo/missing.js",
    ],
)
async def test_file_serving_refuses_traversal(hass: HomeAssistant, setup_integration, hass_client_no_auth, path: str) -> None:
    client = await hass_client_no_auth()

    response = await client.get(path)

    assert response.status in (400, 404)
    assert "nope" not in await response.text()


async def test_ws_lists_apps(hass: HomeAssistant, setup_integration, hass_ws_client) -> None:
    ws = await hass_ws_client(hass)
    await ws.send_json({"id": 1, "type": "uno_ha/apps"})
    msg = await ws.receive_json()

    assert msg["success"]
    assert [a["name"] for a in msg["result"]] == ["cardonly", "demo"]


async def test_upload_installs_and_registers_panel(hass: HomeAssistant, setup_integration, hass_client, apps_root: Path) -> None:
    client = await hass_client()

    response = await client.post(
        "/api/uno_ha/apps/fresh",
        data=make_zip({"index.html": "<html>fresh</html>", "uno-ha.json": '{"title": "Fresh"}'}),
        headers={"Content-Type": "application/zip"},
    )

    assert response.status == 200, await response.text()
    assert (await response.json())["url"] == "/uno_ha/apps/fresh/"
    assert (apps_root / "fresh" / "index.html").read_text() == "<html>fresh</html>"
    assert hass.data[DATA_PANELS]["uno-fresh"].sidebar_title == "Fresh"


async def test_upload_replaces_in_place(hass: HomeAssistant, setup_integration, hass_client, apps_root: Path) -> None:
    client = await hass_client()

    response = await client.post("/api/uno_ha/apps/demo", data=make_zip({"index.html": "v2"}))

    assert response.status == 200
    assert (apps_root / "demo" / "index.html").read_text() == "v2"
    assert not (apps_root / "demo" / "app.wasm").exists()
    assert hass.data[DATA_PANELS]["uno-demo"].sidebar_title == "demo"


async def test_upload_rejects_non_admin(
    hass: HomeAssistant, setup_integration, hass_client, hass_read_only_access_token, apps_root: Path
) -> None:
    client = await hass_client(hass_read_only_access_token)

    response = await client.post("/api/uno_ha/apps/demo", data=make_zip({"index.html": "evil"}))
    delete = await client.delete("/api/uno_ha/apps/demo")

    assert response.status == 401
    assert delete.status == 401
    assert (apps_root / "demo" / "index.html").read_text() == "<html>demo</html>"


async def test_upload_rejects_anonymous(hass: HomeAssistant, setup_integration, hass_client_no_auth) -> None:
    client = await hass_client_no_auth()

    response = await client.post("/api/uno_ha/apps/demo", data=make_zip({"index.html": "evil"}))

    assert response.status == 401


async def test_upload_rejects_zip_slip(hass: HomeAssistant, setup_integration, hass_client, apps_root: Path) -> None:
    client = await hass_client()

    response = await client.post(
        "/api/uno_ha/apps/demo",
        data=make_zip({"index.html": "x", "../../evil.yaml": "pwned"}),
    )

    assert response.status == 400
    assert not (apps_root.parent / "evil.yaml").exists()
    assert (apps_root / "demo" / "index.html").read_text() == "<html>demo</html>"


async def test_upload_rejects_bad_name(hass: HomeAssistant, setup_integration, hass_client) -> None:
    client = await hass_client()

    response = await client.post("/api/uno_ha/apps/Bad%20Name", data=make_zip({"index.html": "x"}))

    assert response.status == 400


async def test_upload_accepts_bundle_over_default_body_limit(
    hass: HomeAssistant, setup_integration, hass_client, apps_root: Path
) -> None:
    client = await hass_client()
    big = make_zip({"index.html": "x", "big.bin": bytes(range(256)) * (20 * 4096)})
    assert len(big) > 16 * 1024 * 1024

    response = await client.post("/api/uno_ha/apps/big", data=big)

    assert response.status == 200, await response.text()
    assert (apps_root / "big" / "big.bin").stat().st_size == 20 * 1024 * 1024


async def test_delete_removes_app_and_panel(hass: HomeAssistant, setup_integration, hass_client, apps_root: Path) -> None:
    client = await hass_client()

    response = await client.delete("/api/uno_ha/apps/demo")

    assert response.status == 200
    assert not (apps_root / "demo").exists()
    assert "uno-demo" not in hass.data[DATA_PANELS]


@pytest.mark.parametrize(
    ("path", "immutable"),
    [
        ("/uno_ha/apps/demo/_framework/dotnet.native.kmc5vva60a.wasm", True),
        ("/uno_ha/apps/demo/package_1dc16d39/uno-bootstrap.js", True),
        ("/uno_ha/apps/demo/_framework/dotnet.js", False),
        ("/uno_ha/apps/demo/", False),
        ("/uno_ha/apps/demo/uno-ha.json", False),
        ("/uno_ha/apps/demo/app.wasm", False),
    ],
)
async def test_fingerprinted_files_are_cached_forever(
    hass: HomeAssistant, setup_integration, hass_client_no_auth, path: str, immutable: bool
) -> None:
    client = await hass_client_no_auth()

    response = await client.get(path)

    assert response.status == 200
    cache = response.headers["Cache-Control"]
    if immutable:
        assert cache == "public, max-age=31536000, immutable"
    else:
        assert cache == "no-cache"


async def test_keep_alive_is_exposed_to_panels_and_cards(
    hass: HomeAssistant, setup_integration, hass_ws_client
) -> None:
    assert hass.data[DATA_PANELS]["uno-demo"].config["keep_alive"] is True

    ws = await hass_ws_client(hass)
    await ws.send_json({"id": 1, "type": "uno_ha/apps"})
    apps = {a["name"]: a for a in (await ws.receive_json())["result"]}

    assert apps["demo"]["keep_alive"] is True
    assert apps["cardonly"]["keep_alive"] is False
