using System;
using System.Collections.Generic;
using System.Linq;

namespace TinyFan
{
    public struct HwCurvePoint
    {
        public byte Temp;
        public byte Duty;
        public HwCurvePoint(byte temp, byte duty) { Temp = temp; Duty = duty; }
    }

    public struct UiCurvePoint
    {
        public byte TempC;
        public ushort Rpm;
        public UiCurvePoint(byte tempC, ushort rpm) { TempC = tempC; Rpm = rpm; }
    }

    public enum FanControlMode
    {
        Smart = 0,
        Fixed = 1
    }

    public sealed class FanHardwarePlan
    {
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
    }

    public sealed class FanCalibration
    {
        public bool Calibrated;
        public ushort[] DisplayRpmTable = new ushort[11];
        public ushort[] PwmRpmTable = new ushort[11];
        public ushort[] DcRpmTable = new ushort[11];
        public byte MaxDutyToKeepStill;
        public byte MinDutyToKeepRunning;
        public ushort RpmOfMaxDutyToKeepStill;
        public ushort RpmOfMinDutyToKeepRunning;
        public ushort RpmLimitation;
        public byte EffectiveDuty = 20;
        public bool HasPwm = true;
        public bool SupportsDualMode;

        public ushort MaxRpm()
        {
            return Math.Max(DisplayRpmTable[10], PwmRpmTable[10]);
        }

        public bool IsDualModeReady()
        {
            return Calibrated && SupportsDualMode && RpmLimitation > 0 && DcRpmTable[10] > 0;
        }

        public bool TryExtremeQuietBand(out ushort eqLow, out ushort eqHigh)
        {
            eqLow = 0; eqHigh = 0;
            if (!IsDualModeReady()) return false;
            double maxR = MaxRpm();
            if (maxR <= 0) return false;
            double hiDuty = Math.Floor(RpmLimitation * 255.0 / maxR);
            double loDuty = Math.Ceiling(RpmOfMaxDutyToKeepStill * 255.0 / maxR);
            ushort hi = (ushort)Math.Round(hiDuty * maxR / 255.0);
            ushort lo = (ushort)Math.Round(loDuty * maxR / 255.0);
            if (hi > lo) { eqLow = lo; eqHigh = hi; }
            else { eqLow = RpmOfMaxDutyToKeepStill; eqHigh = RpmLimitation; }
            return true;
        }

        public ushort GraphMaxRpm()
        {
            ushort mr = MaxRpm();
            if (mr == 0) return 2500;
            int step = (int)Math.Ceiling((mr / 10.0) / 10.0) * 10;
            return (ushort)(Math.Max(step, 50) * 10);
        }

        public FanCalibration Clone()
        {
            return new FanCalibration
            {
                Calibrated = Calibrated,
                DisplayRpmTable = (ushort[])DisplayRpmTable.Clone(),
                PwmRpmTable = (ushort[])PwmRpmTable.Clone(),
                DcRpmTable = (ushort[])DcRpmTable.Clone(),
                MaxDutyToKeepStill = MaxDutyToKeepStill,
                MinDutyToKeepRunning = MinDutyToKeepRunning,
                RpmOfMaxDutyToKeepStill = RpmOfMaxDutyToKeepStill,
                RpmOfMinDutyToKeepRunning = RpmOfMinDutyToKeepRunning,
                RpmLimitation = RpmLimitation,
                EffectiveDuty = EffectiveDuty,
                HasPwm = HasPwm,
                SupportsDualMode = SupportsDualMode
            };
        }

