using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace TinyFan
{
    public struct HwmRegPair
    {
        public readonly byte Bank;
        public readonly byte Index;
        public HwmRegPair(byte bank, byte index) { Bank = bank; Index = index; }
    }

    public struct HwmRegTriple
    {
        public readonly byte Bank;
        public readonly byte Index;
        public readonly byte Data;
        public HwmRegTriple(byte bank, byte index, byte data) { Bank = bank; Index = index; Data = data; }
    }

    public struct SioRegPair
    {
        public readonly byte Ldn;
        public readonly byte Index;
        public SioRegPair(byte ldn, byte index) { Ldn = ldn; Index = index; }
    }

    public interface IHardwareAccess : IDisposable
    {
        string BackendName { get; }
        ushort DetectedChipId { get; }
        byte ReadHwm(byte bank, byte index);
        void WriteHwm(byte bank, byte index, byte data);
        byte[] BurstReadHwm(HwmRegPair[] pairs);
        void BurstWriteHwm(HwmRegTriple[] triples);
        byte ReadSio(byte ldn, byte index);
        void WriteSio(byte ldn, byte index, byte data);
        byte[] BurstReadSio(SioRegPair[] pairs);
        int? ReadCpuPackageTempC();
    }

    /// <summary>
    /// Zero-Armoury-Crate hardware backend powered by the open-source, WHQL-signed PawnIO kernel driver
    /// with official signed LpcIO.bin &amp; IntelMSR.bin modules embedded directly inside TinyFan.exe.
    /// </summary>
    public sealed class PawnIoHardware : IHardwareAccess
    {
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

        const uint WAIT_OBJECT_0 = 0;
        const uint WAIT_ABANDONED = 0x80;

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
        readonly FnPawnIoOpen _open;
        readonly FnPawnIoLoad _load;
        readonly FnPawnIoExecute _execute;
        readonly FnPawnIoClose _close;

        IntPtr _lpcHandle;
        IntPtr _msrHandle;
        IntPtr _isaMutex;

        readonly ushort _sioPort;
        readonly ushort _hwmIdxPort;
        readonly ushort _hwmDatPort;
        readonly ushort _chipId;
        readonly int _tjMax;
        readonly object _sync = new object();
        readonly ulong[] _in1 = new ulong[1];
        readonly ulong[] _in2 = new ulong[2];
        readonly ulong[] _out1 = new ulong[1];
        bool _disposed;

        public string BackendName { get { return "PawnIO LpcIO"; } }
        public ushort DetectedChipId { get { return _chipId; } }

        static byte[] LoadEmbeddedResource(string resourceName)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var s = asm.GetManifestResourceStream(resourceName))
            {
                if (s == null)
                    throw new InvalidOperationException("缺少内嵌 PawnIO 模块资源: " + resourceName);
                var buf = new byte[s.Length];
                int read = 0;
                while (read < buf.Length)
                {
                    int n = s.Read(buf, read, buf.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return buf;
            }
        }

        static T GetDelegate<T>(IntPtr module, string name) where T : class
        {
            IntPtr p = GetProcAddress(module, name);
            if (p == IntPtr.Zero)
                throw new InvalidOperationException("PawnIOLib.dll 缺少导出函数: " + name);
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        PawnIoHardware(
            IntPtr dll,
            FnPawnIoOpen open, FnPawnIoLoad load, FnPawnIoExecute execute, FnPawnIoClose close,
            IntPtr lpcHandle, IntPtr msrHandle, IntPtr isaMutex,
            ushort sioPort, ushort hwmBase, ushort chipId, int tjMax)
        {
            _dll = dll;
            _open = open;
            _load = load;
            _execute = execute;
            _close = close;
            _lpcHandle = lpcHandle;
            _msrHandle = msrHandle;
            _isaMutex = isaMutex;
            _sioPort = sioPort;
            _hwmIdxPort = (ushort)(hwmBase + 5);
            _hwmDatPort = (ushort)(hwmBase + 6);
            _chipId = chipId;
            _tjMax = tjMax;
        }

        public static PawnIoHardware Connect()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates = new[]
            {
                Path.Combine(exeDir, "PawnIOLib.dll"),
                @"C:\Program Files\PawnIO\PawnIOLib.dll",
                "PawnIOLib.dll"
            };

            IntPtr dll = IntPtr.Zero;
            foreach (string path in candidates)
            {
                dll = LoadLibraryW(path);
                if (dll != IntPtr.Zero) break;
            }
            if (dll == IntPtr.Zero)
                throw new InvalidOperationException("未检测到 PawnIO（请安装开源驱动 PawnIO 2.0+，网址 pawnio.eu）");

            IntPtr lpc = IntPtr.Zero;
            IntPtr msr = IntPtr.Zero;
            IntPtr isaMutex = IntPtr.Zero;
            try
            {
                var open = GetDelegate<FnPawnIoOpen>(dll, "pawnio_open");
                var load = GetDelegate<FnPawnIoLoad>(dll, "pawnio_load");
                var execute = GetDelegate<FnPawnIoExecute>(dll, "pawnio_execute");
                var close = GetDelegate<FnPawnIoClose>(dll, "pawnio_close");

                byte[] lpcBin = LoadEmbeddedResource("LpcIO.bin");
                lpc = OpenModule(open, load, close, lpcBin, "LpcIO");

                isaMutex = CreateMutexW(IntPtr.Zero, false, @"Global\Access_ISABUS.HTP.Method");

                ushort sioPort, hwmBase, chipId;
                bool locked = isaMutex != IntPtr.Zero && WaitForSingleObject(isaMutex, 500) == WAIT_OBJECT_0;
                try
                {
                    ProbeNuvotonSio(execute, lpc, out sioPort, out hwmBase, out chipId);
                }
                finally
                {
                    if (locked) ReleaseMutex(isaMutex);
                }

                int tjMax = 100;
                try
                {
                    byte[] msrBin = LoadEmbeddedResource("IntelMSR.bin");
                    msr = OpenModule(open, load, close, msrBin, "IntelMSR");
                    var outArr = new ulong[1];
                    UIntPtr retSz;
                    if (execute(msr, "ioctl_read_msr", new ulong[] { 0x1A2 }, (UIntPtr)1, outArr, (UIntPtr)1, out retSz) >= 0)
                    {
                        int v = (int)((outArr[0] >> 16) & 0xFF);
                        if (v >= 70 && v <= 125) tjMax = v;
                    }
                }
                catch
                {
                    if (msr != IntPtr.Zero) { close(msr); msr = IntPtr.Zero; }
                }

                return new PawnIoHardware(dll, open, load, execute, close, lpc, msr, isaMutex, sioPort, hwmBase, chipId, tjMax);
            }
            catch
            {
                if (msr != IntPtr.Zero) { try { GetDelegate<FnPawnIoClose>(dll, "pawnio_close")(msr); } catch { } }
                if (lpc != IntPtr.Zero) { try { GetDelegate<FnPawnIoClose>(dll, "pawnio_close")(lpc); } catch { } }
                if (isaMutex != IntPtr.Zero) CloseHandle(isaMutex);
                FreeLibrary(dll);
                throw;
            }
        }

        static IntPtr OpenModule(FnPawnIoOpen open, FnPawnIoLoad load, FnPawnIoClose close, byte[] bin, string name)
        {
            IntPtr h;
            int hr = open(out h);
            if (hr < 0)
            {
                uint code = (uint)hr;
                if (code == 0x80070005)
                    throw new UnauthorizedAccessException("权限不足（需要管理员权限访问 PawnIO）");
                throw new InvalidOperationException("pawnio_open(" + name + ") 失败: 0x" + code.ToString("X8"));
            }
            int hrLoad = load(h, bin, (UIntPtr)bin.Length);
            if (hrLoad < 0)
            {
                close(h);
                throw new InvalidOperationException("pawnio_load(" + name + ") 失败: 0x" + ((uint)hrLoad).ToString("X8"));
            }
            return h;
        }

        static void ProbeNuvotonSio(FnPawnIoExecute exec, IntPtr handle, out ushort sioPort, out ushort hwmBase, out ushort chipId)
        {
            var slots = new[] { new[] { 0UL, 0x2EUL }, new[] { 1UL, 0x4EUL } };
            UIntPtr ret;
            foreach (var pair in slots)
            {
                ulong slot = pair[0];
                ushort port = (ushort)pair[1];
                if (exec(handle, "ioctl_select_slot", new[] { slot }, (UIntPtr)1, null, UIntPtr.Zero, out ret) < 0)
                    continue;

                exec(handle, "ioctl_pio_outb", new ulong[] { port, 0x87 }, (UIntPtr)2, null, UIntPtr.Zero, out ret);
                exec(handle, "ioctl_pio_outb", new ulong[] { port, 0x87 }, (UIntPtr)2, null, UIntPtr.Zero, out ret);

                var hi = new ulong[1];
                var lo = new ulong[1];
                bool okHi = exec(handle, "ioctl_superio_inb", new ulong[] { 0x20 }, (UIntPtr)1, hi, (UIntPtr)1, out ret) >= 0;
                bool okLo = exec(handle, "ioctl_superio_inb", new ulong[] { 0x21 }, (UIntPtr)1, lo, (UIntPtr)1, out ret) >= 0;

                if (okHi && okLo)
                {
                    ushort cid = (ushort)(((hi[0] & 0xFF) << 8) | (lo[0] & 0xFF));
                    if (cid != 0x0000 && cid != 0xFFFF)
                    {
                        bool barsOk = exec(handle, "ioctl_find_bars", null, UIntPtr.Zero, null, UIntPtr.Zero, out ret) >= 0;
                        exec(handle, "ioctl_superio_outb", new ulong[] { 0x07, 0x0B }, (UIntPtr)2, null, UIntPtr.Zero, out ret);
                        var bh = new ulong[1];
                        var bl = new ulong[1];
                        exec(handle, "ioctl_superio_inb", new ulong[] { 0x60 }, (UIntPtr)1, bh, (UIntPtr)1, out ret);
                        exec(handle, "ioctl_superio_inb", new ulong[] { 0x61 }, (UIntPtr)1, bl, (UIntPtr)1, out ret);
                        ushort rawBar = (ushort)((((bh[0] & 0xFF) << 8) | (bl[0] & 0xFF)) & 0xFFF8);

                        exec(handle, "ioctl_pio_outb", new ulong[] { port, 0xAA }, (UIntPtr)2, null, UIntPtr.Zero, out ret);

                        if (barsOk && rawBar >= 0x100 && rawBar != 0xFFF8)
                        {
                            sioPort = port;
                            hwmBase = rawBar;
                            chipId = cid;
                            return;
                        }
                    }
                }
                exec(handle, "ioctl_pio_outb", new ulong[] { port, 0xAA }, (UIntPtr)2, null, UIntPtr.Zero, out ret);
            }
            throw new InvalidOperationException("PawnIO LpcIO 未探测到 Nuvoton SuperIO 芯片");
        }

        void ExecChecked(IntPtr handle, string fn, ulong[] inp, ulong[] outp)
        {
            UIntPtr ret;
            ulong[] inBuf = (inp == null || inp.Length == 0) ? null : inp;
            ulong[] outBuf = (outp == null || outp.Length == 0) ? null : outp;
            UIntPtr inLen = inBuf == null ? UIntPtr.Zero : (UIntPtr)inBuf.Length;
            UIntPtr outLen = outBuf == null ? UIntPtr.Zero : (UIntPtr)outBuf.Length;
            int hr = _execute(handle, fn, inBuf, inLen, outBuf, outLen, out ret);
            if (hr < 0)
                throw new InvalidOperationException("PawnIO " + fn + " 失败: 0x" + ((uint)hr).ToString("X8"));
        }

        static readonly ulong[] EmptyArgs = new ulong[0];

        void SioEnter()
        {
            PioOutb(_sioPort, 0x87);
            PioOutb(_sioPort, 0x87);
        }

        void SioExit()
        {
            PioOutb(_sioPort, 0xAA);
        }

        byte SuperioInb(byte reg)
        {
            _in1[0] = reg;
            ExecChecked(_lpcHandle, "ioctl_superio_inb", _in1, _out1);
            return (byte)(_out1[0] & 0xFF);
        }

        void SuperioOutb(byte reg, byte val)
        {
            _in2[0] = reg;
            _in2[1] = val;
            ExecChecked(_lpcHandle, "ioctl_superio_outb", _in2, EmptyArgs);
        }

        byte PioInb(ushort port)
        {
            _in1[0] = port;
            ExecChecked(_lpcHandle, "ioctl_pio_inb", _in1, _out1);
            return (byte)(_out1[0] & 0xFF);
        }

        void PioOutb(ushort port, byte val)
        {
            _in2[0] = port;
            _in2[1] = val;
            ExecChecked(_lpcHandle, "ioctl_pio_outb", _in2, EmptyArgs);
        }

        void SetHwmBankFast(byte bankHi, byte bank)
        {
            PioOutb(_hwmIdxPort, 0x4E);
            PioOutb(_hwmDatPort, (byte)(bankHi | (bank & 0x0F)));
        }

        bool LockIsa()
        {
            if (_isaMutex == IntPtr.Zero) return false;
            uint w = WaitForSingleObject(_isaMutex, 500);
            return w == WAIT_OBJECT_0 || w == WAIT_ABANDONED;
        }

        /// <summary>
        /// Exact `Direct_Enter` / `Direct_Exit` lock sequence: temporarily clear CR28h bit 4 (HMLK),
        /// exit SIO config BEFORE accessing 0x295/0x296, save &amp; restore Bank 0x4E, and restore HMLK on exit.
        /// Passes `savedBank` so burst operations switch banks without redundant 0x4E reads.
        /// </summary>
        T WithHwmUnlocked<T>(Func<byte, T> body)
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException("PawnIoHardware");
                bool locked = LockIsa();
                try
                {
                    SioEnter();
                    byte r28 = SuperioInb(0x28);
                    bool wasLocked = (r28 & 0x10) != 0;
                    if (wasLocked)
                        SuperioOutb(0x28, (byte)(r28 & ~0x10));
                    SioExit();

                    PioOutb(_hwmIdxPort, 0x4E);
                    byte savedBank = PioInb(_hwmDatPort);
                    try
                    {
                        return body(savedBank);
                    }
                    finally
                    {
                        try
                        {
                            PioOutb(_hwmIdxPort, 0x4E);
                            PioOutb(_hwmDatPort, savedBank);
                        }
                        catch { }
                        if (wasLocked)
                        {
                            try
                            {
                                SioEnter();
                                SuperioOutb(0x28, r28);
                                SioExit();
                            }
                            catch { }
                        }
                    }
                }
                finally
                {
                    if (locked) ReleaseMutex(_isaMutex);
                }
            }
        }

        public byte ReadHwm(byte bank, byte index)
        {
            return WithHwmUnlocked(savedBank =>
            {
                if ((savedBank & 0x0F) != (bank & 0x0F))
                    SetHwmBankFast((byte)(savedBank & 0xF0), bank);
                PioOutb(_hwmIdxPort, index);
                return PioInb(_hwmDatPort);
            });
        }

        public void WriteHwm(byte bank, byte index, byte data)
        {
            WithHwmUnlocked(savedBank =>
            {
                if ((savedBank & 0x0F) != (bank & 0x0F))
                    SetHwmBankFast((byte)(savedBank & 0xF0), bank);
                PioOutb(_hwmIdxPort, index);
                PioOutb(_hwmDatPort, data);
                return 0;
            });
        }

        public byte[] BurstReadHwm(HwmRegPair[] pairs)
        {
            return WithHwmUnlocked(savedBank =>
            {
                var result = new byte[pairs.Length];
                byte bankHi = (byte)(savedBank & 0xF0);
                int curBank = savedBank & 0x0F;
                for (int i = 0; i < pairs.Length; i++)
                {
                    int b = pairs[i].Bank & 0x0F;
                    if (curBank != b)
                    {
                        SetHwmBankFast(bankHi, (byte)b);
                        curBank = b;
                    }
                    PioOutb(_hwmIdxPort, pairs[i].Index);
                    result[i] = PioInb(_hwmDatPort);
                }
                return result;
            });
        }

        public void BurstWriteHwm(HwmRegTriple[] triples)
        {
            WithHwmUnlocked(savedBank =>
            {
                byte bankHi = (byte)(savedBank & 0xF0);
                int curBank = savedBank & 0x0F;
                for (int i = 0; i < triples.Length; i++)
                {
                    int b = triples[i].Bank & 0x0F;
                    if (curBank != b)
                    {
                        SetHwmBankFast(bankHi, (byte)b);
                        curBank = b;
                    }
                    PioOutb(_hwmIdxPort, triples[i].Index);
                    PioOutb(_hwmDatPort, triples[i].Data);
                }
                return 0;
            });
        }

        public byte ReadSio(byte ldn, byte index)
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException("PawnIoHardware");
                bool locked = LockIsa();
                try
                {
                    SioEnter();
                    try
                    {
                        SuperioOutb(0x07, ldn);
                        return SuperioInb(index);
                    }
                    finally { try { SioExit(); } catch { } }
                }
                finally { if (locked) ReleaseMutex(_isaMutex); }
            }
        }

        public byte[] BurstReadSio(SioRegPair[] pairs)
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException("PawnIoHardware");
                var result = new byte[pairs.Length];
                if (pairs.Length == 0) return result;
                bool locked = LockIsa();
                try
                {
                    SioEnter();
                    try
                    {
                        int curLdn = -1;
                        for (int i = 0; i < pairs.Length; i++)
                        {
                            if (curLdn != pairs[i].Ldn)
                            {
                                SuperioOutb(0x07, pairs[i].Ldn);
                                curLdn = pairs[i].Ldn;
                            }
                            result[i] = SuperioInb(pairs[i].Index);
                        }
                        return result;
                    }
                    finally { try { SioExit(); } catch { } }
                }
                finally { if (locked) ReleaseMutex(_isaMutex); }
            }
        }

        public void WriteSio(byte ldn, byte index, byte data)
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException("PawnIoHardware");
                bool locked = LockIsa();
                try
                {
                    SioEnter();
                    try
                    {
                        SuperioOutb(0x07, ldn);
                        SuperioOutb(index, data);
                    }
                    finally { try { SioExit(); } catch { } }
                }
                finally { if (locked) ReleaseMutex(_isaMutex); }
            }
        }

        public int? ReadCpuPackageTempC()
        {
            lock (_sync)
            {
                if (_disposed || _msrHandle == IntPtr.Zero) return null;
                _in1[0] = 0x1B1;
                UIntPtr ret;
                if (_execute(_msrHandle, "ioctl_read_msr", _in1, (UIntPtr)1, _out1, (UIntPtr)1, out ret) >= 0)
                {
                    if ((_out1[0] & (1UL << 31)) != 0 || _out1[0] != 0)
                    {
                        int dts = (int)((_out1[0] >> 16) & 0x7F);
                        int temp = _tjMax - dts;
                        if (temp >= 0 && temp <= 125) return temp;
                    }
                }
                return null;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                if (_lpcHandle != IntPtr.Zero) { try { _close(_lpcHandle); } catch { } _lpcHandle = IntPtr.Zero; }
                if (_msrHandle != IntPtr.Zero) { try { _close(_msrHandle); } catch { } _msrHandle = IntPtr.Zero; }
                if (_isaMutex != IntPtr.Zero) { CloseHandle(_isaMutex); _isaMutex = IntPtr.Zero; }
                if (_dll != IntPtr.Zero) FreeLibrary(_dll);
            }
        }
    }
}
