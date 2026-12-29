using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace checksum;

/// <summary>
/// Writes verification results to terminals and redirected standard handles.
/// </summary>
internal sealed class VerificationOutput(TextWriter console, int descriptor, bool windows, IntPtr handle) : TextWriter
{
    private const int Interrupted = 4;
    private const int IoPending = 997;
    private const uint FileTypePipe = 3;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;

    private readonly bool windowsPipe = windows && GetFileType(handle) == FileTypePipe;

    public override Encoding Encoding => console.Encoding;

    internal static bool SupportsTerminalColors =>
        Environment.OSVersion.Platform == PlatformID.Win32NT
        || Environment.GetEnvironmentVariable("TERM") is { Length: > 0 } term && term != "dumb";

    internal static TextWriter ForStandardHandle(TextWriter console, int descriptor, out bool isTerminal)
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            var handle = GetStdHandle(descriptor == 1 ? StdOutputHandle : StdErrorHandle);
            isTerminal = GetConsoleMode(handle, out _);
            return isTerminal ? console : new VerificationOutput(console, descriptor, true, handle);
        }

        isTerminal = IsTerminal(descriptor) == 1;
        // Mono already uses sequential descriptor writes and reports Unix pipe errors.
        return isTerminal || FileJobs.IsMono ? console : new VerificationOutput(console, descriptor, false, IntPtr.Zero);
    }

    internal static void WriteResult(TextWriter output, string filename, string status, string detail, bool color)
    {
        if (!color)
        {
            output.WriteLine($"{filename}: {status}{detail}");
            return;
        }

        var foreground = status switch
        {
            "OK" => ConsoleColor.Green,
            "NOT FOUND" => ConsoleColor.Yellow,
            _ => ConsoleColor.Red
        };
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            // Write to stdout directly so color still works with stdin redirected on Mono.
            var start = foreground switch
            {
                ConsoleColor.Green => "\u001b[92m",
                ConsoleColor.Yellow => "\u001b[93m",
                _ => "\u001b[91m"
            };
            output.WriteLine($"{filename}: {start}{status}\u001b[39m{detail}");
            return;
        }

        var previous = Console.ForegroundColor;
        output.Write($"{filename}: ");
        try
        {
            Console.ForegroundColor = foreground;
            output.Write(status);
        }
        finally
        {
            Console.ForegroundColor = previous;
        }

        output.WriteLine(detail);
    }

    public override void WriteLine(string? value)
    {
        // Sequential writes preserve shared offsets when the shell duplicates stdout onto stderr.
        // Console's own pipe streams can swallow broken-pipe errors.
        var bytes = Encoding.GetBytes(value + NewLine);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var address = pinned.AddrOfPinnedObject();
            var remaining = bytes.Length;
            while (remaining != 0)
            {
                var count = windows ? WriteWindows(address, remaining) : WriteUnix(address, remaining);
                if (count == 0)
                {
                    throw new IOException("The verification output stream stopped accepting data.");
                }

                address = IntPtr.Add(address, count);
                remaining -= count;
            }
        }
        finally
        {
            pinned.Free();
        }
    }

    private int WriteWindows(IntPtr address, int length)
    {
        if (windowsPipe)
        {
            return WriteWindowsPipe(address, length);
        }

        if (!WriteFile(handle, address, length, out var written, IntPtr.Zero))
        {
            throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }

        return written;
    }

    private int WriteWindowsPipe(IntPtr address, int length)
    {
        using var completed = new EventWaitHandle(false, EventResetMode.ManualReset);
        // Flag the event so this write cannot post to an inherited handle's completion port.
        var overlapped = new NativeOverlapped
        {
            EventHandle = IntPtr.Add(completed.SafeWaitHandle.DangerousGetHandle(), 1)
        };

        if (!WriteFile(handle, address, length, out _, ref overlapped))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != IoPending)
            {
                throw new IOException(new Win32Exception(error).Message);
            }
        }

        if (!GetOverlappedResult(handle, ref overlapped, out var written, true))
        {
            throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }

        return written;
    }

    private int WriteUnix(IntPtr address, int length)
    {
        while (true)
        {
            var written = WriteDescriptor(descriptor, address, (UIntPtr)(uint)length).ToInt64();
            if (written >= 0)
            {
                return (int)written;
            }

            var error = Marshal.GetLastWin32Error();
            if (error != Interrupted)
            {
                throw new IOException(new Win32Exception(error).Message);
            }
        }
    }

    [DllImport("libc", EntryPoint = "isatty")]
    private static extern int IsTerminal(int descriptor);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern IntPtr WriteDescriptor(int descriptor, IntPtr buffer, UIntPtr length);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(IntPtr handle, IntPtr buffer, int length, out int written, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(IntPtr handle, IntPtr buffer, int length, out int written, ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(IntPtr handle, ref NativeOverlapped overlapped, out int written, [MarshalAs(UnmanagedType.Bool)] bool wait);
}