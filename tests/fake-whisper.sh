#!/usr/bin/env sh
set -eu

output_file=""
while [ "$#" -gt 0 ]; do
    if [ "$1" = "--output-file" ]; then
        shift
        output_file="$1"
    fi
    shift
done

if [ -z "$output_file" ]; then
    exit 2
fi

printf '1\n00:00:00,500 --> 00:00:03,500\nRosy found the strongest moment.\n' > "${output_file}.srt"
