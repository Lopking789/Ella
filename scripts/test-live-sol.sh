#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"

if [[ -x "${repo_root}/.tools/dotnet/dotnet" ]]; then
    export DOTNET_ROOT="$(dirname -- "$(readlink -f -- "${repo_root}/.tools/dotnet/dotnet")")"
fi

codex login status

ELLA_BRAIN_BACKEND=codex \
ELLA_SMOKE_PROMPT='Reply with exactly: ELLA_STREAMING_OK' \
QT_QPA_PLATFORM=offscreen \
    "${repo_root}/build/src/ui/ella-ui/ella-ui" \
    --smoke-test \
    --brain "${repo_root}/build/brain/Ella.Brain"

echo "Live GPT-5.6 Sol streaming test passed."