        /// <summary>Real Z690-A CPU Fan calibration measured on this machine.</summary>
        public static FanCalibration DefaultZ690ACpuFan()
        {
            return new FanCalibration
            {
                Calibrated = true,
                DisplayRpmTable = new ushort[] { 0, 0, 449, 673, 898, 1122, 1347, 1571, 1796, 2020, 2245 },
                PwmRpmTable = new ushort[] { 531, 531, 531, 798, 1071, 1332, 1523, 1764, 1965, 2109, 2245 },
                DcRpmTable = new ushort[] { 0, 0, 0, 0, 171, 228, 275, 352, 410, 473, 531 },
                MaxDutyToKeepStill = 15,
                MinDutyToKeepRunning = 8,
                RpmOfMaxDutyToKeepStill = 336,
                RpmOfMinDutyToKeepRunning = 188,
                RpmLimitation = 531,
                EffectiveDuty = 21,
                HasPwm = true,
                SupportsDualMode = true
            };
        }
    }

    public sealed class FanProfile
    {
        public int FanId;
        public bool Managed;
        public FanControlMode Mode = FanControlMode.Smart;
        public UiCurvePoint[] SmartPoints = new UiCurvePoint[4];
        public ushort FixedRpm = 1000;
        public byte FixedDutyPct = 50;
        public bool EqEnabled;
        public byte StepUpTime;
        public byte StepDownTime;
        public byte StepUpUnit;
        public byte StepDownUnit;
        public byte T1DelayTime;
        public int[] TempSources = new[] { 0 };
        public FanCalibration Calibration = new FanCalibration();

        public ushort MinAllowedRpm()
        {
            if (!Calibration.Calibrated) return 0;
            if (EqEnabled && Calibration.IsDualModeReady())
            {
                ushort lo, hi;
                if (Calibration.TryExtremeQuietBand(out lo, out hi)) return lo;
                return Calibration.RpmOfMaxDutyToKeepStill;
            }
            if (Calibration.RpmLimitation > 0) return Calibration.RpmLimitation;
            return Calibration.RpmOfMaxDutyToKeepStill;
        }

        public ushort MaxFanRpm()
        {
            ushort m = Calibration.MaxRpm();
            return m > 0 ? m : Calibration.GraphMaxRpm();
        }

        public FanProfile Clone()
        {
            return new FanProfile
            {
                FanId = FanId,
                Managed = Managed,
                Mode = Mode,
                SmartPoints = (UiCurvePoint[])SmartPoints.Clone(),
                FixedRpm = FixedRpm,
                FixedDutyPct = FixedDutyPct,
                EqEnabled = EqEnabled,
                StepUpTime = StepUpTime,
                StepDownTime = StepDownTime,
                StepUpUnit = StepUpUnit,
                StepDownUnit = StepDownUnit,
                T1DelayTime = T1DelayTime,
                TempSources = (int[])TempSources.Clone(),
                Calibration = Calibration.Clone()
            };
        }

        public bool SameSettingsAs(FanProfile o)
        {
            if (o == null || Mode != o.Mode || FixedRpm != o.FixedRpm || EqEnabled != o.EqEnabled
                || StepUpTime != o.StepUpTime || StepDownTime != o.StepDownTime
                || StepUpUnit != o.StepUpUnit || StepDownUnit != o.StepDownUnit)
                return false;
            for (int i = 0; i < 4; i++)
                if (SmartPoints[i].TempC != o.SmartPoints[i].TempC || SmartPoints[i].Rpm != o.SmartPoints[i].Rpm)
                    return false;
            return true;
        }

