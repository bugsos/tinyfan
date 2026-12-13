using System;
using System.Collections.Generic;
using System.Text;

namespace TinyFan
{
    public sealed class LiveTelemetry
    {
        public ushort[] FanRpms = new ushort[7];
        public byte[] FanDuties = new byte[7];
        public int?[] TempsC = new int?[6];
        public ushort ChipId;
        public DateTime At = DateTime.UtcNow;
    }

    public sealed class FanHardwareSnapshot
    {
        public int FanId;
        public HwCurvePoint[] PwmCurve = new HwCurvePoint[4];
        public HwCurvePoint[] DcCurve = new HwCurvePoint[4];
        public bool EqEnabled;
        public bool IsPwmMode;
        public byte StepUpTime;
        public byte StepDownTime;
        public byte StepUpUnit;
        public byte StepDownUnit;
        public byte T1DelayTime;
        public int[] TempSources = new[] { 0 };
        public byte CurrentDuty;
    }

    /// <summary>
    /// Complete Nuvoton NCT6798D/NCT6796DEx fan controller driver implementing exact register sequences
    /// verified against AsusFanControlService.exe (EQ Dual-Mode + 10Hz Smooth Step Control).
    /// </summary>
    public sealed class NuvotonDriver : IDisposable
    {
        readonly IHardwareAccess _hw;

        public NuvotonDriver(IHardwareAccess hw)
        {
            _hw = hw;
        }

        public string BackendName { get { return _hw.BackendName; } }
        public ushort ChipId { get { return _hw.DetectedChipId; } }

        public ushort ReadChipId()
        {
            byte hi = _hw.ReadSio(0x00, 0x20);
            byte lo = _hw.ReadSio(0x00, 0x21);
            return (ushort)((hi << 8) | lo);
        }

        public void ConfigSioGpio(byte pin, bool isInput, bool levelHigh)
        {
            SioGpioGroup grp;
            byte mask;
            if (!BoardZ690A.DecodeSioGpioPin(pin, out grp, out mask))
                throw new ArgumentException("无效 SIO GPIO 引脚: " + pin);

            var vals = _hw.BurstReadSio(new[]
            {
                new SioRegPair(0x0F, grp.PushPullRegLdn0F),
                new SioRegPair(grp.Ldn, 0x30),
                new SioRegPair(grp.Ldn, grp.DirReg),
                new SioRegPair(grp.Ldn, grp.DataReg),
            });

            byte newPp = (byte)(vals[0] & ~mask);
            if (newPp != vals[0]) _hw.WriteSio(0x0F, grp.PushPullRegLdn0F, newPp);

            byte newEn = (byte)(vals[1] | grp.EnableMaskReg30);
            if (newEn != vals[1]) _hw.WriteSio(grp.Ldn, 0x30, newEn);

            byte newDir = isInput ? (byte)(vals[2] | mask) : (byte)(vals[2] & ~mask);
            if (newDir != vals[2]) _hw.WriteSio(grp.Ldn, grp.DirReg, newDir);

            if (!isInput)
            {
                byte newDat = levelHigh ? (byte)(vals[3] | mask) : (byte)(vals[3] & ~mask);
                if (newDat != vals[3]) _hw.WriteSio(grp.Ldn, grp.DataReg, newDat);
            }
        }

        public bool ReadSioGpioLevel(byte pin)
        {
            SioGpioGroup grp;
            byte mask;
            if (!BoardZ690A.DecodeSioGpioPin(pin, out grp, out mask)) return true;
            return (_hw.ReadSio(grp.Ldn, grp.DataReg) & mask) != 0;
        }

        void SetBitSio(byte ldn, byte reg, byte mask)
        {
            byte v = _hw.ReadSio(ldn, reg);
            byte nv = (byte)(v | mask);
            if (nv != v) _hw.WriteSio(ldn, reg, nv);
        }

