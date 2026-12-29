# `checksum`: performance and verification implementation plan

**Project:** LTRData/DotNetFileTools · `checksum`  
**Date:** 2026-12-29  
**Status:** Proposed implementation plan; no source changes or benchmark results yet.  
**Audience:** Maintainer and coding agents implementing and reviewing the work.

## 1. Objectives and scope

Improve the existing cross-platform checksum utility without compromising its small size, simplicity, support for arbitrary .NET hash providers, or interoperability with existing checksum files.

1. Improve sequential throughput for one large file through explicit buffer management.
2. Parallelize individual files, not just command-line arguments, with bounded resource use.
3. Reduce overhead for large collections of small files.
4. Add verification of previously generated checksum manifests using the same hashing engine.
5. Investigate overlapping I/O and hashing, multiple digests in one pass, and intrinsically parallel algorithms in separate follow-up stages.
6. Measure results against the original implementation and preserve all supported target frameworks.

The first production increment should not introduce new native dependencies, a new general-purpose hashing library, changes to other tools, a new command-line parser, a release, package publishing, or signing changes. Preserve MD5 as the existing default (not a recommendation for security-sensitive integrity). Treat performance hypotheses as unverified until measured.

## 2. Baseline and repository constraints

The inspected sources are:

- [checksum/Program.cs](https://github.com/LTRData/DotNetFileTools/blob/master/checksum/Program.cs), inspected blob `e96c06915b4008c3adf66c316ac8c6fa5b56aa26`.
- [checksum/checksum.csproj](https://github.com/LTRData/DotNetFileTools/blob/master/checksum/checksum.csproj), inspected blob `7f749909943e00cd7456e87b1b30282a587ac267`.
- [AGENTS.md](https://github.com/LTRData/DotNetFileTools/blob/master/AGENTS.md), [README.md](https://github.com/LTRData/DotNetFileTools/blob/master/README.md), [ARCHITECTURE.md](https://github.com/LTRData/DotNetFileTools/blob/master/ARCHITECTURE.md), [BUILD.md](https://github.com/LTRData/DotNetFileTools/blob/master/BUILD.md), [CONTRIBUTING.md](https://github.com/LTRData/DotNetFileTools/blob/master/CONTRIBUTING.md).
- [HashAlgorithm implementation in dotnet/runtime main](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/HashAlgorithm.cs) and [buffered FileStream strategy](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Private.CoreLib/src/System/IO/Strategies/BufferedFileStreamStrategy.cs), inspected as references, not as proof of the behavior of every deployed runtime.

Before editing, read the current repository and applicable global agent instructions, verify branch/commit and relevant changes, inspect `.editorconfig` and the actual `LTRData.Extensions` command-line parser behavior. Record resolved package versions because dependencies float. Preserve `net40`, `netstandard2.1`, `net10.0`, `net11.0`, nullable correctness, and existing public static method signatures unless explicitly approved. .NET Standard is a compatibility target, not a standalone runtime.

### Current behavior

- `UnsafeMain` uses `CommandLineParser.ParseCommandLine`; existing options include `-a`, `-k`, `-s`, `-x`, `-l`, `-v`, `-c`; default MD5; `-` denotes stdin.
- `Parallel.ForEach` schedules positional arguments when there are multiple arguments. `PrintCheckSumForFiles` calls `Directory.GetFiles` per pattern and hashes that pattern's files serially. A quoted recursive wildcard is therefore serial.
- `PrintCheckSumForFile` resolves/creates a `HashAlgorithm` instance per file, configures keyed providers with UTF-8 bytes, opens a read-only stream using `FileShare.Read | FileShare.Delete` and `FileOptions.SequentialScan`, then calls `ComputeHash(Stream)`.
- Buffer size currently derives from the digest length in bits times 8192: MD5 1 MiB, SHA1 1.25 MiB, SHA256 2 MiB, SHA512 4 MiB. This is the FileStream buffer, not necessarily the actual hashing chunk size.
- The inspected modern runtime `ComputeHash(Stream)` rents approximately 4 KiB and loops reading and hashing. An explicit large application buffer can avoid the extra buffered copy and reduce hash update calls. Verify this against the exact runtime versions used for testing.
- `CreateHashProvider` tries `HashAlgorithm.Create(alg)` first, then reflects over loaded assemblies for matching provider types and suffixes. Loading assemblies with `-x` and listing providers with `-l` must continue to work.
- Output already writes one complete formatted string at a time: lowercase hexadecimal followed by ` *` and the filename, or existing `-c` formatting. Errors use a mixture of stdout/stderr and console colors; outer error handling is part of the current observable behavior.

## 3. Compatibility contract and CLI design

### 3.1 Existing commands

Existing successful invocations, exact digest bytes, casing, spacing, output encoding, filename spelling, legacy code formatting, algorithm/provider selection precedence, UTF-8 string and HMAC semantics must remain compatible. Retain the current file open mode, sharing flags and read-until-EOF semantics; do not silently use the initial length as the limit for an input that changes while being read. Do not follow a different symlink policy or deduplicate overlapping input patterns implicitly.

Current error destinations, diagnostics, option ordering, exit behavior, empty argument handling and public entry points must be characterized through baseline tests. Do not slip unrelated cleanup or exit-code fixes into generation mode. Preserve provider listing and assembly loading behavior. For unusual legacy combinations, document and test the behavior rather than redesigning them incidentally.

### 3.2 Proposed new options

| Option | Proposed semantics |
|---|---|
| `-j:N` | Positive integer maximum number of concurrent file hashing jobs. `-j:1` is fully serial. Reject zero, negative, overflow and malformed values. |
| `--verify:MANIFEST` | Verify each file listed in an existing manifest instead of generating checksums. `--verify:-` reads the manifest from stdin. |
| `--quiet` | Verification only: suppress successful per-file records and success summary; preserve errors and failure exit status. Optional if implementation scope must be reduced. |

Use the existing parser and its actual supported separators/prefix conventions; these spellings are proposals. Add parser-level tests before committing the public syntax. Avoid collision with existing `-c` and `-v`.

Examples (quote wildcards intentionally when delegating expansion to the utility):

```sh
checksum -j:4 -a:SHA256 -s '*' > /some/other/directory/checksums.txt
checksum -a:SHA256 -j:8 --verify:/some/other/directory/checksums.txt
checksum -j:1 -a:SHA256 --verify:/some/other/directory/checksums.txt
cat /some/other/directory/checksums.txt | checksum -a:SHA256 --verify:-
checksum -a:SHA256 --verify:/some/other/directory/checksums.txt --quiet
```

Generate the manifest outside the scanned directory or exclude it by choosing an appropriate pattern. Shell redirection creates/truncates the output file before enumeration begins; the utility cannot reliably infer what redirected stdout refers to across platforms.

### 3.3 Default concurrency and ordering

Initial PR: preserve the default scheduling policy for legacy generation (one input pattern serial, multiple arguments parallel); explicit `-j:N` uses the improved flattened scheduler. Verification may use a conservative bounded default (candidate `min(4, max(1, Environment.ProcessorCount))`) with `-j:1` available. Do not create two wholly separate hashing engines merely to preserve scheduling compatibility.

After benchmarks and maintainer review, consider enabling bounded flattened scheduling by default for generation as well. A default of up to four workers is a candidate, not an asserted optimum. Explicit `-j:1` must always perform enumeration-order processing; for parallel mode, emit completed records in completion order. If preserving original wildcard enumeration order by default is important for downstream scripts, retain the compatibility policy or expose a separately approved ordered mode. Avoid an unbounded reorder buffer. Do not sort input or hide duplicate occurrences.

### 3.4 Verification-specific exit codes

- **0:** at least one valid entry processed and all entries verified successfully.
- **1:** one or more valid entries did not verify (missing/unreadable file, hash failure, digest mismatch).
- **2:** invocation/configuration/manifest error (unsupported algorithm, missing key, invalid text, malformed entry, manifest open/read failure, empty/no usable entries). If both entry failures and manifest errors occur, 2 takes precedence.

These are deliberately proposed for verification only. Use a scoped return/status mechanism from the verification command without breaking existing `Main`/`UnsafeMain` consumers; test real subprocess exit codes. A malformed manifest must never produce a success exit code. Cancellation/output failures must never produce a false success either. Avoid `Environment.Exit` inside worker code; dispose/finish first.

## 4. Shared architecture

Keep responsibilities local to `checksum`; no framework shared with independent tools. Suggested decomposition (names illustrative, adjust to repository style):

- **Options / operation context:** immutable snapshot of selected algorithm, key, format, degree of parallelism and operation mode at the proper point in legacy parsing.
- **Input enumeration:** convert file patterns into individual file work items; preserve original display name and path, source pattern/line number for diagnostics, duplicates, and stdin identity. Separate manifest parser supplies equivalent entries with expected digest bytes.
- **Provider factory:** preserve existing selection and key validation, resolve reusable information once where safe, construct/configure independent provider instances. Never share hash state across files concurrently.
- **Hash engine / worker context:** reusable buffer, algorithm context, read-only stream handling, sequential append/finalization, result/exception conversion.
- **Scheduler:** bounded work concurrency, lazy input admission, cancellation/exception cleanup, serial stdin handling.
- **Result writer:** preserve current generation output, provide verification status records, serialize complete output/diagnostic operations, maintain aggregate verification status.

Conceptually:

```text
CLI file patterns -> file enumerator -----+
                                         +-> bounded scheduler -> hash workers -> result writer
Manifest file -> parser/validation -------+
```

A work item includes original display name, path to open, optional expected digest, and manifest line/pattern identity as appropriate. For verification, a filename equal to `-` means a literal disk filename, not the stdin data sentinel. Use a distinct explicit input kind internally rather than overloading the path string. A result includes digest or classified error and comparison status. Never return pooled storage in a result without transferring its ownership; a digest must remain valid until output is complete.

Keep the original `PrintCheckSumForFile`, `PrintCheckSumForFiles`, `PrintCheckSumForData`, `PrintChecksum`, `CreateHashProvider` and related public methods as compatible wrappers as needed. No new public reusable API unless justified.

## 5. Stage P0 — characterization, tests and performance baseline

1. Record baseline commit SHA, SDK/runtime versions, OS/architecture, dependencies, CPU configuration and storage location.
2. Create deterministic independent fixtures in disposable directories (C# or shell/PowerShell helpers, no unnecessary runtime dependencies). Include empty files, partial reads, files around hashing and I/O chunk boundaries, Unicode/space filenames, duplicates, recursive patterns, stdin, `-v`, `-c`, keyed and custom provider cases, and missing/unreadable inputs.
3. Capture subprocess stdout/stderr, exit status, output bytes/encoding and non-deterministic ordering rules. Test `-x` loading and `-l` listing using a small test provider when feasible.
4. Provide a repeatable harness comparing baseline and candidate executables built in Release. Use unique build outputs because Directory.Build.props shares output directories. Compare output correctness before measuring throughput. For parallel runs, compare a multiset of complete records, not a set that would miss duplicates.
5. Record baseline performance using the matrix in section 12. Do not optimize the test harness instead of the tool; measure command wall time as well as isolated steady-state work where useful.

**Gate P0:** baseline characterization and benchmark instructions reproducible; independent expected digests pass; known baseline behavior/limitations documented; no production behavior modified.

## 6. Stage P1a — shared engine and explicit buffers

### Implementation

Extract a sequential worker routine from the existing hashing/printing loop. Replace the internal `ComputeHash(Stream)` chunking for normal operation with an explicit read loop using the existing `HashAlgorithm.TransformBlock`/`TransformFinalBlock` API, which is available on legacy targets. For example (illustrative, not final patch):

```csharp
int bytesRead;
while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) > 0)
{
    algorithm.TransformBlock(buffer, 0, bytesRead, null, 0);
}
algorithm.TransformFinalBlock(buffer, 0, 0);
return algorithm.Hash!;
```

Check legacy implementation behavior for a null output buffer; where needed use the same input/output array and offset without introducing unnecessary copying. Always finalize once, including empty inputs. The loop must correctly handle short reads and never hash stale bytes or unused buffer capacity. Treat a read returning zero as EOF according to the stream contract. Never assume that the full buffer was filled or that stream length/seek are supported. Preserve the hash provider's input byte sequence, not merely its total byte count.

Use the same generic provider path for dynamically loaded classes and keyed hashes. Validate conventional providers and test a conforming custom provider with varied chunk sizes. Do not assume `HashAlgorithm` implementations accept concurrent calls, or change algorithm names or digest semantics as an optimization. If a custom provider requires the old path in practice, investigate and document compatibility before deciding on fallback.

Benchmark 64 KiB, 256 KiB, 1 MiB, 2 MiB, 4 MiB and optionally 8 MiB application buffers. Select a documented measured default independent of digest length (1 MiB is an initial candidate). For ordinary files consider bypassing FileStream's own buffering with a supported small/disabled buffer setting when reading large application blocks; retain SequentialScan and existing sharing policy. Do not disable internal buffering for stdin or special streams without validation. Retain the old implementation for benchmark comparison on the baseline branch, rather than a permanent undocumented production switch.

Reuse one buffer per logical worker/partition; allocate lazily for actual reads. On `net40`, reuse ordinary byte arrays; on modern compatible targets, compare `ArrayPool<byte>` against worker-owned arrays. If pooled, return in finally even after read/hash failures and clear used data before returning (or otherwise ensure no stale sensitive bytes cross ownership boundaries). Avoid per-file large object heap allocation and per-small-file buffer initialization. A worker owns its buffer until completion. Do not reuse the buffer until the current provider has consumed it.

Benchmark independently of parallelism using one worker. Consider a separate tiny-file fast path only if measurements justify the added code. Do not blindly choose static `HashData(Stream)` as a fast path: measure actual read chunking and preserve arbitrary provider support.

**Gate P1a:** unchanged generation semantics for baseline cases, exact digests across buffer boundaries/providers, no unsupported API on legacy targets, no read-only regressions, benchmark results isolate buffer and copy/call reductions. Retain or revise changes based on measured benefit.

## 7. Stage P1b — provider and small-file overhead

- Separate provider discovery from instance construction. Resolve reflection fallback types/constructors once per effective operation context where practical; respect `HashAlgorithm.Create` / CryptoConfig mappings and provider precedence. Avoid permanently caching misses or overriding custom aliases; newly loaded assemblies or configuration changes must be considered. Do not replace CryptoConfig with a hardcoded switch that changes semantics.
- Begin with an independent instance per file (including custom providers). Cache discovery metadata/factory where semantics permit, not mutable hash state. Consider one provider instance per worker only for tested providers with known-safe initialization/reuse, including HMAC. `CanReuseTransform` is a necessary signal, not a reason to trust arbitrary provider subclasses. Discard/recreate on any error or failed reset. Verify repeated empty/nonempty files, key changes, alternating sizes and failure-then-success cases. Remove reuse if it yields negligible benefit.
- Encode key bytes once per context, configure independent keyed providers, never log secrets. Do not accept a missing key or apply a key to an unkeyed algorithm differently from the original generation mode. Avoid mutating shared key arrays; clear owned sensitive buffers on disposal where appropriate.
- Investigate direct-open for unambiguous single literal filenames only after measuring enumeration overhead. The existing pattern handling has platform-dependent casing/wildcard/path/display semantics; don't optimize it in a way that changes matches or diagnostics. Defer if equivalence is hard to establish.
- Avoid allocating unnecessary strings or intermediate hex arrays in the output path only if profiling shows a meaningful bottleneck. Preserve exact formatting including lowercase hexadecimal and `-c` output.

**Gate P1b:** equivalent results and provider behavior even after injected exceptions; reduced allocations or improved small-file throughput demonstrated; dynamic providers not excluded.

## 8. Stage P1c — bounded file-level concurrency

### Scheduling

For explicit `-j:N` and the new verification mode, flatten pattern expansion into individual jobs. Use `Directory.EnumerateFiles` for streaming and a simple `Parallel.ForEach` implementation with `ParallelOptions.MaxDegreeOfParallelism` and local worker state where practical (`net40` compatible). If partitioner prefetch or per-pattern error handling cannot meet bounds, use a small bounded `BlockingCollection` producer/consumer design; do not introduce channels or async infrastructure just for preference. No task per file or materializing an arbitrarily large full list.

- One file job owns one worker buffer and one hash state. Explicit concurrency is a maximum, never a promise to occupy N cores.
- Bound the number of open input streams, worker buffers, queued jobs, and completed-but-unwritten results. Memory scales with worker count and buffer size plus bounded queue/enumerator overhead, not file count. Document that a 1 MiB buffer × 8 jobs is approximately 8 MiB of application buffers, not total process RSS.
- Preserve multiple patterns, overlapping patterns/duplicates, recursive enumeration and current display-name adjustment (`.\` handling); do not introduce global sorting or new symlink traversal semantics.
- `Directory.EnumerateFiles` can yield valid entries before failing, whereas `GetFiles` may fail before any results. For legacy default mode retain the original eager-per-pattern behavior if required for compatibility, or explicitly approve the partial-progress change. For new flattened mode document partial progress, catch failures at pattern boundaries (including enumerator MoveNext), and continue independent patterns. An enumeration/open error must never silently terminate unrelated work.
- Treat stdin as a special serial producer/consumer boundary. No simultaneous reads of the same handle. Preserve established single stdin behavior and characterize multiple `-` references; reject or serialize them in a clearly documented way rather than accidentally hashing racing fragments. For special/non-regular potentially blocking inputs, avoid speculative reads or changes to their semantics.
- Use one synchronized writer or a small shared output lock for complete records and grouped console color/reset diagnostics. Do not hold the lock while reading/hashing. Preserve separate stdout and stderr routing; no claim of total ordering between streams redirected independently. Completion-order writing should require no whole-manifest retention.
- Handle exceptions per file; dispose streams/providers and worker buffers in finally. If enumeration or output fails fatally, stop admitting work, signal cancellation, drain/join active operations, and report the failure without deadlock. Never print a digest for incomplete data. Test finite/infinite/slow stdin cases with time-bounded subprocess tests.

**Gate P1c:** same digest multiset for `-j:1/2/4/8`, quoted wildcards, shell expansion and recursion; bounded resources over large collections; no interleaved records; no loss/duplication; missing/unreadable inputs do not stop unrelated files. Review any existing-default compatibility change separately.

## 9. Stage P1d — checksum manifest verification

### 9.1 Input grammar

Support the existing generation format, with interoperable GNU text-mode separator:

```text
<even, nonempty hexadecimal digest><space><asterisk><nonempty filename>
<even, nonempty hexadecimal digest><space><space><nonempty filename>
```

The digest must contain only hex characters and exactly the selected provider's expected digest length (in bytes, taking its advertised HashSize contract into account). Accept uppercase and lowercase hex; compare decoded bytes. Consume exactly the two-character separator after the hex token. Do not `Split` on whitespace or `Trim()` the filename; preserve all spaces, tabs where valid, leading asterisk after the separator, and all other literal characters. `*` is the binary-mode marker in the format, not a wildcard; open the referenced file literally, never expand it.

Accept CRLF and LF, final line without newline, UTF-8 with or without BOM; consider BOM-detected UTF-16 for manifests written by older Windows PowerShell, but do not guess arbitrary legacy encodings. Validate decoding (no silent replacement of invalid UTF-8) and document platform/runtime encoding caveats, including older console encodings. Ignore genuinely empty lines; do not invent comment syntax that could hide malformed records. Treat whitespace-only lines as malformed unless explicitly documented otherwise. Preserve line numbers. Reasonably bound line length against unreasonable inputs without truncation; decide/document limit based on supported paths and digest lengths. Stream line-by-line, not `ReadAllLines`.

Existing `-c` code output and `-v` string output (empty filename) are not disk-file manifests. Reject them explicitly or as malformed; do not infer missing filenames. Existing generation does not implement GNU escaped-newline/backslash records; initially reject GNU escaped lines (leading `\` before digest) with a diagnostic unless deliberately implementing their exact grammar with independent tests. Unix filenames containing literal newline cannot round-trip through the current line-based format; document limitation and defer any generation escaping change to an explicitly compatible feature. For conventional paths with literal backslashes, do not globally replace separators.

### 9.2 Algorithm and key

Resolve/check selected provider and key before processing entries; default MD5 still applies when `-a` is omitted. Do not auto-detect by digest length (e.g. multiple independent algorithms can have equal output lengths). One manifest currently represents one selected algorithm. Verify HMAC with exactly the same algorithm/key supplied at generation. Unsupported providers or invalid key configuration are manifest/invocation errors, not file mismatches. Reuse shared hashing engine/provider policy.

### 9.3 Path resolution and trust

- Default: resolve relative paths against the current working directory, matching how generation stores filenames and conventional use of checksum manifests. Capture working directory once for the operation or otherwise prevent unexpected changes during scheduling. A relative path in a manifest read from another directory is still relative to CWD. Absolute paths remain absolute. Display original manifest filename, not absolute resolved path unless a diagnostic needs it.
- Do not silently normalize Windows separators to Unix or the reverse. On Unix a backslash can be a valid filename character. Cross-platform verification works naturally for matching paths and portable separators; document limitations for Windows absolute paths and separators. Consider an explicit manifest-relative/base-directory option and/or opt-in separator translation later, rather than guesses.
- Manifest content is untrusted. Verification opens literal paths read-only using existing sharing policy. Absolute and parent-relative paths can reference files outside a manifest's directory; document trust boundary and avoid disclosing actual computed digests on mismatches by default. Verification must never expand input patterns or interpret filenames as command-line options. Consider an explicit confined-root mode separately; do not claim a lexical path check alone prevents symlink traversal/TOCTOU races. Do not claim a digest manifest authenticates its source; obtain manifests through a trusted channel.
- A manifest from stdin is read serially; file jobs may hash concurrently. Treat `-` inside a manifest as an ordinary filename. Never consume stdin for hashing manifest entries. Never close or share a standard handle in a way that races manifest enumeration.

### 9.4 Error behavior and output

Produce one complete record per valid entry, in completion order for parallel runs:

```text
file1.txt: OK
file2.txt: FAILED
dir/file3.txt: NOT FOUND
file4.txt: ERROR (reason)
```

Use stdout for verification result records, stderr for manifest parse/configuration diagnostics and optional summary. `--quiet` suppresses successes, not failures (including stderr), and suppresses success summary. If a failure needs exception text, keep it attached to the record or a clearly identified diagnostic without leaking secrets. Escape embedded control characters in verification display/diagnostics if needed to prevent forged lines; preserve the actual literal path used for opening and do not silently change existing generation output. Consider line numbers in diagnostics for ambiguous duplicates.

Count valid entries, OK, mismatched, missing, read/hash failures, and malformed lines using synchronized/atomic aggregation; report totals on stderr if desired. Count duplicate entries separately, including contradictory expected digests. Continue after malformed lines and individual file failures where safe, then apply exit-code precedence. An unrecoverable manifest read/decode error aborts further admission, allows cleanup of already-admitted work, and returns 2. Empty/no usable records never return 0. No success record if hashing or comparison failed. Verify exact exit status in subprocess tests.

### 9.5 Option combinations

Define and test `--verify` with `-a`, `-k`, `-x`, `-j`, `--quiet`, stdin and help. Reject conflicting generation-only positional inputs, `-v`, `-c`, `-s` (paths already listed), repeated verify manifests unless deliberately supported, and conflicting `-l` unless a clear existing parser convention indicates otherwise. Reject `--quiet` outside verify mode or document a separate meaning. Confirm old invocations without verification remain unchanged; do not accidentally interpret a path named like an option differently from existing parser behavior.

**Gate P1d:** round-trip generation to verification across targets, positive/negative/error/empty manifests and exact status codes, streaming operation with bounded resources, independent GNU-format fixtures, literal path handling, stdin works, no changes to existing checksum output. Add CLI help and README examples.

## 10. Stage P2 — single-file throughput and multiple algorithms

These are follow-up experiments after a measured P1 baseline. Keep changes separate and merge only if useful.

### P2a. Optional pipelined reads and hashing

For large regular files, overlap reading buffer B while a single ordered hash consumer processes A. Start with two reusable buffers. Use an implementation suitable for each supported target: one outstanding asynchronous read on modern streams if justified (correct file open async flags/platform behavior), or a dedicated bounded producer/consumer if measurements favor it and legacy support warrants it. Do not parallelize updates to one hash state. Preserve sequential byte order, read-until-EOF, short reads, and full consumption. Swap buffer ownership only when reads and hash updates are complete. On first failure/cancel, stop both stages, join/await outstanding I/O before returning/reusing either buffer, dispose stream/provider, and never emit partial digest. Avoid oversubscription with file-level workers; cap total buffers, threads and pending I/O. Initially enable in an opt-in experimental path or only for large regular files with one file worker; derive thresholds from benchmark, not digest type. Leave stdin/special streams on simple synchronous path unless explicitly validated.

Idealized throughput: serial = 1/(1/R + 1/H), overlapped = min(R,H), where R and H are independent read/hash rates. Maximum ideal speedup 2x; OS read-ahead, CPU/cache bandwidth and scheduling may substantially reduce it. Compare warm/cold storage and retain simpler path where no improvement.

### P2b. Multiple algorithms in one pass

Design an explicit new invocation form (candidate `-a:MD5,SHA1,SHA256`, or separate `--algorithms` option if current provider names/argument parser make that ambiguous). Preserve all existing single-algorithm syntax and exact output. A file block is read once and fed in order to independent providers. First implement serial updates within each buffer; then benchmark concurrent provider lanes with a bounded global CPU budget. Keep buffer immutable until all lanes finish; arbitrary providers that mutate or retain input must be excluded from a shared-buffer concurrent path or handled safely. Finalize all providers before reporting success for the corresponding digest; define partial failures and exit behavior. No task per chunk per provider without measurement; long-lived lanes or bounded scheduling preferred. Avoid multiplying file-worker × algorithm-worker × pipeline counts without limits.

Define a new, explicit multi-algorithm output/manifest format or separate per-algorithm output destinations. Do not silently emit ambiguous lines incompatible with current verification grammar. Decide algorithm labels, key semantics (mixed keyed/unkeyed), validation/verification mode compatibility and ordering in a dedicated design review. Keep single-algorithm verification unchanged.

**Gates P2:** exact digest equivalence, deterministic cleanup under injected failures, no regression on small files/serial mode beyond agreed tolerance, measurable throughput benefit on representative systems. No architecture solely to improve idealized benchmark results.

## 11. Stage P3 — additional hash algorithms

Evaluate interoperable algorithms as separate optional features; preserve existing MD5 default and runtime-specific providers. Do not claim concatenating independent MD5/SHA chunk hashes equals the whole-file digest.

- **BLAKE3:** standardized algorithm designed for parallel tree hashing. Evaluate a maintained implementation, verified standard test vectors, native/SIMD performance, licensing and distributable dependencies on Windows x64/ARM64, Linux x64/ARM64, FreeBSD, macOS and legacy targets. A single-thread-only provider is not evidence of parallel scalability. Measure internal parallelism vs outer file workers; avoid multiplying parallelism budgets. If necessary, restrict support to modern targets transparently or use a plugin via `-x` rather than removing legacy targets.
- **CRC32/CRC64:** evaluate mathematical combine using correct polynomial, reflection, initialization, final XOR and byte lengths for the selected variants. Independent chunk computations must reproduce the exact standard serial CRC, including empty/partial chunks and ordered concatenation; use established vetted implementations/test vectors. CRCs are for accidental corruption, not authenticity.
- **XXH3/xxHash and similar:** consider non-cryptographic algorithms for fast data identity checks with clear naming and standardized digests; do not assume arbitrary chunk hash combination preserves the original digest. Evaluate existing libraries before introducing new native code.
- **Custom tree hashes:** lower priority; explicit format/specification/version required and never label as conventional MD5/SHA checksum. Prefer standard BLAKE3 where suitable.

Defer memory mapping, raw/direct I/O, sparse hole shortcuts, bespoke SIMD and multi-buffer native cryptographic kernels unless profiling identifies a compelling benefit. Ordinary hashes must process logical zero bytes in sparse regions just as if allocated.

## 12. Benchmark methodology and acceptance criteria

### Workload matrix

| Workload | Suggested fixture | Main measurement |
|---|---|---|
| Large single file | 1–8 GiB synthetic allocated file; optional disposable/lab VHDX of realistic size | MiB/s, wall time, CPU, buffer size, pipeline benefit |
| Many large files | 4–16 files, hundreds of MiB to several GiB each | Aggregate MiB/s vs jobs; device saturation |
| Many small files | 1,000–100,000 files of 0–16 KiB | Files/s, allocation/GC, metadata cost, output cost |
| Mixed tree | nested files from empty to hundreds of MiB | Throughput, scheduling fairness, memory, completion order |
| Verification | valid/mixed-error manifests over same fixtures | Files/s and digest correctness, exit code |
| Provider-only | prefilled memory or RAM disk/warm cache | Hashing rate and provider overhead, distinct from disk |
| stdin | generated finite data and intentionally fragmented stream | Chunk correctness and throughput |

Start with MD5, SHA256, SHA512, HMAC and a reflection-discovered test provider. Test buffer sizes in P1a and degrees 1, 2, 4, 8, 16 (more only if justified). Capture same workload with output to real file and redirected/discarded stdout; no text formatting removed to make a benchmark appear faster. Generate deterministic non-sparse/non-compressible data for physical-throughput tests unless intentionally measuring sparse/compressed storage. Keep datasets identical between candidates; do not overwrite original disk images. Include first invocation vs warm process effects when assessing small files.

### Representative platforms

- Windows x64 and ARM64, including Windows Server 2025 and desktop if available.
- Linux x64/ARM64 (including Ubuntu, and Raspberry Pi/Termux where supported).
- FreeBSD amd64/arm64 as available; Mono or deployed modern .NET builds as appropriate.
- macOS runners and the existing legacy targets where supported.
- Storage: single spinning disk (1/2 workers), SATA SSD (1/2/4), NVMe/RAID0 (1/2/4/8/16), NFS/SMB (1/2/4/8), RAM disk/cached files (1/2/4/8/16). These are benchmark candidates, not assumed optima. Use the user's fast short-lived work storage under `/ssdisk/workfiles/` (Windows equivalent `M:\workfiles\`) only when explicitly available and permitted; distinguish NFS-backed NVMe from local NVMe. Do not drop host caches or disrupt production workloads without user approval.

### Procedure and metrics

- Record exact source commit, executable/runtime/dependency versions, commands, dataset hashes/sizes, provider names, CPU/architecture, storage/FS, cache state, job count, actual buffer size, OS/kernel, GC mode and output destination. Use same Release configuration and machine for comparisons.
- Separate warm-cache and cold/first-pass tests. A first pass is not proof of cold OS/server/device caches, particularly on NFS/SMB; label unknown cache state rather than guessing. Interleave baseline and candidate runs where practical; at least three, preferably five measured repetitions after optional warmups. Report median and spread, note noisy runs instead of cherry-picking.
- Measure wall time, aggregate throughput (MiB/s or files/s), process CPU time, peak RSS/working set, managed allocation and GC counts where available, open handles/FDs, in-flight jobs, and correctness/exit status. Record storage throughput/IOPS/queue depth where readily observable; do not claim counters that were not collected.
- Compare single changes in separate commits or controlled harness variants: original -> explicit buffer -> provider/buffer reuse -> flattened jobs -> verification -> pipeline. Include `-j:1` sequential candidate as a control, plus default legacy invocation and explicit parallel candidate. GNU `md5sum`/`sha256sum`, platform tools and BLAKE3 reference tools may be useful independent digest/performance comparators where installed; ensure equivalent data and output workloads.

### Proposed acceptance thresholds (review after baseline)

Correctness is non-negotiable: all independent expected digest tests, existing CLI characterization tests and verification regressions must pass. No new compiler warnings, preserved frameworks, bounded resource behavior, no silent file omissions, no partial success on failure.

Performance thresholds are provisional decision criteria, not forecast results:

- P1a/P1b: prefer at least a repeatable ~10% gain on a CPU-bound/cache-resident large-file or small-file workload, or demonstrably meaningful allocation/copy reduction. Avoid a repeatable >5% regression on representative sequential workloads unless explicitly justified.
- P1c: demonstrate meaningful aggregate gain over `-j:1` on at least one fast-storage or warm-cache multi-file workload (candidate ~1.5x with 4 workers when not I/O bound). No requirement for HDD speedup; user must be able to choose `-j:1`. Do not change the default scheduling policy without testing common slower devices and agreeing acceptable tradeoffs.
- P2a: require repeatable improvement on representative large-file workloads (candidate ~10% or more), otherwise defer/remove added pipeline complexity. A theoretical speedup alone is insufficient.
- P2b/P3: compare to equivalent reference algorithms and separate full-file passes; exact interoperability and dependency/platform suitability mandatory.

When variance is comparable to a threshold, mark result inconclusive, repeat/adjust experiment or retain simpler implementation. Report absent platforms/caches/algorithms explicitly.

## 13. Regression coverage checklist

Add focused tests in the existing repository test style. A dedicated checksum test project or references from existing TestProject may be appropriate; avoid changing shared solution/test assumptions unnecessarily. Include subprocess tests for CLI text/status and in-process tests for hash and manifest primitives. Independent expectations: published known-answer test vectors, independently calculated digests using platform tools or separate APIs, not solely the newly implemented path.

- Empty file, one byte, hash block boundaries, buffer boundaries ±1, multi-buffer, non-seekable/short-read stream, exact finalization, repeated calls with success/failure, file read exception mid-stream.
- MD5/SHA variants/keyed hashes, valid/invalid keys, unknown algorithm, reflection fallback/alias precedence, custom provider across multiple files and chunk sizes, loaded provider discovery, `-l` and `-x` behavior. Independent provider per worker and no cross-file state contamination.
- Single/multiple literal arguments, wildcard/shell-expanded args, internal wildcard, recursion, no matches, missing directories, enumeration failures after partial results, duplicate and overlapping patterns, Unicode, spaces, leading spaces/asterisks, platform-specific case and separators, symlinks according to baseline behavior; files disappearing or changing while processed (no promise of stable snapshots).
- `-v`, stdin (including default input and empty input), `-c` exact spacing, preexisting help/options/status behavior; standard stream ownership, combinations, redirected output/encoding and console color cleanup.
- Parallel `-j:1/2/4/8`, invalid values, large trees, bounded open files and buffers, output record integrity, independent failure handling, cancellation/broken output, no deadlock and no leftover workers or rented buffers (use deterministic fault injection and timeouts).
- Valid generated and independently authored manifests, binary/text-mode separators, uppercase/lowercase hex, CRLF/LF, optional BOM and final line without newline; malformed hex/length/separator/empty filename, blank/whitespace lines, empty manifest, encoding errors, overlong lines, unsupported escaped lines, manifest read error.
- Literal filename `-`, wildcard characters where legal, spaces and control characters without accidental interpretation, relative paths when CWD differs from manifest location, absolute/parent-relative path behavior, missing/unreadable files, duplicate entries including contradictory digest values, digest mismatches, unsupported algorithms, HMAC wrong key and correct key, quiet mode, error status precedence, stdin manifest with parallel workers.
- Manifest over large entry count: bounded memory and queue size, entries processed exactly once, no all-lines allocation. Parallel verification output/status correct even when file completions out of order.

## 14. Delivery sequence and checkpoints

1. **P0:** baseline characterization and benchmark harness/test fixtures; review current semantics and CLI spelling.
2. **P1a:** shared sequential hashing engine and explicit buffer management; compare to baseline.
3. **P1b:** provider discovery caching and small-file optimization, gated provider/buffer reuse; independently benchmark.
4. **P1c:** bounded per-file scheduling, `-j`, lazy enumeration for new mode, output synchronization; validate legacy default and decide default policy only after measurements.
5. **P1d:** verification mode, manifest parser, diagnostics/status, tests and help/README. Together P1a–P1d constitute the first functional release candidate; maintainers decide PR boundaries, review and release timing. Work in a dedicated branch/worktree from verified baseline; preserve unrelated modifications. Separate commits by concern.
6. **P2a/P2b:** separately approved experiments on read/hash overlap and multi-algorithm operation; evaluate each against P1 before merging.
7. **P3:** evaluate standard parallel/fast algorithms and dependency/platform policy as separate features.

Build all four declared checksum targets with applicable SDK/reference assemblies; run representative modern and legacy executable tests. Example focused build commands from repository docs:

```sh
dotnet build checksum/checksum.csproj -c Release -f net40
dotnet build checksum/checksum.csproj -c Release -f netstandard2.1
dotnet build checksum/checksum.csproj -c Release -f net10.0
dotnet build checksum/checksum.csproj -c Release -f net11.0
```

Adapt to installed toolchains and platform constraints. Record exact restore/build/test commands, warnings, resolved dependencies, baseline/candidate SHA, benchmark results and environment/fixture omissions. Follow repository `.editorconfig`, nullable and documentation requirements; do not suppress new warnings or weaken tests to pass. Do not merge, publish packages, alter signing or change version numbers without maintainer authorization.

## 15. Decisions to confirm before enabling new defaults or later features

| Decision | Proposed resolution |
|---|---|
| CLI spelling | `-j:N`, `--verify:MANIFEST`, optional `--quiet`; validate actual parser compatibility |
| Generation default | Preserve baseline scheduling initially; choose bounded flattened default after representative benchmarks/review |
| Parallel output order | Completion order; explicit `-j:1` retains enumeration/manifest order |
| Enumeration errors | Preserve eager legacy semantics if necessary; document partial progress for lazy mode |
| Verification base path | Current working directory initially; optional explicit alternate base later |
| Verification algorithm | Explicit `-a` or existing MD5 default, no length-based inference |
| Manifest format | Existing hexadecimal format + conventional two-space separator; no undeclared changes to emitted format |
| Trust/security | Read-only literal paths; document out-of-tree access; no claims of authenticated manifests or snapshot consistency |
| New verification status | 0/1/2 as specified; existing generation exit behavior untouched |
| Buffer default | Candidate 1 MiB, finalized empirically rather than based on hash size |
| Provider reuse | Independent instances initially; reuse only for validated providers and safe reset behavior |
| Later algorithms/format | Separate reviews for multi-algorithm output, BLAKE3/native dependencies and CRC variants |

The desired outcome is a faster tool that remains recognizable as the same `checksum`: one simple cross-platform CLI, generic .NET provider support, conventional manifest output, scalable processing, and reliable verification. Do not exchange these properties for speculative benchmark gains.
