using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TinyFan
{
    /// <summary>
    /// BIOS "LED lighting → When system is in working state" (ROG STRIX Z690-A BIOS 4505).
    /// Armoury Crate exposes this as ATK item 0x13060040 "RGB LED S0 Switch". Its BIOS
    /// item DLL reads and writes byte 4 of the UEFI variable SetupLedData. The BIOS applies
    /// the value while booting, so a change takes effect after a restart.
    /// </summary>
    public static class AsusBiosLed
    {
        public const int AllOn = 0;
        public const int Stealth = 1;
        public const int AuraOnly = 2;
        public const int AuraOff = 3;

        const string VarName = "SetupLedData";
        const string VarGuid = "{EC87D643-EBA4-4BB5-A1E5-3F3E36B20DA9}";
        const int WorkingStateOffset = 4;
        const int VarSize = 12;

        [StructLayout(LayoutKind.Sequential)] struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] struct TOKEN_PRIVILEGES { public int Count; public LUID Luid; public int Attributes; }

        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string system, string name, out LUID luid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, int length, IntPtr previous, IntPtr returnLength);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFirmwareEnvironmentVariableExW(string name, string guid, byte[] buffer, uint size, out uint attributes);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetFirmwareEnvironmentVariableExW(string name, string guid, byte[] value, uint size, uint attributes);

        static bool _privilege;

        static void EnablePrivilege()
        {
            if (_privilege) return;
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) throw new Win32Exception();
            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, "SeSystemEnvironmentPrivilege", out luid)) throw new Win32Exception();
                var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = 2 };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                if (Marshal.GetLastWin32Error() != 0) throw new Win32Exception();
                _privilege = true;
            }
            finally { CloseHandle(token); }
        }

        static byte[] ReadVariable(out uint attributes)
        {
            EnablePrivilege();
            var buffer = new byte[64];
            uint size = GetFirmwareEnvironmentVariableExW(VarName, VarGuid, buffer, (uint)buffer.Length, out attributes);
            if (size == 0) throw new Win32Exception();
            if (size != VarSize) throw new InvalidOperationException("BIOS SetupLedData 长度异常（" + size + " 字节），不是已知的主板 BIOS");
            var data = new byte[size];
            Array.Copy(buffer, data, size);
            return data;
        }

        /// <summary>Returns 0..3, or -1 when the variable is unavailable.</summary>
        public static int ReadWorkingState()
        {
            try
            {
                uint attributes;
                int value = ReadVariable(out attributes)[WorkingStateOffset];
                return value <= AuraOff ? value : -1;
            }
            catch { return -1; }
        }

        public static bool RgbEnabled(int state) { return state == AllOn || state == AuraOnly; }

        public static string Name(int state)
        {
            switch (state)
            {
                case AllOn: return "All On";
                case Stealth: return "Stealth Mode";
                case AuraOnly: return "Aura Only";
                case AuraOff: return "Aura Off";
                default: return "未知";
            }
        }

        /// <summary>
        /// Turns RGB on while keeping the functional LED choice, as Armoury Crate does:
        /// Aura Off becomes All On, Stealth Mode becomes Aura Only.
        /// </summary>
        public static int EnableRgb()
        {
            uint attributes;
            var data = ReadVariable(out attributes);
            int current = data[WorkingStateOffset];
            if (RgbEnabled(current)) return current;
            if (current != Stealth && current != AuraOff)
                throw new InvalidOperationException("BIOS LED 设置值未知（" + current + "），未修改");

            int target = current == Stealth ? AuraOnly : AllOn;
            data[WorkingStateOffset] = (byte)target;
            if (!SetFirmwareEnvironmentVariableExW(VarName, VarGuid, data, (uint)data.Length, attributes))
                throw new Win32Exception();

            uint check;
            if (ReadVariable(out check)[WorkingStateOffset] != target)
                throw new InvalidOperationException("BIOS LED 设置写入后校验失败");
            return target;
        }
    }
}