        void ClearBitSio(byte ldn, byte reg, byte mask)
        {
            byte v = _hw.ReadSio(ldn, reg);
            byte nv = (byte)(v & ~mask);
            if (nv != v) _hw.WriteSio(ldn, reg, nv);
        }

        /// <summary>
        /// Pack `(stepUpUnit, stepDownUnit)` into NCT6798D `Reg 0x66` (`DUTY PER STEP`).
        /// Any `0` nibble maps to `0x0F` (15 = maximum step size) so `0x66` never holds `0x00` when `Reg 0x20` bit 0 is set.
        /// </summary>
        public static byte PackStepUnit(byte stepUpUnit, byte stepDownUnit)
        {
            int hi = (stepUpUnit & 0x0F) == 0 ? 0x0F : (stepUpUnit & 0x0F);
            int lo = (stepDownUnit & 0x0F) == 0 ? 0x0F : (stepDownUnit & 0x0F);
            return (byte)((hi << 4) | lo);
        }

        public static void UnpackStepUnit(byte raw, out byte stepUpUnit, out byte stepDownUnit)
        {
            int hi = (raw >> 4) & 0x0F;
            int lo = raw & 0x0F;
            stepUpUnit = hi == 0x0F ? (byte)0 : (byte)hi;
            stepDownUnit = lo == 0x0F ? (byte)0 : (byte)lo;
        }

        static readonly HwmRegPair[] TelemetryPairs = BuildTelemetryPairs();

        static HwmRegPair[] BuildTelemetryPairs()
        {
            // Group bank 0x00 before bank 0x04 so bank 0x04 is only selected once.
            var pairs = new HwmRegPair[28];
            int k = 0;
            for (int i = 0; i < 7; i++)
                pairs[k++] = new HwmRegPair(BoardZ690A.Fans[i].SioBank, 0x09); // 0..6
            pairs[7] = new HwmRegPair(0x00, 0x75); // 7: CPU Fan monitored temp (bank 0)
            k = 8;
            for (int i = 0; i < 7; i++)
            {
                pairs[k++] = new HwmRegPair(BoardZ690A.Fans[i].RpmBank, BoardZ690A.Fans[i].RpmHi); // 8..21 (all bank 4)
                pairs[k++] = new HwmRegPair(BoardZ690A.Fans[i].RpmBank, BoardZ690A.Fans[i].RpmLo);
            }
            pairs[22] = new HwmRegPair(0x04, 0xF4); // PECI_0_CAL (exact 0x1C CPU Fan sensor)
            pairs[23] = new HwmRegPair(0x04, 0x91); // CPUTIN
            pairs[24] = new HwmRegPair(0x04, 0x90); // SYSTIN (Motherboard)
            pairs[25] = new HwmRegPair(0x04, 0x00); // PCH_CHIP_CPU_MAX_TEMP
            pairs[26] = new HwmRegPair(0x04, 0x01); // PCH_CHIP_TEMP
            pairs[27] = new HwmRegPair(0x04, 0x96); // TSENSOR
            return pairs;
        }

        public LiveTelemetry ReadLiveTelemetry()
        {
            var t = new LiveTelemetry { ChipId = _hw.DetectedChipId, At = DateTime.UtcNow };
            byte[] vals = _hw.BurstReadHwm(TelemetryPairs);
            for (int i = 0; i < 7; i++)
            {
                t.FanDuties[i] = vals[i];
                int rpm = (vals[8 + i * 2] << 8) | vals[8 + i * 2 + 1];
                t.FanRpms[i] = (rpm == 0xFFFF || rpm >= 20000 || rpm < 20) ? (ushort)0 : (ushort)rpm;
            }

            int? msrPkg = _hw.ReadCpuPackageTempC();
            int? cpuFanT = DecodeTemp(vals[7]);
            int? peciCal = DecodeTemp(vals[22]);
            int? cputin = DecodeTemp(vals[23]);
            int? systin = DecodeTemp(vals[24]);
            int? pch = DecodeTemp(vals[25]) ?? DecodeTemp(vals[26]);
            int? tsensor = DecodeTemp(vals[27]);

            t.TempsC[0] = peciCal ?? cpuFanT ?? cputin ?? msrPkg;
            t.TempsC[1] = msrPkg ?? peciCal;
            t.TempsC[2] = systin;
            t.TempsC[3] = pch;
            t.TempsC[5] = tsensor;
            return t;
        }