        public static FanProfile DefaultFor(FanHwDescriptor fan)
        {
            if (fan.Id == 0)
            {
                return new FanProfile
                {
                    FanId = 0,
                    Managed = true,
                    Mode = FanControlMode.Smart,
                    SmartPoints = new[]
                    {
                        new UiCurvePoint(49, 449),
                        new UiCurvePoint(69, 935),
                        new UiCurvePoint(89, 2245),
                        new UiCurvePoint(100, 2245)
                    },
                    FixedRpm = 1000,
                    FixedDutyPct = 45,
                    EqEnabled = true,
                    StepUpTime = 1,
                    StepDownTime = 1,
                    StepUpUnit = 2,
                    StepDownUnit = 2,
                    T1DelayTime = 0,
                    TempSources = new[] { 0 },
                    Calibration = FanCalibration.DefaultZ690ACpuFan()
                };
            }
            if (fan.IsPump)
            {
                return new FanProfile
                {
                    FanId = fan.Id,
                    Mode = FanControlMode.Fixed,
                    SmartPoints = new[]
                    {
                        new UiCurvePoint(30, 2500),
                        new UiCurvePoint(55, 2500),
                        new UiCurvePoint(75, 2500),
                        new UiCurvePoint(100, 2500)
                    },
                    FixedRpm = 2500,
                    FixedDutyPct = 100,
                    EqEnabled = false,
                    TempSources = new[] { 0 },
                    Calibration = new FanCalibration { HasPwm = true }
                };
            }
            return new FanProfile
            {
                FanId = fan.Id,
                Mode = FanControlMode.Smart,
                SmartPoints = new[]
                {
                    new UiCurvePoint(30, 800),
                    new UiCurvePoint(55, 1300),
                    new UiCurvePoint(75, 1900),
                    new UiCurvePoint(90, 2500)
                },
                FixedRpm = 1200,
                FixedDutyPct = 50,
                EqEnabled = false,
                TempSources = new[] { 0 },
                Calibration = new FanCalibration { HasPwm = true }
            };
        }
    }

    public sealed class SmoothPreset
    {
        public readonly byte Time;
        public readonly byte Unit;
        public readonly string Label;
        public readonly string ShortDur;
        public readonly string Desc;

        public SmoothPreset(byte time, byte unit, string label, string shortDur, string desc)
        {
            Time = time; Unit = unit; Label = label; ShortDur = shortDur; Desc = desc;
        }
    }

    public static class DualModeMath
    {
        /// <summary>
        /// Verified 10 Hz micro-stepped NCT6798D presets (`0 = 极流畅 12s` .. `6 = 立即 0s`).
        /// Larger `Unit` (Reg 0x66 UP_STEP/DOWN_STEP) = faster ramp; `Time = 1` = 0.1s PWM / 0.4s DC tick.
        /// </summary>
        public static readonly SmoothPreset[] SmoothPresets = new[]
        {
            new SmoothPreset(1, 2,  "极流畅", "12s",  "最平缓（每 0.1s 步进 2/255，全程约 12.8s，消除瞬时抽风）"),
            new SmoothPreset(1, 3,  "很流畅", "8s",   "柔和过渡（每 0.1s 步进 3/255，全程约 8.5s）"),
            new SmoothPreset(1, 4,  "较流畅", "6s",   "平缓响应（每 0.1s 步进 4/255，全程约 6.4s）"),
            new SmoothPreset(1, 6,  "均衡",   "4s",   "适中响应（每 0.1s 步进 6/255，全程约 4.3s）"),
            new SmoothPreset(1, 9,  "较快",   "2.5s", "快速平缓（每 0.1s 步进 9/255，全程约 2.8s）"),
            new SmoothPreset(1, 14, "迅速",   "1.8s", "轻微缓冲（每 0.1s 步进 14/255，全程约 1.8s）"),
            new SmoothPreset(0, 0,  "立即",   "0s",   "零延迟立即响应（关闭硬件步进限速）"),
        };

        public static double SmoothSlowness(byte time, byte unit)
        {
            if (time == 0) return 0.0;
            int u = unit & 0x0F;
            double effU = u == 0 ? 15.0 : u;
            return time / effU;
        }

        public static int SmoothToSliderIdx(byte time, byte unit)
        {
            if (time == 0) return SmoothPresets.Length - 1;
            double target = SmoothSlowness(time, unit);
            int best = 0;
            double bestDiff = double.MaxValue;
            for (int i = 0; i < SmoothPresets.Length; i++)
            {
                double d = Math.Abs(SmoothSlowness(SmoothPresets[i].Time, SmoothPresets[i].Unit) - target);
                if (d < bestDiff) { bestDiff = d; best = i; }
            }
            return best;
        }

