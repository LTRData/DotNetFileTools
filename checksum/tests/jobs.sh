#!/usr/bin/env bash
set -euo pipefail
export LC_ALL=C.UTF-8
cmd=("$@")
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
mkdir -p inputs/nested
printf a > 'inputs/file æ'
printf b > inputs/nested/file
sha256sum -b 'inputs/file æ' inputs/nested/file inputs/nested/file | sort > expected
for jobs in 1 2 4 8; do
    timeout 60 "${cmd[@]}" "-j:$jobs" -s -a:SHA256 'inputs/*' 'inputs/nested/*' missing 'absent/*' > actual 2> error
    sort -o actual actual
    cmp expected actual
    rg -F "File 'missing' not found" error
    rg -F 'absent/*:' error
done
for bad in 0 -1 2147483648 abc +2 ''; do
    "${cmd[@]}" "-j:$bad" 'inputs/*' > actual
    printf '%s\n' '-j requires one positive integer.' > expected
    cmp expected actual
done
"${cmd[@]}" -j:1 -j:2 'inputs/*' > actual
cmp expected actual
{
    printf '0cc175b9c0f1b6a831c399e269772661 *inputs/file æ\n'
    printf '900150983cd24fb0d6963f7d28e17f72 *-\n'
    printf 'd41d8cd98f00b204e9800998ecf8427e *-\n'
    printf '92eb5ffee6ae2fec3ad71c777531578f *inputs/nested/file\n'
} > expected
printf abc | timeout 60 "${cmd[@]}" -j:4 'inputs/file æ' - - inputs/nested/file > actual
cmp expected actual
echo 'Bounded file jobs passed'
