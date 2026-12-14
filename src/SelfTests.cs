#if RUN_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;

namespace TinyFan
{
    sealed class MockHardware : IHardwareAccess
    {
        public readonly Dictionary<int, byte> Hwm = new Dictionary<int, byte>();
        public readonly Dictionary<int, byte> Sio = new Dictionary<int, byte>();
        public string BackendName { get { return "MockHw"; } }
        public ushort DetectedChipId { get { return 0xD42B; } }
        static int Key(byte a, byte b) { return (a << 8) | b; }
        public int HwmBurstCount;
        public int SioBurstCount;
        public byte ReadHwm(byte bank, byte index) { byte v; return Hwm.TryGetValue(Key(bank, index), out v) ? v : (byte)0; }
        public void WriteHwm(byte bank, byte index, byte data) { Hwm[Key(bank, index)] = data; }
        public byte[] BurstReadHwm(HwmRegPair[] pairs) { HwmBurstCount++; var r = new byte[pairs.Length]; for (int i = 0; i < pairs.Length; i++) r[i] = ReadHwm(pairs[i].Bank, pairs[i].Index); return r; }
        public void BurstWriteHwm(HwmRegTriple[] triples) { for (int i = 0; i < triples.Length; i++) WriteHwm(triples[i].Bank, triples[i].Index, triples[i].Data); }
        public byte ReadSio(byte ldn, byte index) { byte v; return Sio.TryGetValue(Key(ldn, index), out v) ? v : (byte)0; }
        public void WriteSio(byte ldn, byte index, byte data) { Sio[Key(ldn, index)] = data; }
        public byte[] BurstReadSio(SioRegPair[] pairs) { SioBurstCount++; var r = new byte[pairs.Length]; for (int i = 0; i < pairs.Length; i++) r[i] = ReadSio(pairs[i].Ldn, pairs[i].Index); return r; }
        public int? ReadCpuPackageTempC() { return 42; }
        public void Dispose() { }
    }

    sealed class MockAuraHid : IAuraHidTransport
    {
        public readonly List<byte[]> Written = new List<byte[]>();
        byte _lastCmd;
        byte _selectedGroup;
        public readonly byte[] Masks = { 0x0F, 0x70, 0, 0 };
        public readonly byte[] Modes = { 5, 5, 5, 5 };
        public bool IgnoreMode;
        public byte FailCommand;
        public bool BadReply;
        public string DeviceName { get { return "Mock AURA LED Controller (0B05:19AF)"; } }

        public bool Write65(byte[] packet)
        {
            var copy = new byte[65];
            Buffer.BlockCopy(packet, 0, copy, 0, 65);
            Written.Add(copy);
            _lastCmd = packet[1];
            if (FailCommand == _lastCmd) return false;
            if (_lastCmd == 0x32) _selectedGroup = packet[2];
            if (_lastCmd == 0x35 && !IgnoreMode) Modes[packet[2]] = packet[5];
            return true;
        }

        public bool Read65(byte[] buf)
        {
            Array.Clear(buf, 0, 65);
            buf[0] = 0xEC;
            if (_lastCmd == 0xB2)
            {
                buf[1] = 0x32;
                buf[2] = BadReply ? (byte)99 : _selectedGroup;
                buf[5] = Masks[_selectedGroup];
                buf[6] = Modes[_selectedGroup];
                return true;
            }
            if (_lastCmd == 0x82)
            {
                buf[1] = 0x02;
                var fw = Encoding.ASCII.GetBytes("AULA3-AR32-0309");
                Buffer.BlockCopy(fw, 0, buf, 2, fw.Length);
                return true;
            }
            if (_lastCmd == 0xB0)
            {
                // Exact real Z690-A D4 config table captured live!
                byte[] realCfg =
                {
                    0xEC, 0x30, 0x00, 0x00, 0x1E, 0x9F, 0x03, 0x01, 0x00, 0x00, 0x78, 0x3C,
                    0x00, 0x01, 0x00, 0x00, 0x78, 0x3C, 0x00, 0x01, 0x00, 0x00, 0x78, 0x3C,
                    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x07, 0x03, 0x01, 0xF4
                };
                Buffer.BlockCopy(realCfg, 0, buf, 0, realCfg.Length);
                return true;
            }
            return false;
        }
        public void Dispose() { }
    }

