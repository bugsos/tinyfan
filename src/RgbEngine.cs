using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace TinyFan
{
    public struct RgbColor
    {
        public byte R;
        public byte G;
        public byte B;

        public RgbColor(byte r, byte g, byte b)
        {
            R = r; G = g; B = b;
        }

        public RgbColor Scale(int brightnessPct)
        {
            double k = Math.Max(0.0, Math.Min(100.0, brightnessPct)) / 100.0;
            return new RgbColor(
                (byte)Math.Round(R * k),
                (byte)Math.Round(G * k),
                (byte)Math.Round(B * k));
        }

        public string ToHex()
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}", R, G, B);
        }

        public static bool TryParseHex(string text, out RgbColor color)
        {
            color = new RgbColor(98, 154, 255);
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
            if (s.Length != 6) return false;
            uint v;
            if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            color = new RgbColor((byte)((v >> 16) & 0xFF), (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF));
            return true;
        }

        public static RgbColor FromHsv(double hDeg, double s, double v)
        {
            double h = ((hDeg % 360.0) + 360.0) % 360.0;
            s = Math.Max(0.0, Math.Min(1.0, s));
            v = Math.Max(0.0, Math.Min(1.0, v));
            double c = v * s;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
            double m = v - c;
            double r1, g1, b1;
            if (h < 60) { r1 = c; g1 = x; b1 = 0; }
            else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
            else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
            else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
            else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
            else { r1 = c; g1 = 0; b1 = x; }
            return new RgbColor(
                (byte)Math.Round((r1 + m) * 255.0),
                (byte)Math.Round((g1 + m) * 255.0),
                (byte)Math.Round((b1 + m) * 255.0));
        }

        public void ToHsv(out double hDeg, out double s, out double v)
        {
            double r = R / 255.0, g = G / 255.0, b = B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            v = max;
            s = max <= 0.0001 ? 0.0 : d / max;
            if (d <= 0.0001) { hDeg = 0.0; return; }
            if (max == r) hDeg = 60.0 * (((g - b) / d) % 6.0);
            else if (max == g) hDeg = 60.0 * (((b - r) / d) + 2.0);
            else hDeg = 60.0 * (((r - g) / d) + 4.0);
            if (hDeg < 0) hDeg += 360.0;
        }

        public static RgbColor Lerp(RgbColor a, RgbColor b, double t)
        {
            t = Math.Max(0.0, Math.Min(1.0, t));
            return new RgbColor(
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t));
        }
    }

    public enum RgbMode
    {
        Static = 0,
        Breathing = 1,
        Rainbow = 2,
        SpectrumCycle = 3,
        Comet = 4,
        Starry = 5,
        CpuTemp = 6,
        Off = 7
    }

    /// <summary>
    /// Logical RGB zones displayed in the Lighting tab.
    /// 0 = All Synced, 1 = Mainboard Aura + 12V RGB, 2..4 = ARGB 1..3, 5 = G.Skill Trident Z Royal RAM, 6 = GALAX GPU.
    /// </summary>
    public enum RgbZoneId
    {
        AllSync = 0,
        Mainboard = 1,
        Argb1 = 2,
        Argb2 = 3,
        Argb3 = 4,
        Ram = 5,
        Gpu = 6
    }

    public sealed class RgbZoneProfile
    {
        public RgbMode Mode = RgbMode.Static;
        public RgbColor Color = new RgbColor(98, 154, 255); // Sleek Glacier Blue #629AFF
        public int Brightness = 80; // 0..100
        public int Speed = 50;      // 0..100
        public bool ReverseDirection;
        public int ArgbLedCount = 30; // For ARGB Direct / CpuTemp mode
        public bool GpuExternalSync;  // For GALAX GPU: follow motherboard 5V sync cable

        public RgbZoneProfile Clone()
        {
            return new RgbZoneProfile
            {
                Mode = Mode,
                Color = Color,
                Brightness = Brightness,
                Speed = Speed,
                ReverseDirection = ReverseDirection,
                ArgbLedCount = ArgbLedCount,
                GpuExternalSync = GpuExternalSync
            };
        }

        public bool SameAs(RgbZoneProfile o)
        {
            return o != null && Mode == o.Mode
                && Color.R == o.Color.R && Color.G == o.Color.G && Color.B == o.Color.B
                && Brightness == o.Brightness && Speed == o.Speed
                && ReverseDirection == o.ReverseDirection
                && ArgbLedCount == o.ArgbLedCount
                && GpuExternalSync == o.GpuExternalSync;
        }
    }

    public sealed class RgbConfig
    {
        public bool SyncAll = true;
        public bool AuraDirect;
        public int SelectedZone = 0; // RgbZoneId
        public RgbZoneProfile Global = new RgbZoneProfile();
        public RgbZoneProfile[] Zones = CreateDefaultZones();

        public static RgbZoneProfile[] CreateDefaultZones()
        {
            var arr = new RgbZoneProfile[7];
            for (int i = 0; i < 7; i++) arr[i] = new RgbZoneProfile();
            arr[(int)RgbZoneId.Gpu].GpuExternalSync = false;
            return arr;
        }

        public RgbConfig Clone()
        {
            var c = new RgbConfig
            {
                SyncAll = SyncAll,
                AuraDirect = AuraDirect,
                SelectedZone = SelectedZone,
                Global = Global.Clone(),
                Zones = new RgbZoneProfile[7]
            };
            for (int i = 0; i < 7; i++) c.Zones[i] = Zones[i].Clone();
            return c;
        }

        public bool SameAs(RgbConfig o)
        {
            if (o == null || SyncAll != o.SyncAll || AuraDirect != o.AuraDirect || !Global.SameAs(o.Global)) return false;
            for (int i = 0; i < 7; i++)
                if (!Zones[i].SameAs(o.Zones[i])) return false;
            return true;
        }

        public RgbZoneProfile EffectiveFor(RgbZoneId zone)
        {
            if (SyncAll || zone == RgbZoneId.AllSync) return Global;
            return Zones[(int)zone];
        }

        public bool NeedsLiveSoftwareTick()
        {
            if (SyncAll) return Global.Mode == RgbMode.CpuTemp;
            for (int i = 1; i <= 6; i++)
                if (Zones[i].Mode == RgbMode.CpuTemp) return true;
            return false;
        }
    }

    public sealed class RgbSwatch
    {
        public readonly string Name;
        public readonly RgbColor Color;
        public RgbSwatch(string name, byte r, byte g, byte b) { Name = name; Color = new RgbColor(r, g, b); }
    }

    public sealed class RgbModeMeta
    {
        public readonly RgbMode Mode;
        public readonly string Name;
        public readonly bool UsesColor;
        public readonly bool UsesSpeed;
        public readonly bool UsesDirection;
        public readonly string Desc;
        public RgbModeMeta(RgbMode m, string name, bool color, bool speed, bool dir, string desc)
        {
            Mode = m; Name = name; UsesColor = color; UsesSpeed = speed; UsesDirection = dir; Desc = desc;
        }
    }

    public sealed class RgbHardwareInventory
    {
        public bool HasAura;
        public string AuraName = "未检测到";
        public string AuraFirmware = "";
        public int AuraArgbCount;
        public int AuraBiosLed = -1; // BIOS LED lighting working state, see AsusBiosLed

        public bool HasDram;
        public string DramName = "未检测到";
        public int DramStickCount;
        public int DramTotalLeds;

        public bool HasGpu;
        public string GpuName = "未检测到";
        public byte GpuAddr;
        public bool GpuExternalSync;

        public int ConnectedDeviceCount
        {
            get { return (HasAura ? 1 : 0) + (HasDram ? 1 : 0) + (HasGpu ? 1 : 0); }
        }

        public string SummaryText()
        {
            var parts = new List<string>();
            if (HasAura) parts.Add("主板 Aura (" + AuraArgbCount + "路 ARGB)");
            if (HasDram) parts.Add("内存×" + DramStickCount + " (" + DramTotalLeds + "灯)");
            if (HasGpu) parts.Add(GpuName);
            return parts.Count > 0 ? string.Join(" · ", parts) : "预览模式（未连接实时灯效硬件）";
        }
    }

    public static class RgbCatalog
    {
        public static readonly RgbModeMeta[] Modes =
        {
            new RgbModeMeta(RgbMode.Static,        "常亮",     true,  false, false, "硬件固化单色常亮，软件退出后持续生效（0 后台占用）。"),
            new RgbModeMeta(RgbMode.Breathing,     "呼吸",     true,  true,  false, "硬件平滑明暗呼吸动画，软件退出后持续生效。"),
            new RgbModeMeta(RgbMode.Rainbow,       "彩虹流光", false, true,  true,  "多色光谱流动，主板/内存/显卡原生硬件渲染。"),
            new RgbModeMeta(RgbMode.SpectrumCycle, "色彩循环", false, true,  false, "全色域平滑渐变循环，优雅低饱和氛围感。"),
            new RgbModeMeta(RgbMode.Comet,         "彗星拖尾", true,  true,  true,  "单色彗星光束扫过灯带并渐隐拖尾。"),
            new RgbModeMeta(RgbMode.Starry,        "星夜闪烁", true,  true,  false, "星点微光随机闪烁效果，夜间低扰动。"),
            new RgbModeMeta(RgbMode.CpuTemp,       "随温变色", false, false, false, "联动本机 CPU 实时温度：低温青蓝 → 中温琥珀 → 高温红橙（托盘轻量化驱动）。"),
            new RgbModeMeta(RgbMode.Off,           "关闭灯效", false, false, false, "立即熄灭所选分区全部灯光，适合夜间沉浸模式。")
        };

        public static readonly RgbSwatch[] Swatches =
        {
            new RgbSwatch("冰川蓝", 98, 154, 255),
            new RgbSwatch("极光青", 56, 224, 196),
            new RgbSwatch("月光白", 224, 236, 255),
            new RgbSwatch("暖日白", 255, 214, 165),
            new RgbSwatch("赛博紫", 168, 118, 255),
            new RgbSwatch("樱花粉", 255, 110, 178),
            new RgbSwatch("琥珀金", 255, 180, 66),
            new RgbSwatch("熔岩红", 255, 64, 78)
        };

        public static RgbModeMeta GetMeta(RgbMode mode)
        {
            for (int i = 0; i < Modes.Length; i++)
                if (Modes[i].Mode == mode) return Modes[i];
            return Modes[0];
        }

        public static RgbColor ColorForCpuTemp(int tempC, int brightnessPct)
        {
            RgbColor cool = new RgbColor(56, 214, 255);  // <= 45 C: Ice Cyan
            RgbColor mid  = new RgbColor(255, 184, 48);  // 65 C: Warm Amber
            RgbColor hot  = new RgbColor(255, 42, 64);   // >= 85 C: Magma Red
            RgbColor baseCol;
            if (tempC <= 45) baseCol = cool;
            else if (tempC < 65) baseCol = RgbColor.Lerp(cool, mid, (tempC - 45.0) / 20.0);
            else if (tempC < 85) baseCol = RgbColor.Lerp(mid, hot, (tempC - 65.0) / 20.0);
            else baseCol = hot;
            return baseCol.Scale(brightnessPct);
        }

        public static RgbColor[] SamplePreviewStrip(RgbZoneProfile p, double timeSec, int cpuTempC, int count)
        {
            var res = new RgbColor[count];
            if (p == null || p.Mode == RgbMode.Off || p.Brightness <= 0)
                return res;

            double speedMul = 0.35 + (p.Speed / 100.0) * 1.9;
            double dir = p.ReverseDirection ? -1.0 : 1.0;

            for (int i = 0; i < count; i++)
            {
                double u = count <= 1 ? 0.0 : (double)i / (count - 1);
                switch (p.Mode)
                {
                    case RgbMode.Static:
                        res[i] = p.Color.Scale(p.Brightness);
                        break;
                    case RgbMode.Breathing:
                    {
                        double breath = 0.18 + 0.82 * (0.5 - 0.5 * Math.Cos(timeSec * speedMul * 2.1));
                        res[i] = p.Color.Scale((int)Math.Round(p.Brightness * breath));
                        break;
                    }
                    case RgbMode.Rainbow:
                    {
                        double hue = (u * 300.0 - timeSec * speedMul * 120.0 * dir) % 360.0;
                        res[i] = RgbColor.FromHsv(hue, 0.88, p.Brightness / 100.0);
                        break;
                    }
                    case RgbMode.SpectrumCycle:
                    {
                        double hue = (timeSec * speedMul * 48.0) % 360.0;
                        res[i] = RgbColor.FromHsv(hue, 0.82, p.Brightness / 100.0);
                        break;
                    }
                    case RgbMode.Comet:
                    {
                        double head = ((timeSec * speedMul * 0.7 * dir) % 1.0 + 1.0) % 1.0;
                        double dist = ((head - u) * dir + 1.0) % 1.0;
                        double tail = dist < 0.45 ? Math.Pow(1.0 - dist / 0.45, 2.2) : 0.04;
                        res[i] = p.Color.Scale((int)Math.Round(p.Brightness * tail));
                        break;
                    }
                    case RgbMode.Starry:
                    {
                        double phase = Math.Sin(timeSec * speedMul * (1.7 + (i % 5) * 0.45) + i * 2.31);
                        double k = phase > 0.2 ? 0.25 + 0.75 * ((phase - 0.2) / 0.8) : 0.12;
                        res[i] = p.Color.Scale((int)Math.Round(p.Brightness * k));
                        break;
                    }
                    case RgbMode.CpuTemp:
                        res[i] = ColorForCpuTemp(cpuTempC, p.Brightness);
                        break;
                }
            }
            return res;
        }
    }

    /// <summary>
    /// Coordinates all 3 local RGB hardware subsystems cleanly:
    /// 1) ASUS Aura USB HID (0B05:19AF, AULA3-AR32)
    /// 2) G.Skill Trident Z Royal ENE SMBus DRAM (via PawnIO SmbusI801.bin)
    /// 3) GALAX RTX 4080 SUPER NvAPI I2C V2 (port 1, 0x50)
    /// Startup Connect() is strictly read-only for LED colors/modes.
    /// </summary>
    public sealed class RgbHardwareCoordinator : IDisposable
    {
        AuraUsbDriver _aura;
        EneDramDriver _dram;
        GalaxGpuRgbDriver _gpu;

        sealed class AuraStrip
        {
            public int Channel;
            public RgbZoneProfile Profile;
            public int LedCount;
            public bool Animated;
        }

        readonly List<AuraStrip> _directStrips = new List<AuraStrip>();
        public bool HasDirectAura { get { return _directStrips.Count != 0; } }
        public bool HasTemperatureAura { get { return _directStrips.Exists(s => s.Profile.Mode == RgbMode.CpuTemp); } }
        public bool AnimateAura { get; private set; }
        public string AuraError { get; private set; }

        public RgbHardwareInventory Inventory { get; private set; }

        public RgbHardwareCoordinator()
        {
            Inventory = new RgbHardwareInventory();
        }

        internal RgbHardwareCoordinator(AuraUsbDriver aura, EneDramDriver dram = null, GalaxGpuRgbDriver gpu = null) : this()
        {
            _aura = aura;
            _dram = dram;
            _gpu = gpu;
            Inventory = BuildInventory(-1);
        }

        RgbHardwareInventory BuildInventory(int biosLed)
        {
            var inv = new RgbHardwareInventory { AuraBiosLed = biosLed };
            if (_aura != null)
            {
                inv.HasAura = true;
                inv.AuraName = _aura.DeviceName;
                inv.AuraFirmware = _aura.FirmwareVersion;
                int argb = 0;
                for (int i = 0; i < _aura.Channels.Count; i++)
                    if (_aura.Channels[i].IsAddressable) argb++;
                inv.AuraArgbCount = argb;
            }
            if (_dram != null)
            {
                inv.HasDram = true;
                inv.DramName = _dram.BusName;
                inv.DramStickCount = _dram.Sticks.Count;
                inv.DramTotalLeds = _dram.TotalLeds;
            }
            if (_gpu != null)
            {
                inv.HasGpu = true;
                inv.GpuName = _gpu.GpuName;
                inv.GpuAddr = _gpu.I2cAddress;
                inv.GpuExternalSync = _gpu.InitialExternalSync;
            }
            return inv;
        }

        public RgbHardwareInventory ConnectAll()
        {
            Dispose();

            // Probe all 3 independent hardware buses (USB HID, SMBus I801, NvAPI I2C) + BIOS UEFI var in parallel.
            AuraUsbDriver aura = null;
            EneDramDriver dram = null;
            GalaxGpuRgbDriver gpu = null;
            int biosLed = -1;

            Parallel.Invoke(
                () => { try { aura = AuraUsbDriver.TryConnect(); } catch { aura = null; } },
                () => { try { biosLed = AsusBiosLed.ReadWorkingState(); } catch { biosLed = -1; } },
                () => { try { dram = EneDramDriver.TryConnect(); } catch { dram = null; } },
                () => { try { gpu = GalaxGpuRgbDriver.TryConnect(); } catch { gpu = null; } }
            );

            _aura = aura;
            _dram = dram;
            _gpu = gpu;
            Inventory = BuildInventory(biosLed);
            return Inventory;
        }

        /// <summary>
        /// Probes only subsystems that have not connected yet (used during early boot in service mode).
        /// Returns true if any new device came online.
        /// </summary>
        public bool TryReconnectMissing()
        {
            bool wantAura = _aura == null;
            bool wantDram = _dram == null;
            bool wantGpu = _gpu == null;
            bool wantBios = Inventory.AuraBiosLed < 0;
            if (!wantAura && !wantDram && !wantGpu && !wantBios) return false;

            AuraUsbDriver newAura = null;
            EneDramDriver newDram = null;
            GalaxGpuRgbDriver newGpu = null;
            int biosLed = Inventory.AuraBiosLed;

            var tasks = new List<Action>();
            if (wantAura) tasks.Add(() => { try { newAura = AuraUsbDriver.TryConnect(); } catch { } });
            if (wantBios) tasks.Add(() => { try { biosLed = AsusBiosLed.ReadWorkingState(); } catch { } });
            if (wantDram) tasks.Add(() => { try { newDram = EneDramDriver.TryConnect(); } catch { } });
            if (wantGpu) tasks.Add(() => { try { newGpu = GalaxGpuRgbDriver.TryConnect(); } catch { } });
            Parallel.Invoke(tasks.ToArray());

            bool added = false;
            if (newAura != null) { _aura = newAura; added = true; }
            if (newDram != null) { _dram = newDram; added = true; }
            if (newGpu != null) { _gpu = newGpu; added = true; }
            if (added || biosLed != Inventory.AuraBiosLed)
                Inventory = BuildInventory(biosLed);
            return added;
        }

        public void RefreshBiosLedState()
        {
            int state = AsusBiosLed.ReadWorkingState();
            if (state >= 0) Inventory.AuraBiosLed = state;
        }

        static byte MapAuraMode(RgbMode m)
        {
            switch (m)
            {
                case RgbMode.Off:           return AuraUsbDriver.MODE_OFF;
                case RgbMode.Static:        return AuraUsbDriver.MODE_STATIC;
                case RgbMode.Breathing:     return AuraUsbDriver.MODE_BREATHING;
                case RgbMode.Rainbow:       return AuraUsbDriver.MODE_RAINBOW;
                case RgbMode.SpectrumCycle: return AuraUsbDriver.MODE_SPECTRUM_CYCLE;
                case RgbMode.Comet:         return AuraUsbDriver.MODE_CHASE_FADE;
                case RgbMode.Starry:        return AuraUsbDriver.MODE_RANDOM_FLICKER;
                default:                    return AuraUsbDriver.MODE_DIRECT;
            }
        }

        static byte MapEneMode(RgbMode m)
        {
            switch (m)
            {
                case RgbMode.Off:           return EneDramDriver.MODE_OFF;
                case RgbMode.Static:        return EneDramDriver.MODE_STATIC;
                case RgbMode.Breathing:     return EneDramDriver.MODE_BREATHING;
                case RgbMode.Rainbow:       return EneDramDriver.MODE_RAINBOW;
                case RgbMode.SpectrumCycle: return EneDramDriver.MODE_SPECTRUM_CYCLE;
                case RgbMode.Comet:         return EneDramDriver.MODE_CHASE_FADE;
                case RgbMode.Starry:        return EneDramDriver.MODE_RANDOM_FLICKER;
                default:                    return EneDramDriver.MODE_STATIC;
            }
        }

        static byte MapGalaxMode(RgbMode m)
        {
            switch (m)
            {
                case RgbMode.Off:           return GalaxGpuRgbDriver.MODE_OFF;
                case RgbMode.Static:        return GalaxGpuRgbDriver.MODE_STATIC;
                case RgbMode.Breathing:
                case RgbMode.Comet:
                case RgbMode.Starry:        return GalaxGpuRgbDriver.MODE_BREATHING;
                case RgbMode.Rainbow:
                case RgbMode.SpectrumCycle: return GalaxGpuRgbDriver.MODE_RAINBOW;
                default:                    return GalaxGpuRgbDriver.MODE_STATIC;
            }
        }

        static RgbZoneId AuraZone(AuraChannelInfo channel)
        {
            return channel.IsAddressable
                ? (RgbZoneId)((int)RgbZoneId.Argb1 + channel.DirectChannel)
                : RgbZoneId.Mainboard;
        }

        void StopAuraFrames()
        {
            AnimateAura = false;
            _directStrips.Clear();
        }

        void ApplyAura(RgbConfig cfg, int cpuTemp, bool save)
        {
            _aura.PrepareLighting();
            var channels = _aura.Channels;
            var modes = new byte[channels.Count];
            var colors = new RgbColor[channels.Count];
            var groups = new Dictionary<byte, byte>();
            foreach (var ch in channels)
            {
                var p = cfg.EffectiveFor(AuraZone(ch));
                byte mode = p.Brightness == 0 ? AuraUsbDriver.MODE_OFF : MapAuraMode(p.Mode);
                colors[ch.Index] = mode == AuraUsbDriver.MODE_OFF ? new RgbColor() : p.Color.Scale(p.Brightness);
                // An ARGB group can use separate color slots but only one effect.
                // Static + off can share a static mode with black for off.
                byte previous;
                if (groups.TryGetValue(ch.EffectChannel, out previous) && previous != mode)
                {
                    mode = previous <= AuraUsbDriver.MODE_STATIC && mode <= AuraUsbDriver.MODE_STATIC
                        ? AuraUsbDriver.MODE_STATIC : AuraUsbDriver.MODE_DIRECT;
                }
                groups[ch.EffectChannel] = mode;
            }

            foreach (var ch in channels)
            {
                var zone = AuraZone(ch);
                var p = cfg.EffectiveFor(zone);
                byte mode = groups[ch.EffectChannel];
                if (cfg.AuraDirect && mode != AuraUsbDriver.MODE_OFF) mode = AuraUsbDriver.MODE_DIRECT;
                modes[ch.Index] = mode;
                if (mode != AuraUsbDriver.MODE_DIRECT) continue;

                bool animated = p.Brightness > 0 && p.Mode != RgbMode.Off && p.Mode != RgbMode.Static && p.Mode != RgbMode.CpuTemp;
                AnimateAura |= animated;
                _directStrips.Add(new AuraStrip {
                    Channel = ch.Index, Profile = p.Clone(), Animated = animated,
                    LedCount = ch.IsAddressable ? Math.Max(1, Math.Min(120, cfg.Zones[(int)zone].ArgbLedCount)) : ch.EffectLedCount
                });
            }

            _aura.ApplyModes(modes, colors, save);
            foreach (var strip in _directStrips)
                SendStrip(strip, 0, cpuTemp);
        }

        void SendStrip(AuraStrip strip, double seconds, int cpuTemp)
        {
            var frame = RgbCatalog.SamplePreviewStrip(strip.Profile, seconds, cpuTemp, strip.LedCount);
            _aura.SetDirectColors(strip.Channel, frame);
        }

        public void TickAuraAnimation(double seconds)
        {
            try
            {
                foreach (var strip in _directStrips)
                    if (strip.Animated) SendStrip(strip, seconds, 0);
            }
            catch (IOException)
            {
                StopAuraFrames();
                throw;
            }
        }

        public string ApplyConfig(RgbConfig cfg, int currentCpuTempC, bool commitFlash, bool auraOnly = false)
        {
            // A disconnected Aura controller must not block the RAM and GPU.
            StopAuraFrames();
            AuraError = _aura == null ? "未连接主板 Aura" : null;

            string auraLabel = null, dramLabel = null, gpuLabel = null;
            Exception otherEx = null;

            Action runAura = () =>
            {
                if (_aura == null) return;
                try
                {
                    ApplyAura(cfg, currentCpuTempC, commitFlash);
                    auraLabel = HasDirectAura ? "主板 Aura（直控）" : "主板 Aura";
                }
                catch (IOException ex)
                {
                    StopAuraFrames();
                    AuraError = ex.Message;
                }
            };

            Action runDram = () =>
            {
                if (auraOnly || _dram == null) return;
                try
                {
                    var prof = cfg.EffectiveFor(RgbZoneId.Ram);
                    if (prof.Mode == RgbMode.CpuTemp)
                    {
                        _dram.SetDirectAll(RgbCatalog.ColorForCpuTemp(currentCpuTempC, prof.Brightness));
                    }
                    else
                    {
                        var scaled = prof.Color.Scale(prof.Brightness);
                        byte spd0to4 = (byte)Math.Max(0, Math.Min(4, (prof.Speed * 4 + 50) / 100));
                        _dram.SetHardwareModeAll(MapEneMode(prof.Mode), spd0to4, prof.ReverseDirection, scaled.R, scaled.G, scaled.B, commitFlash);
                    }
                    dramLabel = "皇家戟×" + _dram.Sticks.Count;
                }
                catch (Exception ex) { otherEx = ex; }
            };

            Action runGpu = () =>
            {
                if (auraOnly || _gpu == null) return;
                try
                {
                    var prof = cfg.EffectiveFor(RgbZoneId.Gpu);
                    // When SyncAll is ON, drive GPU directly via I2C unless user explicitly enabled external 5V sync cable in GPU zone.
                    bool extSync = !cfg.SyncAll && cfg.Zones[(int)RgbZoneId.Gpu].GpuExternalSync;
                    if (extSync && prof.Mode != RgbMode.Off)
                    {
                        _gpu.Apply(GalaxGpuRgbDriver.MODE_STATIC, true, 0, 0, 0, prof.Brightness, prof.Speed, true);
                    }
                    else if (prof.Mode == RgbMode.CpuTemp)
                    {
                        var col = RgbCatalog.ColorForCpuTemp(currentCpuTempC, 100);
                        _gpu.SetDirectColor(col.R, col.G, col.B, prof.Brightness);
                    }
                    else
                    {
                        _gpu.Apply(MapGalaxMode(prof.Mode), false, prof.Color.R, prof.Color.G, prof.Color.B, prof.Brightness, prof.Speed, true);
                    }
                    gpuLabel = _gpu.GpuName;
                }
                catch (Exception ex) { otherEx = ex; }
            };

            // Dispatch Aura USB, ENE SMBus, and GALAX NvAPI I2C in parallel (3 independent buses!).
            int activeCount = (_aura != null ? 1 : 0) + (!auraOnly && _dram != null ? 1 : 0) + (!auraOnly && _gpu != null ? 1 : 0);
            if (activeCount > 1)
                Parallel.Invoke(runAura, runDram, runGpu);
            else
            {
                runAura();
                runDram();
                runGpu();
            }

            if (otherEx != null) throw otherEx;

            var applied = new List<string>(3);
            if (auraLabel != null) applied.Add(auraLabel);
            if (dramLabel != null) applied.Add(dramLabel);
            if (gpuLabel != null) applied.Add(gpuLabel);
            return applied.Count > 0 ? string.Join(" + ", applied) : "无";
        }

        public void TickCpuTempLive(RgbConfig cfg, int cpuTempC)
        {
            try
            {
                foreach (var strip in _directStrips)
                    if (strip.Profile.Mode == RgbMode.CpuTemp) SendStrip(strip, 0, cpuTempC);
            }
            catch (IOException ex)
            {
                StopAuraFrames();
                AuraError = ex.Message;
            }

            // A motherboard-only toggle can precede the first global apply.
            if (cfg == null) return;
            if (_dram != null)
            {
                var prof = cfg.EffectiveFor(RgbZoneId.Ram);
                if (prof.Mode == RgbMode.CpuTemp)
                    _dram.SetDirectAll(RgbCatalog.ColorForCpuTemp(cpuTempC, prof.Brightness));
            }

            if (_gpu != null)
            {
                var prof = cfg.EffectiveFor(RgbZoneId.Gpu);
                bool extSync = cfg.Zones[(int)RgbZoneId.Gpu].GpuExternalSync;
                if (!extSync && prof.Mode == RgbMode.CpuTemp)
                {
                    var col = RgbCatalog.ColorForCpuTemp(cpuTempC, 100);
                    _gpu.SetDirectColor(col.R, col.G, col.B, prof.Brightness);
                }
            }
        }

        public void Dispose()
        {
            StopAuraFrames();
            if (_aura != null) { _aura.Dispose(); _aura = null; }
            if (_dram != null) { _dram.Dispose(); _dram = null; }
            if (_gpu != null) { _gpu.Dispose(); _gpu = null; }
        }
    }
}
