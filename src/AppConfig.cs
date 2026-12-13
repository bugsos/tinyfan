using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;

namespace TinyFan
{
    public sealed class AppConfig
    {
        public int Version = 3;
        public bool CloseToTray = true;
        public bool MinimizeToTray = true;
        public int ActiveTab = 0; // 0 = Fan, 1 = RGB
        public int SelectedFan = 0;
        public List<FanProfile> Fans = new List<FanProfile>();
        public RgbConfig Rgb = new RgbConfig();

        public static string PortablePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tinyfan.json"); }
        }

        public static AppConfig CreateDefault()
        {
            var cfg = new AppConfig();
            foreach (var f in BoardZ690A.Fans)
                cfg.Fans.Add(FanProfile.DefaultFor(f));
            cfg.Rgb = new RgbConfig();
            return cfg;
        }

        public void EnsureValid()
        {
            while (Fans.Count < BoardZ690A.Fans.Length)
                Fans.Add(FanProfile.DefaultFor(BoardZ690A.Fans[Fans.Count]));
            if (Fans.Count > BoardZ690A.Fans.Length)
                Fans.RemoveRange(BoardZ690A.Fans.Length, Fans.Count - BoardZ690A.Fans.Length);
            if (SelectedFan < 0 || SelectedFan >= BoardZ690A.Fans.Length)
                SelectedFan = 0;
            if (ActiveTab < 0 || ActiveTab > 1) ActiveTab = 0;
            if (Rgb == null) Rgb = new RgbConfig();
            if (Rgb.Global == null) Rgb.Global = new RgbZoneProfile();
            if (Rgb.Zones == null || Rgb.Zones.Length != 7) Rgb.Zones = RgbConfig.CreateDefaultZones();
            for (int i = 0; i < 7; i++)
                if (Rgb.Zones[i] == null) Rgb.Zones[i] = new RgbZoneProfile();
            if (Rgb.SelectedZone < 0 || Rgb.SelectedZone > 6) Rgb.SelectedZone = 0;
        }

        public static AppConfig LoadOrInit(out string notice)
        {
            notice = null;
            string path = PortablePath;
            string legacyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fanctl.json");
            string loadFrom = File.Exists(path) ? path : (File.Exists(legacyPath) ? legacyPath : null);

            if (loadFrom != null)
            {
                try
                {
                    string raw = File.ReadAllText(loadFrom, Encoding.UTF8);
                    bool migrated;
                    var cfg = Deserialize(raw, out migrated);
                    cfg.EnsureValid();
                    if (migrated || !string.Equals(loadFrom, path, StringComparison.OrdinalIgnoreCase))
                    {
                        try { cfg.Save(); } catch { }
                        notice = "已自动迁移旧版风扇配置并初始化灯效配置至 tinyfan.json";
                    }
                    return cfg;
                }
                catch { }
            }
            var def = CreateDefault();
            try { def.Save(); } catch { }
            return def;
        }

