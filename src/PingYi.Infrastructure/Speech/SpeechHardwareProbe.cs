using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using PingYi.Core;

namespace PingYi.Infrastructure;

internal static class SpeechHardwareProbe
{
    internal static SpeechHardware Read(TranslationLoad translation) =>
        new(Environment.ProcessorCount, AvailableMiB(), Avx2.IsSupported, translation);

    private static long AvailableMiB()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                if (GlobalMemoryStatusEx(ref status)) return (long)(status.AvailablePhysical >> 20);
            }
            else if (OperatingSystem.IsLinux())
                return ParseAvailableMiB(File.ReadLines("/proc/meminfo"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or EntryPointNotFoundException
            or DllNotFoundException) { }
        return 0;
    }

    internal static long ParseAvailableMiB(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal)) continue;
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields is [_, var amount, "kB"] &&
                long.TryParse(amount, NumberStyles.None, CultureInfo.InvariantCulture, out var kib)) return kib / 1024;
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