        public static void NormalizeLegacySmooth(byte time, byte unit, out byte outTime, out byte outUnit)
        {
            if (time == 0) { outTime = 0; outUnit = 0; return; }
            if (SmoothSlowness(time, unit) > 1.0)
            {
                outTime = SmoothPresets[0].Time;
                outUnit = SmoothPresets[0].Unit;
                return;
            }
            var p = SmoothPresets[SmoothToSliderIdx(time, unit)];
            outTime = p.Time;
            outUnit = p.Unit;
        }

        public static byte RpmToDuty(ushort[] table, ushort targetRpm)
        {
            int countGt = 0;
            for (int i = 0; i < 11; i++)
                if (table[i] > targetRpm) countGt++;
            int idx = 10 - countGt;
            if (idx < 0) return 0;
            if (idx >= 10) return 255;
            double x1 = table[idx];
            double y1 = idx * 10.0;
            double x2 = table[idx + 1];
            double y2 = (idx + 1) * 10.0;
            double slope = Math.Abs(x2 - x1) < 1e-9 ? 0.0 : (y2 - y1) / (x2 - x1);
            double dutyPct = Math.Floor((targetRpm - x1) * slope + 0.5) + y1;
            dutyPct = Math.Max(0.0, Math.Min(100.0, dutyPct));
            double dutyByte = Math.Floor(dutyPct * 255.0 * 0.01 + 0.5);
            return (byte)Math.Max(0.0, Math.Min(255.0, dutyByte));
        }

        public static ushort DutyToRpm(ushort[] table, byte dutyByte)
        {
            int dutyPct = (int)Math.Max(0.0, Math.Min(100.0, Math.Floor(dutyByte * 100.0 / 255.0 + 0.5)));
            if (dutyPct >= 100) return table[10];
            int lowIdx = dutyPct / 10;
            int highIdx = Math.Min(lowIdx + 1, 10);
            double x1 = lowIdx * 10.0;
            double y1 = table[lowIdx];
            double x2 = highIdx * 10.0;
            double y2 = table[highIdx];
            double slope = Math.Abs(x2 - x1) < 1e-9 ? 0.0 : (y2 - y1) / (x2 - x1);
            double rpm = Math.Floor((dutyPct - x1) * slope + 0.5) + y1;
            return (ushort)Math.Max(0.0, rpm);
        }

        public static byte ComputeTransitionTemp(UiCurvePoint[] points, ushort rpmLimitation)
        {
            double lim = rpmLimitation;
            for (int i = 0; i < 3; i++)
            {
                double r1 = points[i].Rpm;
                double r2 = points[i + 1].Rpm;
                if (i == 0 && r1 >= lim && r2 >= lim)
                    return points[0].TempC;
                if (r1 <= lim && r2 >= lim)
                {
                    double t1 = points[i].TempC;
                    double t2 = points[i + 1].TempC;
                    double slope = Math.Abs(r2 - r1) < 1e-9 ? 0.0 : (t2 - t1) / (r2 - r1);
                    double intercept = Math.Round(t1 - r1 * slope, MidpointRounding.AwayFromZero);
                    double trans = Math.Round(lim * slope, MidpointRounding.AwayFromZero) + intercept;
                    double lo = Math.Min(points[i].TempC, points[i + 1].TempC);
                    double hi = Math.Max(points[i].TempC, points[i + 1].TempC);
                    trans = Math.Max(lo, Math.Min(hi, trans));
                    trans = Math.Max(10.0, Math.Min(100.0, trans));
                    return (byte)trans;
                }
            }
            if (points.All(p => p.Rpm < rpmLimitation)) return 100;
            return points[0].TempC;
        }

