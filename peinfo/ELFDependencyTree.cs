using Arsenal.ImageMounter.IO.Native;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace peinfo;

internal sealed class ELFDependencyTree(Func<string, bool> fileExists, Func<string, byte[]> readAllBytes)
{
    private static readonly Regex OriginToken = new(@"\$\{ORIGIN\}|\$ORIGIN(?![A-Za-z0-9_])");

    private readonly bool hostFiles = fileExists == (Func<string, bool>)File.Exists;
    private readonly Dictionary<string, ELFViewer.DynamicInfo?> libraries = new(StringComparer.Ordinal);
    private readonly Lazy<ILookup<string, string>> libraryCache = new(ReadLibraryCache);

    public void Write(string? filePath, ELFViewer.DynamicInfo root, (ushort Machine, bool Is64, bool IsLittleEndian) architecture)
    {
        filePath = string.IsNullOrEmpty(filePath) || filePath == "-" ? null : NormalizePath(filePath!);
        var rootOrigin = filePath is null ? null : Path.GetDirectoryName(filePath);
        var environmentPaths = hostFiles
            ? ExpandPaths(Environment.GetEnvironmentVariable("LD_LIBRARY_PATH"), rootOrigin, [':', ';']).ToArray()
            : [];
        string[] defaultPaths = architecture.Is64 ? ["/lib64", "/usr/lib64", "/lib", "/usr/lib"] : ["/lib", "/usr/lib"];
        var shownPaths = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<(string Name, string? Origin, string[] InheritedRPaths, string[] SearchPaths, int Depth)>();

        if (filePath is not null)
        {
            shownPaths.Add(filePath);
            libraries[filePath] = root;
        }

        Console.WriteLine();
        Console.WriteLine("Dependency Tree:");

        if (root.Needed.Length == 0)
        {
            Console.WriteLine("  (no dependencies)");
            return;
        }

        AddDependencies(root, rootOrigin, [], 1);

        while (pending.Count != 0)
        {
            var (name, origin, inheritedRPaths, searchPaths, depth) = pending.Pop();
            var indent = new string(' ', depth * 2);
            var (path, info) = Resolve(name, origin, searchPaths);
            if (path is null || info is null)
            {
                Console.WriteLine($"{indent}{name} => [unresolved]");
                continue;
            }

            var firstVisit = shownPaths.Add(path);
            Console.WriteLine($"{indent}{name} => {path}{(firstVisit ? "" : " [already shown]")}");

            if (firstVisit)
            {
                AddDependencies(info, Path.GetDirectoryName(path), inheritedRPaths, depth + 1);
            }
        }

        void AddDependencies(ELFViewer.DynamicInfo info, string? origin, string[] inheritedRPaths, int depth)
        {
            var rpaths = info.RunPath is null
                ? ExpandPaths(info.RPath, origin, [':']).Concat(inheritedRPaths).ToArray()
                : inheritedRPaths;
            var searchPaths = info.RunPath is null
                ? rpaths.Concat(environmentPaths).ToArray()
                : environmentPaths.Concat(ExpandPaths(info.RunPath, origin, [':'])).ToArray();

            for (var index = info.Needed.Length - 1; index >= 0; index--)
            {
                pending.Push((info.Needed[index], origin, rpaths, searchPaths, depth));
            }
        }

        (string?, ELFViewer.DynamicInfo?) Resolve(string name, string? origin, string[] searchPaths)
        {
            if (name.Length == 0 || ExpandOrigin(name, origin) is not { } expandedName)
            {
                return default;
            }

            foreach (var candidate in GetCandidates(name, expandedName, searchPaths))
            {
                try
                {
                    var path = NormalizePath(candidate);
                    if (!libraries.TryGetValue(path, out var info))
                    {
                        info = fileExists(path) ? ReadLibrary(path) : null;
                        libraries.Add(path, info);
                    }

                    if (info is not null)
                    {
                        return (path, info);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                           BadImageFormatException or NotSupportedException or OverflowException or IndexOutOfRangeException)
                {
                    // A missing, unreadable or invalid candidate does not preclude later matches.
                }
            }

            return default;
        }

        IEnumerable<string> GetCandidates(string name, string expandedName, string[] searchPaths)
        {
            if (expandedName.Contains('/') || expandedName.Contains(Path.DirectorySeparatorChar))
            {
                yield return expandedName;
                yield break;
            }

            foreach (var dir in searchPaths)
            {
                yield return Path.Combine(dir, expandedName);
            }

            if (hostFiles)
            {
                foreach (var path in libraryCache.Value[name])
                {
                    yield return path;
                }
            }

            foreach (var dir in defaultPaths)
            {
                yield return Path.Combine(dir, expandedName);
            }
        }

        ELFViewer.DynamicInfo? ReadLibrary(string path)
        {
            var data = readAllBytes(path);
            if (data.Length < 52 || !data.AsSpan(0, 4).SequenceEqual("\u007fELF"u8))
            {
                return null;
            }

            var reader = new ElfReader(data);
            return (ushort)reader.Header.Type == 3 // ET_DYN
                   && ELFViewer.GetArchitecture(reader) == architecture
                ? ELFViewer.ReadDynamicInfo(data, reader)
                : null;
        }
    }

    private string NormalizePath(string path)
    {
        if (hostFiles)
        {
            return Path.GetFullPath(path);
        }

        // Image paths are rooted in the inspected filesystem.
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/'))
        {
            if (part == ".." && parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
            else if (part is not ("" or "." or ".."))
            {
                parts.Add(part);
            }
        }

        return "/" + string.Join("/", parts);
    }

    private static IEnumerable<string> ExpandPaths(string? paths, string? origin, char[] separators)
    {
        if (!string.IsNullOrEmpty(paths))
        {
            foreach (var path in paths!.Split(separators))
            {
                if (ExpandOrigin(path, origin) is { } expanded)
                {
                    yield return expanded.Length == 0 ? "." : expanded;
                }
            }
        }
    }

    private static string? ExpandOrigin(string value, string? origin)
        => origin is not null ? OriginToken.Replace(value, _ => origin)
            : OriginToken.IsMatch(value) ? null : value;

    private static ILookup<string, string> ReadLibraryCache()
    {
        var entries = new List<(string Name, string Path)>();

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return entries.ToLookup(entry => entry.Name, entry => entry.Path, StringComparer.Ordinal);
        }

        try
        {
            var ldconfig = File.Exists("/sbin/ldconfig") ? "/sbin/ldconfig" : "/usr/sbin/ldconfig";
            var startInfo = new ProcessStartInfo(ldconfig, "-p")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            startInfo.EnvironmentVariables.Remove("LD_LIBRARY_PATH");
            startInfo.EnvironmentVariables.Remove("LD_PRELOAD");
            startInfo.EnvironmentVariables.Remove("LD_AUDIT");

            using var process = Process.Start(startInfo);
            if (process is not null)
            {
                var error = process.StandardError.ReadToEndAsync();
                while (process.StandardOutput.ReadLine() is { } line)
                {
                    var name = line.TrimStart();
                    var nameEnd = name.IndexOf(" (", StringComparison.Ordinal);
                    var pathStart = name.IndexOf(" => /", StringComparison.Ordinal);
                    if (nameEnd > 0 && pathStart > nameEnd)
                    {
                        entries.Add((name.Substring(0, nameEnd), name.Substring(pathStart + 4)));
                    }
                }

                error.GetAwaiter().GetResult();
                process.WaitForExit();
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            // ldconfig is optional. The regular library directories are still searched.
        }

        return entries.ToLookup(entry => entry.Name, entry => entry.Path, StringComparer.Ordinal);
    }
}