        static readonly byte[] SnapshotOffsets =
        {
            0x00, 0x03, 0x04, 0x09,
            0x11, 0x12, 0x13, 0x14,
            0x17, 0x18, 0x19, 0x1A,
            0x1C, 0x1D, 0x1E, 0x1F,
            0x21, 0x22, 0x23, 0x24,
            0x27, 0x28, 0x29, 0x2A,
            0x20, 0x66, 0x67
        };

        static FanHardwareSnapshot ParseFanSnapshot(FanHwDescriptor fan, byte[] v, int off, byte sioE1, bool modePinHigh)
        {
            bool eqPinMux = fan.EqSupported && ((sioE1 & fan.EqMask) != 0);
            bool eqEnabled = fan.EqSupported && eqPinMux && ((v[off + 12] & 0x80) != 0);
            bool isPwmMode = eqEnabled || !fan.ModePin.HasValue || modePinHigh;

            var pwm = new HwCurvePoint[4];
            var dc = new HwCurvePoint[4];
            if (eqEnabled)
            {
                for (int i = 0; i < 4; i++)
                {
                    dc[i] = new HwCurvePoint(v[off + 16 + i], v[off + 20 + i]);
                    pwm[i] = new HwCurvePoint(v[off + 4 + i], v[off + 8 + i]);
                }
            }
            else
            {
                for (int i = 0; i < 4; i++)
                {
                    pwm[i] = new HwCurvePoint(v[off + 16 + i], v[off + 20 + i]);
                    dc[i] = new HwCurvePoint(40, 255);
                }
            }

            bool smoothOn = (v[off + 24] & 0x01) != 0;
            byte suTime = 0, sdTime = 0, suUnit = 0, sdUnit = 0;
            if (smoothOn)
            {
                byte u, d;
                UnpackStepUnit(v[off + 25], out u, out d);
                suTime = v[off + 1];
                sdTime = v[off + 2];
                suUnit = suTime == 0 ? (byte)0 : u;
                sdUnit = sdTime == 0 ? (byte)0 : d;
            }

            var sources = new List<int> { BoardZ690A.TempSensorFromHwmSource(v[off + 0]) };
            if (fan.MultiSourceSupported && (v[off + 15] & 0x01) != 0)
            {
                int s1 = BoardZ690A.TempSensorFromHwmSource(v[off + 13]);
                int s2 = BoardZ690A.TempSensorFromHwmSource(v[off + 14]);
                if (!sources.Contains(s1)) sources.Add(s1);
                if (!sources.Contains(s2)) sources.Add(s2);
            }

            return new FanHardwareSnapshot
            {
                FanId = fan.Id,
                PwmCurve = pwm,
                DcCurve = dc,
                EqEnabled = eqEnabled,
                IsPwmMode = isPwmMode,
                StepUpTime = suTime,
                StepDownTime = sdTime,
                StepUpUnit = suUnit,
                StepDownUnit = sdUnit,
                T1DelayTime = v[off + 26],
                TempSources = sources.ToArray(),
                CurrentDuty = v[off + 3]
            };
        }

        public FanHardwareSnapshot ReadFanSnapshot(FanHwDescriptor fan)
        {
            int n = SnapshotOffsets.Length;
            var regs = new HwmRegPair[n];
            for (int i = 0; i < n; i++) regs[i] = new HwmRegPair(fan.SioBank, SnapshotOffsets[i]);
            byte[] v = _hw.BurstReadHwm(regs);

            byte sioE1 = fan.EqSupported ? _hw.ReadSio(0x0D, 0xE1) : (byte)0;
            bool modeHigh = !fan.ModePin.HasValue || ReadSioGpioLevel(fan.ModePin.Value);
            return ParseFanSnapshot(fan, v, 0, sioE1, modeHigh);
        }

