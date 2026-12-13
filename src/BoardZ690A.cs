using System;

namespace TinyFan
{
    public sealed class FanHwDescriptor
    {
        public readonly int Id;
        public readonly uint StoreKey;
        public readonly uint CalibKey;
        public readonly string Name;
        public readonly byte SioBank;
        public readonly bool EqSupported;
        public readonly byte EqMask;
        public readonly bool Cha3ClearReg2cBit3;
        public readonly byte? ModePin;
        public readonly byte? DualModePin;
        public readonly byte RpmBank;
        public readonly byte RpmHi;
        public readonly byte RpmLo;
        public readonly bool MultiSourceSupported;
        public readonly bool IsPump;

        public FanHwDescriptor(
            int id, uint storeKey, uint calibKey, string name,
            byte sioBank, bool eqSupported, byte eqMask, bool cha3Clear2c,
            byte? modePin, byte? dualModePin,
            byte rpmBank, byte rpmHi, byte rpmLo,
            bool multiSource, bool isPump)
        {
            Id = id;
            StoreKey = storeKey;
            CalibKey = calibKey;
            Name = name;
            SioBank = sioBank;
            EqSupported = eqSupported;
            EqMask = eqMask;
            Cha3ClearReg2cBit3 = cha3Clear2c;
            ModePin = modePin;
            DualModePin = dualModePin;
            RpmBank = rpmBank;
            RpmHi = rpmHi;
            RpmLo = rpmLo;
            MultiSourceSupported = multiSource;
            IsPump = isPump;
        }
    }

    public sealed class TempSensorDescriptor
    {
        public readonly int Index;
        public readonly uint AsusId;
        public readonly string DisplayName;
        public readonly byte HwmSource;
        public readonly byte AioHwmSource;

        public TempSensorDescriptor(int index, uint asusId, string displayName, byte hwmSource, byte aioHwmSource)
        {
            Index = index;
            AsusId = asusId;
            DisplayName = displayName;
            HwmSource = hwmSource;
            AioHwmSource = aioHwmSource;
        }
    }

    public struct SioGpioGroup
    {
        public readonly byte PushPullRegLdn0F;
        public readonly byte Ldn;
        public readonly byte EnableMaskReg30;
        public readonly byte DirReg;
        public readonly byte DataReg;

        public SioGpioGroup(byte pp, byte ldn, byte en30, byte dir, byte dat)
        {
            PushPullRegLdn0F = pp;
            Ldn = ldn;
            EnableMaskReg30 = en30;
            DirReg = dir;
            DataReg = dat;
        }
    }

    /// <summary>
    /// Exact hardware map for ASUSTeK ROG STRIX Z690-A GAMING WIFI D4 (Nuvoton NCT6798D).
    /// </summary>
    public static class BoardZ690A
    {
        public const string BoardModel = "ROG STRIX Z690-A GAMING WIFI D4";

        public static readonly SioGpioGroup[] SioGpioGroups = new[]
        {
            new SioGpioGroup(0xE9, 0x08, 0x02, 0xE0, 0xE1), // GP0x
            new SioGpioGroup(0xE0, 0x08, 0x80, 0xF0, 0xF1), // GP1x
            new SioGpioGroup(0xE1, 0x09, 0x01, 0xE0, 0xE1), // GP2x
            new SioGpioGroup(0xE2, 0x09, 0x02, 0xE4, 0xE5), // GP3x
            new SioGpioGroup(0xE3, 0x09, 0x04, 0xF0, 0xF1), // GP4x
            new SioGpioGroup(0xE4, 0x09, 0x08, 0xF4, 0xF5), // GP5x
            new SioGpioGroup(0xE5, 0x07, 0x01, 0xF4, 0xF5), // GP6x
            new SioGpioGroup(0xE6, 0x07, 0x02, 0xE0, 0xE1), // GP7x
            new SioGpioGroup(0xE7, 0x07, 0x04, 0xE4, 0xE5), // GP8x
            new SioGpioGroup(0xEA, 0x07, 0x08, 0xE8, 0xE9), // GP9x
        };

        public static readonly FanHwDescriptor[] Fans = new[]
        {
            new FanHwDescriptor(0, 0, 0, "CPU Fan",       0x02, true,  0x02, false, 71, 3,    0x04, 0xC2, 0xC3, false, false),
            new FanHwDescriptor(1, 1, 1, "Chassis Fan 1", 0x01, true,  0x01, false, 50, 52,   0x04, 0xC0, 0xC1, true,  false),
            new FanHwDescriptor(2, 5, 2, "Chassis Fan 2", 0x03, true,  0x04, false, 54, 55,   0x04, 0xC4, 0xC5, true,  false),
            new FanHwDescriptor(3, 6, 3, "Chassis Fan 3", 0x08, true,  0x08, true,  26, 27,   0x04, 0xC6, 0xC7, true,  false),
            new FanHwDescriptor(4, 7, 4, "Chassis Fan 4", 0x09, true,  0x10, false, 44, 45,   0x04, 0xC8, 0xC9, true,  false),
            new FanHwDescriptor(5, 8, 5, "Chassis Fan 5", 0x0A, true,  0x20, false, 34, 46,   0x04, 0xCA, 0xCB, true,  false),
            new FanHwDescriptor(6, 9, 6, "AIO Pump",      0x0B, false, 0x00, false, 35, null, 0x04, 0xCC, 0xCD, true,  true),
        };

        public static readonly TempSensorDescriptor[] TempSensors = new[]
        {
            new TempSensorDescriptor(0, 0x06030012, "CPU",      0x1C, 0x1C),
            new TempSensorDescriptor(1, 0x06030015, "CPU 封装", 0x10, 0x10),
            new TempSensorDescriptor(2, 0x06030014, "主板",     0x01, 0x01),
            new TempSensorDescriptor(3, 0x06030028, "芯片组",   0x13, 0x13),
            new TempSensorDescriptor(4, 0x06030038, "VRM 供电", 0x0B, 0x1F),
            new TempSensorDescriptor(5, 0x06030030, "T Sensor", 0x0B, 0x1F),
        };

        public static bool DecodeSioGpioPin(byte pin, out SioGpioGroup grp, out byte mask)
        {
            int g = pin / 10;
            int b = pin % 10;
            if (g < 0 || g >= SioGpioGroups.Length || b < 0 || b >= 8)
            {
                grp = default(SioGpioGroup);
                mask = 0;
                return false;
            }
            grp = SioGpioGroups[g];
            mask = (byte)(1 << b);
            return true;
        }

        public static int TempSensorFromHwmSource(byte hwmSrc)
        {
            switch (hwmSrc & 0x1F)
            {
                case 0x1C: return 0;
                case 0x10: return 1;
                case 0x01: return 2;
                case 0x13: return 3;
                case 0x0B:
                case 0x1F: return 4;
                default: return 0;
            }
        }
    }
}
