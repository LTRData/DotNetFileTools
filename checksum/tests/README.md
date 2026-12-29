# Checksum build, regression and benchmark notes

The baseline is `616b94996557f79fd4920a6fe8656a5a216f9532`. The buffer
change is `04ddc7c`, provider preparation is `d4156b8`, explicit jobs are
`da35784` and manifest verification is `a11d569`.

## Build and regression tests

The measured build used .NET SDK 11.0.101 on Linux 7.0.0-56-generic x64 with
32 logical CPUs on an Intel Xeon Gold 6130. Dependencies included
LTRData.Extensions 1.0.25 and .NET Framework 4.0 reference assemblies 1.0.3.
All four Release targets built. The existing `SYSLIB0045` warning was
reported on .NET 10 and 11 because the application retains
`HashAlgorithm.Create(string)` for CryptoConfig alias resolution.

Run the following from the repository root with an absolute, task-specific
directory for outputs. Use each source revision in its own checkout or
disposable source export. Adjust the stage name to isolate each build.

```bash
root=/var/tmp/olof/agents/dnft-checksum
stage=verification
export LocalNuGetPath="$root/packages"
export TMPDIR="$root/tmp" TMP="$root/tmp" TEMP="$root/tmp"
mkdir -p "$LocalNuGetPath" "$TMPDIR"
for tfm in net40 netstandard2.1 net10.0 net11.0; do
    dotnet build checksum/checksum.csproj -c Release -f "$tfm" \
        -p:BaseIntermediateOutputPath="$root/$stage/obj/" \
        -p:OutputPath="$root/$stage/$tfm/" -p:NuGetAudit=false
done

for suite in compatibility jobs verification; do
    for tfm in net10.0 net11.0; do
        bash "checksum/tests/$suite.sh" dotnet "$root/$stage/$tfm/checksum.dll"
    done
    bash "checksum/tests/$suite.sh" mono "$root/$stage/net40/checksum.exe"
done
bash checksum/tests/provider-mono.sh "$root/baseline/net40/checksum.exe" baseline
bash checksum/tests/provider-mono.sh "$root/$stage/net40/checksum.exe"
```

The generation tests also passed against the baseline. The regression suites
passed on .NET 10.0.16, .NET 11.0.1 and Mono 6.14.1. The Mono provider suite
checks listing and loading with `-x`, digest equivalence, a provider exception,
and a separate stream that fails partway through fragmented reads. Repeated
parallel provider probes sometimes emitted a Mono shutdown diagnostic on
stdout under high host load. The expected digest records were present in the
captured occurrence, and subsequent complete runs passed. The .NET Standard
target was compile-checked. Windows, FreeBSD, macOS and ARM runtime testing
were unavailable.

The parser groups repeated option values and stops parsing options at the
first positional argument. It accepts both colons and equals for option values.
Baseline subprocess tests captured empty argv with no output, stdin with `-`,
the exact legacy string and code output, key diagnostics, recursive discovery,
and missing-match diagnostics.

On Linux, use the util-linux `script` command to check verification colors in
a pseudoterminal along with redirected output and quiet mode.

```bash
bash checksum/tests/verification-colors.sh dotnet /absolute/path/checksum.dll
```

On Windows, run the pipe tests with PowerShell 7 and an absolute executable
or assembly path. The [GitHub Actions workflow](../../.github/workflows/checksum-windows-pipes.yml)
runs both scripts on Windows for all four build targets. It runs the
.NET Standard assembly with the .NET 10 runtime.

```powershell
pwsh -File checksum/tests/verification-closed-output.ps1 dotnet C:\path\checksum.dll
pwsh -File checksum/tests/verification-windows-pipes.ps1 dotnet C:\path\checksum.dll
pwsh -File checksum/tests/verification-windows-pipes.ps1 -Executable C:\path\checksum.exe
```

The Windows probe passes synchronous and overlapped named-pipe handles to the
child at process creation. It checks full output after backpressure and exit
code 2 when stdout or stderr is closed, including closing stdout during a
write. For that case, checksum verifies one entry on its initial thread and
emits a result larger than the pipe buffer. The probe peeks without consuming
data, waits for queued bytes to exceed the pipe's original buffer size, and
confirms pending I/O on that thread before closing the reader.
One overlapped case disables the file object's completion event to
exercise waiting on the individual write. Another case also binds the write
handle to a parent-owned I/O completion port and verifies that the child
leaves the port's queue empty.

## Performance

```bash
bash checksum/tests/benchmark.sh "$root/fixtures" \
    "$root/baseline/net10.0/checksum.dll" "$root/buffer/net10.0/checksum.dll" 3 \
    2> "$root/buffer.csv"
bash checksum/tests/benchmark-jobs.sh "$root/fixtures" \
    "$root/verification/net10.0/checksum.dll" 3 2> "$root/jobs.csv"
```

