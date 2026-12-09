#!/bin/sh
# Runs the integration tests in a Python 3.14 container (pytest-homeassistant-custom-component needs >=3.14).
cd "$(dirname "$0")/../.." || exit 1
MSYS_NO_PATHCONV=1 docker run --rm -v "$(pwd -W 2>/dev/null || pwd):/repo" -v uno-ha-pipcache:/root/.cache/pip -w /repo python:3.14 \
  sh -c "pip install -q --root-user-action=ignore -r tests/python/requirements.txt && python -m pytest -q -p no:cacheprovider $*"
