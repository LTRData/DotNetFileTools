#!/usr/bin/env bash
# Usage: provider-mono.sh /absolute/path/to/net40/checksum.exe [baseline]
set -euo pipefail
export LC_ALL=C.UTF-8
test_dir=$(cd "$(dirname "$0")" && pwd)
binary=$1
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
cp "$(dirname "$binary")"/*.dll .
cp "$binary" checksum.exe
cp "$test_dir/ChunkProbe.cs.txt" ChunkProbe.cs
mcs -target:library -out:ChunkProbe.dll ChunkProbe.cs
mono ./checksum.exe -x:ChunkProbe.dll -l | rg -qx ChunkProbe
mkdir samples
printf '!failure' > samples/bad
cat /dev/null > samples/empty
printf abc > samples/small
head -c 2048001 /dev/zero | tr '\000' a > samples/large
printf '00 *samples/empty\n26 *samples/small\n61 *samples/large\n' | sort > expected
if [[ ${2:-} == baseline ]]; then
    jobs=()
else
    jobs=(-j:4)
fi
timeout 60 mono ./checksum.exe -x:ChunkProbe.dll -a:ChunkProbe "${jobs[@]}" 'samples/*' 2> error | sort > actual
diff -u expected actual
rg -q 'Injected hash update failure' error
if [[ ${2:-} != baseline ]]; then
    mono ./checksum.exe -x:ChunkProbe.dll -a:ChunkProbe -j:4 --verify:expected --quiet
    cp "$test_dir/StreamProbe.cs.txt" StreamProbe.cs
    mcs -out:StreamProbe.exe StreamProbe.cs
    timeout 60 mono StreamProbe.exe ./checksum.exe
fi
echo 'Custom provider passed'