The scripts use allocated, deterministic data on Linux ext4 on local disk.
The fixtures include a 1 GiB single file, eight 256 MiB files, and 2,000
files of 4 KiB. Correctness is checked before timing. Runs are interleaved
and use warm or uncontrolled OS caches without dropping system caches.
Wall time includes process startup and formatting. The CSVs retain user and
system CPU time and peak RSS. CPU contention varied substantially during
the measurements. No device performance counters, managed allocation counts,
or cold-cache timings were collected.

Median wall time in seconds, three runs per cell for each build. These runs
used the original scheduling with one input pattern.

| Algorithm | Workload | Baseline | Explicit 1 MiB buffer |
| --- | --- | ---: | ---: |
| MD5 | Single | 2.25 | 2.13 |
| MD5 | Eight large | 4.76 | 4.55 |
| MD5 | Small | 0.45 | 0.15 |
| SHA256 | Single | 3.74 | 3.53 |
| SHA256 | Eight large | 11.71 | 10.88 |
| SHA256 | Small | 0.76 | 0.27 |
| SHA512 | Single | 3.94 | 3.58 |
| SHA512 | Eight large | 6.00 | 6.02 |
| SHA512 | Small | 0.65 | 0.16 |

The five-run buffer sweep rebuilt the buffer commit with only `BufferSize`
changed. Median single-file wall times in seconds follow.

| Buffer | MD5 | SHA256 | SHA512 |
| --- | ---: | ---: | ---: |
| 64 KiB | 2.82 | 6.03 | 4.87 |
| 256 KiB | 2.95 | 6.50 | 5.05 |
| 1 MiB | 3.00 | 6.13 | 4.46 |
| 2 MiB | 3.04 | 5.31 | 4.65 |
| 4 MiB | 3.28 | 6.67 | 4.97 |

The 1 MiB default balances per-worker buffer size and throughput across
providers. The sweep had substantial spread. For example, 1 MiB SHA256 runs
took 3.52–7.57 seconds. A separate disposable modern build rented 1 MiB
from `ArrayPool<byte>` and returned it cleared at the end of each pattern.
On SHA256 its medians were 0.50 seconds for the small tree and 2.32 seconds
for a single 256 MiB file, versus 0.72 and 2.81 seconds with worker-owned
arrays. The ranges overlapped on both workloads. The production version
uses worker-owned arrays on all targets and allocates one lazily per
worker. Provider instances stay independent for each file.

For the reflection benchmark, the Mono fixture provider was installed beside
each `net40` executable. From the same fixture directory the timed command
was `mono /absolute/path/to/checksum.exe -x:/absolute/path/to/ChunkProbe.dll -a:ChunkProbe
'small/*'`, with stdout and stderr captured and compared for each stage.
Median wall times over five runs were 15.87 seconds for the baseline, 17.37
seconds for the explicit-buffer stage, and 0.90 seconds after caching
reflection discovery. This fixture intentionally selects reflection and
does little work per byte. Standard CryptoConfig providers continue to
resolve through CryptoConfig for each instance.

SHA256 job scaling, median wall time in seconds over three runs.

| Mode | Jobs | Output | Eight large | Small |
| --- | ---: | --- | ---: | ---: |
| Generation | 1 | Discarded | 18.44 | 0.58 |
| Generation | 2 | Discarded | 9.17 | 0.55 |
| Generation | 4 | Discarded | 4.42 | 0.41 |
| Generation | 8 | Discarded | 2.70 | 0.39 |
| Generation | 16 | Discarded | 2.75 | 0.44 |
| Generation | 4 | File | 4.84 | 0.50 |
| Verification | 4 | File | 5.27 | 0.51 |

The eight-file run took about one-quarter of the serial wall time with four
jobs. The serial runs ranged from 17.41 to 22.04 seconds and the four-job
runs ranged from 4.41 to 6.12 seconds. These results cover one host and
filesystem. Legacy generation keeps its default scheduling. The later
pipeline, multiple-digest and additional-algorithm experiments are separate
stages of the plan.

For the built-in providers, an additional five-run stage comparison used
`-a:SHA256 'small/*'` and `-a:HMACSHA256 -k:benchmark 'small/*'`. Output
was compared after each run. Median seconds were 1.51, 0.73 and 1.10 for
SHA256, and 1.14, 0.75 and 0.81 for HMACSHA256, in baseline, buffer and
provider-stage order. In these runs the provider stage helped the custom
reflection workload and timed slower than the buffer stage for the built-in
providers. The SHA256 buffer and provider-stage ranges overlapped
(0.43–1.04 and 0.57–1.41). This host cannot establish a built-in-provider
benefit from the provider changes.
