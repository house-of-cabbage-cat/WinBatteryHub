using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinBatteryHub.Services.Providers
{
    internal sealed class Vader4UsbTransport
    {
        private const uint GetDescriptorFromNodeConnection = 0x220410;
        private const int DescriptorRequestSize = 12;
        private const int GeneralFailure = 31;
        private static readonly byte[] DeviceDescriptor =
            Convert.FromHexString("12010002FFFFFF085E048E02040101020301");
        private static readonly byte[] ProductDescriptor = StringDescriptor("Flydigi VADER4");
        private static readonly byte[] ManufacturerDescriptor = StringDescriptor("Flydigi");
        private readonly object _sync = new();
        private Xbox360UsbIdentity.Attachment? _attachment;
        private string? _mode;

        internal readonly record struct DescriptorRead(int Error, byte[] Data)
        {
            internal bool Matches(ReadOnlySpan<byte> expected) =>
                Error == 0 && Data.AsSpan().SequenceEqual(expected);

            internal bool IsGeneralFailure => Error == GeneralFailure && Data is { Length: 0 };
        }

        internal string? ReadMode()
        {
            lock (_sync)
            {
                var current = Xbox360UsbIdentity.ReadVader4Attachment();
                if (current is { Arrival: > 0 } && current == _attachment) return _mode;
                _attachment = null;
                _mode = null;
                if (current is not { } attached) return null;

                using var hub = CreateFileW(attached.HubPath, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (hub.IsInvalid) return null;
                string? mode = Classify((type, index, length) => ReadDescriptor(hub, attached.Port, type, index, length));
                if (mode == null || Xbox360UsbIdentity.ReadVader4Attachment() != attached) return null;
                if (attached.Arrival > 0)
                {
                    _mode = mode;
                    _attachment = attached;
                }
                return mode;
            }
        }

        internal static string? Classify(Func<byte, byte, int, DescriptorRead> readDescriptor)
        {
            if (!readDescriptor(1, 0, DeviceDescriptor.Length).Matches(DeviceDescriptor) ||
                !readDescriptor(3, 2, ProductDescriptor.Length).Matches(ProductDescriptor) ||
                !readDescriptor(3, 1, 15).Matches(ManufacturerDescriptor.AsSpan(0, 15)))
                return null;

            // When asked for more than its 16-byte manufacturer descriptor, the receiver
            // returns the complete short response. The tested wired firmware stalls instead.
            var overLength = readDescriptor(3, 1, 17);
            var maximum = readDescriptor(3, 1, 255);
            string mode;
            if (overLength.Matches(ManufacturerDescriptor) && maximum.Matches(ManufacturerDescriptor))
                mode = FlydigiSpaceStation.Receiver;
            else if (overLength.IsGeneralFailure && maximum.IsGeneralFailure &&
                     readDescriptor(3, 1, 9).Matches(ManufacturerDescriptor.AsSpan(0, 9)))
                mode = FlydigiSpaceStation.Wired;
            else
                return null;

            return readDescriptor(3, 2, ProductDescriptor.Length).Matches(ProductDescriptor) ? mode : null;
        }

        private static byte[] StringDescriptor(string value)
        {
            var bytes = new byte[2 + Encoding.Unicode.GetByteCount(value)];
            bytes[0] = (byte)bytes.Length;
            bytes[1] = 3;
            Encoding.Unicode.GetBytes(value, bytes.AsSpan(2));
            return bytes;
        }

        private static DescriptorRead ReadDescriptor(SafeFileHandle hub, uint port, byte type, byte index, int length)
        {
            // USB_DESCRIPTOR_REQUEST contains the hub port and an 8-byte USB setup packet.
            var request = new byte[DescriptorRequestSize + length];
            BinaryPrimitives.WriteUInt32LittleEndian(request, port);
            request[4] = 0x80;
            request[5] = 6; // GET_DESCRIPTOR
            request[6] = index;
            request[7] = type;
            if (type == 3) BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(8), 0x0409);
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(10), (ushort)length);

            var response = new byte[request.Length];
            if (!DeviceIoControl(hub, GetDescriptorFromNodeConnection, request, request.Length,
                    response, response.Length, out int received, IntPtr.Zero))
                return new DescriptorRead(Marshal.GetLastWin32Error(), []);
            return received >= DescriptorRequestSize && received <= response.Length
                ? new DescriptorRead(0, response[DescriptorRequestSize..received])
                : new DescriptorRead(0, []);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputSize,
            [Out] byte[] output, int outputSize, out int received, IntPtr overlapped);
    }
}
