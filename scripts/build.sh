#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
build_dir="${repo_root}/build"

if [[ -x "${repo_root}/.tools/dotnet/dotnet" ]]; then
    export PATH="${repo_root}/.tools/dotnet:${PATH}"
    export DOTNET_ROOT="$(dirname -- "$(readlink -f -- "${repo_root}/.tools/dotnet/dotnet")")"
fi

cmake -S "${repo_root}" -B "${build_dir}" -G Ninja \
    -DCMAKE_BUILD_TYPE=Debug \
    -DELLA_BUILD_TESTS=ON
cmake --build "${build_dir}" --parallel
ctest --test-dir "${build_dir}" --output-on-failure
