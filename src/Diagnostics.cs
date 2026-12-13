using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace TinyFan
{
    /// <summary>`TinyFan.exe --diag`: read-only timing of every hardware stage.</summary>
    static class Diagnostics
    {
        public static int Run(string outPath)
        {
            var sb = new StringBuilder();
            var total = Stopwatch.StartNew();
            Action<string, Action> step = (name, body) =>
            {
                var sw = Stopwatch.StartNew();
                string result = "ok";
                try { body(); }
                catch (Exception ex) { result = "ERR " + ex.Message; }
                sb.AppendFormat("{0,7:0.0} ms  {1}  {2}\r\n", sw.Elapsed.TotalMilliseconds, name, result);
            };

            PawnIoHardware hw = null;
            NuvotonDriver fan = null;
            step("PawnIO LpcIO+MSR connect", () => hw = PawnIoHardware.Connect());
            if (hw != null)
            {
                step("Nuvoton driver init", () => fan = new NuvotonDriver(hw));
                for (int i = 0; i < 3; i++) step("ReadLiveTelemetry #" + i, () => fan.ReadLiveTelemetry());
                step("ReadAllFanSnapshots (single burst x7)", () => fan.ReadAllFanSnapshots());
            }

            RgbHardwareCoordinator rgb = new RgbHardwareCoordinator();
            step("RgbHardwareCoordinator.ConnectAll (parallel)", () => rgb.ConnectAll());
            sb.AppendFormat("           Aura={0} BIOS={1} DRAM={2}({3}) GPU={4}\r\n",
                rgb.Inventory.HasAura, rgb.Inventory.AuraBiosLed, rgb.Inventory.HasDram,
                rgb.Inventory.DramStickCount, rgb.Inventory.HasGpu);

            step("Dispose all", () =>
            {
                rgb.Dispose();
                if (fan != null) fan.Dispose();
            });
            sb.AppendFormat("{0,7:0.0} ms  TOTAL\r\n", total.Elapsed.TotalMilliseconds);
            File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
            return 0;
        }
    }
}
