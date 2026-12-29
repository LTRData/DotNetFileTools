#!/usr/bin/env bash
# Pass the absolute path and runtime for a built checksum executable.
set -euo pipefail
export LC_ALL=C.UTF-8
cmd=("$@")
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
mkdir manifests
printf abc > file
for name in '-' '*literal' ' leading æ ' $'tab\tname' 'back\slash'; do
    cp file "./$name"
done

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

digest=BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD
printf '\357\273\277%s  file\r\n\r\n%s *-\n%s **literal\n%s * leading æ \n%s *tab\tname\n%s *back\\slash' \
    "$digest" "$digest" "$digest" "$digest" "$digest" "$digest" > manifests/valid
cat > expected <<'RECORDS'
file: OK
-: OK
*literal: OK
 leading æ : OK
tab\u0009name: OK
back\slash: OK
RECORDS
run 0 --verify:manifests/valid -j:1 -a:SHA256
cmp expected actual
sort -o expected expected
run 0 -a:SHA256 -j:4 --verify:- < manifests/valid
sort -o actual actual
cmp expected actual
run 0 -a:SHA256 -j:8 --verify=manifests/valid --quiet
test ! -s actual && test ! -s error

"${cmd[@]}" -a:SHA256 file > manifests/generated
run 0 -a:SHA256 --verify:manifests/generated
run 0 -a:SHA256 --verify:manifests/generated -j:1
cat actual error > expected
"${cmd[@]}" -a:SHA256 --verify:manifests/generated -j:1 > merged 2>&1
cmp expected merged

mkdir escaped
cp file escaped/file
cp file $'escaped/file\r'
cp file $'escaped/back\\slash\nname'
"${cmd[@]}" -a:SHA256 -j:1 $'escaped/file\r' $'escaped/back\\slash\nname' > manifests/escaped
sha256sum -b $'escaped/file\r' $'escaped/back\\slash\nname' > manifests/gnu-escaped
cmp manifests/gnu-escaped manifests/escaped
run 0 -a:SHA256 -j:1 --verify:manifests/gnu-escaped
rg -Fqx 'escaped/file\u000d: OK' actual
printf changed > $'escaped/file\r'
run 1 -a:SHA256 -j:1 --verify:manifests/escaped
rg -Fqx 'escaped/file\u000d: FAILED' actual
printf '%s *escaped/file\r\n' "$digest" > manifests/ambiguous
run 2 -a:SHA256 -j:1 --verify:manifests/ambiguous
rg -q 'ambiguous carriage return' error
test ! -s actual

printf '%s *%s/file\n%s *../file\n' "$digest" "$fixture" "$digest" > manifests/absolute
(
    cd manifests
    cp ../file ./file
    run 0 -a:SHA256 --verify:absolute
)
printf '%064d *file\n%s *missing\n%s *file\n' 0 "$digest" "$digest" > manifests/mixed
run 1 -a:SHA256 --verify:manifests/mixed --quiet -j:1
printf 'file: FAILED\nmissing: NOT FOUND\n' > expected
cmp expected actual
printf 'bad\n' >> manifests/mixed
run 2 -a:SHA256 --verify:manifests/mixed -j:1
rg -q 'manifests/mixed:4:' error
printf '%s *\n%s ?file\nG%s *file\n\\%s *file\\z\n \n' \
    "$digest" "$digest" "${digest:1}" "$digest" > manifests/malformed
run 2 -a:SHA256 --verify:manifests/malformed
test ! -s actual
for line in 1 2 3 4 5; do rg -q "manifests/malformed:$line:" error; done
printf '\377\376\300\257' > manifests/bad-encoding
run 2 -a:SHA256 --verify:manifests/bad-encoding
test ! -s actual
{
    head -c 70000 /dev/zero | tr '\000' x
    printf '\n%s *file\n' "$digest"
} > manifests/overlong
run 2 -a:SHA256 --verify:manifests/overlong
rg -q 'line exceeds 65536' error
rg -q '^file: OK$' actual
touch manifests/empty
run 2 --verify:manifests/empty
run 2 --verify:manifests/missing
run 2 --verify:manifests
run 2 --verify:manifests/generated -a:no-such-hash
run 2 --verify:manifests/generated -a:HMACSHA256
run 2 --verify:manifests/generated -a:SHA256 -k:key
run 2 --verify:manifests/generated -j:0
run 2 --verify
run 2 --verify:
run 2 --verify --verify:manifests/generated
run 2 --verify:manifests/generated --verify:manifests/generated
run 2 --quiet
run 2 --verify:manifests/generated --quiet:yes
for conflict in -c -l -s -v:value --help file; do
    run 2 --verify:manifests/generated "$conflict"
done

hmac=$(openssl dgst -sha256 -hmac key file)
printf '%s *file\n' "${hmac##* }" > manifests/hmac
run 0 --verify:manifests/hmac -a:HMACSHA256 -k:key
run 1 --verify:manifests/hmac -a:HMACSHA256 -k:wrong
for ((index=0; index<5000; index++)); do
    printf '%s *file\n' "$digest"
done > manifests/many
run 0 -a:SHA256 -j:8 --verify:manifests/many
test "$(wc -l < actual)" -eq 5000
test "$(sort -u actual)" = 'file: OK'
if [[ -c /dev/full ]]; then
    status=0
    timeout 60 "${cmd[@]}" -a:SHA256 --verify:manifests/generated >/dev/full 2>error || status=$?
    test "$status" -eq 2
    status=0
    timeout 60 "${cmd[@]}" -a:SHA256 --verify:manifests/generated >actual 2>/dev/full || status=$?
    test "$status" -eq 2

    truncate -s 64M stream-file
    sha256sum -b stream-file > manifests/stream
    mkfifo manifest.pipe
    for source in - manifest.pipe; do
        { cat manifests/stream; exec sleep 12; } > manifest.pipe &
        producer=$!
        status=0
        if [[ $source == - ]]; then
            timeout 6 "${cmd[@]}" -a:SHA256 -j:4 --verify:- < manifest.pipe >/dev/full 2>error || status=$?
        else
            timeout 6 "${cmd[@]}" -a:SHA256 -j:4 "--verify:$source" >/dev/full 2>error || status=$?
        fi
        kill "$producer" 2>/dev/null || true
        wait "$producer" 2>/dev/null || true
        test "$status" -eq 2
    done
fi
status=0
timeout 60 "${cmd[@]}" -a:SHA256 --verify:manifests/many 2>error | head -n 0 || status=$?
test "$status" -eq 2
echo 'Manifest verification passed'
