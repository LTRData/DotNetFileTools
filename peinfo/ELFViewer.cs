using Arsenal.ImageMounter.IO.Native;
using LTRData.Extensions.Buffers;

namespace peinfo;

#pragma warning disable IDE0079 // Remove unnecessary suppression
#pragma warning disable IDE0056 // Use index operator

public static class ELFViewer
{
    public static void ProcessELFFile(ReadOnlyMemory<byte> fileData, Options options)
        => ProcessELFFile(fileData, null, File.Exists, File.ReadAllBytes, options);

    internal static void ProcessELFFile(ReadOnlyMemory<byte> fileData,
                                        string? filePath,
                                        Func<string, bool> fileExists,
                                        Func<string, byte[]> readAllBytes,
                                        Options options)
    {
        var reader = new ElfReader(fileData);

        var elf = reader.Header;

        if (!options.HasFlag(Options.SuppressHeaders))
        {
            Console.WriteLine();
            Console.WriteLine("ELF identity:");
            Console.WriteLine($"{"Class",-35}{elf.Ident.Class} (0x{(byte)elf.Ident.Class:x2})");
            Console.WriteLine($"{"Data encoding",-35}{elf.Ident.Data} (0x{(byte)elf.Ident.Data:x2})");
            Console.WriteLine($"{"Version",-35}{elf.Ident.Version} (0x{(byte)elf.Ident.Version:x2})");
            Console.WriteLine($"{"OS/ABI",-35}{elf.Ident.OsAbi} (0x{(byte)elf.Ident.OsAbi:x2})");
            Console.WriteLine($"{"ABI version",-35}0x{elf.Ident.AbiVersion:x2}");
            Console.WriteLine();
            Console.WriteLine("ELF header:");
            Console.WriteLine($"{"Type",-35}{elf.Type} (0x{(ushort)elf.Type:x4})");
            Console.WriteLine($"{"Machine",-35}{elf.Machine} (0x{(ushort)elf.Machine:x4})");
            Console.WriteLine($"{"Version",-35}{elf.Version} (0x{(uint)elf.Version:x8})");

            if (elf.Is64)
            {
                Console.WriteLine();
                Console.WriteLine($"{"Entry point",-35}0x{elf.EntryPoint:x16}");
                Console.WriteLine($"{"Program header offset",-35}0x{elf.ProgramHeaderOffset:x16}");
                Console.WriteLine($"{"Section header offset",-35}0x{elf.SectionHeaderOffset:x16}");
            }
            else
            {
                Console.WriteLine();
                Console.WriteLine($"{"Entry point",-35}0x{elf.EntryPoint:x8}");
                Console.WriteLine($"{"Program header offset",-35}0x{elf.ProgramHeaderOffset:x8}");
                Console.WriteLine($"{"Section header offset",-35}0x{elf.SectionHeaderOffset:x8}");
            }

            Console.WriteLine();
            Console.WriteLine($"{"Machine flags",-35}{elf.Flags} (0x{(uint)elf.Flags:x8})");
            Console.WriteLine($"{"ELF header size",-35}{elf.HeaderSize:N0} bytes");
            Console.WriteLine($"{"Program header entry size",-35}{elf.ProgramHeaderEntrySize:N0} bytes");
            Console.WriteLine($"{"Number of program header entries",-35}{elf.ProgramHeaderEntryCount:N0}");
            Console.WriteLine($"{"Section header entry size",-35}{elf.SectionHeaderEntrySize:N0} bytes");
            Console.WriteLine($"{"Number of section header entries",-35}{elf.SectionHeaderEntryCount:N0}");
            Console.WriteLine($"{"Section header string table index",-35}{elf.SectionHeaderStringTableIndex}");
        }

        if ((options & (Options.ShowDependencies | Options.ShowDependencyTree | Options.ShowImports | Options.IncludeDelayedImports | Options.ShowExports)) == 0)
        {
            return;
        }

        var showTree = options.HasFlag(Options.ShowDependencyTree);
        var checkImports = (options & (Options.ShowDependencies | Options.ShowDependencyTree)) != 0;
        var dynamicInfo = ReadDynamicInfo(fileData, reader, checkImports);
        if (!showTree && dynamicInfo is not null
            && (options & (Options.IncludeDelayedImports | Options.ShowImports | Options.ShowDependencies)) != 0)
        {
            Console.WriteLine();
            Console.WriteLine("Imported Modules:");

            if (dynamicInfo.RPath is { } rpath)
            {
                Console.WriteLine($"{"rpath",-35}{rpath}");
            }

            if (dynamicInfo.RunPath is { } runpath)
            {
                Console.WriteLine($"{"runpath",-35}{runpath}");
            }

            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Cyan;

            foreach (var needed in dynamicInfo.Needed)
            {
                Console.WriteLine(needed);
            }

            Console.ResetColor();
        }

        if (showTree || (checkImports && dynamicInfo?.Symbols?.Imports.Length > 0))
        {
            var tree = new ELFDependencyTree(fileExists, readAllBytes);
            tree.Inspect(filePath, dynamicInfo ?? new([], null, null, null, null), GetArchitecture(reader), showTree);
        }

        if (dynamicInfo is not null && (options & (Options.IncludeDelayedImports | Options.ShowImports)) != 0)
        {
            Console.WriteLine("Showing individual imported symbols is not yet implemented for ELF files.");
        }

        if (options.HasFlag(Options.ShowExports) && dynamicInfo?.Soname is { } soname)
        {
            Console.WriteLine();
            Console.WriteLine("Exported symbols:");
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine(soname);
            Console.ResetColor();
            Console.WriteLine("Showing individual exported symbols is not yet implemented for ELF files.");
        }
    }

