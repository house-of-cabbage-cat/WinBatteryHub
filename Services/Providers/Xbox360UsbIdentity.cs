using System.Runtime.InteropServices;
using System.Text;

namespace WinBatteryHub.Services.Providers
{
    internal static class Xbox360UsbIdentity
    {
        internal const ushort VendorId = 0x045E;
        internal const ushort ProductId = 0x028E;

        private const string UsbHardwareId = @"USB\VID_045E&PID_028E";
        private const uint MatchPresentEnumerator = 0x101;
        private const int BufferTooSmall = 0x1A;
        private const uint StringProperty = 0x12;
        private const uint UInt32Property = 0x07;
        private const uint FileTimeProperty = 0x10;
        private static readonly Guid UsbHubInterface = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");
        private static readonly DevicePropertyKey BusReportedDescription = new()
        {
            Format = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"),
            Id = 4
        };
        private static readonly DevicePropertyKey Parent = new()
        {
            Format = new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"),
            Id = 8
        };
        private static readonly DevicePropertyKey Address = new()
        {
            Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            Id = 30
        };
        private static readonly DevicePropertyKey LastArrival = new()
        {
            Format = new Guid("83da6326-97a6-4088-9453-a1923f573b29"),
            Id = 102
        };

        internal readonly record struct Attachment(string HubPath, uint Port, long Arrival);

        internal static string? ResolveModel(int activeControllers, IReadOnlyList<string?> usbDescriptions)
        {
            if (activeControllers != 1 || usbDescriptions.Count != 1) return null;

            return usbDescriptions[0]?.Trim().ToUpperInvariant() switch
            {
                "FLYDIGI VADER4" or "FLYDIGI VADER4 PRO" or "FLYDIGI VADER 4 PRO" => "飞智黑武士 4 Pro",
                _ => null
            };
        }

        internal static IReadOnlyList<string?> ReadPresentUsbDescriptions() =>
            ReadPresentUsbIds().Select(id => CM_Locate_DevNodeW(out uint node, id, 0) == 0
                ? ReadStringProperty(node, BusReportedDescription) : null).ToArray();

        internal static Attachment? ReadVader4Attachment()
        {
            var ids = ReadPresentUsbIds();
            if (ids.Length != 1 || CM_Locate_DevNodeW(out uint node, ids[0], 0) != 0 ||
                ResolveModel(1, [ReadStringProperty(node, BusReportedDescription)]) == null)
                return null;

            string? parent = ReadStringProperty(node, Parent);
            byte[] address = new byte[sizeof(uint)];
            byte[] time = new byte[sizeof(long)];
            if (string.IsNullOrEmpty(parent) || ReadProperty(node, Address, UInt32Property, address) != address.Length ||
                ReadProperty(node, LastArrival, FileTimeProperty, time) != time.Length)
                return null;

            uint port = BitConverter.ToUInt32(address);
            long arrival = BitConverter.ToInt64(time);
            if (port is 0 or > 255 || arrival <= 0) return null;

            string? path = ReadHubInterface(parent);
            return path == null ? null : new Attachment(path, port, arrival);
        }

        private static string? ReadHubInterface(string parent)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (CM_Get_Device_Interface_List_SizeW(out uint length, in UsbHubInterface, parent, 0) != 0 || length < 2)
                    return null;
                var buffer = new char[length];
                int status = CM_Get_Device_Interface_ListW(in UsbHubInterface, parent, buffer, length, 0);
                if (status == BufferTooSmall) continue;
                if (status != 0) return null;

                var paths = new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                return paths.Length == 1 ? paths[0] : null;
            }
            return null;
        }

        private static string[] ReadPresentUsbIds()
        {
            // Count matching Xbox-compatible parents even if their description is missing.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (CM_Get_Device_ID_List_SizeW(out uint length, UsbHardwareId, MatchPresentEnumerator) != 0 || length == 0)
                    return [];

                var ids = new char[length];
                int result = CM_Get_Device_ID_ListW(UsbHardwareId, ids, length, MatchPresentEnumerator);
                if (result == BufferTooSmall) continue;
                if (result != 0) return [];

                return new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .Where(id => id.StartsWith(UsbHardwareId + "\\", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }

            return [];
        }

        private static string? ReadStringProperty(uint node, DevicePropertyKey key)
        {
            var buffer = new byte[2048];
            int length = ReadProperty(node, key, StringProperty, buffer);
            return length > 0 && length % 2 == 0 ? Encoding.Unicode.GetString(buffer, 0, length).TrimEnd('\0') : null;
        }

        private static int ReadProperty(uint node, DevicePropertyKey key, uint expectedType, byte[] buffer)
        {
            uint length = (uint)buffer.Length;
            int status = CM_Get_DevNode_PropertyW(node, in key, out uint type, buffer, ref length, 0);
            return status == 0 && type == expectedType && length <= buffer.Length ? (int)length : 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevicePropertyKey
        {
            public Guid Format;
            public uint Id;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Locate_DevNodeW(out uint node, string instanceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_DevNode_PropertyW(uint node, in DevicePropertyKey key, out uint type,
            [Out] byte[] buffer, ref uint length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_Device_Interface_List_SizeW(out uint length, in Guid interfaceClass,
            string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_Device_Interface_ListW(in Guid interfaceClass, string deviceId,
            [Out] char[] buffer, uint length, uint flags);
    }
}