        static int GetInt(Dictionary<string, object> m, string key, int defVal)
        {
            object v;
            if (m != null && m.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToInt32(v); } catch { }
            }
            return defVal;
        }

        static bool GetBool(Dictionary<string, object> m, string key, bool defVal)
        {
            object v;
            if (m != null && m.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToBoolean(v); } catch { }
            }
            return defVal;
        }

        static string GetStr(Dictionary<string, object> m, string key, string defVal)
        {
            object v;
            if (m != null && m.TryGetValue(key, out v) && v is string) return (string)v;
            return defVal;
        }

        static ushort[] GetU16Table(Dictionary<string, object> m, string key, ushort[] defArr)
        {
            object v;
            if (m != null && m.TryGetValue(key, out v))
            {
                var arr = v as object[];
                if (arr != null && arr.Length == 11)
                {
                    var res = new ushort[11];
                    for (int i = 0; i < 11; i++)
                        res[i] = (ushort)Math.Max(0, Math.Min(65535, Convert.ToInt32(arr[i])));
                    return res;
                }
            }
            return (ushort[])defArr.Clone();
        }

        static RgbZoneProfile ParseRgbZone(Dictionary<string, object> m, RgbZoneProfile def)
        {
            var z = def != null ? def.Clone() : new RgbZoneProfile();
            if (m == null) return z;
            int modeVal = GetInt(m, "mode", (int)z.Mode);
            if (modeVal >= 0 && modeVal <= 7) z.Mode = (RgbMode)modeVal;
            RgbColor col;
            if (RgbColor.TryParseHex(GetStr(m, "color", z.Color.ToHex()), out col))
                z.Color = col;
            z.Brightness = Math.Max(0, Math.Min(100, GetInt(m, "brightness", z.Brightness)));
            z.Speed = Math.Max(0, Math.Min(100, GetInt(m, "speed", z.Speed)));
            z.ReverseDirection = GetBool(m, "reverse", z.ReverseDirection);
            z.ArgbLedCount = Math.Max(1, Math.Min(120, GetInt(m, "argb_leds", z.ArgbLedCount)));
            z.GpuExternalSync = GetBool(m, "gpu_ext_sync", z.GpuExternalSync);
            return z;
        }

        public static AppConfig Deserialize(string jsonText, out bool migrated)
        {
            migrated = false;
            var js = new JavaScriptSerializer { MaxJsonLength = 524288 };
            var root = js.DeserializeObject(jsonText) as Dictionary<string, object>;
            if (root == null) throw new InvalidDataException("无效 JSON");

            var cfg = CreateDefault();
            int ver = GetInt(root, "version", 1);
            cfg.CloseToTray = GetBool(root, "minimize_to_tray_on_close", GetBool(root, "close_to_tray", true));
            cfg.MinimizeToTray = GetBool(root, "minimize_to_tray", true);
            cfg.ActiveTab = GetInt(root, "active_tab", 0);
            cfg.SelectedFan = GetInt(root, "selected_fan", 0);

            object fansObj;
            if (root.TryGetValue("fans", out fansObj))
            {
                var arr = fansObj as object[];
                if (arr != null)
                {
                    for (int idx = 0; idx < arr.Length && idx < BoardZ690A.Fans.Length; idx++)
                    {
                        var fm = arr[idx] as Dictionary<string, object>;
                        if (fm == null) continue;
                        int fid = GetInt(fm, "fan_id", idx);
                        if (fid < 0 || fid >= BoardZ690A.Fans.Length) continue;
                        var prof = cfg.Fans[fid];

                        string modeStr = GetStr(fm, "mode", "Smart");
                        prof.Managed = GetBool(fm, "managed", fid == 0);
                        prof.Mode = string.Equals(modeStr, "Fixed", StringComparison.OrdinalIgnoreCase)
                            ? FanControlMode.Fixed : FanControlMode.Smart;
                        prof.FixedRpm = (ushort)Math.Max(0, Math.Min(10000, GetInt(fm, "fixed_rpm", prof.FixedRpm)));
                        prof.FixedDutyPct = (byte)Math.Max(0, Math.Min(100, GetInt(fm, "fixed_duty_pct", prof.FixedDutyPct)));
                        prof.EqEnabled = GetBool(fm, "eq_enabled", prof.EqEnabled);

                        byte ut = (byte)Math.Max(0, Math.Min(255, GetInt(fm, "step_up_time", prof.StepUpTime)));
                        byte dt = (byte)Math.Max(0, Math.Min(255, GetInt(fm, "step_down_time", prof.StepDownTime)));
                        byte uu = (byte)Math.Max(0, Math.Min(15, GetInt(fm, "step_up_unit", prof.StepUpUnit)));
                        byte du = (byte)Math.Max(0, Math.Min(15, GetInt(fm, "step_down_unit", prof.StepDownUnit)));
                        if (ver < 2)
                        {
                            byte nut, nuu, ndt, ndu;
                            DualModeMath.NormalizeLegacySmooth(ut, uu, out nut, out nuu);
                            DualModeMath.NormalizeLegacySmooth(dt, du, out ndt, out ndu);
                            if (nut != ut || nuu != uu || ndt != dt || ndu != du) migrated = true;
                            ut = nut; uu = nuu; dt = ndt; du = ndu;
                        }
                        prof.StepUpTime = ut;
                        prof.StepDownTime = dt;
                        prof.StepUpUnit = uu;
                        prof.StepDownUnit = du;
                        prof.T1DelayTime = (byte)Math.Max(0, Math.Min(255, GetInt(fm, "t1_delay_time", 0)));

                        object ptsObj;
                        if (fm.TryGetValue("smart_points", out ptsObj))
                        {
                            var ptsArr = ptsObj as object[];
                            if (ptsArr != null && ptsArr.Length == 4)
                            {
                                for (int p = 0; p < 4; p++)
                                {
                                    var pm = ptsArr[p] as Dictionary<string, object>;
                                    if (pm == null) continue;
                                    byte tc = (byte)Math.Max(10, Math.Min(100, GetInt(pm, "temp_c", prof.SmartPoints[p].TempC)));
                                    ushort rp = (ushort)Math.Max(0, Math.Min(10000, GetInt(pm, "rpm", prof.SmartPoints[p].Rpm)));
                                    prof.SmartPoints[p] = new UiCurvePoint(tc, rp);
                                }
                            }
                        }

                        object srcObj;
                        if (fm.TryGetValue("temp_sources", out srcObj))
                        {
                            var srcArr = srcObj as object[];
                            if (srcArr != null && srcArr.Length > 0)
                                prof.TempSources = srcArr.Select(x => Math.Max(0, Math.Min(5, Convert.ToInt32(x)))).ToArray();
                        }

                        object calObj;
                        if (fm.TryGetValue("calibration", out calObj))
                        {
                            var cm = calObj as Dictionary<string, object>;
                            if (cm != null)
                            {
                                var c = prof.Calibration;
                                c.Calibrated = GetBool(cm, "calibrated", c.Calibrated);
                                c.DisplayRpmTable = GetU16Table(cm, "display_rpm_table", c.DisplayRpmTable);
                                c.PwmRpmTable = GetU16Table(cm, "pwm_rpm_table", c.PwmRpmTable);
                                c.DcRpmTable = GetU16Table(cm, "dc_rpm_table", c.DcRpmTable);
                                c.MaxDutyToKeepStill = (byte)Math.Max(0, Math.Min(100, GetInt(cm, "max_duty_to_keep_still", c.MaxDutyToKeepStill)));
                                c.MinDutyToKeepRunning = (byte)Math.Max(0, Math.Min(100, GetInt(cm, "min_duty_to_keep_running", c.MinDutyToKeepRunning)));
                                c.RpmOfMaxDutyToKeepStill = (ushort)Math.Max(0, Math.Min(10000, GetInt(cm, "rpm_of_max_duty_to_keep_still", c.RpmOfMaxDutyToKeepStill)));
                                c.RpmOfMinDutyToKeepRunning = (ushort)Math.Max(0, Math.Min(10000, GetInt(cm, "rpm_of_min_duty_to_keep_running", c.RpmOfMinDutyToKeepRunning)));
                                c.RpmLimitation = (ushort)Math.Max(0, Math.Min(10000, GetInt(cm, "rpm_limitation", c.RpmLimitation)));
                                c.EffectiveDuty = (byte)Math.Max(0, Math.Min(100, GetInt(cm, "effective_duty", c.EffectiveDuty)));
                                c.HasPwm = GetBool(cm, "has_pwm", c.HasPwm);
                                c.SupportsDualMode = GetBool(cm, "supports_dual_mode", c.SupportsDualMode);
                            }
                        }
                    }
                }
            }

            object rgbObj;
            if (root.TryGetValue("rgb", out rgbObj))
            {
                var rm = rgbObj as Dictionary<string, object>;
                if (rm != null)
                {
                    cfg.Rgb.SyncAll = GetBool(rm, "sync_all", true);
                    cfg.Rgb.AuraDirect = GetBool(rm, "aura_direct", false);
                    cfg.Rgb.SelectedZone = GetInt(rm, "selected_zone", 0);
                    object gObj;
                    if (rm.TryGetValue("global", out gObj))
                        cfg.Rgb.Global = ParseRgbZone(gObj as Dictionary<string, object>, cfg.Rgb.Global);
                    object zObj;
                    if (rm.TryGetValue("zones", out zObj))
                    {
                        var zArr = zObj as object[];
                        if (zArr != null)
                        {
                            for (int i = 0; i < zArr.Length && i < 7; i++)
                                cfg.Rgb.Zones[i] = ParseRgbZone(zArr[i] as Dictionary<string, object>, cfg.Rgb.Zones[i]);
                        }
                    }
                }
            }

            if (ver < 3) { cfg.Version = 3; migrated = true; }
            return cfg;
        }

        static void AppendRgbZoneJson(StringBuilder sb, RgbZoneProfile z, string indent)
        {
            sb.AppendFormat("{0}{{ \"mode\": {1}, \"color\": \"{2}\", \"brightness\": {3}, \"speed\": {4}, \"reverse\": {5}, \"argb_leds\": {6}, \"gpu_ext_sync\": {7} }}",
                indent, (int)z.Mode, z.Color.ToHex(), z.Brightness, z.Speed,
                z.ReverseDirection ? "true" : "false", z.ArgbLedCount, z.GpuExternalSync ? "true" : "false");
        }

        public string Serialize()
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendFormat("  \"version\": {0},\r\n", Version);
            sb.AppendFormat("  \"active_tab\": {0},\r\n", ActiveTab);
            sb.AppendFormat("  \"selected_fan\": {0},\r\n", SelectedFan);
            sb.AppendFormat("  \"minimize_to_tray_on_close\": {0},\r\n", CloseToTray ? "true" : "false");
            sb.AppendFormat("  \"minimize_to_tray\": {0},\r\n", MinimizeToTray ? "true" : "false");

            // RGB Section
            sb.AppendLine("  \"rgb\": {");
            sb.AppendFormat("    \"sync_all\": {0},\r\n", Rgb.SyncAll ? "true" : "false");
            sb.AppendFormat("    \"aura_direct\": {0},\r\n", Rgb.AuraDirect ? "true" : "false");
            sb.AppendFormat("    \"selected_zone\": {0},\r\n", Rgb.SelectedZone);
            sb.Append("    \"global\": ");
            AppendRgbZoneJson(sb, Rgb.Global, "");
            sb.AppendLine(",");
            sb.AppendLine("    \"zones\": [");
            for (int i = 0; i < 7; i++)
            {
                AppendRgbZoneJson(sb, Rgb.Zones[i], "      ");
                sb.AppendLine(i < 6 ? "," : "");
            }
            sb.AppendLine("    ]");
            sb.AppendLine("  },");

            // Fans Section
            sb.AppendLine("  \"fans\": [");
            for (int i = 0; i < Fans.Count; i++)
            {
                var f = Fans[i];
                var c = f.Calibration;
                sb.AppendLine("    {");
                sb.AppendFormat("      \"fan_id\": {0},\r\n", f.FanId);
                sb.AppendFormat("      \"managed\": {0},\r\n", f.Managed ? "true" : "false");
                sb.AppendFormat("      \"mode\": \"{0}\",\r\n", f.Mode == FanControlMode.Fixed ? "Fixed" : "Smart");
                sb.AppendLine("      \"smart_points\": [");
                for (int p = 0; p < 4; p++)
                    sb.AppendFormat("        {{ \"temp_c\": {0}, \"rpm\": {1} }}{2}\r\n",
                        f.SmartPoints[p].TempC, f.SmartPoints[p].Rpm, p < 3 ? "," : "");
                sb.AppendLine("      ],");
                sb.AppendFormat("      \"fixed_rpm\": {0},\r\n", f.FixedRpm);
                sb.AppendFormat("      \"fixed_duty_pct\": {0},\r\n", f.FixedDutyPct);
                sb.AppendFormat("      \"eq_enabled\": {0},\r\n", f.EqEnabled ? "true" : "false");
                sb.AppendFormat("      \"step_up_time\": {0},\r\n", f.StepUpTime);
                sb.AppendFormat("      \"step_down_time\": {0},\r\n", f.StepDownTime);
                sb.AppendFormat("      \"step_up_unit\": {0},\r\n", f.StepUpUnit);
                sb.AppendFormat("      \"step_down_unit\": {0},\r\n", f.StepDownUnit);
                sb.AppendFormat("      \"t1_delay_time\": {0},\r\n", f.T1DelayTime);
                sb.AppendFormat("      \"temp_sources\": [{0}],\r\n", string.Join(", ", f.TempSources));
                sb.AppendLine("      \"calibration\": {");
                sb.AppendFormat("        \"calibrated\": {0},\r\n", c.Calibrated ? "true" : "false");
                sb.AppendFormat("        \"display_rpm_table\": [{0}],\r\n", string.Join(", ", c.DisplayRpmTable));
                sb.AppendFormat("        \"pwm_rpm_table\": [{0}],\r\n", string.Join(", ", c.PwmRpmTable));
                sb.AppendFormat("        \"dc_rpm_table\": [{0}],\r\n", string.Join(", ", c.DcRpmTable));
                sb.AppendFormat("        \"max_duty_to_keep_still\": {0},\r\n", c.MaxDutyToKeepStill);
                sb.AppendFormat("        \"min_duty_to_keep_running\": {0},\r\n", c.MinDutyToKeepRunning);
                sb.AppendFormat("        \"rpm_of_max_duty_to_keep_still\": {0},\r\n", c.RpmOfMaxDutyToKeepStill);
                sb.AppendFormat("        \"rpm_of_min_duty_to_keep_running\": {0},\r\n", c.RpmOfMinDutyToKeepRunning);
                sb.AppendFormat("        \"rpm_limitation\": {0},\r\n", c.RpmLimitation);
                sb.AppendFormat("        \"effective_duty\": {0},\r\n", c.EffectiveDuty);
                sb.AppendFormat("        \"has_pwm\": {0},\r\n", c.HasPwm ? "true" : "false");
                sb.AppendFormat("        \"supports_dual_mode\": {0}\r\n", c.SupportsDualMode ? "true" : "false");
                sb.AppendLine("      }");
                sb.AppendFormat("    }}{0}\r\n", i + 1 < Fans.Count ? "," : "");
            }
            sb.AppendLine("  ]");
            sb.Append("}");
            return sb.ToString();
        }

        static readonly object _saveLock = new object();

        public void Save()
        {
            lock (_saveLock)
            {
                string path = PortablePath;
                string tmp = path + "." + Process.GetCurrentProcess().Id + ".tmp";
                File.WriteAllText(tmp, Serialize(), new UTF8Encoding(false));
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                catch
                {
                    File.Copy(tmp, path, true);
                    try { File.Delete(tmp); } catch { }
                }
            }
        }
    }

    public sealed class SystemMeter
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx m);

        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        long _prevTotal, _prevIdle;

        public double? SampleCpuPercent()
        {
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return null;
            long total = kernel + user;
            long delta = total - _prevTotal;
            long idleDelta = idle - _prevIdle;
            _prevTotal = total;
            _prevIdle = idle;
            if (delta <= 0 || _prevTotal == delta) return null;
            return Math.Max(0.0, Math.Min(100.0, 100.0 * (1.0 - (double)idleDelta / delta)));
        }

        public double? SampleRamPercent()
        {
            var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
            if (!GlobalMemoryStatusEx(ref m) || m.TotalPhys == 0) return null;
            return 100.0 * (m.TotalPhys - m.AvailPhys) / m.TotalPhys;
        }
    }

    public static class PlatformHelper
    {
        const string TaskName = "TinyFanAutoApply";
        const string LegacyTaskName = "FanCtlAutoApply";

        public static bool IsElevated()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        public static bool IsAutostartEnabled()
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + TaskName + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                p.WaitForExit(2000);
                return p.ExitCode == 0;
            }
            catch { return false; }
        }

        public static void RemoveLegacyScheduledTasks()
        {
            foreach (string name in new[] { TaskName, LegacyTaskName })
            {
                try
                {
                    var p = Process.Start(new ProcessStartInfo("schtasks.exe", "/Delete /F /TN \"" + name + "\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    p.WaitForExit(1500);
                }
                catch { }
            }
        }

        public static string SetAutostart(bool enable)
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            // Clean up legacy FanCtl task if migrating
            try
            {
                var delOld = Process.Start(new ProcessStartInfo("schtasks.exe", "/Delete /F /TN \"" + LegacyTaskName + "\"")
                {
                    CreateNoWindow = true, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true
                });
                delOld.WaitForExit(1500);
            }
            catch { }

            string args = enable
                ? string.Format("/Create /F /TN \"{0}\" /TR \"\\\"{1}\\\" --apply\" /SC ONLOGON /RL HIGHEST", TaskName, exe)
                : "/Delete /F /TN \"" + TaskName + "\"";
            var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(4000);
            if (p.ExitCode != 0)
                throw new InvalidOperationException("设置开机自启失败: " + err.Trim());
            return enable ? "已开启开机自启（登录后自动静默应用风扇与灯效）" : "已关闭开机自启";
        }
    }
}
