using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace WinBatteryHub.Services
{
    internal static class DesktopToastRegistration
    {
        internal const string AppId = "WinBatteryHub";
        private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
        private static readonly PropertyKey AppIdKey = new()
        {
            FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            PropertyId = 5
        };
        private static bool _registered;

        internal static bool TryRegister()
        {
            if (_registered) return true;

            try
            {
                string executable = Path.Combine(AppContext.BaseDirectory, "WinBatteryHub.exe");
                string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                if (!File.Exists(executable) || string.IsNullOrEmpty(programs)) return false;

                Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(AppId));
                Directory.CreateDirectory(programs);
                string shortcut = Path.Combine(programs, "WinBatteryHub 电量管家.lnk");
                bool existed = File.Exists(shortcut);
                WriteShortcut(shortcut, executable);
                const uint createItem = 0x00000002;
                const uint updateItem = 0x00002000;
                const uint pathUnicode = 0x0005;
                const uint flush = 0x1000;
                SHChangeNotify(existed ? updateItem : createItem, pathUnicode | flush, shortcut, IntPtr.Zero);
                _registered = true;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Failed to register desktop notifications: {ex.Message}");
            }

            return _registered;
        }

        internal static void WriteShortcut(string path, string executable)
        {
            var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClass)!)!;
            var appId = new PropertyVariant { Type = 31, Value = Marshal.StringToCoTaskMemUni(AppId) };
            try
            {
                link.SetPath(executable);
                var properties = (IPropertyStore)link;
                properties.SetValue(in AppIdKey, in appId);
                properties.Commit();
                ((IPersistFile)link).Save(path, true);
            }
            finally
            {
                Marshal.FreeCoTaskMem(appId.Value);
                Marshal.ReleaseComObject(link);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern void SHChangeNotify(uint eventId, uint flags, string item, IntPtr secondItem);

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid FormatId;
            public uint PropertyId;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropertyVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Value;
        }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            // Preserve the COM vtable slots preceding SetPath.
            void GetPath();
            void GetIDList();
            void SetIDList();
            void GetDescription();
            void SetDescription();
            void GetWorkingDirectory();
            void SetWorkingDirectory();
            void GetArguments();
            void SetArguments();
            void GetHotkey();
            void SetHotkey();
            void GetShowCmd();
            void SetShowCmd();
            void GetIconLocation();
            void SetIconLocation();
            void SetRelativePath();
            void Resolve();
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount();
            void GetAt();
            void GetValue();
            void SetValue(in PropertyKey key, in PropertyVariant value);
            void Commit();
        }
    }
}
