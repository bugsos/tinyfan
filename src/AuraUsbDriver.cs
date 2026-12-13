using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TinyFan
{
    public interface IAuraHidTransport : IDisposable
    {
        string DeviceName { get; }
        bool Write65(byte[] packet);
        bool Read65(byte[] buffer);
    }

    /// <summary>
    /// Native Windows HID transport for ASUS AURA USB Controller (VID 0x0B05, PID 0x19AF / etc.).
    /// Zero kernel drivers and zero Armoury Crate services required.
    /// </summary>
    public sealed class Win32AuraHidTransport : IAuraHidTransport
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SP_DEVICE_INTERFACE_DETAIL_DATA
        {
            public int cbSize;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)]
            public string DevicePath;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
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

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FlushQueue(SafeFileHandle h);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder buf, int len);
        [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hw, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devData, ref Guid g, uint idx, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA data, ref SP_DEVICE_INTERFACE_DETAIL_DATA detail, int size, out int req, IntPtr devData);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);
        const uint FILE_FLAG_OVERLAPPED = 0x40000000;

        static readonly ushort[] KnownAuraPids = { 0x19AF, 0x18F3, 0x1939, 0x1A52, 0x19B6, 0x18A3 };

        readonly SafeFileHandle _handle;
        readonly FileStream _stream;
        readonly object _sync = new object();

        public string DeviceName { get; private set; }

        Win32AuraHidTransport(SafeFileHandle handle, string name)
        {
            _handle = handle;
            // Keep each 65-byte report a separate USB transfer. A silent device
            // must not stall the shared fan/lighting worker indefinitely.
            _stream = new FileStream(handle, FileAccess.ReadWrite, 1, true);
            DeviceName = name;
        }

        public static Win32AuraHidTransport TryOpen()
        {
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr info = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x12);
            if (info == IntPtr.Zero || info.ToInt64() == -1) return null;

            try
            {
                var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref hidGuid, i, ref did); i++)
                {
                    var detail = new SP_DEVICE_INTERFACE_DETAIL_DATA { cbSize = IntPtr.Size == 8 ? 8 : 6 };
                    int req;
                    if (!SetupDiGetDeviceInterfaceDetail(info, ref did, ref detail, Marshal.SizeOf(detail), out req, IntPtr.Zero))
                        continue;
                    if (detail.DevicePath == null || detail.DevicePath.IndexOf("vid_0b05", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    var h = CreateFile(detail.DevicePath, 0xC0000000u, 3u, IntPtr.Zero, 3u, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                    if (h.IsInvalid) { h.Dispose(); continue; }

                    var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES)) };
                    bool match = false;
                    string prodName = "ASUS AURA LED Controller";
                    if (HidD_GetAttributes(h, ref attr) && attr.VendorID == 0x0B05)
                    {
                        bool pidOk = false;
                        for (int k = 0; k < KnownAuraPids.Length; k++)
                            if (KnownAuraPids[k] == attr.ProductID) { pidOk = true; break; }

                        if (pidOk)
                        {
                            IntPtr ppd;
                            HIDP_CAPS caps;
                            if (HidD_GetPreparsedData(h, out ppd))
                            {
                                HidP_GetCaps(ppd, out caps);
                                HidD_FreePreparsedData(ppd);
                                if (caps.InputReportByteLength == 65 && caps.OutputReportByteLength == 65)
                                {
                                    var sb = new StringBuilder(128);
                                    if (HidD_GetProductString(h, sb, 256) && sb.Length > 0)
                                        prodName = sb.ToString();
                                    prodName = string.Format("{0} (0B05:{1:X4})", prodName, attr.ProductID);
                                    match = true;
                                }
                            }
                        }
                    }

                    if (match)
                    {
                        try { return new Win32AuraHidTransport(h, prodName); }
                        catch { h.Dispose(); throw; }
                    }
                    h.Dispose();
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(info);
            }
            return null;
        }

        public bool Write65(byte[] packet) { return Transfer(packet, true); }
        public bool Read65(byte[] buffer) { return Transfer(buffer, false); }

        bool Transfer(byte[] buffer, bool write)
        {
            lock (_sync)
            {
                if (_handle.IsInvalid || _handle.IsClosed || buffer == null || buffer.Length != 65) return false;
                try
                {
                    // HID input reports from other open handles may still be
                    // queued. Only a new query expects a response.
                    if (write && (buffer[1] & 0x80) != 0) HidD_FlushQueue(_handle);
                    var op = write ? _stream.BeginWrite(buffer, 0, 65, null, null)
                                   : _stream.BeginRead(buffer, 0, 65, null, null);
                    using (var done = op.AsyncWaitHandle)
                    {
                        bool timedOut = !done.WaitOne(350);
                        if (timedOut) CancelIoEx(_handle, IntPtr.Zero);
                        if (write) _stream.EndWrite(op);
                        else if (_stream.EndRead(op) != 65) return false;
                        return !timedOut;
                    }
                }
                catch (IOException) { return false; }
                catch (OperationCanceledException) { return false; }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _stream.Dispose();
            }
        }
    }

    public sealed class AuraChannelInfo
    {
        public int Index;
        public string Name;
        public byte EffectChannel;
        public byte DirectChannel;
        public byte EffectLedCount;
        public byte EffectStartLed;
        public bool IsAddressable;
        public int EffectMask { get { return ((1 << EffectLedCount) - 1) << EffectStartLed; } }
    }

    /// <summary>
    /// ASUS Aura USB Mainboard Controller driver (verified against OpenRGB AsusAuraMainboardController
    /// and live probed on ROG STRIX Z690-A D4 firmware AULA3-AR32-0309).
    /// Startup is 100% read-only (only queries 0xEC 0x82 and 0xEC 0xB0).
    /// </summary>
    public sealed class AuraUsbDriver : IDisposable
    {
        public const byte MODE_OFF = 0;
        public const byte MODE_STATIC = 1;
        public const byte MODE_BREATHING = 2;
        public const byte MODE_FLASHING = 3;
        public const byte MODE_SPECTRUM_CYCLE = 4;
        public const byte MODE_RAINBOW = 5;
        public const byte MODE_CHASE_FADE = 7;
        public const byte MODE_RANDOM_FLICKER = 13;
        public const byte MODE_DIRECT = 0xFF;

        const byte CMD_SELECT_GROUP = 0x32;
        const byte CMD_READ_GROUP = 0xB2;
        const byte CMD_EFFECT = 0x35;
        const byte CMD_EFFECT_COLOR = 0x36;
        const byte CMD_COMMIT = 0x3F;
        const byte CMD_DIRECT = 0x40;
        const byte CMD_FW_VERSION = 0x82;
        const byte CMD_CONFIG_TABLE = 0xB0;

        const byte DIRECT_APPLY = 0x80;
        const int LEDS_PER_PACKET = 20;

        readonly IAuraHidTransport _hid;
        readonly List<AuraChannelInfo> _channels = new List<AuraChannelInfo>();
        bool _initialized;
        bool SupportsGroupQuery { get { return FirmwareVersion == "AULA3-AR32-0309"; } }

        public string DeviceName { get { return _hid.DeviceName; } }
        public string FirmwareVersion { get; private set; }
        public byte[] ConfigTable { get; private set; }
        public IList<AuraChannelInfo> Channels { get { return _channels; } }

        public AuraUsbDriver(IAuraHidTransport transport)
        {
            _hid = transport;
            FirmwareVersion = ReadFirmwareVersion();
            ConfigTable = ReadConfigTable();
            ParseChannels();
        }

        public static AuraUsbDriver TryConnect()
        {
            var hid = Win32AuraHidTransport.TryOpen();
            if (hid == null) return null;
            try
            {
                var drv = new AuraUsbDriver(hid);
                if (drv.Channels.Count == 0)
                {
                    drv.Dispose();
                    return null;
                }
                return drv;
            }
            catch
            {
                hid.Dispose();
                return null;
            }
        }

        void Write(byte[] packet)
        {
            if (!_hid.Write65(packet))
                throw new IOException(string.Format("主板 Aura USB 写入失败（EC {0:X2}）", packet[1]));
        }

        byte[] Query(byte command, int expectedGroup = -1)
        {
            var tx = new byte[65];
            var rx = new byte[65];
            tx[0] = 0xEC;
            tx[1] = command;
            Write(tx);
            for (int i = 0; i < 4 && _hid.Read65(rx); i++)
                if (rx[0] == 0xEC && rx[1] == (command & 0x7F) &&
                    (expectedGroup < 0 || rx[2] == expectedGroup)) return rx;
            throw new IOException(string.Format("主板 Aura USB 未返回有效数据（EC {0:X2}）", command));
        }

        string ReadFirmwareVersion()
        {
            return Encoding.ASCII.GetString(Query(CMD_FW_VERSION), 2, 16).TrimEnd('\0');
        }

        byte[] ReadConfigTable()
        {
            var tbl = new byte[60];
            Buffer.BlockCopy(Query(CMD_CONFIG_TABLE), 4, tbl, 0, 60);
            return tbl;
        }

        void ParseChannels()
        {
            byte numMainboardLeds = ConfigTable[0x1B];
            byte numArgbHeaders = ConfigTable[0x02];
            byte effCh = 0;
            byte startLed = 0;

            if (numArgbHeaders > 3 || numMainboardLeds + numArgbHeaders > 16)
                throw new IOException("主板 Aura 灯区配置超出支持范围");

            // Legacy layout for firmwares without group readback. The 0309
            // controller reports its actual assignments on the first apply.
            bool argbFromZero = !SupportsGroupQuery && FirmwareVersion.StartsWith("AULA3-AR32", StringComparison.Ordinal);

            if (numMainboardLeds > 0)
            {
                byte mbEffCh = argbFromZero ? numArgbHeaders : effCh;
                _channels.Add(new AuraChannelInfo
                {
                    Index = _channels.Count,
                    Name = "主板板载与 12V RGB",
                    EffectChannel = mbEffCh,
                    DirectChannel = 0x04,
                    EffectLedCount = numMainboardLeds,
                    EffectStartLed = startLed,
                    IsAddressable = false
                });
                startLed += numMainboardLeds;
                if (!argbFromZero) effCh++;
            }

            for (int i = 0; i < numArgbHeaders; i++)
            {
                _channels.Add(new AuraChannelInfo
                {
                    Index = _channels.Count,
                    Name = "5V ARGB 接口 " + (i + 1),
                    EffectChannel = effCh,
                    DirectChannel = (byte)i,
                    EffectLedCount = 1,
                    EffectStartLed = startLed,
                    IsAddressable = true
                });
                startLed += 1;
                effCh++;
            }
        }

        // Accurate sub-tick delay: on Windows' default 15.6ms timer, Thread.Sleep(2) actually
        // sleeps 15.6ms (~8x slower). SpinWait for short <=10ms controller pacing keeps writes snappy.
        static void PreciseDelayMs(int ms)
        {
            if (ms <= 0) return;
            if (ms > 15) { Thread.Sleep(ms); return; }
            long target = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * ms) / 1000;
            var sw = new SpinWait();
            while (Stopwatch.GetTimestamp() < target) sw.SpinOnce();
        }

        byte[] ReadGroup(byte group)
        {
            var select = new byte[65];
            select[0] = 0xEC;
            select[1] = CMD_SELECT_GROUP;
            select[2] = group;
            Write(select);
            PreciseDelayMs(2);
            return Query(CMD_READ_GROUP, group);
        }

        // EC 32 selects a group. EC B2 returns its running LED mask and mode
        // at offsets 4..6. On the Z690-A the active masks are 000F and 0070.
        // Direct channels remain 4, 0, 1, 2 independently of these groups.
        void ResolveGroups()
        {
            int assigned = 0;
            for (byte group = 0; group < _channels.Count; group++)
            {
                var state = ReadGroup(group);
                int mask = (state[4] << 8) | state[5];
                foreach (var ch in _channels)
                {
                    if ((mask & ch.EffectMask) == 0) continue;
                    if ((mask & ch.EffectMask) != ch.EffectMask || (assigned & ch.EffectMask) != 0)
                        throw new IOException("主板 Aura 灯组掩码冲突");
                    ch.EffectChannel = group;
                    assigned |= ch.EffectMask;
                }
            }
            foreach (var ch in _channels)
                if ((assigned & ch.EffectMask) == 0) throw new IOException("主板 Aura 未分配灯组 · " + ch.Name);
        }

        public void PrepareLighting()
        {
            if (_initialized) return;
            var tx = new byte[65];
            tx[0] = 0xEC;
            tx[1] = 0x52;
            tx[2] = 0x53;
            tx[3] = 0x00;
            tx[4] = 0x01;
            Write(tx);
            Thread.Sleep(20);
            if (SupportsGroupQuery) ResolveGroups();
            _initialized = true;
        }

        public void ApplyModes(byte[] modes, RgbColor[] colors, bool save)
        {
            PrepareLighting();
            var groups = new Dictionary<byte, byte>();
            var palette = new byte[65];
            palette[0] = 0xEC;
            palette[1] = CMD_EFFECT_COLOR;
            int mask = 0;
            bool direct = false;
            bool lightOn = false;
            foreach (var ch in _channels)
            {
                byte mode = modes[ch.Index];
                byte other;
                if (groups.TryGetValue(ch.EffectChannel, out other) && mode != other)
                    throw new InvalidOperationException("同一 Aura 灯组不能同时使用不同的硬件模式");
                groups[ch.EffectChannel] = mode;
                lightOn |= mode != MODE_OFF;
                if (mode == MODE_DIRECT) { direct = true; continue; }

                mask |= ch.EffectMask;
                var c = mode == MODE_OFF ? new RgbColor() : colors[ch.Index];
                for (int i = 0; i < ch.EffectLedCount; i++)
                {
                    int p = 5 + (ch.EffectStartLed + i) * 3;
                    palette[p] = c.R;
                    palette[p + 1] = c.G;
                    palette[p + 2] = c.B;
                }
            }

            if (SupportsGroupQuery && lightOn)
            {
                // Enable the running output only. Leave sleep/shutdown settings alone.
                var enable = new byte[65];
                enable[0] = 0xEC;
                enable[1] = 0x38;
                enable[3] = 1;
                Write(enable);
                PreciseDelayMs(5);
            }
            foreach (var group in groups)
            {
                var effect = new byte[65];
                effect[0] = 0xEC;
                effect[1] = CMD_EFFECT;
                effect[2] = group.Key;
                effect[5] = group.Value;
                Write(effect);
                PreciseDelayMs(2);
            }
            if (mask != 0)
            {
                palette[2] = (byte)(mask >> 8);
                palette[3] = (byte)mask;
                Write(palette);
                PreciseDelayMs(2);
            }
            if (SupportsGroupQuery)
            {
                foreach (var group in groups)
                {
                    var state = ReadGroup(group.Key);
                    if (state[6] != group.Value)
                    {
                        // Allow the controller to finish a pending direct frame.
                        Thread.Sleep(25);
                        state = ReadGroup(group.Key);
                    }
                    if (state[6] != group.Value)
                        throw new IOException(string.Format("主板 Aura 灯组 {0} 模式校验失败（发送 {1:X2}，返回 {2:X2}）",
                                                            group.Key, group.Value, state[6]));
                }
            }
            // EC 3F saves the entire controller, including other groups. A
            // direct group has no standalone animation to restore on boot.
            if (save && !direct)
            {
                var commit = new byte[65];
                commit[0] = 0xEC;
                commit[1] = CMD_COMMIT;
                commit[2] = 0x55;
                Write(commit);
                PreciseDelayMs(10);
            }
        }

        public void SetDirectColors(int channelIdx, RgbColor[] colors)
        {
            if (channelIdx < 0 || channelIdx >= _channels.Count || colors == null || colors.Length == 0) return;
            var ch = _channels[channelIdx];

            int total = Math.Min(colors.Length, ch.IsAddressable ? 120 : (int)ch.EffectLedCount);
            for (int configured = 0; configured < total; configured += LEDS_PER_PACKET)
            {
                int count = Math.Min(LEDS_PER_PACKET, total - configured);
                var tx = new byte[65];
                tx[0] = 0xEC;
                tx[1] = CMD_DIRECT;
                tx[2] = ch.DirectChannel;
                if (configured + count == total) tx[2] |= DIRECT_APPLY;
                tx[3] = (byte)configured;
                tx[4] = (byte)count;
                for (int i = 0; i < count; i++)
                {
                    var c = colors[configured + i];
                    tx[5 + i * 3 + 0] = c.R;
                    tx[5 + i * 3 + 1] = c.G;
                    tx[5 + i * 3 + 2] = c.B;
                }
                Write(tx);
            }
        }

        public void Dispose()
        {
            if (_hid != null) _hid.Dispose();
        }
    }
}