        /// <summary>
        /// Reads all 7 fans in a single HWM unlock burst + a single SIO unlock burst (~7x fewer mutex/SIO cycles).
        /// </summary>
        public List<FanHardwareSnapshot> ReadAllFanSnapshots()
        {
            var fans = BoardZ690A.Fans;
            int perFan = SnapshotOffsets.Length;
            var hwmPairs = new HwmRegPair[fans.Length * perFan];
            for (int f = 0; f < fans.Length; f++)
            {
                byte bank = fans[f].SioBank;
                int baseOff = f * perFan;
                for (int i = 0; i < perFan; i++)
                    hwmPairs[baseOff + i] = new HwmRegPair(bank, SnapshotOffsets[i]);
            }
            byte[] allHwm = _hw.BurstReadHwm(hwmPairs);

            // Batch SIO reads: index 0 = LDN 0x0D:0xE1, followed by each fan's unique ModePin GPIO DataReg.
            var sioPairs = new List<SioRegPair> { new SioRegPair(0x0D, 0xE1) };
            var modeSioIdx = new int[fans.Length];
            var modeMask = new byte[fans.Length];
            for (int f = 0; f < fans.Length; f++)
            {
                modeSioIdx[f] = -1;
                if (!fans[f].ModePin.HasValue) continue;
                SioGpioGroup grp;
                byte mask;
                if (!BoardZ690A.DecodeSioGpioPin(fans[f].ModePin.Value, out grp, out mask)) continue;
                modeMask[f] = mask;
                int found = -1;
                for (int j = 1; j < sioPairs.Count; j++)
                    if (sioPairs[j].Ldn == grp.Ldn && sioPairs[j].Index == grp.DataReg) { found = j; break; }
                if (found < 0) { found = sioPairs.Count; sioPairs.Add(new SioRegPair(grp.Ldn, grp.DataReg)); }
                modeSioIdx[f] = found;
            }
            byte[] allSio = _hw.BurstReadSio(sioPairs.ToArray());
            byte sioE1 = allSio[0];

            var result = new List<FanHardwareSnapshot>(fans.Length);
            for (int f = 0; f < fans.Length; f++)
            {
                bool modeHigh = modeSioIdx[f] < 0 || ((allSio[modeSioIdx[f]] & modeMask[f]) != 0);
                result.Add(ParseFanSnapshot(fans[f], allHwm, f * perFan, sioE1, modeHigh));
            }
            return result;
        }

        static int? DecodeTemp(byte raw)
        {
            if (raw == 0x00 || raw == 0xFF || raw == 0x80 || raw == 0x7F) return null;
            int c = (sbyte)raw;
            return (c >= 1 && c <= 125) ? (int?)c : null;
        }

