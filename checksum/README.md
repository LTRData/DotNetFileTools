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

## Optional algorithms

Use `-l` to list providers available on the current runtime. The bundled
opt-in providers use the following names and targets. CryptoConfig aliases
and matching providers in loaded assemblies take precedence over the
bundled providers.

| Algorithm | `-a` value | Targets |
| --- | --- | --- |
| Unkeyed BLAKE3, 256-bit output | `BLAKE3` | .NET 10 and .NET 11 |
| CRC-32/ISO-HDLC | `CRC32-ISO-HDLC` | .NET 10, .NET 11, and .NET Standard 2.1 |

BLAKE3 uses the [managed Blake3 package](https://www.nuget.org/packages/Blake3/3.0.2)
and one hash worker per file. CRC-32/ISO-HDLC uses [System.IO.Hashing](https://www.nuget.org/packages/System.IO.Hashing/10.0.1)
and prints the numeric checksum as eight lowercase hex digits. For
example, the ASCII bytes `123456789` produce `cbf43926`. Use CRC for
accidental corruption checks. Both providers use the regular checksum
record format and take no key.

```sh
checksum -a:BLAKE3 sample.bin > checksums.txt
checksum -a:BLAKE3 --verify:checksums.txt
checksum -a:CRC32-ISO-HDLC sample.bin
```

## Verify manifests

Select the same algorithm and key used to create the manifest. Verification
accepts one manifest, either a filename or stdin with `--verify:-`. Use
`--help` on its own for syntax. Verification accepts `-a`, `-k`, `-x`,
`-j` and `--quiet`. Disk manifests default to at most four concurrent file
jobs, with the processor count as an additional limit. Verification from
stdin or a named pipe processes each entry before reading the next one,
even with `-j:N`, so it can report an output failure while the producer
still holds the input open.
`-j:1` preserves manifest order.
`--quiet` suppresses successful records and the all-success summary.

Each record contains lowercase or uppercase hex, a space followed by an
asterisk or a second space, and the literal filename. Verification accepts
UTF-8 with an optional BOM, LF and CRLF, and a final line without a newline.
It skips empty lines and limits each line to 65,536 UTF-16 code units.
Convert manifests from legacy console encodings or UTF-16 to UTF-8 before
verifying. A leading backslash marks a GNU-style escaped record. Inside
its filename, `\\`, `\r` and `\n` represent a backslash, carriage return
and newline respectively. Generation uses this form for filenames with
carriage returns or newlines. Regenerate older manifests for these names.
Verification reports an ambiguous unescaped CRLF record when the
carriage-return-suffixed path also exists. Output from `-v` or `-c`
falls outside the disk manifest format.
[GNU checksum output modes](https://www.gnu.org/software/coreutils/manual/html_node/cksum-output-modes.html)

Paths are resolved from the working directory. Absolute paths and paths
with `..` can refer to files outside the manifest directory. Verification
opens files read-only, preserves the platform's path syntax, and treats
wildcards and a filename of `-` literally. Use manifests from a trusted source
when deciding which paths to read. A digest alone cannot authenticate who
created the manifest, and files may change while being read.

Results go to stdout. On an interactive terminal, the executable colors the
status label green for `OK`, yellow for `NOT FOUND`, and red for `FAILED`
or `ERROR`. Redirected and embedded verification output stays plain.
Manifest diagnostics and totals go to stderr. Valid
entries are checked even when other lines are malformed. A read or decoding
error ends manifest input.

The executable checks writes to redirected standard handles. Embedded
calls to `Program.Main` or `Program.UnsafeMain` use the host's configured
`Console.Out` and `Console.Error` writers. An embedded writer can report
an output failure by throwing.

| Exit code | Meaning |
| --- | --- |
| 0 | At least one entry was checked and every entry verified. |
| 1 | At least one file was missing, unreadable, failed to hash, or had a mismatched digest. |
| 2 | Invocation, manifest, or output error, including an empty manifest. Takes precedence over code 1. |
