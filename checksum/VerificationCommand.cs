using LTRData.Extensions.CommandLine;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
#if NETCOREAPP
using Microsoft.Win32.SafeHandles;
#endif

namespace checksum;

public static partial class Program
{
    private static int RunVerification(string[] commandLine, IDictionary<string, string[]> options, bool processEntry)
    {
        try
        {
            if (!options.TryGetValue("verify", out var manifests))
            {
                throw new ArgumentException("--quiet requires --verify.");
            }

            // The parser groups values and discards repeated bare option tokens.
            // Count occurrences with the same parser to reject a bare option mixed with a valued one.
            if (manifests.Length != 1 || string.IsNullOrEmpty(manifests[0])
                || commandLine.Count(token => CommandLineParser.ParseCommandLine([token],
                    StringComparer.OrdinalIgnoreCase).ContainsKey("verify")) != 1)
            {
                throw new ArgumentException("--verify requires exactly one manifest (or - for stdin).");
            }

            foreach (var option in options.Keys)
            {
                switch (option.ToLowerInvariant())
                {
                    case "verify":
                    case "a":
                    case "k":
                    case "x":
                    case "j":
                    case "quiet":
                        break;
                    default:
                        throw new ArgumentException(string.IsNullOrEmpty(option)
                            ? "Positional arguments are incompatible with --verify."
                            : $"Option '{option}' is incompatible with --verify.");
                }
            }

            var quiet = options.TryGetValue("quiet", out var quietValues);
            if (quiet && quietValues!.Length != 0)
            {
                throw new ArgumentException("--quiet does not take a value.");
            }

            var jobs = ParseJobs(options.TryGetValue("j", out var jobValues) ? jobValues : null)
                ?? Math.Min(4, Math.Max(1, Environment.ProcessorCount));
            var algorithm = options.TryGetValue("a", out var algorithms) ? algorithms.Single() : "md5";
            var key = options.TryGetValue("k", out var keys) ? keys.SingleOrDefault() : null;

            if (options.TryGetValue("x", out var assemblies))
            {
                LoadHashAssemblies(assemblies);
            }

            TextWriter output = Console.Out;
            TextWriter diagnostics = Console.Error;
#if NETCOREAPP
            using var redirectedOutput = OpenRedirectedOutput(processEntry, Console.IsOutputRedirected, 1);
            using var redirectedDiagnostics = OpenRedirectedOutput(processEntry, Console.IsErrorRedirected, 2);
            output = redirectedOutput ?? output;
            diagnostics = redirectedDiagnostics ?? diagnostics;
#endif
            return new ManifestVerifier(manifests[0], quiet, output, diagnostics)
                .Verify(algorithm, key, jobs);
        }
        catch (Exception ex)
        {
            try
            {
                Console.Error.WriteLine(ManifestVerifier.EscapeDisplay(ex.Message));
            }
            catch (Exception)
            {
                // There may be no writable diagnostic stream left. Preserve the verification status.
            }

            return 2;
        }
    }

#if NETCOREAPP
    private static TextWriter? OpenRedirectedOutput(bool processEntry, bool redirected, int descriptor)
    {
        if (processEntry && redirected && !OperatingSystem.IsWindows())
        {
            // Modern Unix Console streams ignore EPIPE. FileStream reports it without owning the descriptor.
            var handle = new SafeFileHandle(new IntPtr(descriptor), ownsHandle: false);
            var stream = new FileStream(handle, FileAccess.Write, bufferSize: 1);
            return new StreamWriter(stream, Console.OutputEncoding) { AutoFlush = true };
        }
        return null;
    }
#endif

    private static void LoadHashAssemblies(string[] files)
    {
        foreach (var file in files)
        {
            var name = System.Reflection.AssemblyName.GetAssemblyName(file);
            _ = System.Reflection.Assembly.Load(name);
        }
    }
}