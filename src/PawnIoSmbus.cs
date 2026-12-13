using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace TinyFan
{
    public interface ISmbusInterface : IDisposable
    {
        string DeviceName { get; }
        int PciVendor { get; }
        int PciDevice { get; }
        int ReadByte(byte addr);
        int ReadByteData(byte addr, byte command);
        int WriteByteData(byte addr, byte command, byte value);
        int WriteWordData(byte addr, byte command, ushort value);
        int WriteBlockData(byte addr, byte command, byte[] data, int length);
    }

    /// <summary>
    /// Intel I801 SMBus backend via WHQL-signed PawnIO + embedded official SmbusI801.bin (0.2.12).
    /// Matches OpenRGB's i2c_smbus_pawnio / namazso PawnIO.Modules SmbusI801.p ABI verbatim.
    /// </summary>
    public sealed class PawnIoSmbus : ISmbusInterface
    {
        const int I2C_SMBUS_WRITE = 0;
        const int I2C_SMBUS_READ = 1;

        const int I2C_SMBUS_BYTE = 1;
        const int I2C_SMBUS_BYTE_DATA = 2;
        const int I2C_SMBUS_WORD_DATA = 3;
        const int I2C_SMBUS_BLOCK_DATA = 5;

        const uint WAIT_OBJECT_0 = 0;
        const uint WAIT_ABANDONED = 0x80;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string lpLibFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateMutexW(IntPtr lpMutexAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInitialOwner, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool ReleaseMutex(IntPtr hMutex);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CloseHandle(IntPtr hObject);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnPawnIoOpen(out IntPtr handle);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnPawnIoLoad(IntPtr handle, byte[] blob, UIntPtr size);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnPawnIoExecute(
            IntPtr handle,
            [MarshalAs(UnmanagedType.LPStr)] string name,
            ulong[] inp,
            UIntPtr inSize,
            ulong[] outp,
            UIntPtr outSize,
            out UIntPtr returnSize);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnPawnIoClose(IntPtr handle);

        readonly IntPtr _dll;
        readonly FnPawnIoExecute _execute;
        readonly FnPawnIoClose _close;
        IntPtr _handle;
        IntPtr _smbusMutex;
        readonly object _sync = new object();
        readonly ulong[] _inBuf = new ulong[9];
        readonly ulong[] _outBuf = new ulong[5];
        readonly byte[] _blkRaw = new byte[40];
        bool _disposed;

        public string DeviceName { get; private set; }
        public int PciVendor { get; private set; }
        public int PciDevice { get; private set; }

        PawnIoSmbus(IntPtr dll, FnPawnIoExecute exec, FnPawnIoClose close, IntPtr handle, IntPtr mutex, string name, int ven, int dev)
        {
            _dll = dll;
            _execute = exec;
            _close = close;
            _handle = handle;
            _smbusMutex = mutex;
            DeviceName = name;
            PciVendor = ven;
            PciDevice = dev;
        }

        static byte[] LoadEmbedded(string resName)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var s = asm.GetManifestResourceStream(resName))
            {
                if (s == null) return null;
                var buf = new byte[s.Length];
                int pos = 0;
                while (pos < buf.Length)
                {
                    int n = s.Read(buf, pos, buf.Length - pos);
                    if (n <= 0) break;
                    pos += n;
                }
                return buf;
            }
        }

        static T GetFn<T>(IntPtr mod, string name) where T : class
        {
            IntPtr p = GetProcAddress(mod, name);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        public static PawnIoSmbus TryConnect()
        {
            byte[] blob = LoadEmbedded("SmbusI801.bin");
            if (blob == null || blob.Length == 0) return null;

            string[] paths =
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PawnIOLib.dll"),
                @"C:\Program Files\PawnIO\PawnIOLib.dll",
                "PawnIOLib.dll"
            };

            IntPtr dll = IntPtr.Zero;
            foreach (string p in paths)
            {
                if (p != "PawnIOLib.dll" && !File.Exists(p)) continue;
                dll = LoadLibraryW(p);
                if (dll != IntPtr.Zero) break;
            }
            if (dll == IntPtr.Zero) return null;

            var fnOpen = GetFn<FnPawnIoOpen>(dll, "pawnio_open");
            var fnLoad = GetFn<FnPawnIoLoad>(dll, "pawnio_load");
            var fnExec = GetFn<FnPawnIoExecute>(dll, "pawnio_execute");
            var fnClose = GetFn<FnPawnIoClose>(dll, "pawnio_close");
            if (fnOpen == null || fnLoad == null || fnExec == null || fnClose == null)
            {
                FreeLibrary(dll);
                return null;
            }

            IntPtr h;
            if (fnOpen(out h) != 0 || h == IntPtr.Zero)
            {
                FreeLibrary(dll);
                return null;
            }

            if (fnLoad(h, blob, (UIntPtr)blob.Length) != 0)
            {
                fnClose(h);
                FreeLibrary(dll);
                return null;
            }

            // Read PCI identity (out[0]=ASCII name, out[2]=vendor|dev|subven|subdev)
            string busName = "Intel I801 SMBus";
            int ven = 0x8086, dev = 0;
            try
            {
                var idIn = new ulong[] { 0 };
                var idOut = new ulong[3];
                UIntPtr ret;
                if (fnExec(h, "ioctl_identity", idIn, (UIntPtr)1, idOut, (UIntPtr)3, out ret) == 0)
                {
                    ven = (int)(idOut[2] & 0xFFFFUL);
                    dev = (int)((idOut[2] >> 16) & 0xFFFFUL);
                    var nb = BitConverter.GetBytes(idOut[0]);
                    string s = Encoding.ASCII.GetString(nb).TrimEnd('\0');
                    if (!string.IsNullOrEmpty(s))
                        busName = string.Format("PawnIO {0} ({1:X4}:{2:X4})", s, ven, dev);
                }

                // PAWNIO_SLEEPMODE_ALWAYSBUSY = 0: SMBus transactions take ~0.2-0.4ms on wire.
                // ALWAYSSLEEP (2) sleeps 15.6ms (one OS tick) per transfer (~50x slower!).
                // Since TinyFan only accesses SMBus on connect and user RGB writes (zero idle polling),
                // ALWAYSBUSY cuts DRAM init from ~6s to <0.1s and writes from ~1.8s to ~30ms with 0% idle CPU.
                var slpIn = new ulong[] { 0 };
                var slpOut = new ulong[1];
                fnExec(h, "ioctl_set_sleep_mode", slpIn, (UIntPtr)1, slpOut, (UIntPtr)1, out ret);
            }
            catch { }

            IntPtr mutex = CreateMutexW(IntPtr.Zero, false, @"Global\Access_SMBUS.HTP.Method");
            return new PawnIoSmbus(dll, fnExec, fnClose, h, mutex, busName, ven, dev);
        }

        int Xfer(byte addr, int readWrite, byte command, int mode, ulong[] dataIn, int dataInLen, out ulong out0)
        {
            out0 = 0;
            lock (_sync)
            {
                if (_disposed) return -1;
                bool locked = false;
                if (_smbusMutex != IntPtr.Zero)
                {
                    uint w = WaitForSingleObject(_smbusMutex, 1500);
                    locked = (w == WAIT_OBJECT_0 || w == WAIT_ABANDONED);
                    if (!locked) return -1;
                }
                try
                {
                    _inBuf[0] = addr;
                    _inBuf[1] = (ulong)readWrite;
                    _inBuf[2] = command;
                    _inBuf[3] = (ulong)mode;
                    for (int i = 0; i < 5; i++)
                        _inBuf[4 + i] = (dataIn != null && i < dataInLen) ? dataIn[i] : 0UL;
                    _outBuf[0] = 0;
                    UIntPtr ret;
                    int hr = _execute(_handle, "ioctl_smbus_xfer", _inBuf, (UIntPtr)9, _outBuf, (UIntPtr)5, out ret);
                    out0 = _outBuf[0];
                    return hr == 0 ? 0 : -1;
                }
                finally
                {
                    if (locked) ReleaseMutex(_smbusMutex);
                }
            }
        }

        public int ReadByte(byte addr)
        {
            ulong o;
            return Xfer(addr, I2C_SMBUS_READ, 0, I2C_SMBUS_BYTE, null, 0, out o) == 0 ? (int)(o & 0xFF) : -1;
        }

        public int ReadByteData(byte addr, byte command)
        {
            ulong o;
            return Xfer(addr, I2C_SMBUS_READ, command, I2C_SMBUS_BYTE_DATA, null, 0, out o) == 0 ? (int)(o & 0xFF) : -1;
        }

        public int WriteByteData(byte addr, byte command, byte value)
        {
            ulong o;
            lock (_sync)
            {
                var tmp = new ulong[] { value };
                return Xfer(addr, I2C_SMBUS_WRITE, command, I2C_SMBUS_BYTE_DATA, tmp, 1, out o);
            }
        }

        public int WriteWordData(byte addr, byte command, ushort value)
        {
            ulong o;
            lock (_sync)
            {
                var tmp = new ulong[] { value };
                return Xfer(addr, I2C_SMBUS_WRITE, command, I2C_SMBUS_WORD_DATA, tmp, 1, out o);
            }
        }

        public int WriteBlockData(byte addr, byte command, byte[] data, int length)
        {
            if (length < 0 || length > 32 || data == null || data.Length < length) return -1;
            lock (_sync)
            {
                Array.Clear(_blkRaw, 0, 40);
                _blkRaw[0] = (byte)length;
                Buffer.BlockCopy(data, 0, _blkRaw, 1, length);
                var packed = new ulong[5];
                Buffer.BlockCopy(_blkRaw, 0, packed, 0, 40);
                ulong o;
                return Xfer(addr, I2C_SMBUS_WRITE, command, I2C_SMBUS_BLOCK_DATA, packed, 5, out o);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                if (_handle != IntPtr.Zero) { try { _close(_handle); } catch { } _handle = IntPtr.Zero; }
                if (_smbusMutex != IntPtr.Zero) { CloseHandle(_smbusMutex); _smbusMutex = IntPtr.Zero; }
                if (_dll != IntPtr.Zero) { FreeLibrary(_dll); }
            }
        }
    }
}
