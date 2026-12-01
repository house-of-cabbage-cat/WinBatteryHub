using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using WinBatteryHub.Models;

namespace WinBatteryHub.Services.Providers
{
    public class WirelessKeyboardBatteryProvider : IHardwareBatteryProvider
    {
        public string ProviderName => "2.4G Wireless Keyboard Provider (FL·ESPORTS / Royuan)";


        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        [DllImport("hid.dll", SetLastError = true)]
        private static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public uint cbSize;
            public Guid interfaceClassGuid;
            public uint flags;
            public IntPtr reserved;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr hDevInfo, IntPtr devInfo, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr hDevInfo, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, ref uint requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr hDevInfo);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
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

        [DllImport("hid.dll", SetLastError = true)]
        private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, int reportBufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, int reportBufferLength);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);


        public Task<List<DeviceBatteryInfo>> PollDevicesAsync()
        {
            return Task.Run(() =>
            {
                var list = new List<DeviceBatteryInfo>();
                try
                {
                    var royuanInfo = QueryRoyuanKeyboardBattery();
                    if (royuanInfo != null)
                    {
                        list.Add(royuanInfo);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error polling 2.4G wireless keyboards: {ex.Message}");
                }
                return list;
            });
        }

        private DeviceBatteryInfo? QueryRoyuanKeyboardBattery()
        {
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr hDevInfo = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x12);
            if (hDevInfo == IntPtr.Zero || hDevInfo.ToInt64() == -1) return null;

            uint idx = 0;
            var ifData = new SP_DEVICE_INTERFACE_DATA();
            ifData.cbSize = (uint)Marshal.SizeOf(ifData);

            try
            {
                while (SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref hidGuid, idx, ref ifData))
                {
                    uint reqSize = 0;
                    SetupDiGetDeviceInterfaceDetail(hDevInfo, ref ifData, IntPtr.Zero, 0, ref reqSize, IntPtr.Zero);
                    IntPtr detailMem = Marshal.AllocHGlobal((int)reqSize);
                    Marshal.WriteInt32(detailMem, IntPtr.Size == 8 ? 8 : 6);

                    try
                    {
                        if (SetupDiGetDeviceInterfaceDetail(hDevInfo, ref ifData, detailMem, reqSize, ref reqSize, IntPtr.Zero))
                        {
                            string? path = Marshal.PtrToStringAuto(new IntPtr(detailMem.ToInt64() + 4));
                            if (!string.IsNullOrEmpty(path) && path.IndexOf("vid_3151", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                using var h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                                if (!h.IsInvalid)
                                {
                                    if (HidD_GetPreparsedData(h, out IntPtr prep))
                                    {
                                        HidP_GetCaps(prep, out HIDP_CAPS caps);
                                        HidD_FreePreparsedData(prep);

                                        // Interface MI_02 with vendor UsagePage 0xFFFF, Usage 0x0002, 65-byte feature report
                                        if (caps.UsagePage == 0xFFFF && caps.Usage == 0x0002 && caps.FeatureReportByteLength == 65)
                                        {
                                            // Send receiver status query frame (Opcode 0xF7: query receiver telemetry without touching keyboard lighting/keymap)
                                            byte[] outBuf = new byte[65];
                                            outBuf[0] = 0; // Report ID 0
                                            outBuf[1] = 0xF7; // Opcode 0xF7 (Receiver Bit7 Status Query)
                                            outBuf[3] = (byte)(0xFF - 0xF7); // Checksum
                                            int battery = -1;
                                            if (HidD_SetFeature(h, outBuf, outBuf.Length))
                                            {
                                                Thread.Sleep(20);
                                                byte[] response = new byte[65];
                                                if (HidD_GetFeature(h, response, response.Length))
                                                    battery = DecodeBattery(response);
                                            }

                                            bool knownModel = path.Contains("pid_5052", StringComparison.OrdinalIgnoreCase);
                                            return new DeviceBatteryInfo
                                            {
                                                Id = $"ROYUAN_{path}",
                                                LegacyIds = knownModel ? new[] { "ROYUAN_VID_3151_PID_5052" } : Array.Empty<string>(),
                                                Name = knownModel ? "腹灵 昔涟·往昔的涟漪" : "腹灵 2.4G 无线机械键盘",
                                                Category = DeviceCategory.Keyboard,
                                                BatteryPercentage = battery,
                                                Status = battery == 100 ? BatteryStatus.Full : BatteryStatus.Unknown,
                                                IsConnected = battery >= 0,
                                                IsConnectionUnknown = battery < 0,
                                                ConnectionType = "2.4G 接收器"
                                            };
                                        }
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailMem);
                    }
                    idx++;
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(hDevInfo);
            }

            return null;
        }

        internal static int DecodeBattery(ReadOnlySpan<byte> response) =>
            response.Length > 2 && response[1] == 0 && response[2] is > 0 and <= 100 ? response[2] : -1;

        public void Dispose()
        {
        }
    }
}

