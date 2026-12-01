using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinBatteryHub.Services.Providers
{
    internal static class WindowsHid
    {
        private const uint PresentDeviceInterfaces = 0x12;
        private const uint FileShareReadWrite = 3;
        private const uint OpenExisting = 3;
        private const uint ReadWriteAccess = 0xC0000000;
        private const uint Overlapped = 0x40000000;
        private const int NoMoreItems = 259;
        private const int HidpStatusSuccess = 0x00110000;

        internal readonly record struct ReportCapabilities(
            ushort UsagePage, ushort Usage, int InputReportLength, int OutputReportLength);

        internal static List<string> EnumeratePaths(ushort vendorId, ushort productId)
        {
            string id = $"vid_{vendorId:x4}&pid_{productId:x4}";
            var paths = new List<string>();
            HidD_GetHidGuid(out var hidClass);
            IntPtr deviceSet = SetupDiGetClassDevsW(in hidClass, IntPtr.Zero, IntPtr.Zero, PresentDeviceInterfaces);
            if (deviceSet == IntPtr.Zero || deviceSet == new IntPtr(-1))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                for (uint index = 0; ; index++)
                {
                    var deviceInterface = new DeviceInterface { Size = (uint)Marshal.SizeOf<DeviceInterface>() };
                    if (!SetupDiEnumDeviceInterfaces(deviceSet, IntPtr.Zero, in hidClass, index, ref deviceInterface))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == NoMoreItems) return paths;
                        throw new Win32Exception(error);
                    }

                    SetupDiGetDeviceInterfaceDetailW(deviceSet, in deviceInterface, IntPtr.Zero, 0, out uint size, IntPtr.Zero);
                    if (size == 0) continue;

                    IntPtr detail = Marshal.AllocHGlobal(checked((int)size));
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(deviceSet, in deviceInterface, detail, size, out _, IntPtr.Zero))
                            continue;

                        string? path = Marshal.PtrToStringUni(detail + sizeof(uint));
                        if (path?.Contains(id, StringComparison.OrdinalIgnoreCase) == true) paths.Add(path);
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(deviceSet); }
        }

        internal static SafeFileHandle OpenMetadata(string path) => Open(path, 0, false);

        internal static SafeFileHandle OpenReadWrite(string path, bool asynchronous) => Open(path, ReadWriteAccess, asynchronous);

        private static SafeFileHandle Open(string path, uint access, bool asynchronous) =>
            CreateFileW(path, access, FileShareReadWrite, IntPtr.Zero, OpenExisting, asynchronous ? Overlapped : 0, IntPtr.Zero);

        internal static ReportCapabilities? ReadCapabilities(SafeFileHandle handle)
        {
            if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out var data)) return null;
            try
            {
                if (HidP_GetCaps(data, out var caps) != HidpStatusSuccess) return null;
                return new ReportCapabilities(caps.UsagePage, caps.Usage, caps.InputReportByteLength, caps.OutputReportByteLength);
            }
            finally { HidD_FreePreparsedData(data); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInterface
        {
            public uint Size;
            public Guid InterfaceClass;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct HidCapabilities
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            public fixed ushort Reserved[17];
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")]
        private static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr data);

        [DllImport("hid.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_FreePreparsedData(IntPtr data);

        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr data, out HidCapabilities capabilities);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(in Guid classGuid, IntPtr enumerator, IntPtr parentWindow, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, in Guid hidClass, uint index, ref DeviceInterface result);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, in DeviceInterface deviceInterface, IntPtr detail,
            uint size, out uint required, IntPtr device);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    }
}