        public void ApplyTempSources(FanHwDescriptor fan, int[] sources)
        {
            byte b = fan.SioBank;
            Func<int, byte> mapSrc = idx =>
            {
                var desc = (idx >= 0 && idx < BoardZ690A.TempSensors.Length)
                    ? BoardZ690A.TempSensors[idx]
                    : BoardZ690A.TempSensors[0];
                return fan.IsPump ? desc.AioHwmSource : desc.HwmSource;
            };

            if (!fan.MultiSourceSupported || sources == null || sources.Length <= 1)
            {
                byte src0 = mapSrc(sources != null && sources.Length > 0 ? sources[0] : 0);
                byte r1f = _hw.ReadHwm(b, 0x1F);
                if ((r1f & 0x01) != 0) _hw.WriteHwm(b, 0x1F, (byte)(r1f & ~0x01));
                byte r00 = _hw.ReadHwm(b, 0x00);
                if ((r00 & 0x1F) != (src0 & 0x1F))
                    _hw.WriteHwm(b, 0x00, (byte)((r00 & 0xE0) | (src0 & 0x1F)));
            }
            else
            {
                byte src0 = mapSrc(sources[0]);
                byte src1 = mapSrc(sources[1]);
                byte src2 = mapSrc(sources.Length > 2 ? sources[2] : sources[1]);
                byte r00 = _hw.ReadHwm(b, 0x00);
                byte r1d = _hw.ReadHwm(b, 0x1D);
                byte r1e = _hw.ReadHwm(b, 0x1E);
                byte r1f = _hw.ReadHwm(b, 0x1F);
                _hw.BurstWriteHwm(new[]
                {
                    new HwmRegTriple(b, 0x00, (byte)((r00 & 0xE0) | (src0 & 0x1F))),
                    new HwmRegTriple(b, 0x1D, (byte)((r1d & 0xE0) | (src1 & 0x1F))),
                    new HwmRegTriple(b, 0x1E, (byte)((r1e & 0xE0) | (src2 & 0x1F))),
                    new HwmRegTriple(b, 0x1F, (byte)(r1f | 0x01)),
                });
            }
        }

        public void ApplySmoothTiming(
            FanHwDescriptor fan, byte stepUpTime, byte stepDownTime,
            byte stepUpUnit, byte stepDownUnit, byte t1DelayTime)
        {
            byte b = fan.SioBank;
            bool enableSmooth = stepUpTime > 0 || stepDownTime > 0 || t1DelayTime > 0;
            byte effUp = stepUpTime == 0 ? (byte)0 : stepUpUnit;
            byte effDn = stepDownTime == 0 ? (byte)0 : stepDownUnit;
            byte packedUnit = PackStepUnit(effUp, effDn);
            byte r20 = _hw.ReadHwm(b, 0x20);
            byte reg20 = enableSmooth ? (byte)(r20 | 0x01) : (byte)(r20 & ~0x01);

            _hw.BurstWriteHwm(new[]
            {
                new HwmRegTriple(b, 0x03, stepUpTime),
                new HwmRegTriple(b, 0x04, stepDownTime),
                new HwmRegTriple(b, 0x66, packedUnit),
                new HwmRegTriple(b, 0x67, t1DelayTime),
                new HwmRegTriple(b, 0x20, reg20),
            });
        }

