# checksum

Calculate a checksum for each matching file. MD5 is the default. Use
`-a:SHA256` for SHA-256, or `-a:HMACSHA256 -k:key` for a keyed digest.
Put options before positional inputs. Quote patterns to let checksum expand
them, and use `-s` to search subdirectories.

```sh
checksum -j:4 -a:SHA256 -s '*' > ../checksums.txt
checksum -a:SHA256 --verify:../checksums.txt
checksum -a:SHA256 -j:1 --quiet --verify:- < ../checksums.txt
```

Write the manifest outside the scanned tree or exclude it with your pattern.
Shell redirection creates the file before checksum enumerates the inputs.

Without `-j`, generation retains its existing scheduling. A single pattern
is processed serially and multiple arguments can run in parallel. Explicit
`-j:N` limits concurrent file jobs across all patterns. `-j:1` processes
matches in enumeration order. Parallel jobs write results as they finish.
Overlapping patterns produce duplicate records. In explicit job mode, files
discovered before an enumeration error can still produce output. Generation
treats a positional `-` as stdin and processes each stdin reference serially.
Each active worker uses up to one application read buffer plus its stream
and hash provider state.

## Verify manifests

Select the same algorithm and key used to create the manifest. Verification
accepts one manifest, either a filename or stdin with `--verify:-`. Use
`--help` on its own for syntax. Verification accepts `-a`, `-k`, `-x`,
`-j` and `--quiet`. It defaults to at most four concurrent file jobs, with
the processor count as an additional limit. `-j:1` preserves manifest order.
`--quiet` suppresses successful records and the all-success summary.

Each record contains lowercase or uppercase hex, a space followed by an
asterisk or a second space, and the literal filename. Verification accepts
UTF-8 with an optional BOM, LF and CRLF, and a final line without a newline.
It skips empty lines and limits each line to 65,536 UTF-16 code units.
Convert manifests from legacy console encodings or UTF-16 to UTF-8 before
verifying. GNU escaped records, filenames containing newlines, and output
from `-v` or `-c` are outside this format.

Paths are resolved from the working directory. Absolute paths and paths
with `..` can refer to files outside the manifest directory. Verification
opens files read-only, preserves the platform's path syntax, and treats
wildcards and a filename of `-` literally. Use manifests from a trusted source
when deciding which paths to read. A digest alone cannot authenticate who
created the manifest, and files may change while being read.

Results go to stdout. Manifest diagnostics and totals go to stderr. Valid
entries are checked even when other lines are malformed. A read or decoding
error ends manifest input. As with generation, an active synchronous read of
an unresponsive input can delay shutdown.

| Exit code | Meaning |
| --- | --- |
| 0 | At least one entry was checked and every entry verified. |
| 1 | At least one file was missing, unreadable, failed to hash, or had a mismatched digest. |
| 2 | Invocation, manifest, or output error, including an empty manifest. Takes precedence over code 1. |
