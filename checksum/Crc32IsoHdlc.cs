#if NETCOREAPP || NETSTANDARD2_1
using System;
using System.Buffers.Binary;
using System.IO.Hashing;
using System.Security.Cryptography;

namespace checksum;

internal sealed class Crc32IsoHdlc : HashAlgorithm
{
    private readonly Crc32 crc = new();

    internal Crc32IsoHdlc()
    {
        HashSizeValue = 32;
    }

    public override void Initialize() => crc.Reset();

    protected override void HashCore(byte[] array, int ibStart, int cbSize) =>
        crc.Append(array.AsSpan(ibStart, cbSize));

    protected override byte[] HashFinal()
    {
        var hash = new byte[sizeof(uint)];
        // Format the numeric ISO-HDLC value consistently with external checksum tools.
        BinaryPrimitives.WriteUInt32BigEndian(hash, crc.GetCurrentHashAsUInt32());
        return hash;
    }
}
#endif