    sealed class MockSmbus : ISmbusInterface
    {
        readonly Dictionary<byte, Dictionary<ushort, byte>> _mem = new Dictionary<byte, Dictionary<ushort, byte>>();
        readonly Dictionary<byte, ushort> _ptr = new Dictionary<byte, ushort>();
        public string DeviceName { get { return "Mock PawnIO I801 (8086:7AA3)"; } }
        public int PciVendor { get { return 0x8086; } }
        public int PciDevice { get { return 0x7AA3; } }

        public void AddStick(byte addr, string fw, byte ledCount)
        {
            var m = new Dictionary<ushort, byte>();
            var fwb = Encoding.ASCII.GetBytes(fw);
            for (int i = 0; i < fwb.Length; i++) m[(ushort)(0x1000 + i)] = fwb[i];
            m[0x1C02] = ledCount;
            _mem[addr] = m;
        }

        public byte PeekReg(byte addr, ushort reg)
        {
            byte v;
            return _mem.ContainsKey(addr) && _mem[addr].TryGetValue(reg, out v) ? v : (byte)0;
        }

        public int ReadByte(byte addr) { return _mem.ContainsKey(addr) ? 0x00 : -1; }
        public int ReadByteData(byte addr, byte cmd)
        {
            if (!_mem.ContainsKey(addr)) return -1;
            if (cmd >= 0xA0 && cmd < 0xB0) return cmd - 0xA0;
            if (cmd == 0x81) { ushort p = _ptr.ContainsKey(addr) ? _ptr[addr] : (ushort)0; return PeekReg(addr, p); }
            return 0;
        }
        public int WriteWordData(byte addr, byte cmd, ushort val)
        {
            if (!_mem.ContainsKey(addr)) return -1;
            if (cmd == 0x00) _ptr[addr] = (ushort)(((val << 8) & 0xFF00) | ((val >> 8) & 0x00FF));
            return 0;
        }
        public int WriteByteData(byte addr, byte cmd, byte val)
        {
            if (!_mem.ContainsKey(addr)) return -1;
            if (cmd == 0x01) { ushort p = _ptr[addr]; _mem[addr][p] = val; }
            return 0;
        }
        public int BlockWriteCount;
        public int WriteBlockData(byte addr, byte cmd, byte[] data, int len)
        {
            if (!_mem.ContainsKey(addr)) return -1;
            BlockWriteCount++;
            if (cmd == 0x03)
            {
                ushort p = _ptr[addr];
                for (int i = 0; i < len; i++) _mem[addr][(ushort)(p + i)] = data[i];
            }
            return 0;
        }
        public void Dispose() { }
    }

    sealed class MockGalaxI2c : IGalaxGpuI2c
    {
        public readonly Dictionary<byte, byte> Regs = new Dictionary<byte, byte>();
        public string GpuName { get { return "影驰 RTX 4080 SUPER"; } }
        public byte I2cAddress { get { return 0x50; } }
        public MockGalaxI2c()
        {
            Regs[0x00] = 0x03; Regs[0x02] = 0x00; Regs[0x03] = 0x00; Regs[0x04] = 0xFF;
            Regs[0x27] = 0x01; Regs[0x2D] = 0x03; Regs[0x30] = 0x12;
        }
        public bool ReadReg(byte reg, out byte val) { return Regs.TryGetValue(reg, out val); }
        public bool WriteReg(byte reg, byte val) { Regs[reg] = val; return true; }
        public void Dispose() { }
    }

    public static class SelfTests
    {
        static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception("ASSERT FAILED: " + msg);
        }

