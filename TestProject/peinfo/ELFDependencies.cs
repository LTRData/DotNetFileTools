using System.Buffers.Binary;
using System.Text;
using global::peinfo;

namespace TestProject.peinfo;

public class ELFDependencies
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ResolvesTransitiveDependencies(bool useRunPath, bool childHasRunPath)
    {
        const string filePath = "/bundle/app.so";
        var root = CreateElf(["libchild.so", "libmissing.so"], "${ORIGIN}/wrong:$ORIGIN/lib", useRunPath);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["/bundle/wrong/libchild.so"] = CreateElf([], machine: 183),
            ["/bundle/lib/libchild.so"] = CreateElf(["libleaf.so"], childHasRunPath ? "$ORIGIN" : null),
            ["/bundle/lib/libleaf.so"] = CreateElf(["libleaf.so"], "$ORIGIN")
        };

        using var output = new StringWriter();
        var previousOutput = Console.Out;
        try
        {
            Console.SetOut(output);
            Program.ProcessFile(root, filePath, files.ContainsKey, path => files[path],
                                Options.SuppressHeaders | Options.ShowDependencies);
            Assert.Contains("Imported Modules:", output.ToString());
            Assert.DoesNotContain("libleaf.so", output.ToString());
            Assert.DoesNotContain("Dependency Tree:", output.ToString());

            output.GetStringBuilder().Clear();
            Program.ProcessFile(root, filePath, files.ContainsKey, path => files[path],
                                Options.SuppressHeaders | Options.ShowDependencies | Options.ShowDependencyTree);

            var expected = new List<string> { "", "Dependency Tree:", "  libchild.so => /bundle/lib/libchild.so" };
            if (useRunPath && !childHasRunPath)
            {
                expected.Add("    libleaf.so => [unresolved]");
            }
            else
            {
                expected.Add("    libleaf.so => /bundle/lib/libleaf.so");
                expected.Add("      libleaf.so => /bundle/lib/libleaf.so [already shown]");
            }

            expected.Add("  libmissing.so => [unresolved]");
            expected.Add("");
            Assert.Equal(string.Join(Environment.NewLine, expected), output.ToString());
        }
        finally
        {
            Console.SetOut(previousOutput);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReportsMissingFunctionsInDependencyModes(bool showTree)
    {
        const string filePath = "/bundle/app.so";
        var root = CreateElf(["libchild.so"], "$ORIGIN/lib", symbols:
        [
            ("from_leaf", 0x12, 0, 0),
            ("removed_function", 0x12, 0, 0),
            ("optional_hook", 0x22, 0, 0),
            ("data_object", 0x11, 0, 0),
            ("from_root", 0x12, 0, 1),
            ("untyped_plt_function", 0x10, 0, 0)
        ], pltSymbol: 6);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["/bundle/lib/libchild.so"] = CreateElf(["libleaf.so"], "$ORIGIN", symbols:
            [
                ("child_missing", 0x12, 0, 0),
                ("from_root", 0x12, 0, 0)
            ]),
            ["/bundle/lib/libleaf.so"] = CreateElf([], symbols:
            [
                ("from_leaf", 0x22, 3, 1), // A protected weak definition can satisfy the strong reference.
                ("removed_function", 0x12, 2, 1) // A hidden definition from another object cannot.
            ])
        };

        using var output = new StringWriter();
        var previousOutput = Console.Out;
        try
        {
            Console.SetOut(output);
            var options = Options.SuppressHeaders | Options.ShowDependencies;
            if (showTree)
            {
                options |= Options.ShowDependencyTree;
            }

            Program.ProcessFile(root, filePath, files.ContainsKey, path => files[path], options);
        }
        finally
        {
            Console.SetOut(previousOutput);
        }

        var lines = output.ToString().Split(Environment.NewLine);
        Assert.Contains("Missing imported functions (searched resolved ELF objects):", lines);
        Assert.Contains("  /bundle/app.so", lines);
        Assert.Contains("    removed_function", lines);
        Assert.Contains("    untyped_plt_function", lines);
        Assert.DoesNotContain("    from_leaf", lines);
        Assert.DoesNotContain("    from_root", lines);
        Assert.DoesNotContain("    optional_hook", lines);
        Assert.DoesNotContain("    data_object", lines);
        Assert.Equal(showTree, lines.Contains("    child_missing"));
        Assert.Equal(showTree, lines.Contains("Dependency Tree:"));
    }

    private static byte[] CreateElf(string[] needed,
                                    string? searchPath = null,
                                    bool useRunPath = true,
                                    ushort machine = 62,
                                    (string Name, byte Info, byte Visibility, ushort Section)[]? symbols = null,
                                    int pltSymbol = 0)
    {
        // Minimal ELF64 image with PT_LOAD and PT_DYNAMIC headers and no section headers.
        var data = new byte[1536];
        const int loadAddress = 0x1000;
        const int dynamicOffset = 0x100;
        const int hashOffset = 0x200;
        const int symbolOffset = 0x240;
        const int relocationOffset = 0x340;
        const int stringOffset = 0x380;
        var dynamicCursor = dynamicOffset;
        var stringCursor = stringOffset + 1;

        "\u007fELF\x02\x01\x01"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), 3); // ET_DYN
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), machine);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 1);
        WriteWord(32, 64); // e_phoff
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(52), 64); // e_ehsize
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(54), 56); // e_phentsize
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(56), 2); // e_phnum

        foreach (var name in needed)
        {
            WriteEntry(1, WriteString(name)); // DT_NEEDED
        }

        if (searchPath is not null)
        {
            WriteEntry(useRunPath ? 29UL : 15UL, WriteString(searchPath)); // DT_RUNPATH / DT_RPATH
        }

        if (symbols is not null)
        {
            WriteEntry(4, loadAddress + hashOffset); // DT_HASH
            WriteEntry(6, loadAddress + symbolOffset); // DT_SYMTAB
            WriteEntry(11, 24); // DT_SYMENT
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(hashOffset), 1); // nbucket
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(hashOffset + 4), (uint)symbols.Length + 1); // nchain

            var symbolCursor = symbolOffset + 24; // The first entry is reserved.
            foreach (var (name, info, visibility, section) in symbols)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(symbolCursor), (uint)WriteString(name));
                data[symbolCursor + 4] = info;
                data[symbolCursor + 5] = visibility;
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(symbolCursor + 6), section);
                symbolCursor += 24;
            }
        }

        if (pltSymbol != 0)
        {
            WriteEntry(23, loadAddress + relocationOffset); // DT_JMPREL
            WriteEntry(2, 24); // DT_PLTRELSZ
            WriteEntry(20, 7); // DT_PLTREL = DT_RELA
            WriteWord(relocationOffset + 8, ((ulong)pltSymbol << 32) | 7); // R_X86_64_JUMP_SLOT
        }

        WriteEntry(5, loadAddress + stringOffset); // DT_STRTAB
        WriteEntry(10, (ulong)(stringCursor - stringOffset)); // DT_STRSZ
        WriteEntry(0, 0); // DT_NULL

        WriteProgramHeader(64, 1, 0, data.Length); // PT_LOAD
        WriteProgramHeader(120, 2, dynamicOffset, dynamicCursor - dynamicOffset); // PT_DYNAMIC
        return data;

        void WriteWord(int position, ulong value)
            => BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(position), value);

        void WriteEntry(ulong tag, ulong value)
        {
            WriteWord(dynamicCursor, tag);
            WriteWord(dynamicCursor + 8, value);
            dynamicCursor += 16;
        }

        ulong WriteString(string value)
        {
            var offset = stringCursor - stringOffset;
            stringCursor += Encoding.ASCII.GetBytes(value, data.AsSpan(stringCursor)) + 1;
            return (ulong)offset;
        }

        void WriteProgramHeader(int position, uint type, int offset, int size)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(position), type);
            WriteWord(position + 8, (ulong)offset);
            WriteWord(position + 16, (ulong)(loadAddress + offset));
            WriteWord(position + 32, (ulong)size);
            WriteWord(position + 40, (ulong)size);
        }
    }
}
