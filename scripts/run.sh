#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
ui_binary="${repo_root}/build/src/ui/ella-ui/ella-ui"

if [[ -x "${repo_root}/.tools/dotnet/dotnet" ]]; then
    export DOTNET_ROOT="$(dirname -- "$(readlink -f -- "${repo_root}/.tools/dotnet/dotnet")")"
fi

if [[ ! -x "${ui_binary}" ]]; then
    echo "Ella is not built. Run scripts/build.sh first." >&2
    exit 1
fi

exec "${ui_binary}" "$@"