        public static FanHardwarePlan BuildHardwarePlan(FanHwDescriptor fan, FanProfile profile)
        {
            var calib = profile.Calibration;
            bool useEq = fan.EqSupported && profile.EqEnabled && calib.IsDualModeReady();
            byte effDuty = (byte)Math.Max(0, Math.Min(255, (calib.EffectiveDuty * 255) / 100));

            var pwm = new HwCurvePoint[4];
            var dc = new HwCurvePoint[4];
            bool eqActive;

            if (profile.Mode == FanControlMode.Fixed)
            {
                if (useEq && profile.FixedRpm < calib.RpmLimitation)
                {
                    byte dcDuty = RpmToDuty(calib.DcRpmTable, profile.FixedRpm);
                    byte[] ts = { 40, 60, 75, 85 };
                    for (int i = 0; i < 4; i++)
                    {
                        pwm[i] = new HwCurvePoint(ts[i], effDuty);
                        dc[i] = new HwCurvePoint(ts[i], dcDuty);
                    }
                    eqActive = true;
                }
                else
                {
                    byte duty = (calib.Calibrated && calib.PwmRpmTable[10] > 0)
                        ? RpmToDuty(calib.PwmRpmTable, profile.FixedRpm)
                        : (byte)Math.Max(0, Math.Min(255, (profile.FixedDutyPct * 255 + 50) / 100));
                    byte[] ts = { 40, 60, 75, 85 };
                    for (int i = 0; i < 4; i++)
                    {
                        pwm[i] = new HwCurvePoint(ts[i], duty);
                        dc[i] = new HwCurvePoint(40, 255);
                    }
                    eqActive = false;
                }
            }
            else
            {
                if (useEq)
                {
                    bool anyInEq = profile.SmartPoints.Any(p => p.Rpm < calib.RpmLimitation);
                    byte trans = ComputeTransitionTemp(profile.SmartPoints, calib.RpmLimitation);
                    for (int i = 0; i < 4; i++)
                    {
                        var pt = profile.SmartPoints[i];
                        if (pt.Rpm < calib.RpmLimitation)
                        {
                            pwm[i] = new HwCurvePoint(trans, effDuty);
                            dc[i] = new HwCurvePoint(pt.TempC, RpmToDuty(calib.DcRpmTable, pt.Rpm));
                        }
                        else
                        {
                            pwm[i] = new HwCurvePoint(pt.TempC, RpmToDuty(calib.PwmRpmTable, pt.Rpm));
                            dc[i] = new HwCurvePoint(trans, 255);
                        }
                    }
                    eqActive = anyInEq;
                }
                else
                {
                    int maxR = Math.Max(1, (int)calib.MaxRpm());
                    for (int i = 0; i < 4; i++)
                    {
                        var pt = profile.SmartPoints[i];
                        byte duty = (calib.Calibrated && calib.PwmRpmTable[10] > 0)
                            ? RpmToDuty(calib.PwmRpmTable, pt.Rpm)
                            : (byte)Math.Max(0, Math.Min(255, (pt.Rpm * 255) / maxR));
                        pwm[i] = new HwCurvePoint(pt.TempC, duty);
                        dc[i] = new HwCurvePoint(40, 255);
                    }
                    eqActive = false;
                }
            }

            bool isFixed = profile.Mode == FanControlMode.Fixed;
            return new FanHardwarePlan
            {
                PwmCurve = pwm,
                DcCurve = dc,
                EqEnabled = eqActive,
                IsPwmMode = calib.HasPwm || useEq,
                StepUpTime = isFixed ? (byte)0 : profile.StepUpTime,
                StepDownTime = isFixed ? (byte)0 : profile.StepDownTime,
                StepUpUnit = isFixed ? (byte)0 : profile.StepUpUnit,
                StepDownUnit = isFixed ? (byte)0 : profile.StepDownUnit,
                T1DelayTime = isFixed ? (byte)0 : profile.T1DelayTime,
                TempSources = (profile.TempSources == null || profile.TempSources.Length == 0)
                    ? new[] { 0 }
                    : (int[])profile.TempSources.Clone()
            };
        }

