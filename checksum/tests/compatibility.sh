#!/usr/bin/env bash
# Pass the executable command as arguments, for example dotnet /absolute/path/checksum.dll.
set -euo pipefail
export LC_ALL=C.UTF-8
cmd=("$@")
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
mkdir -p inputs/nested
touch inputs/empty
printf abc > 'inputs/nested/file with spaces æ'
for size in 1 63 64 65 4095 4096 4097 1048575 1048576 1048577 2100021; do
    head -c "$size" /dev/urandom > "inputs/file.$size"
done
find inputs -type f -print0 | xargs -0 sha256sum -b | sort > expected
"${cmd[@]}" -a:SHA256 -s 'inputs/*' | sort > actual
cmp expected actual
printf '900150983cd24fb0d6963f7d28e17f72 *-\n' > expected
printf abc | "${cmd[@]}" - > actual
cmp expected actual
printf abc | "${cmd[@]}" > actual
test ! -s actual
printf '900150983cd24fb0d6963f7d28e17f72 *\n' > expected
"${cmd[@]}" -v:abc > actual
cmp expected actual
printf '{ 0x90, 0x01, 0x50, 0x98, 0x3c, 0xd2, 0x4f, 0xb0, 0xd6, 0x96, 0x3f, 0x7d, 0x28, 0xe1, 0x7f, 0x72 };  // \n' > expected
"${cmd[@]}" -c -v:abc > actual
cmp expected actual
expected_hash=$(printf abc | openssl dgst -sha256 -hmac key)
printf '%s *inputs/nested/file with spaces æ\n' "${expected_hash##* }" > expected
"${cmd[@]}" -a:HMACSHA256 -k:key 'inputs/nested/file with spaces æ' > actual
cmp expected actual
"${cmd[@]}" -a:HMACSHA256 inputs/empty > actual
printf "Hash algorithm 'HMACSHA256' requires key.\n" > expected
cmp expected actual
"${cmd[@]}" missing > actual 2> error
test ! -s actual
printf "File 'missing' not found\n" > expected
cmp expected error
echo 'Generation compatibility passed'
