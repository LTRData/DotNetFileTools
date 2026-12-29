#!/usr/bin/env bash
# Usage: mono-shutdown.sh /absolute/path/checksum.exe
set -euo pipefail
export LC_ALL=C.UTF-8
binary=$1
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
mkdir inputs
printf abc > inputs/file
record=$(md5sum -b inputs/file)
for ((row=0; row<5000; row++)); do
    printf '%s\n' "$record"
done > manifest
sed 's/.*/inputs\/file: OK/' manifest > expected
printf 'Verified 5000 entries: 5000 OK, 0 mismatched, 0 missing, 0 errors, 0 malformed.\n' > expected-error
printf '%s\n' "$record" "$record" > expected-generation

for trial in {1..8}; do
    jobs=()
    if ((trial % 2 == 0)); then jobs=(-j:8); fi
    timeout -k 2 15 mono "$binary" "${jobs[@]}" --verify:manifest > actual 2> error
    cmp expected actual
    cmp expected-error error
    timeout -k 2 15 mono "$binary" inputs/file inputs/file > actual 2> error
    cmp expected-generation actual
    test ! -s error
done
echo 'Mono parallel shutdown passed'
