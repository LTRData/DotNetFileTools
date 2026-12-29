using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace checksum;

public static partial class Program
{
    private static int? ParseJobs(string[]? values)
    {
        if (values is null)
        {
            return null;
        }

        if (values.Length != 1
            || !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var jobs)
            || jobs <= 0)
        {
            throw new ArgumentException("-j requires one positive integer.");
        }

        return jobs;
    }

    private static void PrintFileJobs(string algorithm, string? key, string[] patterns, bool outputCode,
        SearchOption searchOption, int jobs)
    {
        using var provider = new HashProvider(algorithm, key);
        var start = 0;
        for (var index = 0; index <= patterns.Length; index++)
        {
            if (index < patterns.Length && patterns[index] != "-" && !string.IsNullOrEmpty(patterns[index]))
            {
                continue;
            }

            if (index > start)
            {
                FileJobs.Run(EnumeratePatterns(patterns, start, index, searchOption), jobs, (file, hasher) =>
                    PrintCheckSumForFile(provider, file, outputCode, hasher, standardInput: false,
                        continueOnProviderError: true));
            }

            if (index < patterns.Length)
            {
                PrintCheckSumForFile(provider, "-", outputCode, new FileHasher(), standardInput: true,
                    continueOnProviderError: true);
            }

            start = index + 1;
        }
    }

    private static IEnumerable<string> EnumeratePatterns(string[] patterns, int start, int end, SearchOption searchOption)
    {
        for (var index = start; index < end; index++)
        {
            var pattern = patterns[index];
            using var files = OpenPattern(pattern, searchOption);
            if (files is null)
            {
                continue;
            }

            var found = false;
            while (true)
            {
                bool hasFile;
                try
                {
                    hasFile = files.MoveNext();
                }
                catch (Exception ex)
                {
                    WriteError($"{pattern}: {ex.Message}");
                    break;
                }

                if (!hasFile)
                {
                    if (!found)
                    {
                        WriteError($"File '{pattern}' not found", color: false);
                    }

                    break;
                }

                found = true;
                yield return GetDisplayName(files.Current);
            }
        }
    }

    private static IEnumerator<string>? OpenPattern(string pattern, SearchOption searchOption)
    {
        try
        {
            return Directory.EnumerateFiles(GetPatternDirectory(pattern), Path.GetFileName(pattern), searchOption)
                .GetEnumerator();
        }
        catch (Exception ex)
        {
            WriteError($"{pattern}: {ex.Message}");
            return null;
        }
    }

    private static string GetPatternDirectory(string pattern)
    {
        var directory = Path.GetDirectoryName(pattern);
        return string.IsNullOrEmpty(directory) ? "." : directory!;
    }

    private static string GetDisplayName(string file) =>
        file.StartsWith(@".\", StringComparison.Ordinal) ? file.Substring(2) : file;

    private static void WriteError(string message, bool color = true)
    {
        lock (OutputLock)
        {
            if (!color)
            {
                Console.Error.WriteLine(message);
                return;
            }

            Console.ForegroundColor = ConsoleColor.Red;
            try
            {
                Console.Error.WriteLine(message);
            }
            finally
            {
                Console.ResetColor();
            }
        }
    }
}