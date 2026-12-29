#!/usr/bin/env bash
# Usage: optional-providers.sh modern|standard|legacy COMMAND [ARGUMENTS...]
set -euo pipefail
export LC_ALL=C.UTF-8
profile=$1
shift
cmd=("$@")
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
mkdir files
touch files/empty
printf abc > files/abc
printf 123456789 > files/check
head -c 1048577 /dev/zero > files/boundary

run() {
    local expected=$1 status=0
    shift
    timeout 60 "${cmd[@]}" "$@" > actual 2> error || status=$?
    if [[ $status != "$expected" ]]; then
        printf 'Expected exit %s, got %s for %s\n' "$expected" "$status" "$*" >&2
        cat actual error >&2
        exit 1
    fi
}

check_absent() {
    local algorithm=$1
    if rg -iqx "$algorithm" providers; then
        printf 'Unexpected provider %s on %s\n' "$algorithm" "$profile" >&2
        exit 1
    fi
    run 2 "-a:$algorithm" --verify:empty.manifest
    rg -Fq "Hash algorithm '$algorithm' not supported." error
}

check_provider() {
    local algorithm=$1 abc=$2 empty=$3 check=$4 boundary=$5
    rg -qx "$algorithm" providers

    printf '%s *files/abc\n%s *files/boundary\n%s *files/check\n%s *files/empty\n' \
        "$abc" "$boundary" "$check" "$empty" | sort > reference

    run 0 "-a:${algorithm,,}" -j:4 'files/*'
    sort -o actual actual
    cmp reference actual

    run 0 "-a:$algorithm" -v:abc
    printf '%s *\n' "$abc" > expected
    cmp expected actual

    printf abc | run 0 "-a:$algorithm" -
    printf '%s *-\n' "$abc" > expected
    cmp expected actual

    run 0 "-a:$algorithm" -j:4 --verify:reference --quiet
    test ! -s actual
    test ! -s error
    run 2 "-a:$algorithm" -k:key --verify:reference
    rg -Fq "Hash algorithm '$algorithm' does not support keyed hashing." error

    sed '/ \*files\/abc$/s/^[0-9a-f]/0/' reference > mismatch
    run 1 "-a:$algorithm" --verify:mismatch
    rg -qx 'files/abc: FAILED' actual
    rg -qx 'files/empty: OK' actual
}

run 0 -l
mv actual providers
touch empty.manifest
run 0 files/abc
printf '900150983cd24fb0d6963f7d28e17f72 *files/abc\n' > expected
cmp expected actual

# Independent values from b3sum and GNU cksum -a crc32b, including a split across the 1 MiB read boundary.
if [[ $profile == modern ]]; then
    check_provider BLAKE3 \
        6437b3ac38465133ffb63b75273a8db548c558465d79db03fd359c6cd5bd9d85 \
        af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262 \
        b7d65b48420d1033cb2595293263b6f72eabee20d55e699d0df1973b3c9deed1 \
        c9b3e89559bb623b5e2dc19daebf3933c1afe5ee5dca08428522e60a40fcb998
else
    check_absent BLAKE3
fi

if [[ $profile == legacy ]]; then
    check_absent CRC32-ISO-HDLC
else
    check_provider CRC32-ISO-HDLC 352441c2 00000000 cbf43926 c6a48b28
fi

echo "Optional provider tests passed ($profile)"
