using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinBatteryHub.Services.Providers
{
    internal static class Vader4KernelBattery
    {
        internal const uint IoctlGetBattery = (0x22u << 16) | (1u << 14) | (0x800u << 2);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Info
        {
            public uint Version;
            public int Percentage;
            public byte Raw;
            public byte DeviceId;
            public byte ConnectType;
            public byte Flags;

            public bool Seen => (Flags & 0x1) != 0;
        }

        internal static Info? TryRead()
        {
            using var handle = CreateFileW(@"\\.\Vader4Battery", 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            var info = new Info();
            bool ok = DeviceIoControl(handle, IoctlGetBattery, IntPtr.Zero, 0, ref info, Marshal.SizeOf<Info>(), out int returned, IntPtr.Zero);
            return ok && returned >= Marshal.SizeOf<Info>() && info.Version == 1 ? info : null;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize, ref Info output, int outputSize, out int returned, IntPtr overlapped);
    }
}
