#!/usr/bin/env bash
# Usage: benchmark-jobs.sh FIXTURE_DIR CANDIDATE_DLL [REPETITIONS]
# Populate FIXTURE_DIR with benchmark.sh first.
set -euo pipefail
export LC_ALL=C
fixture=$1 candidate=$2 repetitions=${3:-3}
cd "$fixture"
test -f ready

for workload in large small; do
    sha256sum -b "$workload"/* | sort > "$workload.expected"
    for jobs in 1 2 4 8 16; do
        dotnet "$candidate" -a:SHA256 "-j:$jobs" "$workload/*" | sort > jobs.actual
        cmp "$workload.expected" jobs.actual
    done
    dotnet "$candidate" -a:SHA256 --verify:"$workload.expected" --quiet
done

echo 'run,mode,workload,jobs,sink,wall_s,user_s,system_s,peak_rss_kib' >&2
for ((run=1; run<=repetitions; run++)); do
    for workload in large small; do
        for jobs in 1 2 4 8 16; do
            /usr/bin/time -f "$run,generation,$workload,$jobs,null,%e,%U,%S,%M" \
                dotnet "$candidate" -a:SHA256 "-j:$jobs" "$workload/*" > /dev/null
        done
        /usr/bin/time -f "$run,generation,$workload,4,file,%e,%U,%S,%M" \
            dotnet "$candidate" -a:SHA256 -j:4 "$workload/*" > jobs.out
        /usr/bin/time -o verification.time -f "$run,verification,$workload,4,file,%e,%U,%S,%M" \
            dotnet "$candidate" -a:SHA256 -j:4 --verify:"$workload.expected" > verification.out 2> verification.err
        cat verification.time >&2
        test "$(wc -l < verification.out)" -eq "$(wc -l < "$workload.expected")"
    done
done
