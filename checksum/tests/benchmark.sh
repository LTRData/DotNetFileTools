#!/usr/bin/env bash
# Usage: benchmark.sh FIXTURE_DIR BASELINE_DLL CANDIDATE_DLL [REPETITIONS]
# Use a dedicated local disk directory. It must not contain unrelated files.
set -euo pipefail
export LC_ALL=C
fixture=$1 baseline=$2 candidate=$3 repetitions=${4:-5}
mkdir -p "$fixture"
cd "$fixture"
if [[ ! -f ready ]]; then
    mkdir -p large small
    # Fixed pseudorandom fixtures, allocated on disk.
    for i in {0..7}; do
        head -c 268435456 /dev/zero |
            openssl enc -aes-128-ctr -K 00000000000000000000000000000000 \
                -iv "$(printf '%032x' "$i")" -nosalt > "large/$i"
    done
    cat large/{0..3} > single
    for ((i=0; i<2000; i++)); do
        dd if=large/0 bs=4096 skip="$i" count=1 status=none > "small/$i"
    done
    touch ready
fi

measure() {
    local run=$1 label=$2 workload=$3 algorithm=$4
    shift 4
    /usr/bin/time -f "$run,$label,$workload,$algorithm,%e,%U,%S,%M" \
        dotnet "$@" > /dev/null
}

echo 'run,version,workload,algorithm,wall_s,user_s,system_s,peak_rss_kib' >&2
for algorithm in MD5 SHA256 SHA512; do
    for workload in single 'large/*' 'small/*'; do
        dotnet "$baseline" "-a:$algorithm" "$workload" | sort > baseline.out
        dotnet "$candidate" "-a:$algorithm" "$workload" | sort > candidate.out
        cmp baseline.out candidate.out
        for ((run=1; run<=repetitions; run++)); do
            measure "$run" baseline "$workload" "$algorithm" "$baseline" "-a:$algorithm" "$workload"
            measure "$run" candidate "$workload" "$algorithm" "$candidate" "-a:$algorithm" "$workload"
        done
    done
done
