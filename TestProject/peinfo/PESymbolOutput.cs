using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using global::peinfo;

namespace TestProject.peinfo;

[CollectionDefinition(nameof(ConsoleOutput), DisableParallelization = true)]
public class ConsoleOutput;

[Collection(nameof(ConsoleOutput))]
public class PESymbolOutput
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrintsAlignedImportAndExportColumns(bool is64Bit)
    {
        var image = CreateImage(is64Bit);
        var lines = Inspect(image, Options.ShowImports | Options.IncludeDelayedImports | Options.ShowExports);

        AssertTable(lines, "  direct.dll",
            "    Ordinal             Hint    Name",
            "    -                   0x0000  NamedImport",
            "    0x25                -       -");

        AssertTable(lines, "  delayed.dll", is64Bit
            ? ["    Ordinal             Hint    Name",
               "    -                   0x002A  DelayedImport",
               "    0x25                -       -"]
            : ["    Ordinal             Hint    Name",
               "    -                   0x002A  DelayedImport"]);

        AssertTable(lines, "  sample.dll",
            "    Ordinal      RVA         Name / Forwarder",
            "    0x0008       -           ForwardedExport -> target.ActualExport",
            "    0x0007       0x000021C0  NamedExport",
            "    0x0007       0x000021C0  -",
            "    0x0008       -           -> target.ActualExport");

        var importsOnly = Inspect(image, Options.ShowImports);
        Assert.Contains("Forwarded functions:", importsOnly);
        AssertTable(importsOnly, "  sample.dll",
            "    Ordinal      RVA         Name / Forwarder",
            "    0x0008       -           ForwardedExport -> target.ActualExport",
            "    0x0008       -           -> target.ActualExport");
    }

    private static void AssertTable(string[] lines, string module, params string[] expected)
    {
        var start = Array.IndexOf(lines, module);
        Assert.True(start >= 0, $"Expected module {module}");
        Assert.Equal(expected, lines.Skip(start + 1).TakeWhile(line => line.StartsWith("    ", StringComparison.Ordinal)));
    }

    private static string[] Inspect(byte[] image, Options options)
    {
        using var output = new StringWriter();
        var previousOutput = Console.Out;
        try
        {
            Console.SetOut(output);
            Program.ProcessFile(image, "sample.dll", File.Exists, File.ReadAllBytes, options | Options.SuppressHeaders);
        }
        finally
        {
            Console.SetOut(previousOutput);
        }

        return output.ToString().Split(Environment.NewLine);
    }

    private static byte[] CreateImage(bool is64Bit)
    {
        var output = new BlobBuilder();
        new SymbolImageBuilder(is64Bit).Serialize(output);
        return output.ToArray();
    }

    private sealed class SymbolImageBuilder(bool is64Bit) : PEBuilder(
        new PEHeaderBuilder(machine: is64Bit ? Machine.Amd64 : Machine.I386,
                            imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
        deterministicIdProvider: null)
    {
        private readonly PEDirectoriesBuilder directories = new();

        protected override ImmutableArray<Section> CreateSections()
            => [new Section(".rdata", SectionCharacteristics.ContainsInitializedData | SectionCharacteristics.MemRead)];

        protected override PEDirectoriesBuilder GetDirectories() => directories;

        protected override BlobBuilder SerializeSection(string name, SectionLocation location)
        {
            var data = new byte[0x200];
            var sectionRva = location.RelativeVirtualAddress;

            void Write32(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

            // Export directory, address table, sorted name pointers and ordinal indexes.
            directories.ExportTable = new DirectoryEntry(sectionRva, 0x90);
            Write32(12, sectionRva + 0x40); // DLL name
            Write32(16, 7); // Ordinal base
            Write32(20, 2); // Address count
            Write32(24, 2); // Name count
            Write32(28, sectionRva + 0x28);
            Write32(32, sectionRva + 0x30);
            Write32(36, sectionRva + 0x38);
            Write32(0x28, sectionRva + 0x1C0);
            Write32(0x2C, sectionRva + 0x70);
            Write32(0x30, sectionRva + 0x50);
            Write32(0x34, sectionRva + 0x60);
            data[0x38] = 1;
            "sample.dll\0"u8.CopyTo(data.AsSpan(0x40));
            "ForwardedExport\0"u8.CopyTo(data.AsSpan(0x50));
            "NamedExport\0"u8.CopyTo(data.AsSpan(0x60));
            "target.ActualExport\0"u8.CopyTo(data.AsSpan(0x70));

            // Ordinary and delay-load descriptors, followed by the thunk tables and hint/name entries.
            directories.ImportTable = new DirectoryEntry(sectionRva + 0x90, 40);
            Write32(0x90, sectionRva + 0x100);
            Write32(0x9C, sectionRva + 0x150);
            Write32(0xA0, sectionRva + 0x100);
            directories.DelayImportTable = new DirectoryEntry(sectionRva + 0xB8, 64);
            Write32(0xB8, 1); // Descriptor uses RVAs.
            Write32(0xBC, sectionRva + 0x160);
            Write32(0xC8, sectionRva + 0x120);
            Write32(0x100, sectionRva + 0x170);
            Write32(0x120, sectionRva + 0x190);
            if (is64Bit)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(0x108), 0x8000000000000025);
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(0x128), 0x8000000000000025);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x104), 0x80000025);
            }

            "direct.dll\0"u8.CopyTo(data.AsSpan(0x150));
            "delayed.dll\0"u8.CopyTo(data.AsSpan(0x160));
            "NamedImport\0"u8.CopyTo(data.AsSpan(0x172));
            data[0x190] = 0x2A;
            "DelayedImport\0"u8.CopyTo(data.AsSpan(0x192));

            var section = new BlobBuilder();
            section.WriteBytes(data);
            return section;
        }
    }
}
