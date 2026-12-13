using System;
using System.Runtime.InteropServices;
using System.Text;

namespace TinyFan
{
    public interface IGalaxGpuI2c : IDisposable
    {
        string GpuName { get; }
        byte I2cAddress { get; }
        bool ReadReg(byte reg, out byte val);
        bool WriteReg(byte reg, byte val);
    }

    /// <summary>
    /// Native NvAPI I2C transport for GALAX / KFA2 RTX 40/50 GPUs (SUBVEN 0x1B4C, port 1, addr 0x50/0x51).
    /// Works directly through nvapi64.dll without admin rights or third-party drivers.
    /// </summary>
    public sealed class NvApiGalaxI2c : IGalaxGpuI2c
    {
        [StructLayout(LayoutKind.Sequential)]
        struct NV_I2C_INFO_V3
        {
            public uint version;
            public uint display_mask;
            public byte is_ddc_port;
            public byte i2c_dev_address;
            public IntPtr i2c_reg_address;
            public uint reg_addr_size;
            public IntPtr data;
            public uint size;
            public uint i2c_speed;
            public uint i2c_speed_khz;
            public byte port_id;
            public uint is_port_id_set;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr mod, string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr DNvQuery(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DInit();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DEnum([Out] IntPtr[] handles, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DFullName(IntPtr h, [Out] byte[] name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DPci(IntPtr h, out uint devId, out uint subSys, out uint rev, out uint ext);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DI2CReadEx(IntPtr h, ref NV_I2C_INFO_V3 info, ref uint unk);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DI2CWriteEx(IntPtr h, ref NV_I2C_INFO_V3 info, ref uint unk);

        readonly IntPtr _gpuHandle;
        readonly DI2CReadEx _readEx;
        readonly DI2CWriteEx _writeEx;
        readonly object _sync = new object();
        IntPtr _pReg;
        IntPtr _pDat;
        bool _disposed;

        public string GpuName { get; private set; }
        public byte I2cAddress { get; private set; }

        NvApiGalaxI2c(IntPtr gpuHandle, DI2CReadEx rd, DI2CWriteEx wr, string name, byte addr)
        {
            _gpuHandle = gpuHandle;
            _readEx = rd;
            _writeEx = wr;
            GpuName = name;
            I2cAddress = addr;
            _pReg = Marshal.AllocHGlobal(1);
            _pDat = Marshal.AllocHGlobal(1);
        }

        static T QueryFn<T>(DNvQuery q, uint id) where T : class
        {
            IntPtr p = q(id);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        public static NvApiGalaxI2c TryOpen()
        {
            IntPtr mod = LoadLibraryW("nvapi64.dll");
            if (mod == IntPtr.Zero) return null;
            IntPtr qp = GetProcAddress(mod, "nvapi_QueryInterface");
            if (qp == IntPtr.Zero) return null;
            var query = (DNvQuery)Marshal.GetDelegateForFunctionPointer(qp, typeof(DNvQuery));

            var init = QueryFn<DInit>(query, 0x0150E828);
            var enumGpus = QueryFn<DEnum>(query, 0xE5AC921F);
            var fullName = QueryFn<DFullName>(query, 0xCEEE8E9F);
            var pciFn = QueryFn<DPci>(query, 0x2DDFB66E);
            var rd = QueryFn<DI2CReadEx>(query, 0x4D7B0709);
            var wr = QueryFn<DI2CWriteEx>(query, 0x283AC65A);
            if (init == null || enumGpus == null || pciFn == null || rd == null || wr == null) return null;
            if (init() != 0) return null;

            var handles = new IntPtr[64];
            int count;
            if (enumGpus(handles, out count) != 0 || count <= 0) return null;

            for (int g = 0; g < count; g++)
            {
                uint devId, subSys, rev, ext;
                if (pciFn(handles[g], out devId, out subSys, out rev, out ext) != 0) continue;
                ushort subVen = (ushort)(subSys & 0xFFFF);
                if (subVen != 0x1B4C) continue; // GALAX / KFA2

                string name = "影驰 RTX GPU";
                if (fullName != null)
                {
                    var nb = new byte[64];
                    if (fullName(handles[g], nb) == 0)
                    {
                        string s = Encoding.ASCII.GetString(nb).TrimEnd('\0').Replace("NVIDIA GeForce ", "");
                        if (!string.IsNullOrEmpty(s)) name = "影驰 " + s;
                    }
                }

                // Probe GALAX V2 addresses 0x50 (RTX 4080 / 4080S) and 0x51 (RTX 5070Ti / 5080) read-only
                foreach (byte addr in new byte[] { 0x50, 0x51 })
                {
                    var probe = new NvApiGalaxI2c(handles[g], rd, wr, name, addr);
                    byte r0, r2d, r30;
                    if (probe.ReadReg(0x00, out r0) && probe.ReadReg(0x2D, out r2d) && probe.ReadReg(0x30, out r30))
                    {
                        if (r2d <= 0x05) // Valid Galax V2 brightness range (0..3)
                            return probe;
                    }
                    probe.Dispose();
                }
            }
            return null;
        }

        public bool ReadReg(byte reg, out byte val)
        {
            val = 0;
            lock (_sync)
            {
                if (_disposed) return false;
                Marshal.WriteByte(_pReg, reg);
                Marshal.WriteByte(_pDat, 0);
                var info = new NV_I2C_INFO_V3
                {
                    version = (uint)(Marshal.SizeOf(typeof(NV_I2C_INFO_V3)) | (3 << 16)),
                    is_ddc_port = 0,
                    i2c_dev_address = (byte)(I2cAddress << 1),
                    i2c_reg_address = _pReg,
                    reg_addr_size = 1,
                    data = _pDat,
                    size = 1,
                    i2c_speed = 0xFFFF,
                    i2c_speed_khz = 0,
                    port_id = 1,
                    is_port_id_set = 1
                };
                uint unk = 0;
                if (_readEx(_gpuHandle, ref info, ref unk) != 0) return false;
                val = Marshal.ReadByte(_pDat);
                return true;
            }
        }

        public bool WriteReg(byte reg, byte val)
        {
            lock (_sync)
            {
                if (_disposed) return false;
                Marshal.WriteByte(_pReg, reg);
                Marshal.WriteByte(_pDat, val);
                var info = new NV_I2C_INFO_V3
                {
                    version = (uint)(Marshal.SizeOf(typeof(NV_I2C_INFO_V3)) | (3 << 16)),
                    is_ddc_port = 0,
                    i2c_dev_address = (byte)(I2cAddress << 1),
                    i2c_reg_address = _pReg,
                    reg_addr_size = 1,
                    data = _pDat,
                    size = 1,
                    i2c_speed = 0xFFFF,
                    i2c_speed_khz = 0,
                    port_id = 1,
                    is_port_id_set = 1
                };
                uint unk = 0;
                return _writeEx(_gpuHandle, ref info, ref unk) == 0;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                if (_pReg != IntPtr.Zero) { Marshal.FreeHGlobal(_pReg); _pReg = IntPtr.Zero; }
                if (_pDat != IntPtr.Zero) { Marshal.FreeHGlobal(_pDat); _pDat = IntPtr.Zero; }
            }
        }
    }

    /// <summary>
    /// GALAX V2 GPU RGB driver (live-verified on GALAX RTX 4080 SUPER 1B4C:18CC at I2C 0x50).
    /// Supports Static, Breathing, Rainbow, Off, Brightness (1..3), Speed (0..9), External 5V Sync, and Flash Save.
    /// </summary>
    public sealed class GalaxGpuRgbDriver : IDisposable
    {
        public const byte REG_RED = 0x02;
        public const byte REG_GREEN = 0x03;
        public const byte REG_BLUE = 0x04;
        public const byte REG_SPEED_A = 0x21;
        public const byte REG_SPEED_B = 0x22;
        public const byte REG_SYNC = 0x27;
        public const byte REG_BRIGHTNESS = 0x2D;
        public const byte REG_MODE = 0x30;
        public const byte REG_SAVE = 0x40;

        public const byte MODE_STATIC = 0x01;
        public const byte MODE_BREATHING = 0x02;
        public const byte MODE_RAINBOW = 0x16;
        public const byte MODE_OFF = 0x19;
        public const byte SAVE_VAL = 0x5A;

        readonly IGalaxGpuI2c _i2c;

        public string GpuName { get { return _i2c.GpuName; } }
        public byte I2cAddress { get { return _i2c.I2cAddress; } }
        public bool InitialExternalSync { get; private set; }
        public RgbColor InitialColor { get; private set; }
        public byte InitialModeReg { get; private set; }

        public GalaxGpuRgbDriver(IGalaxGpuI2c i2c)
        {
            _i2c = i2c;
            ReadSnapshot();
        }

        public static GalaxGpuRgbDriver TryConnect()
        {
            var i2c = NvApiGalaxI2c.TryOpen();
            return i2c == null ? null : new GalaxGpuRgbDriver(i2c);
        }

        void ReadSnapshot()
        {
            byte r, g, b, sync, mode;
            _i2c.ReadReg(REG_RED, out r);
            _i2c.ReadReg(REG_GREEN, out g);
            _i2c.ReadReg(REG_BLUE, out b);
            _i2c.ReadReg(REG_SYNC, out sync);
            _i2c.ReadReg(REG_MODE, out mode);
            InitialColor = new RgbColor(r, g, b);
            InitialExternalSync = (sync == 0x01);
            InitialModeReg = mode;
        }

        public void Apply(byte galaxMode, bool externalSync, byte r, byte g, byte b, int brightnessPct, int speedPct, bool saveToFlash)
        {
            if (externalSync)
            {
                _i2c.WriteReg(REG_SYNC, 0x01);
                if (saveToFlash) _i2c.WriteReg(REG_SAVE, SAVE_VAL);
                return;
            }

            _i2c.WriteReg(REG_SYNC, 0x00);
            byte effectiveMode = brightnessPct <= 0 ? MODE_OFF : galaxMode;
            _i2c.WriteReg(REG_MODE, effectiveMode);

            if (effectiveMode != MODE_OFF)
            {
                byte brightLevel = brightnessPct <= 35 ? (byte)1 : brightnessPct <= 70 ? (byte)2 : (byte)3;
                byte speedVal = (byte)Math.Max(0, Math.Min(9, (speedPct * 9 + 50) / 100));
                _i2c.WriteReg(REG_SPEED_A, speedVal);
                _i2c.WriteReg(REG_SPEED_B, speedVal);
                _i2c.WriteReg(REG_BRIGHTNESS, brightLevel);
                _i2c.WriteReg(REG_RED, r);
                _i2c.WriteReg(REG_GREEN, g);
                _i2c.WriteReg(REG_BLUE, b);
            }

            // Always latch/save so GALAX V2 MCU applies register updates immediately
            _i2c.WriteReg(REG_SAVE, SAVE_VAL);
        }

        public void SetDirectColor(byte r, byte g, byte b, int brightnessPct)
        {
            byte brightLevel = brightnessPct <= 35 ? (byte)1 : brightnessPct <= 70 ? (byte)2 : (byte)3;
            _i2c.WriteReg(REG_SYNC, 0x00);
            _i2c.WriteReg(REG_MODE, MODE_STATIC);
            _i2c.WriteReg(REG_RED, r);
            _i2c.WriteReg(REG_GREEN, g);
            _i2c.WriteReg(REG_BLUE, b);
            _i2c.WriteReg(REG_BRIGHTNESS, brightLevel);
        }

        public void Dispose()
        {
            if (_i2c != null) _i2c.Dispose();
        }
    }
}
