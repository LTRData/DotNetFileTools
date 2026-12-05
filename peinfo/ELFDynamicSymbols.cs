using Arsenal.ImageMounter.IO.Native;
using System.Buffers.Binary;

namespace peinfo;

internal sealed record ELFDynamicSymbols(ELFDynamicSymbols.Symbol[] Imports, ELFDynamicSymbols.Symbol[] Exports)
{
    internal readonly record struct Symbol(string Name, string? Version)
    {
        public override string ToString() => Version is null ? Name : $"{Name}@{Version}";
    }

    public static ELFDynamicSymbols? Read(ReadOnlySpan<byte> fileData,
                                          ElfReader reader,
                                          ReadOnlySpan<byte> strings,
                                          Dictionary<ulong, ulong> tags)
    {
        try
        {
            return new SymbolReader(fileData, reader, strings, tags).Read();
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException or InvalidDataException)
        {
            // Invalid symbol metadata should not prevent dependency listing.
            return null;
        }
    }

    private readonly ref struct SymbolReader(ReadOnlySpan<byte> data,
                                             ElfReader reader,
                                             ReadOnlySpan<byte> stringTable,
                                             Dictionary<ulong, ulong> tags)
    {
        private readonly ReadOnlySpan<byte> fileData = data;
        private readonly ReadOnlySpan<byte> strings = stringTable;
        private readonly bool is64 = reader.Header.Is64;
        private readonly bool littleEndian = reader.Header.IsLittleEndian;

        public ELFDynamicSymbols Read()
        {
            var symbolTable = GetTable(6); // DT_SYMTAB
            if (symbolTable.IsEmpty)
            {
                return new([], []);
            }

            var entrySize = is64 ? 24 : 16;
            if (GetValue(11) != (ulong)entrySize) // DT_SYMENT
            {
                throw new InvalidDataException();
            }

            var pltImports = new HashSet<int>();
            var pltRelocations = GetTable(23); // DT_JMPREL
            var maxPltSymbol = ReadRelocations(pltRelocations[..checked((int)GetValue(2))],
                                               hasAddend: GetValue(20) == 7, pltImports); // DT_PLTRELSZ, DT_PLTREL
            var maxRelSymbol = ReadRelocations(GetTable(17)[..checked((int)GetValue(18))], hasAddend: false); // DT_REL, DT_RELSZ
            var maxRelaSymbol = ReadRelocations(GetTable(7)[..checked((int)GetValue(8))], hasAddend: true); // DT_RELA, DT_RELASZ
            // An empty GNU hash table can omit imports that are referenced by relocations.
            var lastRelocationSymbol = Math.Max(maxPltSymbol, Math.Max(maxRelSymbol, maxRelaSymbol));
            var symbolCount = Math.Max(GetHashSymbolCount(), checked(lastRelocationSymbol + 1));
            symbolTable = symbolTable[..checked(symbolCount * entrySize)];

            var versionTable = GetTable(0x6ffffff0); // DT_VERSYM
            if (!versionTable.IsEmpty)
            {
                versionTable = versionTable[..checked(symbolCount * 2)];
            }

            var imports = new List<Symbol>();
            var exports = new List<Symbol>();
            var requiredVersions = new Dictionary<int, string>();
            var definedVersions = new Dictionary<int, string>();
            ReadRequiredVersions(requiredVersions);
            ReadDefinedVersions(definedVersions);

            for (var index = 1; index < symbolCount; index++)
            {
                var entry = symbolTable[(index * entrySize)..];
                var info = entry[is64 ? 4 : 12];
                var binding = info >> 4;
                var type = info & 0xf;
                var visibility = entry[is64 ? 5 : 13] & 3;
                var undefined = ReadUInt16(entry[(is64 ? 6 : 14)..]) == 0; // SHN_UNDEF
                var isFunction = type is 2 or 10; // STT_FUNC, STT_GNU_IFUNC
                // PLT relocations also identify callable symbols marked STT_NOTYPE.
                var isImport = undefined && binding == 1 && (isFunction || (type == 0 && pltImports.Contains(index)));
                var isExport = !undefined && binding is 1 or 2 && visibility is 0 or 3 && (isFunction || type == 0);
                if (!isImport && !isExport)
                {
                    continue;
                }

                var nameOffset = ReadUInt32(entry);
                if (nameOffset == 0)
                {
                    continue;
                }

                var name = ELFViewer.ReadDynamicString(strings, nameOffset);
                var version = versionTable.IsEmpty ? 1 : ReadUInt16(versionTable[(index * 2)..]);
                var versionIndex = version & 0x7fff;
                var versions = isImport ? requiredVersions : definedVersions;

                if (versionIndex == 0)
                {
                    continue;
                }

                string? versionName = null;
                if (versionIndex > 1 && !versions.TryGetValue(versionIndex, out versionName))
                {
                    continue;
                }

                if (isImport)
                {
                    imports.Add(new Symbol(name, versionName));
                }
                else
                {
                    exports.Add(new Symbol(name, versionName));
                    if (versionName is not null && (version & 0x8000) == 0)
                    {
                        exports.Add(new Symbol(name, null));
                    }
                }
            }

            return new([.. imports], [.. exports]);
        }

        private int GetHashSymbolCount()
        {
            var sysvHash = GetTable(4); // DT_HASH
            if (!sysvHash.IsEmpty)
            {
                return checked((int)ReadUInt32(sysvHash[4..])); // nchain
            }

            var gnuHash = GetTable(0x6ffffef5); // DT_GNU_HASH
            if (gnuHash.IsEmpty)
            {
                return 0;
            }

            var bucketCount = checked((int)ReadUInt32(gnuHash));
            var firstSymbol = checked((int)ReadUInt32(gnuHash[4..]));
            var bloomCount = checked((int)ReadUInt32(gnuHash[8..]));
            var buckets = gnuHash[checked(16 + bloomCount * (is64 ? 8 : 4))..];
            var chains = buckets[checked(bucketCount * 4)..];
            var lastBucket = 0;
            for (var index = 0; index < bucketCount; index++)
            {
                lastBucket = Math.Max(lastBucket, checked((int)ReadUInt32(buckets[(index * 4)..])));
            }

            if (lastBucket == 0)
            {
                return firstSymbol;
            }

            var chainOffset = checked((lastBucket - firstSymbol) * 4);
            while ((ReadUInt32(chains[chainOffset..]) & 1) == 0)
            {
                chainOffset += 4;
            }

            return checked(firstSymbol + chainOffset / 4 + 1);
        }

        private int ReadRelocations(ReadOnlySpan<byte> entries, bool hasAddend, HashSet<int>? symbolIndices = null)
        {
            var wordSize = is64 ? 8 : 4;
            var entrySize = (hasAddend ? 3 : 2) * wordSize;
            var mips64 = is64 && (ushort)reader.Header.Machine == 8;
            var maxSymbol = 0;

            for (var offset = 0; offset <= entries.Length - entrySize; offset += entrySize)
            {
                var info = entries[(offset + wordSize)..];
                var symbol = checked((int)(is64
                    ? ReadUInt32(info[(mips64 || !littleEndian ? 0 : 4)..])
                    : ReadUInt32(info) >> 8));
                maxSymbol = Math.Max(maxSymbol, symbol);
                symbolIndices?.Add(symbol);
            }

            return maxSymbol;
        }

        private void ReadRequiredVersions(Dictionary<int, string> versions)
        {
            var need = GetTable(0x6ffffffe); // DT_VERNEED
            var count = GetValue(0x6fffffff); // DT_VERNEEDNUM
            for (ulong index = 0; index < count && !need.IsEmpty; index++)
            {
                var aux = need[checked((int)ReadUInt32(need[8..]))..]; // vn_aux
                var auxCount = ReadUInt16(need[2..]); // vn_cnt
                for (var entry = 0; entry < auxCount && !aux.IsEmpty; entry++)
                {
                    var versionIndex = ReadUInt16(aux[6..]) & 0x7fff; // vna_other
                    versions[versionIndex] = ELFViewer.ReadDynamicString(strings, ReadUInt32(aux[8..])); // vna_name
                    aux = NextVersionEntry(aux, ReadUInt32(aux[12..])); // vna_next
                }

                need = NextVersionEntry(need, ReadUInt32(need[12..])); // vn_next
            }
        }

        private void ReadDefinedVersions(Dictionary<int, string> versions)
        {
            var definition = GetTable(0x6ffffffc); // DT_VERDEF
            var count = GetValue(0x6ffffffd); // DT_VERDEFNUM
            for (ulong index = 0; index < count && !definition.IsEmpty; index++)
            {
                var versionIndex = ReadUInt16(definition[4..]) & 0x7fff; // vd_ndx
                var aux = definition[checked((int)ReadUInt32(definition[12..]))..]; // vd_aux
                versions[versionIndex] = ELFViewer.ReadDynamicString(strings, ReadUInt32(aux)); // vda_name
                definition = NextVersionEntry(definition, ReadUInt32(definition[16..])); // vd_next
            }
        }

        private static ReadOnlySpan<byte> NextVersionEntry(ReadOnlySpan<byte> entry, uint offset)
            => offset == 0 ? default : entry[checked((int)offset)..];

        private ulong GetValue(ulong tag) => tags.TryGetValue(tag, out var value) ? value : 0;

        private ReadOnlySpan<byte> GetTable(ulong tag)
        {
            var address = GetValue(tag);
            if (address == 0)
            {
                return default;
            }

            var offset = reader.VaToFile(address);
            return offset < 0 ? throw new InvalidDataException() : fileData[checked((int)offset)..];
        }

        private ushort ReadUInt16(ReadOnlySpan<byte> value)
            => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(value) : BinaryPrimitives.ReadUInt16BigEndian(value);

        private uint ReadUInt32(ReadOnlySpan<byte> value)
            => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(value) : BinaryPrimitives.ReadUInt32BigEndian(value);
    }
}
