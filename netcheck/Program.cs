using System;
using System.Collections.Generic;
using System.IO;
#if NET35_OR_GREATER || NETSTANDARD || NETCOREAPP
using System.Linq;
#endif
using System.Reflection;
#if NET461_OR_GREATER || NETSTANDARD || NETCOREAPP
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
#endif
#if NETCOREAPP
using System.Runtime.Loader;
#endif
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace netcheck;

#if NETCOREAPP
/// <summary>
/// Custom AssemblyLoadContext that resolves dependencies from a base directory.
/// </summary>
internal class DependencyLoadContext : AssemblyLoadContext
{
    private readonly string _baseDirectory;

    public DependencyLoadContext(string baseDirectory) : base(isCollectible: true)
    {
        _baseDirectory = baseDirectory ?? string.Empty;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        string probePath = Path.Combine(_baseDirectory, assemblyName.Name + ".dll");
        if (File.Exists(probePath))
        {
            return LoadFromAssemblyPath(probePath);
        }

        string exePath = Path.Combine(_baseDirectory, assemblyName.Name + ".exe");
        if (File.Exists(exePath))
        {
            return LoadFromAssemblyPath(exePath);
        }

        return null;
    }
}
#endif

#pragma warning disable IDE0079 // Remove unnecessary suppression
#pragma warning disable IDE0057 // Use range operator

public static class Program
{
    private static readonly Version Version_5_0 = new(5, 0);

    public static int Main(params string[] args)
    {
        try
        {
            return UnsafeMain(args);
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.WriteLine($"Exception: {ex}");
            Console.ResetColor();
            return Marshal.GetHRForException(ex);
        }
    }

    public static int UnsafeMain(params string[] args)
    {
        var errors = 0;
        var nodep = false;
        var depforall = false;
        foreach (var arg in args)
        {
            if (arg == "-l")
            {
                nodep = true;
                continue;
            }

            if (arg == "-a")
            {
                depforall = true;
                continue;
            }

            try
            {
                var path = Path.GetFullPath(arg);
                var asmname = AssemblyName.GetAssemblyName(path);
                DisplayDependencies([], Path.GetDirectoryName(path), asmname, "", nodep, depforall);
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.Error.Write(ex.ToString());
                Console.Error.Write(": ");
                Console.Error.WriteLine(arg);
                Console.ResetColor();
                errors += 1;
            }
        }

        return errors;
    }

    public static void DisplayDependencies(List<AssemblyName> asmlist, string? basepath, AssemblyName asmname, string indentlevel, bool nodep, bool depforall)
    {
        var existing = asmlist.Find(name => AssemblyName.ReferenceMatchesDefinition(name, asmname)) is not null;

        if (!depforall && existing)
        {
            return;
        }

        if (!existing)
        {
            asmlist.Add(asmname);
        }

        Assembly? asm = null;
        string? loadPath = null;

        // Determine the path to load from
        if (asmname.CodeBase is not null)
        {
            loadPath = asmname.CodeBase;
        }
        else
        {
            var dllName = $"{asmname.Name}.dll";
            loadPath = Path.Combine(basepath ?? ".", dllName);

            if (!File.Exists(loadPath))
            {
                loadPath = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), dllName);
            }
        }

        try
        {
#if NETCOREAPP
            var loadContext = new DependencyLoadContext(basepath ?? ".");
            asm = loadContext.LoadFromAssemblyPath(loadPath);
#else
            asm = Assembly.LoadFrom(loadPath);
#endif
            asmname = asm.GetName();
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.Error.WriteLine($"Error loading {asmname}: {ex.GetBaseException().Message}");
            Console.ResetColor();
            return;
        }

        var isFrameworkAssembly = false;

#if !NETCOREAPP

        isFrameworkAssembly = asm.GlobalAssemblyCache;
#else

        isFrameworkAssembly = Path.GetDirectoryName(asm.Location.AsSpan()).Equals(RuntimeEnvironment.GetRuntimeDirectory().AsSpan().TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

#endif

        if (existing && isFrameworkAssembly)
        {
            return;
        }

        Console.Write(indentlevel);

        if (isFrameworkAssembly)
        {
            Console.ForegroundColor = ConsoleColor.Green;
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write($"{asm.Location}: ");
        }

        Console.Write(asmname.FullName);

#if NET461_OR_GREATER || NETSTANDARD || NETCOREAPP

        try
        {
            using var reader = new PEReader(asm.GetFiles()[0]);

            var metadataversion = reader.GetMetadataReader().MetadataVersion;
            var target_framework = asm.GetCustomAttributes<TargetFrameworkAttribute>().FirstOrDefault()?.FrameworkName;
            var framework = GetTargetFramework(metadataversion, target_framework);
            if (!string.IsNullOrWhiteSpace(framework))
            {
                Console.Write(", ");
                Console.Write(framework);
            }
        }
        catch
        {
        }

#endif

        Console.ResetColor();
        Console.WriteLine();
        if (nodep || existing)
        {
            return;
        }

        var subindentlevel = $"{indentlevel} ";

        // Get the directory of the loaded assembly to use as the base path for dependencies
        var asmDir = Path.GetDirectoryName(asm.Location);

        foreach (var refasm in asm.GetReferencedAssemblies())
        {
            DisplayDependencies(asmlist, asmDir, refasm, subindentlevel, nodep, depforall);
        }
    }

#if NET461_OR_GREATER || NETSTANDARD || NETCOREAPP
    private static string? GetTargetFramework(string metadataversion, string? target_framework)
    {
        if (string.IsNullOrWhiteSpace(metadataversion))
        {
            return null;
        }

        if (target_framework is null
            || string.IsNullOrWhiteSpace(target_framework))
        {
            var netfx = metadataversion.Split(['v', '.']);
            return $"net{netfx[1]}{netfx[2]}";
        }

        if (target_framework.StartsWith(".NETFramework,Version=v", StringComparison.Ordinal))
        {
            return $"net{target_framework.Substring(".NETFramework,Version=v".Length).Replace(".", "")}";
        }

        var sep = target_framework.IndexOf(",Version=v", StringComparison.Ordinal);
        var fx = target_framework.Remove(sep).TrimStart('.').ToLowerInvariant();
        var ver = target_framework.Substring(sep + ",Version=v".Length);
        
        if (fx == "netcoreapp" && Version.Parse(ver) >= Version_5_0)
        {
            fx = "net";
        }

        return $"{fx}{ver}";
    }
#endif
}
