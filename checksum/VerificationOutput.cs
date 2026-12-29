using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace checksum;

/// <summary>
/// Writes redirected verification records through the operating system's standard handles.
/// </summary>
internal sealed class VerificationOutput(TextWriter console, int descriptor, bool windows, IntPtr handle) : TextWriter
{
    private const int Interrupted = 4;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;

    public override Encoding Encoding => console.Encoding;

    internal static TextWriter ForStandardHandle(TextWriter console, int descriptor)
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            var handle = GetStdHandle(descriptor == 1 ? StdOutputHandle : StdErrorHandle);
            return GetConsoleMode(handle, out _) ? console : new VerificationOutput(console, descriptor, true, handle);
        }

        // Mono already uses sequential descriptor writes and reports Unix pipe errors.
        return Type.GetType("Mono.Runtime") is not null || IsTerminal(descriptor) == 1 ? console : new VerificationOutput(console, descriptor, false, IntPtr.Zero);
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
        if (!WriteFile(handle, address, length, out var written, IntPtr.Zero))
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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(IntPtr handle, IntPtr buffer, int length, out int written, IntPtr overlapped);
}