        public void ApplyFanPlan(FanHwDescriptor fan, FanHardwarePlan plan)
        {
            byte b = fan.SioBank;

            // Single burst read of all control registers needed for temp sources, smooth timing, and DualMode.
            byte[] cur = _hw.BurstReadHwm(new[]
            {
                new HwmRegPair(b, 0x00), // 0
                new HwmRegPair(b, 0x02), // 1
                new HwmRegPair(b, 0x1C), // 2
                new HwmRegPair(b, 0x1D), // 3
                new HwmRegPair(b, 0x1E), // 4
                new HwmRegPair(b, 0x1F), // 5
                new HwmRegPair(b, 0x20), // 6
            });
            byte r00 = cur[0], r02 = cur[1], r1c = cur[2], r1d = cur[3], r1e = cur[4], r1f = cur[5], r20 = cur[6];

            // Pre-SIO batch: temp sources + smooth timing + temporarily clear DualMode bit 0x80 if set.
            var pre = new List<HwmRegTriple>(12);
            Func<int, byte> mapSrc = idx =>
            {
                var desc = (idx >= 0 && idx < BoardZ690A.TempSensors.Length)
                    ? BoardZ690A.TempSensors[idx]
                    : BoardZ690A.TempSensors[0];
                return fan.IsPump ? desc.AioHwmSource : desc.HwmSource;
            };

            var sources = plan.TempSources;
            if (!fan.MultiSourceSupported || sources == null || sources.Length <= 1)
            {
                byte src0 = mapSrc(sources != null && sources.Length > 0 ? sources[0] : 0);
                if ((r1f & 0x01) != 0) pre.Add(new HwmRegTriple(b, 0x1F, (byte)(r1f & ~0x01)));
                if ((r00 & 0x1F) != (src0 & 0x1F))
                    pre.Add(new HwmRegTriple(b, 0x00, (byte)((r00 & 0xE0) | (src0 & 0x1F))));
            }
            else
            {
                byte src0 = mapSrc(sources[0]);
                byte src1 = mapSrc(sources[1]);
                byte src2 = mapSrc(sources.Length > 2 ? sources[2] : sources[1]);
                pre.Add(new HwmRegTriple(b, 0x00, (byte)((r00 & 0xE0) | (src0 & 0x1F))));
                pre.Add(new HwmRegTriple(b, 0x1D, (byte)((r1d & 0xE0) | (src1 & 0x1F))));
                pre.Add(new HwmRegTriple(b, 0x1E, (byte)((r1e & 0xE0) | (src2 & 0x1F))));
                pre.Add(new HwmRegTriple(b, 0x1F, (byte)(r1f | 0x01)));
            }

            bool enableSmooth = plan.StepUpTime > 0 || plan.StepDownTime > 0 || plan.T1DelayTime > 0;
            byte effUp = plan.StepUpTime == 0 ? (byte)0 : plan.StepUpUnit;
            byte effDn = plan.StepDownTime == 0 ? (byte)0 : plan.StepDownUnit;
            byte packedUnit = PackStepUnit(effUp, effDn);
            byte reg20 = enableSmooth ? (byte)(r20 | 0x01) : (byte)(r20 & ~0x01);
            pre.Add(new HwmRegTriple(b, 0x03, plan.StepUpTime));
            pre.Add(new HwmRegTriple(b, 0x04, plan.StepDownTime));
            pre.Add(new HwmRegTriple(b, 0x66, packedUnit));
            pre.Add(new HwmRegTriple(b, 0x67, plan.T1DelayTime));
            pre.Add(new HwmRegTriple(b, 0x20, reg20));

            if ((r1c & 0x80) != 0)
            {
                r1c = (byte)(r1c & 0x7F);
                pre.Add(new HwmRegTriple(b, 0x1C, r1c));
            }
            _hw.BurstWriteHwm(pre.ToArray());

            if (plan.EqEnabled && fan.EqSupported)
            {
                if (fan.ModePin.HasValue)
                    ConfigSioGpio(fan.ModePin.Value, false, true);
                if (fan.DualModePin.HasValue)
                    ConfigSioGpio(fan.DualModePin.Value, true, false);

                SetBitSio(0x0D, 0xE1, fan.EqMask);
                if (fan.Cha3ClearReg2cBit3)
                    ClearBitSio(0x0D, 0x2C, 0x08);

                _hw.BurstWriteHwm(new[]
                {
                    new HwmRegTriple(b, 0x02, (byte)((r02 & 0x0F) | 0x40)),
                    new HwmRegTriple(b, 0x21, plan.DcCurve[0].Temp),
                    new HwmRegTriple(b, 0x22, plan.DcCurve[1].Temp),
                    new HwmRegTriple(b, 0x23, plan.DcCurve[2].Temp),
                    new HwmRegTriple(b, 0x24, plan.DcCurve[3].Temp),
                    new HwmRegTriple(b, 0x27, plan.DcCurve[0].Duty),
                    new HwmRegTriple(b, 0x28, plan.DcCurve[1].Duty),
                    new HwmRegTriple(b, 0x29, plan.DcCurve[2].Duty),
                    new HwmRegTriple(b, 0x2A, plan.DcCurve[3].Duty),
                    new HwmRegTriple(b, 0x11, plan.PwmCurve[0].Temp),
                    new HwmRegTriple(b, 0x12, plan.PwmCurve[1].Temp),
                    new HwmRegTriple(b, 0x13, plan.PwmCurve[2].Temp),
                    new HwmRegTriple(b, 0x14, plan.PwmCurve[3].Temp),
                    new HwmRegTriple(b, 0x17, plan.PwmCurve[0].Duty),
                    new HwmRegTriple(b, 0x18, plan.PwmCurve[1].Duty),
                    new HwmRegTriple(b, 0x19, plan.PwmCurve[2].Duty),
                    new HwmRegTriple(b, 0x1A, plan.PwmCurve[3].Duty),
                    new HwmRegTriple(b, 0x1B, plan.PwmCurve[0].Temp),
                    new HwmRegTriple(b, 0x1C, (byte)((r1c & 0xFA) | 0x82)),
                });
            }
            else
            {
                if (fan.EqSupported)
                {
                    ClearBitSio(0x0D, 0xE1, fan.EqMask);
                    if (fan.Cha3ClearReg2cBit3)
                        ClearBitSio(0x0D, 0x2C, 0x08);
                }
                if (fan.ModePin.HasValue)
                    ConfigSioGpio(fan.ModePin.Value, false, plan.IsPwmMode);
                if (fan.DualModePin.HasValue)
                    ConfigSioGpio(fan.DualModePin.Value, plan.IsPwmMode, false);

                _hw.BurstWriteHwm(new[]
                {
                    new HwmRegTriple(b, 0x02, (byte)((r02 & 0x0F) | 0x40)),
                    new HwmRegTriple(b, 0x21, plan.PwmCurve[0].Temp),
                    new HwmRegTriple(b, 0x22, plan.PwmCurve[1].Temp),
                    new HwmRegTriple(b, 0x23, plan.PwmCurve[2].Temp),
                    new HwmRegTriple(b, 0x24, plan.PwmCurve[3].Temp),
                    new HwmRegTriple(b, 0x27, plan.PwmCurve[0].Duty),
                    new HwmRegTriple(b, 0x28, plan.PwmCurve[1].Duty),
                    new HwmRegTriple(b, 0x29, plan.PwmCurve[2].Duty),
                    new HwmRegTriple(b, 0x2A, plan.PwmCurve[3].Duty),
                });
            }
        }