    internal static (ushort Machine, bool Is64, bool IsLittleEndian) GetArchitecture(ElfReader reader)
        => ((ushort)reader.Header.Machine, reader.Header.Is64, reader.Header.IsLittleEndian);

    internal static DynamicInfo? ReadDynamicInfo(ReadOnlyMemory<byte> fileData, ElfReader reader, bool readSymbols)
    {
        if (reader.DynamicHeader is not { } dynamicHeader)
        {
            return null;
        }

        var header = reader.Header;
        var entries = fileData.Span.Slice(checked((int)dynamicHeader.Offset), checked((int)dynamicHeader.Filesz));
        var neededOffsets = new List<ulong>();
        var tags = new Dictionary<ulong, ulong>();
        var wordSize = header.Is64 ? 8 : 4;
        var entrySize = wordSize * 2;

        for (var offset = 0; offset <= entries.Length - entrySize; offset += entrySize)
        {
            var tag = ReadDynamicWord(entries[offset..], header.Is64, header.IsLittleEndian);
            if (tag == 0) // DT_NULL
            {
                break;
            }

            var value = ReadDynamicWord(entries[(offset + wordSize)..], header.Is64, header.IsLittleEndian);
            if (tag == 1) // DT_NEEDED
            {
                neededOffsets.Add(value);
            }
            else
            {
                tags[tag] = value;
            }
        }

        if (!tags.TryGetValue(5, out var stringTableAddress) || !tags.TryGetValue(10, out var stringTableSize)
            || stringTableSize == 0)
        {
            return null;
        }

        var stringTableOffset = reader.VaToFile(stringTableAddress);
        if (stringTableOffset < 0)
        {
            return null;
        }

        var strings = fileData.Span.Slice(checked((int)stringTableOffset), checked((int)stringTableSize));
        var needed = new string[neededOffsets.Count];

        for (var index = 0; index < needed.Length; index++)
        {
            needed[index] = ReadDynamicString(strings, neededOffsets[index]);
        }

        return new(needed,
                   tags.TryGetValue(15, out var rpath) ? ReadDynamicString(strings, rpath) : null,
                   tags.TryGetValue(29, out var runpath) ? ReadDynamicString(strings, runpath) : null,
                   tags.TryGetValue(14, out var soname) ? ReadDynamicString(strings, soname) : null,
                   readSymbols ? ELFDynamicSymbols.Read(fileData.Span, reader, strings, tags) : null);
    }

    private static ulong ReadDynamicWord(ReadOnlySpan<byte> data, bool is64, bool littleEndian)
        => is64 ? ElfUInt64.Parse(data, littleEndian) : ElfUInt32.Parse(data, littleEndian);

    internal static string ReadDynamicString(ReadOnlySpan<byte> table, ulong offset)
    {
        var value = table[checked((int)offset)..];
        if (value.IndexOf((byte)0) < 0)
        {
            throw new InvalidDataException("Unterminated ELF dynamic string.");
        }

        return value.ReadNullTerminatedAsciiString();
    }

    internal sealed record DynamicInfo(string[] Needed, string? RPath, string? RunPath, string? Soname, ELFDynamicSymbols? Symbols);
}
