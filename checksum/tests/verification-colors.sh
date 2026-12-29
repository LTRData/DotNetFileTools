#!/usr/bin/env bash
# Usage: verification-colors.sh COMMAND [ARGUMENTS...]
# Requires the util-linux script command to provide a pseudoterminal.
set -euo pipefail
command=("$@")
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"

printf abc > file
mkdir directory
cat > manifest <<'EOF'
900150983cd24fb0d6963f7d28e17f72 *file
00000000000000000000000000000000 *file
900150983cd24fb0d6963f7d28e17f72 *missing
900150983cd24fb0d6963f7d28e17f72 *directory
EOF

run_terminal() {
    local terminal=$1 capture=$2 status=0 invocation
    shift 2
    printf -v invocation '%q ' "${command[@]}" -j:1 "$@"
    # Ignore the runtime's terminal keypad initialization sequence.
    TERM="$terminal" SHELL=/bin/bash script -qec "${invocation} <manifest 2>diagnostics" /dev/null < /dev/null |
        tr -d '\r' | sed $'s/\033\\[?1h\033=//' > "$capture" || status=$?
    test "$status" -eq 1
}

# Supplying the manifest on stdin leaves only stdout attached to the terminal.
run_terminal xterm-256color colored --verify:-
grep -Fxq $'file: \033[92mOK\033[39m' colored
grep -Fxq $'file: \033[91mFAILED\033[39m' colored
grep -Fxq $'missing: \033[93mNOT FOUND\033[39m' colored
grep -Fq $'directory: \033[91mERROR\033[39m (' colored
grep -Fq 'Verified 4 entries: 1 OK, 1 mismatched, 1 missing, 1 errors, 0 malformed.' diagnostics
if grep -q $'\033' diagnostics; then exit 1; fi

run_terminal xterm-256color quiet --verify:manifest --quiet
tail -n +2 colored > expected
cmp expected quiet

status=0
TERM=xterm-256color "${command[@]}" -j:1 --verify:manifest > redirected 2> diagnostics || status=$?
test "$status" -eq 1
sed -E $'s/\033\\[[0-9]+m//g' colored > expected
cmp expected redirected
if grep -q $'\033' diagnostics; then exit 1; fi

run_terminal dumb plain --verify:manifest
cmp expected plain

echo 'Verification colors passed'
