using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace checksum;

internal sealed class ManifestVerifier(string manifest, bool quiet, TextWriter output, TextWriter diagnostics, bool color)
{
    private const int MaxLineLength = 65536;
    private readonly string workingDirectory = Directory.GetCurrentDirectory();
    private readonly object outputLock = new();
    private long passed;
    private long mismatched;
    private long missing;
    private long errors;
    private long malformed;

    internal int Verify(string algorithm, string? key, int jobs)
    {
        using var provider = new HashProvider(algorithm, key);
        int digestLength;
        using (var probe = provider.CreateConfigured(out var error))
        {
            if (error is not null)
            {
                throw new ArgumentException(error);
            }

            var bits = probe!.HashSize;
            if (bits <= 0 || bits % 8 != 0 || bits / 4 >= MaxLineLength - 2)
            {
                throw new ArgumentException("The selected provider does not advertise a supported digest size.");
            }

            digestLength = bits / 8;
        }

        using var stream = manifest == "-"
            ? Console.OpenStandardInput()
            : FileHasher.OpenRead(Path.Combine(workingDirectory, manifest));
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        if (reader.Peek() == '\uFEFF')
        {
            _ = reader.Read();
        }

        // A pipe producer can keep stdin open after a record. Report its result before reading again.
        FileJobs.Run(ReadEntries(reader, digestLength), manifest == "-" || !stream.CanSeek ? 1 : jobs,
            (entry, hasher) => VerifyEntry(entry, hasher, provider));

        var total = passed + mismatched + missing + errors;
        if (total == 0)
        {
            diagnostics.WriteLine($"{EscapeDisplay(manifest)}: no usable checksum entries.");
        }

        if (!quiet || malformed != 0 || passed != total || total == 0)
        {
            diagnostics.WriteLine($"Verified {total} entries: {passed} OK, {mismatched} mismatched, "
                + $"{missing} missing, {errors} errors, {malformed} malformed.");
        }

        return malformed != 0 || total == 0 ? 2 : passed == total ? 0 : 1;
    }

    private IEnumerable<Entry> ReadEntries(TextReader reader, int digestLength)
    {
        var line = new StringBuilder();
        var lineNumber = 0L;
        while (true)
        {
            var overlong = false;
            int character;
            while ((character = reader.Read()) >= 0 && character != '\n')
            {
                // Leave room for CR in a CRLF terminator.
                if (line.Length <= MaxLineLength)
                {
                    line.Append((char)character);
                }
                else
                {
                    overlong = true;
                }
            }

            if (character < 0 && line.Length == 0 && !overlong)
            {
                yield break;
            }

            lineNumber++;
            var crlf = character == '\n' && line.Length != 0 && line[line.Length - 1] == '\r';
            if (crlf)
            {
                line.Length--;
            }

            if (overlong || line.Length > MaxLineLength)
            {
                ReportMalformed(lineNumber, $"line exceeds {MaxLineLength} characters.");
            }
            else if (line.Length != 0)
            {
                var entry = ParseEntry(line, digestLength, lineNumber, crlf);
                if (entry is not null)
                {
                    yield return entry;
                }
            }

            line.Length = 0;
        }
    }

