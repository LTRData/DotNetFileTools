using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LTRData.Extensions.CommandLine;
using LTRData.Extensions.Formatting;

namespace checksum;

public static partial class Program
{
    private static readonly object OutputLock = new();
    private static readonly object StandardInputLock = new();

    public static void Main(params string[] args) => RunMain(args, processEntry: false);

    internal static void RunMain(string[] args, bool processEntry)
    {
        try
        {
            if (RunCommand(args, processEntry) is int status)
            {
                Environment.ExitCode = status;
            }
        }
        catch (Exception? ex)
        {
#if DEBUG
            Trace.WriteLine(ex.ToString());
#endif

            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine(ex.JoinMessages());
            Console.ResetColor();
        }
    }

    public static void UnsafeMain(params string[] cmdLine) => _ = RunCommand(cmdLine);

    private static int? RunCommand(string[] cmdLine, bool processEntry = false)
    {
        var cmd = CommandLineParser.ParseCommandLine(cmdLine, StringComparer.OrdinalIgnoreCase);
        if (cmd.ContainsKey("verify") || cmd.ContainsKey("quiet"))
        {
            return RunVerification(cmdLine, cmd, processEntry);
        }

        var jobs = ParseJobs(cmd.TryGetValue("j", out var jobValues) ? jobValues : null);
        var alg = "md5";
        string? key = null;
        var search_option = SearchOption.TopDirectoryOnly;
        var output_code = false;
        var value = false;

        foreach (var arg in cmd)
        {
            if (arg.Key.Equals("j", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (arg.Key.Equals("x", StringComparison.OrdinalIgnoreCase))
            {
                LoadHashAssemblies(arg.Value);
            }
            else if (arg.Key.Equals("l", StringComparison.OrdinalIgnoreCase))
            {
                ListHashProviders();
            }
            else if (arg.Key.Equals("a", StringComparison.OrdinalIgnoreCase))
            {
                alg = arg.Value.Single();
            }
            else if (arg.Key.Equals("k", StringComparison.OrdinalIgnoreCase))
            {
                key = arg.Value.SingleOrDefault();
            }
            else if (arg.Key.Equals("s", StringComparison.OrdinalIgnoreCase))
            {
                search_option = SearchOption.AllDirectories;
            }
            else if (arg.Key.Equals("c", StringComparison.OrdinalIgnoreCase))
            {
                output_code = true;
            }
            else if (arg.Key.Equals("v", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                foreach (var valuestr in arg.Value)
                {
                    var valuebytes = Encoding.UTF8.GetBytes(valuestr);
                    PrintCheckSumForData(alg, key, output_code, valuebytes);
                }
            }
            else if (arg.Key == "")
            {
                if (value)
                {
                    foreach (var valuestr in arg.Value)
                    {
                        var valuebytes = Encoding.UTF8.GetBytes(valuestr);
                        PrintCheckSumForData(alg, key, output_code, valuebytes);
                    }
                }
                else
                {
                    var files = arg.Value;

                    if (files.Length == 0)
                    {
                        files = ["-"];
                    }

                    if (jobs is int maxJobs)
                    {
                        PrintFileJobs(alg, key, files, output_code, search_option, maxJobs);
                    }
                    else if (files.Length == 1)
                    {
                        PrintCheckSumForFiles(alg, key, files[0], output_code, search_option);
                    }
                    else if (FileJobs.IsMono)
                    {
                        FileJobs.Run(files, files.Length,
                            (file, _) => PrintCheckSumForFiles(alg, key, file, output_code, search_option));
                    }
                    else
                    {
                        Parallel.ForEach(files,
                            file => PrintCheckSumForFiles(alg, key, file, output_code, search_option));
                    }
                }
            }
            else
            {
                Console.WriteLine(@"Generic .NET checksum calculation tool.
Copyright (c) 2012 - 2026, Olof Lagerkvist, LTR Data.
http://ltr-data.se/opencode.html

Syntax for calculating hash of file data:
checksum [-x:assembly] [-s] [-j:N] [-a:algorithm] [-k:key] file1 [file2 ...]

Syntax for calculating hash of UTF8 bytes of a string:
checksum [-x:assembly] [-s] [-a:algorithm] [-k:key] -v:string

List available hash algorithms:
checksum [-x:assembly] -l

-x      Specify name and path to assembly file to search for hash algorithms.

-s      Search subdirectories for files to hash.

-j:N    Limit concurrent file jobs to N. Use 1 for serial processing.

Verify a UTF-8 checksum manifest (use - for stdin):
checksum [-x:assembly] [-a:algorithm] [-k:key] [-j:N] --verify:manifest [--quiet]
Paths are relative to the working directory. Exit codes: 0 OK, 1 file failure,
2 invocation or manifest error. --quiet suppresses successful records.

-a      Specifies algorithm. Can be any .NET supported hashing algorithm, such
        as MD5 (default) or SHA256. Use -l for available providers.

-k      For HMAC shared-key hash providers, specifies secret key for checksum.

-c      Output in C/C++/C# code format.

-l      Lists available hash algorithms.
");

                return null;
            }
        }

        return null;
    }

    public static void ListHashProviders()
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();

#if NETCOREAPP
        if (Array.IndexOf(assemblies, typeof(SHA256).Assembly) < 0)
        {
            assemblies = AppDomain.CurrentDomain.GetAssemblies();
        }

        if (Array.IndexOf(assemblies, typeof(MD5).Assembly) < 0)
        {
            assemblies = AppDomain.CurrentDomain.GetAssemblies();
        }

        if (Array.IndexOf(assemblies, typeof(TripleDES).Assembly) < 0)
        {
            assemblies = AppDomain.CurrentDomain.GetAssemblies();
        }
#endif

        var List = new List<string>();

        foreach (var Assembly in assemblies)
        {
            foreach (var Type in HashProvider.GetLoadableTypes(Assembly, out _))
            {
                if (Type is not null && Type.IsClass
                    && !Type.IsAbstract && typeof(HashAlgorithm).IsAssignableFrom(Type)
                    && Type.GetConstructor(System.Type.EmptyTypes) is not null)
                {
                    var name = Type.Name;
                    if (name == "Implementation" && Type.DeclaringType is not null)
                    {
                        name = Type.DeclaringType.Name;
                    }

                    foreach (var suffix in new[] { "CryptoServiceProvider", "Managed", "Cng" })
                    {
                        if (name.EndsWith(suffix))
                        {
                            name = name.Remove(name.Length - suffix.Length);
                            break;
                        }
                    }

                    if (!List.Contains(name))
                    {
                        List.Add(name);
                    }
                }
            }
        }

        foreach (var name in HashProvider.OptionalProviderNames)
        {
            if (!List.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                List.Add(name);
            }
        }

        List.ForEach(Console.WriteLine);
    }

    public static HashAlgorithm? CreateHashProvider(string alg)
    {
        using var provider = new HashProvider(alg, null);
        return provider.Create();
    }

    public static void PrintCheckSumForFiles(string alg, string? key, string filename_pattern, bool output_code, SearchOption search_option)
    {
        using var provider = new HashProvider(alg, key);
        var hasher = new FileHasher();

        try
        {
            if (string.IsNullOrEmpty(filename_pattern) || "-" == filename_pattern)
            {
                PrintCheckSumForFile(provider, "-", output_code, hasher, standardInput: true);
            }
            else
            {
                var dir = GetPatternDirectory(filename_pattern);
                var filepart = Path.GetFileName(filename_pattern);

                var found = false;

                foreach (var file in Directory.GetFiles(dir, filepart, search_option))
                {
                    found = true;
                    var filename = GetDisplayName(file);
                    PrintCheckSumForFile(provider, filename, output_code, hasher, filename == "-");
                }

                if (!found)
                {
                    WriteError($"File '{filename_pattern}' not found", color: false);
                }
            }
        }
        catch (Exception ex)
        {
            WriteError($"{filename_pattern}: {ex.Message}");
        }
    }

    public static void PrintCheckSumForFile(string alg, string? key, string filename, bool output_code)
    {
        using var provider = new HashProvider(alg, key);
        PrintCheckSumForFile(provider, filename, output_code, new FileHasher(), filename == "-");
    }

    private static void PrintCheckSumForFile(HashProvider provider, string filename, bool output_code,
        FileHasher hasher, bool standardInput, bool continueOnProviderError = false)
    {
        HashAlgorithm? configured;
        string? error;
        try
        {
            configured = provider.CreateConfigured(out error);
        }
        catch (Exception ex) when (continueOnProviderError)
        {
            WriteError($"Error configuring hash for '{filename}': {ex.Message}");
            return;
        }

        try
        {
            if (error is not null)
            {
                lock (OutputLock)
                {
                    Console.WriteLine(error);
                }

                return;
            }

            byte[] hash;

            try
            {
                hash = standardInput ? HashStandardInput(configured!) : hasher.HashFile(filename, configured!);
            }
            catch (Exception ex)
            {
                WriteError($"Error opening or reading file '{filename}': {ex.Message}");
                return;
            }

            PrintChecksum(hash, filename, output_code);
        }
        finally
        {
            try
            {
                configured?.Dispose();
            }
            catch (Exception ex) when (continueOnProviderError)
            {
                WriteError($"Error disposing hash for '{filename}': {ex.Message}");
            }
        }
    }

    private static byte[] HashStandardInput(HashAlgorithm algorithm)
    {
        lock (StandardInputLock)
        {
            using var stream = Console.OpenStandardInput(algorithm.HashSize * 8192);
            return algorithm.ComputeHash(stream);
        }
    }

    public static void PrintCheckSumForData(string alg, string? key, bool output_code, byte[] data)
    {
        using var provider = new HashProvider(alg, key);
        using var algorithm = provider.CreateConfigured(out var error);
        if (error is not null)
        {
            Console.WriteLine(error);
            return;
        }

        var hash = algorithm!.ComputeHash(data);
        PrintChecksum(hash, "", output_code);
    }

    public static void PrintChecksum(byte[] hash, string filename, bool output_code)
    {
        StringBuilder sb;

        if (output_code)
        {
            sb = new StringBuilder(hash.Length * 6 + 10 + filename.Length);

            sb.Append("{ ");

            sb.Append(string.Join(", ", Array.ConvertAll(hash, b => $"0x{b:x2}")));

            sb.Append(" };  // ").Append(filename);
        }
        else
        {
            sb = new StringBuilder(hash.Length * 2 + 2 + filename.Length);

            if (filename.IndexOf('\r') >= 0 || filename.IndexOf('\n') >= 0)
            {
                sb.Append('\\');
                filename = filename.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n");
            }

            Array.ForEach(hash, b => sb.Append(b.ToString("x2")));

            sb.Append(" *").Append(filename);
        }

        lock (OutputLock)
        {
            Console.WriteLine(sb.ToString());
        }
    }
}

internal static class CommandLineEntryPoint
{
    private static void Main(string[] args) => Program.RunMain(args, processEntry: true);
}