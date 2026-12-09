"""Tests for app discovery and bundle installation."""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from custom_components.uno_ha.apps import (
    InvalidAppError,
    install_app_zip,
    remove_app,
    resolve_app_file,
    scan_apps,
)

from .conftest import make_zip


def _write_zip(tmp_path: Path, data: bytes) -> Path:
    path = tmp_path / "upload.zip"
    path.write_bytes(data)
    return path


def test_scan_reads_manifest_and_skips_non_apps(tmp_path: Path) -> None:
    root = tmp_path / "apps"
    (root / "dash").mkdir(parents=True)
    (root / "dash" / "index.html").write_text("<html>")
    (root / "dash" / "uno-ha.json").write_text(
        json.dumps({"title": "Dash", "icon": "mdi:home", "panel": False})
    )
    (root / "plain").mkdir()
    (root / "plain" / "index.html").write_text("<html>")
    (root / "empty").mkdir()
    (root / "Bad Name").mkdir()
    (root / "Bad Name" / "index.html").write_text("<html>")
    (root / ".staging-x").mkdir()

    apps = scan_apps(root)

    assert list(apps) == ["dash", "plain"]
    assert apps["dash"].title == "Dash"
    assert apps["dash"].panel is False
    assert apps["plain"].title == "plain"
    assert apps["plain"].panel is True


def test_scan_tolerates_broken_manifest(tmp_path: Path) -> None:
    (tmp_path / "a").mkdir()
    (tmp_path / "a" / "index.html").write_text("x")
    (tmp_path / "a" / "uno-ha.json").write_text("{not json")

    assert scan_apps(tmp_path)["a"].title == "a"


def test_install_extracts_bundle(tmp_path: Path) -> None:
    zip_path = _write_zip(
        tmp_path, make_zip({"index.html": "<html>", "package_1/app.wasm": b"\0asm"})
    )

    app = install_app_zip(tmp_path / "apps", "demo", zip_path)

    assert app.name == "demo"
    assert (tmp_path / "apps" / "demo" / "package_1" / "app.wasm").read_bytes() == b"\0asm"


def test_install_replaces_in_place(tmp_path: Path) -> None:
    root = tmp_path / "apps"
    install_app_zip(root, "demo", _write_zip(tmp_path, make_zip({"index.html": "v1", "old.js": "x"})))

    install_app_zip(root, "demo", _write_zip(tmp_path, make_zip({"index.html": "v2"})))

    assert (root / "demo" / "index.html").read_text() == "v2"
    assert not (root / "demo" / "old.js").exists()
    assert sorted(p.name for p in root.iterdir()) == ["demo"]


@pytest.mark.parametrize(
    "evil",
    ["../escape.txt", "sub/../../escape.txt", "/abs.txt", "C:/win.txt", "..\\escape.txt"],
)
def test_install_rejects_path_traversal(tmp_path: Path, evil: str) -> None:
    root = tmp_path / "apps"
    zip_path = _write_zip(tmp_path, make_zip({"index.html": "x", evil: "pwned"}))

    with pytest.raises(InvalidAppError):
        install_app_zip(root, "demo", zip_path)

    assert not (tmp_path / "escape.txt").exists()
    assert not (root / "demo").exists()


def test_install_rejects_symlinks(tmp_path: Path) -> None:
    zip_path = _write_zip(
        tmp_path, make_zip({"index.html": "x"}, symlinks={"link": "/etc/passwd"})
    )

    with pytest.raises(InvalidAppError):
        install_app_zip(tmp_path / "apps", "demo", zip_path)


def test_failed_install_keeps_previous_version(tmp_path: Path) -> None:
    root = tmp_path / "apps"
    install_app_zip(root, "demo", _write_zip(tmp_path, make_zip({"index.html": "v1"})))

    with pytest.raises(InvalidAppError):
        install_app_zip(root, "demo", _write_zip(tmp_path, make_zip({"main.js": "no index"})))

    assert (root / "demo" / "index.html").read_text() == "v1"


def test_install_rejects_non_zip(tmp_path: Path) -> None:
    with pytest.raises(InvalidAppError):
        install_app_zip(tmp_path / "apps", "demo", _write_zip(tmp_path, b"not a zip"))


@pytest.mark.parametrize("name", ["", "UPPER", "../x", "a/b", "-lead", "a" * 64])
def test_install_rejects_bad_app_names(tmp_path: Path, name: str) -> None:
    zip_path = _write_zip(tmp_path, make_zip({"index.html": "x"}))

    with pytest.raises(InvalidAppError):
        install_app_zip(tmp_path / "apps", name, zip_path)


def test_resolve_refuses_escape(tmp_path: Path) -> None:
    (tmp_path / "apps" / "demo").mkdir(parents=True)
    (tmp_path / "apps" / "demo" / "index.html").write_text("x")
    (tmp_path / "apps" / "secret.txt").write_text("s")

    assert resolve_app_file(tmp_path / "apps", "demo", "") == tmp_path / "apps" / "demo" / "index.html"
    assert resolve_app_file(tmp_path / "apps", "demo", "../secret.txt") is None
    assert resolve_app_file(tmp_path / "apps", "..", "secret.txt") is None
    assert resolve_app_file(tmp_path / "apps", "demo", "missing.js") is None


def test_remove_app(tmp_path: Path) -> None:
    install_app_zip(tmp_path, "demo", _write_zip(tmp_path, make_zip({"index.html": "x"})))

    assert remove_app(tmp_path, "demo") is True
    assert remove_app(tmp_path, "demo") is False
    assert not (tmp_path / "demo").exists()