    private Entry? ParseEntry(StringBuilder line, int digestLength, long lineNumber, bool crlf)
    {
        var escaped = line[0] == '\\';
        var digestStart = escaped ? 1 : 0;
        var separator = digestStart + (digestLength * 2);
        if (line.Length <= separator + 2 || line[separator] != ' '
            || (line[separator + 1] != '*' && line[separator + 1] != ' '))
        {
            ReportMalformed(lineNumber, "expected a digest of the selected length, a separator and a filename.");
            return null;
        }

        var digest = new byte[digestLength];
        for (var index = 0; index < digest.Length; index++)
        {
            var high = HexValue(line[digestStart + (index * 2)]);
            var low = HexValue(line[digestStart + (index * 2) + 1]);
            if (high < 0 || low < 0)
            {
                ReportMalformed(lineNumber, "digest contains a non-hexadecimal character.");
                return null;
            }

            digest[index] = (byte)((high << 4) | low);
        }

        var filename = line.ToString(separator + 2, line.Length - separator - 2);
        if (escaped)
        {
            var decoded = UnescapeFilename(filename);
            if (decoded is null)
            {
                ReportMalformed(lineNumber, "invalid filename escape.");
                return null;
            }

            filename = decoded;
        }
        else if (crlf && Environment.OSVersion.Platform != PlatformID.Win32NT && HasCarriageReturnPath(filename))
        {
            ReportMalformed(lineNumber, "ambiguous carriage return at the end of the filename. Regenerate the manifest.");
            return null;
        }

        return new Entry(filename, digest);
    }

    private bool HasCarriageReturnPath(string filename)
    {
        try
        {
            _ = File.GetAttributes(Path.Combine(workingDirectory, filename + '\r'));
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static string? UnescapeFilename(string filename)
    {
        var result = new StringBuilder(filename.Length);
        for (var index = 0; index < filename.Length; index++)
        {
            var character = filename[index];
            if (character == '\\')
            {
                if (++index == filename.Length)
                {
                    return null;
                }

                switch (filename[index])
                {
                    case 'n':
                        character = '\n';
                        break;
                    case 'r':
                        character = '\r';
                        break;
                    case '\\':
                        break;
                    default:
                        return null;
                }
            }

            result.Append(character);
        }

        return result.ToString();
    }

    private static int HexValue(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'a' and <= 'f' => character - 'a' + 10,
        >= 'A' and <= 'F' => character - 'A' + 10,
        _ => -1
    };

    private void ReportMalformed(long lineNumber, string message)
    {
        malformed++;
        lock (outputLock)
        {
            diagnostics.WriteLine($"{EscapeDisplay(manifest)}:{lineNumber}: {message}");
        }
    }

    private void VerifyEntry(Entry entry, FileHasher hasher, HashProvider provider)
    {
        var result = CheckEntry(entry, hasher, provider, out var reason);
        lock (outputLock)
        {
            switch (result)
            {
                case "OK":
                    passed++;
                    if (quiet)
                    {
                        return;
                    }

                    break;
                case "FAILED":
                    mismatched++;
                    break;
                case "NOT FOUND":
                    missing++;
                    break;
                default:
                    errors++;
                    break;
            }

            var detail = reason is null ? "" : $" ({EscapeDisplay(reason)})";
            VerificationOutput.WriteResult(output, EscapeDisplay(entry.Filename), result, detail, color);
        }
    }

    private string CheckEntry(Entry entry, FileHasher hasher, HashProvider provider, out string? reason)
    {
        reason = null;
        var openingFile = false;
        try
        {
            using var algorithm = provider.CreateConfigured(out reason);
            if (reason is not null)
            {
                return "ERROR";
            }

            openingFile = true;
            using var file = FileHasher.OpenRead(Path.Combine(workingDirectory, entry.Filename));
            openingFile = false;
            var digest = hasher.HashStream(file, algorithm!);
            return digest.SequenceEqual(entry.Digest) ? "OK" : "FAILED";
        }
        catch (FileNotFoundException) when (openingFile)
        {
            return "NOT FOUND";
        }
        catch (DirectoryNotFoundException) when (openingFile)
        {
            return "NOT FOUND";
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return "ERROR";
        }
    }

    internal static string EscapeDisplay(string value)
    {
        var escaped = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.GetUnicodeCategory(character) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                escaped.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                escaped.Append(character);
            }
        }

        return escaped.ToString();
    }

    private sealed class Entry(string filename, byte[] digest)
    {
        internal string Filename { get; } = filename;
        internal byte[] Digest { get; } = digest;
    }
}