        public static void MergeHardwareCurvesToUi(
            HwCurvePoint[] pwmCurve, HwCurvePoint[] dcCurve, bool eqActive, FanCalibration calib,
            out UiCurvePoint[] uiPoints, out FanControlMode mode, out ushort fixedRpm)
        {
            uiPoints = new UiCurvePoint[4];
            int maxR = calib.MaxRpm() > 0 ? calib.MaxRpm() : 2500;
            bool dcValid = eqActive && calib.IsDualModeReady();

            for (int i = 0; i < 4; i++)
            {
                if (dcValid && dcCurve[i].Duty > 0 && dcCurve[i].Duty < 255)
                {
                    byte t = (byte)Math.Max(10, Math.Min(100, (int)dcCurve[i].Temp));
                    uiPoints[i] = new UiCurvePoint(t, DutyToRpm(calib.DcRpmTable, dcCurve[i].Duty));
                }
                else
                {
                    ushort rpm = (calib.Calibrated && calib.PwmRpmTable[10] > 0)
                        ? DutyToRpm(calib.PwmRpmTable, pwmCurve[i].Duty)
                        : (ushort)((pwmCurve[i].Duty * maxR + 127) / 255);
                    byte t = (byte)Math.Max(10, Math.Min(100, (int)pwmCurve[i].Temp));
                    uiPoints[i] = new UiCurvePoint(t, rpm);
                }
            }
            for (int i = 1; i < 4; i++)
                if (uiPoints[i].TempC < uiPoints[i - 1].TempC)
                    uiPoints[i].TempC = uiPoints[i - 1].TempC;

            bool flatPwm = pwmCurve.All(p => p.Duty == pwmCurve[0].Duty);
            bool flatDc = dcCurve.All(p => p.Duty == dcCurve[0].Duty);
            mode = (flatPwm && (!dcValid || flatDc)) ? FanControlMode.Fixed : FanControlMode.Smart;
            fixedRpm = uiPoints[0].Rpm;
        }

        /// <summary>
        /// Monotonic cascading node drag: smoothly pushes neighbor points instead of deadlocking.
        /// </summary>
        public static bool MoveSmartPoint(
            UiCurvePoint[] points, int idx, int targetTemp, int targetRpm, ushort minRpm, ushort maxRpm)
        {
            int minT = 10 + idx;
            int maxT = 100 - (3 - idx);
            byte ct = (byte)Math.Max(minT, Math.Min(maxT, targetTemp));
            ushort loR = Math.Min(minRpm, maxRpm);
            ushort hiR = Math.Max(minRpm, maxRpm);
            ushort cr = (ushort)Math.Max((int)loR, Math.Min((int)hiR, targetRpm));

            var before = (UiCurvePoint[])points.Clone();
            points[idx].TempC = ct;
            points[idx].Rpm = cr;

            for (int j = idx - 1; j >= 0; j--)
            {
                byte maxLeftT = (byte)Math.Max(10 + j, points[j + 1].TempC - 1);
                if (points[j].TempC > maxLeftT) points[j].TempC = maxLeftT;
                if (points[j].Rpm > points[j + 1].Rpm)
                    points[j].Rpm = Math.Max(loR, points[j + 1].Rpm);
            }
            for (int j = idx + 1; j < 4; j++)
            {
                byte minRightT = (byte)Math.Min(100 - (3 - j), points[j - 1].TempC + 1);
                if (points[j].TempC < minRightT) points[j].TempC = minRightT;
                if (points[j].Rpm < points[j - 1].Rpm)
                    points[j].Rpm = Math.Min(hiR, points[j - 1].Rpm);
            }

            for (int i = 0; i < 4; i++)
                if (points[i].TempC != before[i].TempC || points[i].Rpm != before[i].Rpm)
                    return true;
            return false;
        }

        public static ushort EvalCurveRpm(UiCurvePoint[] points, double tempC)
        {
            if (tempC <= points[0].TempC) return points[0].Rpm;
            for (int i = 0; i < 3; i++)
            {
                double t1 = points[i].TempC;
                double t2 = points[i + 1].TempC;
                if (tempC <= t2)
                {
                    double span = Math.Max(1.0, t2 - t1);
                    double frac = Math.Max(0.0, Math.Min(1.0, (tempC - t1) / span));
                    return (ushort)Math.Round(points[i].Rpm + frac * (points[i + 1].Rpm - points[i].Rpm));
                }
            }
            return points[3].Rpm;
        }

