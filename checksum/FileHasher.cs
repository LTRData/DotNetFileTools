using System.IO;
using System.Security.Cryptography;

namespace checksum;

internal sealed class FileHasher
{
    private const int BufferSize = 1024 * 1024;
    private byte[]? buffer;

    internal byte[] HashFile(string path, HashAlgorithm algorithm)
    {
        using var stream = OpenRead(path);
        return HashStream(stream, algorithm);
    }

    internal static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);

    internal byte[] HashStream(Stream stream, HashAlgorithm algorithm)
    {
        var bytes = buffer ??= new byte[BufferSize];
        int bytesRead;

        while ((bytesRead = stream.Read(bytes, 0, bytes.Length)) > 0)
        {
            // Using the input array and offset also works on providers with legacy transform semantics.
            _ = algorithm.TransformBlock(bytes, 0, bytesRead, bytes, 0);
        }

        _ = algorithm.TransformFinalBlock(bytes, 0, 0);
        return algorithm.Hash!;
    }
}