        public string DumpDiagnostics()
        {
            var sb = new StringBuilder();
            ushort cid = ReadChipId();
            byte e1 = _hw.ReadSio(0x0D, 0xE1);
            byte r2c = _hw.ReadSio(0x0D, 0x2C);
            sb.AppendFormat("Backend: {0} | ChipID: 0x{1:X4} | LDN 0x0D:0xE1=0x{2:X2} 0x2C=0x{3:X2}\r\n", BackendName, cid, e1, r2c);
            var tel = ReadLiveTelemetry();
            sb.AppendFormat("CPU Temp: {0} | Pkg: {1} | MB: {2} | PCH: {3}\r\n",
                tel.TempsC[0], tel.TempsC[1], tel.TempsC[2], tel.TempsC[3]);
            foreach (var fan in BoardZ690A.Fans)
            {
                byte b = fan.SioBank;
                var regs = new[]
                {
                    new HwmRegPair(b, 0x00), new HwmRegPair(b, 0x02), new HwmRegPair(b, 0x03), new HwmRegPair(b, 0x04),
                    new HwmRegPair(b, 0x09), new HwmRegPair(b, 0x20), new HwmRegPair(b, 0x66), new HwmRegPair(b, 0x1B),
                    new HwmRegPair(b, 0x1C),
                };
                var v = _hw.BurstReadHwm(regs);
                sb.AppendFormat("[{0}] Bank 0x{1:X2} | RPM={2} | 00={3:X2} 02={4:X2} 03={5:X2} 04={6:X2} 09={7:X2} 20={8:X2} 66={9:X2} 1B={10} 1C={11:X2}\r\n",
                    fan.Name, b, tel.FanRpms[fan.Id], v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8]);
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            _hw.Dispose();
        }
    }
}
