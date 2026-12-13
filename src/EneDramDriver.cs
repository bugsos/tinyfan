using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace TinyFan
{
    public sealed class EneDramStick
    {
        public byte Address;
        public string FirmwareVersion;
        public int LedCount;
        public ushort DirectReg;
        public ushort EffectReg;
        public bool InDirectMode;
        public bool ModeInitialized;
    }

    /// <summary>
    /// ENE SMBus DRAM RGB driver for G.Skill Trident Z Royal / Trident Z RGB / Aura DRAM.
    /// Verified verbatim against OpenRGB ENESMBusController + ENESMBusInterface_i2c_smbus.
    /// IMPORTANT: ENE color byte order is R-B-G (NOT R-G-B).
    /// </summary>
    public sealed class EneDramDriver : IDisposable
    {
        public const ushort REG_DEVICE_NAME = 0x1000;
        public const ushort REG_MICRON_CHECK = 0x1030;
        public const ushort REG_CONFIG_TABLE = 0x1C00;
        public const ushort REG_COLORS_DIRECT_V1 = 0x8000;
        public const ushort REG_COLORS_EFFECT_V1 = 0x8010;
        public const ushort REG_DIRECT = 0x8020;
        public const ushort REG_MODE = 0x8021;
        public const ushort REG_SPEED = 0x8022;
        public const ushort REG_DIRECTION = 0x8023;
        public const ushort REG_APPLY = 0x80A0;
        public const ushort REG_SLOT_INDEX = 0x80F8;
        public const ushort REG_I2C_ADDRESS = 0x80F9;
        public const ushort REG_COLORS_DIRECT_V2 = 0x8100;
        public const ushort REG_COLORS_EFFECT_V2 = 0x8160;

        public const byte APPLY_VAL = 0x01;
        public const byte SAVE_VAL = 0xAA;

        public const byte MODE_OFF = 0;
        public const byte MODE_STATIC = 1;
        public const byte MODE_BREATHING = 2;
        public const byte MODE_FLASHING = 3;
        public const byte MODE_SPECTRUM_CYCLE = 4;
        public const byte MODE_RAINBOW = 5;
        public const byte MODE_CHASE_FADE = 7;
        public const byte MODE_RANDOM_FLICKER = 13;

        static readonly byte[] CandidateAddrs =
        {
            0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77,
            0x4F, 0x66, 0x67, 0x39, 0x3A, 0x3B, 0x3C, 0x3D
        };

        readonly ISmbusInterface _bus;
        readonly bool _ownsBus;
        readonly List<EneDramStick> _sticks = new List<EneDramStick>();

        public string BusName { get { return _bus != null ? _bus.DeviceName : ""; } }
        public IList<EneDramStick> Sticks { get { return _sticks; } }

        public int TotalLeds
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < _sticks.Count; i++) sum += _sticks[i].LedCount;
                return sum;
            }
        }

        public EneDramDriver(ISmbusInterface bus, bool ownsBus = true)
        {
            _bus = bus;
            _ownsBus = ownsBus;
            DetectSticks();
        }

        public static EneDramDriver TryConnect()
        {
            var bus = PawnIoSmbus.TryConnect();
            if (bus == null) return null;
            try
            {
                var drv = new EneDramDriver(bus, true);
                if (drv.Sticks.Count == 0)
                {
                    drv.Dispose();
                    return null;
                }
                return drv;
            }
            catch
            {
                bus.Dispose();
                return null;
            }
        }

        static ushort Swap16(ushort reg)
        {
            return (ushort)(((reg << 8) & 0xFF00) | ((reg >> 8) & 0x00FF));
        }

        public byte ReadReg(byte addr, ushort reg)
        {
            _bus.WriteWordData(addr, 0x00, Swap16(reg));
            int v = _bus.ReadByteData(addr, 0x81);
            return v >= 0 ? (byte)v : (byte)0;
        }

        public void WriteReg(byte addr, ushort reg, byte val)
        {
            _bus.WriteWordData(addr, 0x00, Swap16(reg));
            _bus.WriteByteData(addr, 0x01, val);
        }

        public void WriteBlock(byte addr, ushort reg, byte[] data, int length)
        {
            _bus.WriteWordData(addr, 0x00, Swap16(reg));
            if (_bus.WriteBlockData(addr, 0x03, data, length) < 0)
            {
                for (int i = 0; i < length; i++)
                    _bus.WriteByteData(addr, 0x01, data[i]);
            }
        }

        static readonly byte[] MicronPrefix = Encoding.ASCII.GetBytes("Micron");

        bool TestForEne(byte addr)
        {
            int res = _bus.ReadByte(addr);
            if (res < 0) res = _bus.ReadByteData(addr, 0x00);
            if (res < 0) return false;

            for (int i = 0xA0; i < 0xB0; i++)
            {
                if (_bus.ReadByteData(addr, (byte)i) != (i - 0xA0))
                    return false;
            }

            // Early-exit Micron check: stop on first mismatched byte (usually byte 0),
            // saving 15 redundant register reads (30 SMBus transfers) per stick!
            bool isMicron = true;
            for (int i = 0; i < MicronPrefix.Length; i++)
            {
                if (ReadReg(addr, (ushort)(REG_MICRON_CHECK + i)) != MicronPrefix[i])
                {
                    isMicron = false;
                    break;
                }
            }
            return !isMicron;
        }

        void DetectSticks()
        {
            // If cold-booted ENE sticks are sitting unmapped at 0x77, remap their volatile I2C alias
            // cleanly to free addresses in CandidateAddrs (exact OpenRGB ENESMBusControllerDetect.cpp logic).
            bool checked77Empty = false;
            int probe77 = _bus.ReadByte(0x77);
            if (probe77 < 0)
            {
                checked77Empty = true;
            }
            else if (TestForEne(0x77))
            {
                int addrIdx = -1;
                for (byte slot = 0; slot < 8; slot++)
                {
                    if (_bus.ReadByte(0x77) < 0) break;
                    int probe = 0;
                    do
                    {
                        addrIdx++;
                        if (addrIdx < CandidateAddrs.Length)
                            probe = _bus.ReadByte(CandidateAddrs[addrIdx]);
                        else
                            break;
                    } while (probe >= 0);

                    if (addrIdx < CandidateAddrs.Length)
                    {
                        WriteReg(0x77, REG_SLOT_INDEX, slot);
                        WriteReg(0x77, REG_I2C_ADDRESS, (byte)(CandidateAddrs[addrIdx] << 1));
                    }
                }
            }

            for (int i = 0; i < CandidateAddrs.Length; i++)
            {
                byte addr = CandidateAddrs[i];
                if (addr == 0x77 && checked77Empty) continue;
                if (!TestForEne(addr)) continue;

                var verBytes = new byte[16];
                int verLen = 0;
                for (int k = 0; k < 15; k++)
                {
                    byte ch = ReadReg(addr, (ushort)(REG_DEVICE_NAME + k));
                    if (ch == 0) break;
                    verBytes[verLen++] = ch;
                }
                string fw = Encoding.ASCII.GetString(verBytes, 0, verLen);

                byte ledCount = ReadReg(addr, (ushort)(REG_CONFIG_TABLE + 0x02));
                if (ledCount == 0 || ledCount > 32) continue;

                bool isV2 = fw.StartsWith("AUDA0-", StringComparison.Ordinal) || fw.StartsWith("AUMA0-", StringComparison.Ordinal);
                _sticks.Add(new EneDramStick
                {
                    Address = addr,
                    FirmwareVersion = fw,
                    LedCount = ledCount,
                    DirectReg = isV2 ? REG_COLORS_DIRECT_V2 : REG_COLORS_DIRECT_V1,
                    EffectReg = isV2 ? REG_COLORS_EFFECT_V2 : REG_COLORS_EFFECT_V1,
                    InDirectMode = false
                });
            }
        }

        static bool ModeUsesEffectColors(byte eneMode)
        {
            return eneMode != MODE_OFF
                && eneMode != MODE_RAINBOW
                && eneMode != MODE_SPECTRUM_CYCLE
                && eneMode != MODE_RANDOM_FLICKER;
        }

        public void SetHardwareModeAll(byte eneMode, byte speed0SlowestTo4Fastest, bool reverseDir, byte r, byte g, byte b, bool saveToFlash)
        {
            // ENE speed register: 0x04 = slowest, 0x00 = fastest
            byte hwSpeed = (byte)Math.Max(0, Math.Min(4, 4 - speed0SlowestTo4Fastest));
            byte hwDir = reverseDir ? (byte)1 : (byte)0;
            bool writeColors = ModeUsesEffectColors(eneMode);
            var triple = writeColors ? new byte[] { r, b, g } : null; // R-B-G order per ENESMBusController.cpp!

            for (int s = 0; s < _sticks.Count; s++)
            {
                var st = _sticks[s];
                if (!st.ModeInitialized || st.InDirectMode)
                {
                    WriteReg(st.Address, REG_DIRECT, 0x00);
                    st.InDirectMode = false;
                    st.ModeInitialized = true;
                }

                if (writeColors)
                {
                    for (int led = 0; led < st.LedCount; led++)
                        WriteBlock(st.Address, (ushort)(st.EffectReg + led * 3), triple, 3);
                }

                WriteReg(st.Address, REG_MODE, eneMode);
                WriteReg(st.Address, REG_SPEED, hwSpeed);
                WriteReg(st.Address, REG_DIRECTION, hwDir);
                WriteReg(st.Address, REG_APPLY, APPLY_VAL);
                if (saveToFlash)
                    WriteReg(st.Address, REG_APPLY, SAVE_VAL);
            }
        }

        public void SetDirectAll(RgbColor color)
        {
            var triple = new byte[] { color.R, color.B, color.G }; // R-B-G!
            for (int s = 0; s < _sticks.Count; s++)
            {
                var st = _sticks[s];
                if (!st.InDirectMode)
                {
                    WriteReg(st.Address, REG_DIRECT, 0x01);
                    WriteReg(st.Address, REG_APPLY, APPLY_VAL);
                    st.InDirectMode = true;
                }
                for (int led = 0; led < st.LedCount; led++)
                    WriteBlock(st.Address, (ushort)(st.DirectReg + led * 3), triple, 3);
            }
        }

        public void SetDirectPerLed(RgbColor[] leds)
        {
            if (leds == null || leds.Length == 0) return;
            int cursor = 0;
            for (int s = 0; s < _sticks.Count; s++)
            {
                var st = _sticks[s];
                if (!st.InDirectMode)
                {
                    WriteReg(st.Address, REG_DIRECT, 0x01);
                    WriteReg(st.Address, REG_APPLY, APPLY_VAL);
                    st.InDirectMode = true;
                }
                for (int led = 0; led < st.LedCount; led++)
                {
                    var c = leds[cursor % leds.Length];
                    cursor++;
                    WriteBlock(st.Address, (ushort)(st.DirectReg + led * 3), new byte[] { c.R, c.B, c.G }, 3);
                }
            }
        }

        public void Dispose()
        {
            if (_ownsBus && _bus != null) _bus.Dispose();
        }
    }
}