        public static int RunAll()
        {
            // 1. Fan EQ Dual-Mode & 10Hz Smooth regression
            var hw = new MockHardware();
            var fanDrv = new NuvotonDriver(hw);
            var prof = FanProfile.DefaultFor(BoardZ690A.Fans[0]);
            var plan = DualModeMath.BuildHardwarePlan(BoardZ690A.Fans[0], prof);
            fanDrv.ApplyFanPlan(BoardZ690A.Fans[0], plan);
            Assert(hw.ReadHwm(0x02, 0x21) == 49 && hw.ReadHwm(0x02, 0x27) == 219, "EQ DC 0x21/0x27");
            Assert(hw.ReadHwm(0x02, 0x17) == 53 && hw.ReadHwm(0x02, 0x1C) == 0x82, "EQ PWM 0x17/0x1C");
            Assert(hw.ReadHwm(0x02, 0x03) == 1 && hw.ReadHwm(0x02, 0x66) == 0x22 && hw.ReadHwm(0x02, 0x20) == 0x01, "10Hz smooth");

            // 1b. Single-burst ReadAllFanSnapshots matches per-fan ReadFanSnapshot
            hw.HwmBurstCount = 0;
            hw.SioBurstCount = 0;
            var allSnaps = fanDrv.ReadAllFanSnapshots();
            Assert(allSnaps.Count == 7 && hw.HwmBurstCount == 1 && hw.SioBurstCount == 1, "ReadAllFanSnapshots uses 1 HWM burst + 1 SIO burst");
            var single0 = fanDrv.ReadFanSnapshot(BoardZ690A.Fans[0]);
            Assert(allSnaps[0].EqEnabled == single0.EqEnabled && allSnaps[0].StepUpTime == single0.StepUpTime
                   && allSnaps[0].DcCurve[0].Temp == single0.DcCurve[0].Temp && allSnaps[0].PwmCurve[0].Duty == single0.PwmCurve[0].Duty,
                   "ReadAllFanSnapshots matches single snapshot");

            // 2. ASUS Aura USB HID (AULA3-AR32-0309) read-only init + exact channel mapping + packets
            var mockHid = new MockAuraHid();
            var aura = new AuraUsbDriver(mockHid);
            Assert(mockHid.Written.Count == 2, "Aura startup is strictly 2 read-only queries (0x82 + 0xB0)");
            Assert(aura.FirmwareVersion == "AULA3-AR32-0309", "Aura FW parsed");
            Assert(aura.Channels.Count == 4, "Aura 1 mainboard + 3 ARGB headers");
            Assert(aura.Channels[0].DirectChannel == 4 && aura.Channels[0].EffectLedCount == 4, "Fixed direct channel and count");
            Assert(aura.Channels[1].EffectStartLed == 4 && aura.Channels[3].EffectStartLed == 6, "ARGB color slots");

            var rgb = new RgbHardwareCoordinator(aura);
            var zones = new RgbConfig { SyncAll = false };
            zones.Zones[1].Color = new RgbColor(0x11, 0x22, 0x33);
            zones.Zones[1].Brightness = 100;
            zones.Zones[2].Mode = RgbMode.Breathing;
            zones.Zones[3].Mode = RgbMode.Breathing;
            zones.Zones[4].Mode = RgbMode.Breathing;
            mockHid.Written.Clear();
            rgb.ApplyConfig(zones, 41, false);
            Assert(rgb.AuraError == null && !rgb.HasDirectAura, "Normal hardware mode");
            Assert(aura.Channels[0].EffectChannel == 0 && aura.Channels[1].EffectChannel == 1
                   && aura.Channels[2].EffectChannel == 1 && aura.Channels[3].EffectChannel == 1, "Live Z690-A group masks");
            Assert(mockHid.Written[0][1] == 0x52 && mockHid.Written[0][2] == 0x53 && mockHid.Written[0][4] == 1, "Prepare on first apply");
            Assert(mockHid.Modes[0] == 1 && mockHid.Modes[1] == 2 && mockHid.Written.FindAll(p => p[1] == 0x35).Count == 2, "One mode per active group");
            var palette = mockHid.Written.Find(p => p[1] == 0x36);
            Assert(palette[3] == 0x7F && palette[5] == 0x11 && palette[15] == 0x22 && palette[16] == 0x33
                   && palette[17] == 0x4E && palette[23] == 0x4E, "All 7 color slots in the same palette");
            Assert(!mockHid.Written.Exists(p => p[1] == 0x3F || (p[1] == 0x35 && p[4] != 0)), "No flash or shutdown changes during live preview");

            mockHid.Written.Clear();
            zones.Zones[2].Mode = RgbMode.Off;
            zones.Zones[3].Mode = RgbMode.Static;
            zones.Zones[4].Mode = RgbMode.Static;
            rgb.ApplyConfig(zones, 41, true);
            palette = mockHid.Written.Find(p => p[1] == 0x36);
            Assert(mockHid.Modes[1] == 1 && palette[17] == 0 && palette[18] == 0 && palette[19] == 0 && palette[20] != 0,
                   "An off header must not blank its neighbors");
            Assert(mockHid.Written.FindAll(p => p[1] == 0x3F && p[2] == 0x55).Count == 1, "One explicit commit");

            mockHid.Written.Clear();
            zones.Zones[3].Mode = RgbMode.Rainbow;
            zones.Zones[3].ArgbLedCount = 21;
            rgb.ApplyConfig(zones, 41, true);
            Assert(rgb.AnimateAura && mockHid.Modes[0] == 1 && mockHid.Modes[1] == 255, "Mixed ARGB switches the shared group to direct");
            Assert(!mockHid.Written.Exists(p => p[1] == 0x3F), "Never save a direct group");
            mockHid.Written.Clear();
            rgb.TickAuraAnimation(1);
            Assert(mockHid.Written.Count == 2 && mockHid.Written[0][2] == 1 && mockHid.Written[0][4] == 20 &&
                   mockHid.Written[1][2] == 0x81 && mockHid.Written[1][3] == 20 && mockHid.Written[1][4] == 1,
                   "Direct ARGB pacing and final frame flag");

            mockHid.Written.Clear();
            zones.SyncAll = true;
            zones.Global.Mode = RgbMode.Static;
            zones.AuraDirect = true;
            rgb.ApplyConfig(zones, 41, false);
            Assert(rgb.HasDirectAura && !rgb.AnimateAura && mockHid.Written.Exists(p => p[1] == 0x40 && p[2] == 0x84 && p[4] == 4),
                   "Manual direct drives onboard LEDs once");
            zones.AuraDirect = false;
            zones.Global.Mode = RgbMode.CpuTemp;
            rgb.ApplyConfig(zones, 41, false);
            mockHid.Written.Clear();
            rgb.TickCpuTempLive(zones, 88);
            Assert(mockHid.Written.Count > 0 && mockHid.Written.TrueForAll(p => p[1] == 0x40 && p[5] == 204), "CPU temperature direct only");

            zones.Global.Mode = RgbMode.Rainbow;
            mockHid.Written.Clear();
            mockHid.IgnoreMode = true;
            Assert(!rgb.ApplyConfig(zones, 41, true).Contains("主板 Aura") && rgb.AuraError != null
                   && !mockHid.Written.Exists(p => p[1] == 0x3F), "Failed readback cannot report success or save");
            mockHid.IgnoreMode = false;
            foreach (byte command in new byte[] { 0x38, 0x35, 0x36, 0x3F, 0x40, 0xB2 })
            {
                mockHid.FailCommand = command;
                zones.AuraDirect = command == 0x40;
                rgb.ApplyConfig(zones, 41, true);
                Assert(rgb.AuraError != null && !rgb.AnimateAura, "USB write failure " + command);
            }
            mockHid.FailCommand = 0;
            mockHid.BadReply = true;
            rgb.ApplyConfig(zones, 41, false);
            Assert(rgb.AuraError != null, "Reject stale group replies");
            mockHid.BadReply = false;
            rgb.ApplyConfig(zones, 41, false);
            Assert(rgb.AuraError == null && !rgb.AnimateAura, "Recover on next apply");
            rgb.Dispose();

            // 3. ENE SMBus DRAM (4x G.Skill Trident Z Royal) exact R-B-G order & V2 register map
            var mockBus = new MockSmbus();
            mockBus.AddStick(0x70, "AUDA0-E6K5-0101", 8);
            mockBus.AddStick(0x71, "AUDA0-E6K5-0101", 8);
            mockBus.AddStick(0x72, "AUDA0-E6K5-0101", 8);
            mockBus.AddStick(0x73, "AUDA0-E6K5-0101", 8);
            var dram = new EneDramDriver(mockBus, false);
            Assert(dram.Sticks.Count == 4 && dram.TotalLeds == 32, "4x Trident Z Royal = 32 LEDs");
            dram.SetHardwareModeAll(EneDramDriver.MODE_STATIC, 2, false, 0xAA, 0xBB, 0xCC, true);
            // Verify R-B-G order at V2 effect reg 0x8160!
            Assert(mockBus.PeekReg(0x70, 0x8160) == 0xAA && mockBus.PeekReg(0x70, 0x8161) == 0xCC && mockBus.PeekReg(0x70, 0x8162) == 0xBB, "ENE R-B-G byte order!");
            Assert(mockBus.PeekReg(0x70, 0x8021) == 1 && mockBus.PeekReg(0x70, 0x80A0) == 0xAA, "ENE mode + save");
            mockBus.BlockWriteCount = 0;
            dram.SetHardwareModeAll(EneDramDriver.MODE_RAINBOW, 2, false, 0xFF, 0xFF, 0xFF, true);
            Assert(mockBus.BlockWriteCount == 0 && mockBus.PeekReg(0x70, 0x8021) == EneDramDriver.MODE_RAINBOW, "ENE Rainbow skips redundant LED color block writes");

            // 4. GALAX RTX 4080 SUPER V2 I2C driver
            var mockGalax = new MockGalaxI2c();
            var gpu = new GalaxGpuRgbDriver(mockGalax);
            Assert(gpu.InitialExternalSync && gpu.InitialColor.B == 0xFF, "GALAX read-only snapshot");
            gpu.Apply(GalaxGpuRgbDriver.MODE_STATIC, false, 0x10, 0x80, 0xF0, 80, 50, true);
            Assert(mockGalax.Regs[0x27] == 0 && mockGalax.Regs[0x30] == 1 && mockGalax.Regs[0x02] == 0x10 && mockGalax.Regs[0x03] == 0x80 && mockGalax.Regs[0x04] == 0xF0, "GALAX static RGB");
            Assert(mockGalax.Regs[0x2D] == 3 && mockGalax.Regs[0x40] == 0x5A, "GALAX brightness + save");

            // 5. HSV/HEX/CpuTemp & Unified v3 Config round-trip (preserving legacy fanctl.json!)
            RgbColor parsed;
            Assert(RgbColor.TryParseHex("#629AFF", out parsed) && parsed.R == 0x62 && parsed.G == 0x9A && parsed.B == 0xFF, "HEX parse");
            var hotCol = RgbCatalog.ColorForCpuTemp(88, 100);
            var coolCol = RgbCatalog.ColorForCpuTemp(38, 100);
            Assert(hotCol.R > 240 && coolCol.B > 240, "CpuTemp color gradient");

            var cfg = AppConfig.CreateDefault();
            cfg.Rgb.Global.Mode = RgbMode.Rainbow;
            cfg.Rgb.AuraDirect = true;
            cfg.Rgb.Global.Brightness = 75;
            cfg.Rgb.Zones[(int)RgbZoneId.Gpu].GpuExternalSync = true;
            bool mig;
            var cfg2 = AppConfig.Deserialize(cfg.Serialize(), out mig);
            Assert(cfg2.Rgb.AuraDirect && cfg2.Rgb.Clone().SameAs(cfg.Rgb), "Aura direct setting saved and cloned");
            Assert(!mig && cfg2.Version == 3 && cfg2.Rgb.Global.Mode == RgbMode.Rainbow && cfg2.Rgb.Global.Brightness == 75 && cfg2.Rgb.Zones[(int)RgbZoneId.Gpu].GpuExternalSync, "v3 JSON round-trip");

            // 5b. Real local Named-Pipe Service IPC round-trip (HardwareBackendHost + TinyFanPipeServer + TinyFanPipeClient)
            {
                string testPipe = "TinyFanTestPipe_" + Guid.NewGuid().ToString("N");
                var svcHw = new MockHardware();
                var svcFan = new NuvotonDriver(svcHw);
                var svcAura = new AuraUsbDriver(new MockAuraHid());
                var svcBus = new MockSmbus();
                svcBus.AddStick(0x70, "AUDA0-E6K5-0101", 8);
                var svcDram = new EneDramDriver(svcBus, false);
                var svcGpu = new GalaxGpuRgbDriver(new MockGalaxI2c());
                var svcRgb = new RgbHardwareCoordinator(svcAura, svcDram, svcGpu);
                var svcCfg = AppConfig.CreateDefault();
                using (var host = new HardwareBackendHost(svcFan, svcRgb, svcCfg))
                using (var server = new TinyFanPipeServer(host, testPipe))
                {
                    host.Start();
                    server.Start();
                    using (var client = TinyFanPipeClient.TryConnect(2000, testPipe))
                    {
                        Assert(client != null, "Pipe client connected to service");
                        var hello = client.Hello();
                        Assert(hello.HasFan && hello.ChipId == 0xD42B && hello.Inventory.HasAura && hello.Inventory.HasDram && hello.Inventory.HasGpu, "Pipe Hello inventory");

                        string ae;
                        var tel = client.GetTelemetry(out ae);
                        Assert(tel != null && tel.ChipId == 0xD42B, "Pipe GetTelemetry");

                        LiveTelemetry afterFan;
                        string desc = client.ApplyFan(0, svcCfg, out afterFan);
                        Assert(!string.IsNullOrEmpty(desc) && svcHw.ReadHwm(0x02, 0x1C) == 0x82, "Pipe ApplyFan writes EQ DualMode");

                        var snaps = client.ReadAllFans();
                        Assert(snaps.Count == 7 && snaps[0].EqEnabled, "Pipe ReadAllFans");

                        svcCfg.Rgb.Global.Mode = RgbMode.Static;
                        svcCfg.Rgb.Global.Color = new RgbColor(0x10, 0x90, 0xF0);
                        var rgbRep = client.ApplyRgb(svcCfg, true, false);
                        Assert(rgbRep.AuraError == null && rgbRep.Summary.Contains("主板 Aura") && rgbRep.Summary.Contains("皇家戟"), "Pipe ApplyRgb parallel");
                    }
                }
            }

            // 6. Real offscreen WPF render verification of BOTH Fan Tab (0) and RGB Tab (1)!
            var app = new Application();
            var uiCfg = AppConfig.CreateDefault();
            uiCfg.Rgb.Global.Mode = RgbMode.Rainbow;
            uiCfg.Rgb.Global.Color = new RgbColor(98, 154, 255);
            uiCfg.Rgb.Global.Brightness = 85;
            uiCfg.Rgb.Global.Speed = 60;
            var win = new MainWindow(uiCfg, null, true, false);

            // 6a. Service-mode vs Standalone UI lifecycle (close/minimize should exit cleanly when Windows Service is running)
            win.SetTestServiceLifecycle(ServiceInstallState.Running, false, false);
            Assert(win.IsServiceManagedMode && !win.EvaluateCloseToTray(true) && !win.EvaluateMinimizeToTray(true),
                "Service running on startup must exit on close and minimize to taskbar (not linger in tray)");
            win.SetTestServiceLifecycle(ServiceInstallState.Running, true, true);
            Assert(win.IsServiceManagedMode && !win.EvaluateCloseToTray(true) && !win.EvaluateMinimizeToTray(true),
                "Connected to service must exit on close and leave only 1 background service process");
            win.SetTestServiceLifecycle(ServiceInstallState.NotInstalled, false, true);
            Assert(!win.IsServiceManagedMode && win.EvaluateCloseToTray(true) && win.EvaluateMinimizeToTray(true),
                "Standalone mode preserves close/minimize to tray");
            win.SetTestServiceLifecycle(ServiceInstallState.Running, false, true);
            Assert(!win.IsServiceManagedMode && win.EvaluateCloseToTray(true),
                "Fallback to local hardware preserves tray lifecycle when pipe is not connected");

            // 6b. Single-instance wake handle closes cleanly and can be re-created immediately
            {
                string testEv = @"Local\TinyFan_TestWake_" + Guid.NewGuid().ToString("N");
                bool c1, c2, c3;
                using (var ev1 = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, testEv, out c1))
                {
                    Assert(c1, "First wake handle created");
                    using (var ev2 = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, testEv, out c2))
                    {
                        Assert(!c2, "Second launch detects existing instance");
                        ev2.Set();
                        Assert(ev1.WaitOne(500), "Existing instance receives wake signal");
                    }
                    ev1.Close(); // Mirrors OnWindowClosing early close; outer using Dispose must remain idempotent
                }
                using (var ev3 = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, testEv, out c3))
                {
                    Assert(c3, "New launch creates fresh instance after previous UI closes");
                }
            }

            byte[] pngFan = win.RenderSnapshot(1180, 748, 1.0, 0);
            byte[] pngRgb = win.RenderSnapshot(1180, 748, 1.0, 1);
            // Also snapshot individual GPU zone view to verify contextual controls
            uiCfg.Rgb.SyncAll = false;
            uiCfg.Rgb.SelectedZone = (int)RgbZoneId.Gpu;
            uiCfg.Rgb.Zones[(int)RgbZoneId.Gpu].Mode = RgbMode.Static;
            uiCfg.Rgb.Zones[(int)RgbZoneId.Gpu].Color = new RgbColor(82, 214, 190);
            byte[] pngRgbGpu = win.RenderSnapshot(1180, 748, 1.0, 1);

            Assert(pngFan.Length > 20000 && pngRgb.Length > 20000 && pngRgbGpu.Length > 20000, "Rendered PNGs non-empty");
            string snapDir = Environment.GetEnvironmentVariable("TINYFAN_TEST_SNAPSHOTS");
            if (Directory.Exists(snapDir))
            {
                File.WriteAllBytes(Path.Combine(snapDir, "tinyfan_tab_fan.png"), pngFan);
                File.WriteAllBytes(Path.Combine(snapDir, "tinyfan_tab_rgb.png"), pngRgb);
                File.WriteAllBytes(Path.Combine(snapDir, "tinyfan_tab_rgb_gpu.png"), pngRgbGpu);
            }

            string demoDir = Environment.GetEnvironmentVariable("TINYFAN_DEMO_SHOTS");
            if (Directory.Exists(demoDir))
            {
                var dCfg = AppConfig.CreateDefault();
                dCfg.Rgb.SyncAll = true;
                dCfg.Rgb.SelectedZone = 0;
                dCfg.Rgb.Global.Mode = RgbMode.Rainbow;
                dCfg.Rgb.Global.Color = new RgbColor(98, 154, 255);
                dCfg.Rgb.Global.Brightness = 85;
                dCfg.Rgb.Global.Speed = 60;
                var dWin = new MainWindow(dCfg, null, true, false);
                dWin.ApplyDemoShowcaseState(0);
                File.WriteAllBytes(Path.Combine(demoDir, "fan-control.png"), dWin.RenderSnapshot(1180, 748, 1.5, 0));

                dWin.ApplyDemoShowcaseState(1);
                File.WriteAllBytes(Path.Combine(demoDir, "rgb-sync.png"), dWin.RenderSnapshot(1180, 748, 1.5, 1));

                dCfg.Rgb.SyncAll = false;
                dCfg.Rgb.SelectedZone = (int)RgbZoneId.Gpu;
                dCfg.Rgb.Zones[(int)RgbZoneId.Gpu].Mode = RgbMode.Static;
                dCfg.Rgb.Zones[(int)RgbZoneId.Gpu].Color = new RgbColor(56, 224, 196);
                dCfg.Rgb.Zones[(int)RgbZoneId.Gpu].Brightness = 90;
                dWin.ApplyDemoShowcaseState(1);
                File.WriteAllBytes(Path.Combine(demoDir, "rgb-gpu.png"), dWin.RenderSnapshot(1180, 748, 1.5, 1));
            }

            Console.WriteLine("PASS ALL TINYFAN FAN + AURA + ENE DRAM + GALAX GPU + WPF DUAL-TAB TESTS");
            return 0;
        }
    }
}
#endif