        /// <summary>Apply one of the 4 quick style presets: 0=原机, 1=安静, 2=标准, 3=加速.</summary>
        public static void ApplyStylePreset(FanProfile prof, FanHwDescriptor fan, int styleIndex)
        {
            prof.Mode = FanControlMode.Smart;
            if (fan.Id == 0 && prof.Calibration.IsDualModeReady())
            {
                ushort maxR = prof.MaxFanRpm();
                switch (styleIndex)
                {
                    case 0: // 原机（匹配用户原机 EQ 静音设定）
                        prof.EqEnabled = true;
                        prof.SmartPoints = new[] {
                            new UiCurvePoint(49, 449), new UiCurvePoint(69, 935),
                            new UiCurvePoint(89, maxR), new UiCurvePoint(100, maxR)
                        };
                        prof.StepUpTime = 1; prof.StepUpUnit = 2;
                        prof.StepDownTime = 1; prof.StepDownUnit = 2;
                        break;
                    case 1: // 安静
                        prof.EqEnabled = true;
                        prof.SmartPoints = new[] {
                            new UiCurvePoint(50, 390), new UiCurvePoint(72, 950),
                            new UiCurvePoint(85, maxR), new UiCurvePoint(100, maxR)
                        };
                        prof.StepUpTime = 1; prof.StepUpUnit = 2;
                        prof.StepDownTime = 1; prof.StepDownUnit = 2;
                        break;
                    case 2: // 标准
                        prof.EqEnabled = true;
                        prof.SmartPoints = new[] {
                            new UiCurvePoint(42, 440), new UiCurvePoint(62, 1180),
                            new UiCurvePoint(78, maxR), new UiCurvePoint(100, maxR)
                        };
                        prof.StepUpTime = 1; prof.StepUpUnit = 4;
                        prof.StepDownTime = 1; prof.StepDownUnit = 3;
                        break;
                    default: // 加速
                        prof.EqEnabled = false;
                        ushort lim = Math.Max((ushort)531, prof.Calibration.RpmLimitation);
                        prof.SmartPoints = new[] {
                            new UiCurvePoint(30, lim), new UiCurvePoint(52, 1380),
                            new UiCurvePoint(72, maxR), new UiCurvePoint(100, maxR)
                        };
                        prof.StepUpTime = 1; prof.StepUpUnit = 9;
                        prof.StepDownTime = 1; prof.StepDownUnit = 4;
                        break;
                }
            }
            else
            {
                ushort maxR = prof.MaxFanRpm();
                ushort minR = prof.MinAllowedRpm();
                Func<double, ushort> P = pct => (ushort)Math.Max((int)minR, Math.Min((int)maxR, (int)Math.Round(maxR * pct)));
                switch (styleIndex)
                {
                    case 0:
                        prof.SmartPoints = new[] { new UiCurvePoint(35, P(0.32)), new UiCurvePoint(60, P(0.55)), new UiCurvePoint(80, maxR), new UiCurvePoint(100, maxR) };
                        break;
                    case 1:
                        prof.SmartPoints = new[] { new UiCurvePoint(45, P(0.25)), new UiCurvePoint(68, P(0.45)), new UiCurvePoint(85, maxR), new UiCurvePoint(100, maxR) };
                        break;
                    case 2:
                        prof.SmartPoints = new[] { new UiCurvePoint(35, P(0.35)), new UiCurvePoint(58, P(0.60)), new UiCurvePoint(78, maxR), new UiCurvePoint(100, maxR) };
                        break;
                    default:
                        prof.SmartPoints = new[] { new UiCurvePoint(25, P(0.45)), new UiCurvePoint(48, P(0.75)), new UiCurvePoint(70, maxR), new UiCurvePoint(100, maxR) };
                        break;
                }
            }
        }
    }
}
