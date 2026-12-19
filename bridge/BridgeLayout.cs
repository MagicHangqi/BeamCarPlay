using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BeamCarPlayBridge
{
    public static class BridgeConstants
    {
        public const int FileSize = 256;
        public const uint StatusMagic = 0x52425043u;    // "CPBR"
        public const uint TelemetryMagic = 0x54435043u; // "CPCT"
        public const ushort Version = 1;
        public const uint DxgiFormatB8G8R8A8Unorm = 87u;

        public const string StatusMappingName = "Local\\ChairPlay.Bridge.v1";
        public const string TelemetryMappingName = "Local\\ChairPlay.Telemetry.v1";

        // cpb_telemetry.flags
        public const uint FlagRpm       = 1u << 0;
        public const uint FlagGear      = 1u << 1;
        public const uint FlagPaused    = 1u << 2;
        public const uint FlagRedline   = 1u << 3;
        public const uint FlagThrottle  = 1u << 4;
        public const uint FlagBrake     = 1u << 5;
        public const uint FlagSteer     = 1u << 6;
        public const uint FlagTopSpeed  = 1u << 7;
        public const uint FlagPosition  = 1u << 8;
        public const uint FlagControls  = 1u << 9;
        public const uint FlagDisplay   = 1u << 10;
        public const uint FlagTheme     = 1u << 11;
        public const uint FlagDark      = 1u << 12;
        public const uint FlagTouch     = 1u << 13;
        public const uint FlagGauges    = 1u << 14;
        public const uint FlagProfile   = 1u << 15;
        public const uint FlagPlay      = 1u << 16;
        public const uint FlagHead      = 1u << 17;
        public const uint FlagCab       = 1u << 18;
        public const uint FlagScreenOff = 1u << 19;

        // cpb_telemetry.buttons
        public const uint BtnLeft      = 1u << 0;
        public const uint BtnRight     = 1u << 1;
        public const uint BtnUp        = 1u << 2;
        public const uint BtnDown      = 1u << 3;
        public const uint BtnSelect    = 1u << 4;
        public const uint BtnBack      = 1u << 5;
        public const uint BtnHome      = 1u << 6;
        public const uint BtnMute      = 1u << 7;
        public const uint BtnPrevious  = 1u << 8;
        public const uint BtnPlayPause = 1u << 9;
        public const uint BtnNext      = 1u << 10;
        public const uint BtnAnswer    = 1u << 11;
        public const uint BtnEndCall   = 1u << 12;
        public const uint BtnSiri      = 1u << 13;
        public const uint BtnCarPlay   = 1u << 14;
        public const uint BtnCar       = 1u << 15;

        // cpb_telemetry.display_options
        public const uint DisplayRightHandDrive = 1u;
        public const uint DisplayDockAuto       = 0u;
        public const uint DisplayDockDriver     = 2u;
        public const uint DisplayDockBottom     = 4u;
        public const uint DisplayRounded        = 8u;

        // cpb_status.screen
        public const uint ScreenCarPlay = 0u;
        public const uint ScreenCar     = 1u;

        // cpb_status.state
        public const uint StateNone    = 0u;
        public const uint StateWaiting = 1u;
        public const uint StateFlowing = 2u;
        public const uint StateFrozen  = 3u;

        public static uint ButtonFromName(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0u;
            switch (name.Trim().ToLowerInvariant())
            {
                case "left": return BtnLeft;
                case "right": return BtnRight;
                case "up": return BtnUp;
                case "down": return BtnDown;
                case "select": return BtnSelect;
                case "back": return BtnBack;
                case "home": return BtnHome;
                case "mute": return BtnMute;
                case "previous":
                case "prev": return BtnPrevious;
                case "play_pause":
                case "playpause":
                case "play": return BtnPlayPause;
                case "next": return BtnNext;
                case "answer": return BtnAnswer;
                case "end_call":
                case "endcall": return BtnEndCall;
                case "siri": return BtnSiri;
                case "carplay": return BtnCarPlay;
                case "car": return BtnCar;
                default: return 0u;
            }
        }

        public static string StateToString(uint state)
        {
            switch (state)
            {
                case StateNone: return "none";
                case StateWaiting: return "waiting";
                case StateFlowing: return "flowing";
                case StateFrozen: return "frozen";
                default: return "unknown";
            }
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    public unsafe struct CpbStatus
    {
        [FieldOffset(0)]   public uint Magic;
        [FieldOffset(4)]   public ushort Version;
        [FieldOffset(6)]   public ushort Size;
        [FieldOffset(8)]   public uint Seq;
        [FieldOffset(12)]  public uint State;
        [FieldOffset(16)]  public uint Generation;
        [FieldOffset(20)]  public uint Width;
        [FieldOffset(24)]  public uint Height;
        [FieldOffset(28)]  public int SafeX;
        [FieldOffset(32)]  public int SafeY;
        [FieldOffset(36)]  public int SafeW;
        [FieldOffset(40)]  public int SafeH;
        [FieldOffset(44)]  public uint DxgiFormat;
        [FieldOffset(48)]  public uint AdapterLuidLow;
        [FieldOffset(52)]  public int AdapterLuidHigh;
        [FieldOffset(56)]  public ulong FrameCounter;
        [FieldOffset(64)]  public uint StreamFps;
        [FieldOffset(68)]  public uint ProducerPid;
        [FieldOffset(72)]  public fixed byte TextureName[64];
        [FieldOffset(136)] public uint Screen;
        [FieldOffset(140)] public uint UiPort;
        [FieldOffset(144)] public fixed byte AppVersion[16];
        [FieldOffset(160)] public uint Brightness;
        [FieldOffset(164)] public fixed byte Reserved[92];

        public string GetTextureName()
        {
            fixed (byte* ptr = TextureName)
            {
                return ReadUtf8Z(ptr, 64);
            }
        }

        public string GetAppVersion()
        {
            fixed (byte* ptr = AppVersion)
            {
                return ReadUtf8Z(ptr, 16);
            }
        }

        private static string ReadUtf8Z(byte* ptr, int maxLen)
        {
            int len = 0;
            while (len < maxLen && ptr[len] != 0) len++;
            if (len == 0) return string.Empty;
            byte[] buf = new byte[len];
            for (int i = 0; i < len; i++) buf[i] = ptr[i];
            return Encoding.UTF8.GetString(buf);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    public unsafe struct CpbTelemetry
    {
        [FieldOffset(0)]   public uint Magic;
        [FieldOffset(4)]   public ushort Version;
        [FieldOffset(6)]   public ushort Size;
        [FieldOffset(8)]   public uint Seq;
        [FieldOffset(12)]  public uint Counter;
        [FieldOffset(16)]  public uint Flags;
        [FieldOffset(20)]  public int Gear;
        [FieldOffset(24)]  public double Speed;
        [FieldOffset(32)]  public double Heading;
        [FieldOffset(40)]  public double Latitude;
        [FieldOffset(48)]  public double Longitude;
        [FieldOffset(56)]  public float Rpm;
        [FieldOffset(60)]  public float Redline;
        [FieldOffset(64)]  public fixed byte Source[32];
        [FieldOffset(96)]  public float Throttle;
        [FieldOffset(100)] public float Brake;
        [FieldOffset(104)] public float SteerDegrees;
        [FieldOffset(108)] public float TopSpeed;
        [FieldOffset(112)] public uint Buttons;
        [FieldOffset(116)] public int KnobSteps;
        [FieldOffset(120)] public int ZoomSteps;
        [FieldOffset(124)] public int VolumeSteps;
        [FieldOffset(128)] public uint DisplayWidth;
        [FieldOffset(132)] public uint DisplayHeight;
        [FieldOffset(136)] public uint DisplayWidthMm;
        [FieldOffset(140)] public uint DisplayOptions;
        [FieldOffset(144)] public float TouchX;
        [FieldOffset(148)] public float TouchY;
        [FieldOffset(152)] public uint TouchDown;
        [FieldOffset(156)] public fixed byte Profile[16];
        [FieldOffset(172)] public int WheelNotches;
        [FieldOffset(176)] public fixed byte ProfileOver[16];
        [FieldOffset(192)] public uint Brightness;
        [FieldOffset(196)] public uint BrightnessSeq;
        [FieldOffset(200)] public float HeadX;
        [FieldOffset(204)] public float HeadY;
        [FieldOffset(208)] public float HeadZ;
        [FieldOffset(212)] public float HeadForwardX;
        [FieldOffset(216)] public float HeadForwardY;
        [FieldOffset(220)] public float HeadForwardZ;
        [FieldOffset(224)] public float HeadUpX;
        [FieldOffset(228)] public float HeadUpY;
        [FieldOffset(232)] public float HeadUpZ;
        [FieldOffset(236)] public short CabLeft;
        [FieldOffset(238)] public short CabRight;
        [FieldOffset(240)] public short CabBottom;
        [FieldOffset(242)] public short CabTop;
        [FieldOffset(244)] public short CabFront;
        [FieldOffset(246)] public short CabBack;
        [FieldOffset(248)] public sbyte CabLowDb;
        [FieldOffset(249)] public sbyte CabMidDb;
        [FieldOffset(250)] public sbyte CabHighDb;
        [FieldOffset(251)] public byte CabLowStep;
        [FieldOffset(252)] public byte CabHighStep;
        [FieldOffset(253)] public byte Reserved;
        [FieldOffset(254)] public ushort DisplayHeightMm;

        public static void VerifyStructLayouts()
        {
            if (Marshal.SizeOf(typeof(CpbStatus)) != 256)
                throw new InvalidOperationException("CpbStatus size mismatch");
            if (Marshal.SizeOf(typeof(CpbTelemetry)) != 256)
                throw new InvalidOperationException("CpbTelemetry size mismatch");

            AssertOffset(typeof(CpbStatus), "Screen", 136);
            AssertOffset(typeof(CpbStatus), "UiPort", 140);
            AssertOffset(typeof(CpbStatus), "Brightness", 160);

            AssertOffset(typeof(CpbTelemetry), "Gear", 20);
            AssertOffset(typeof(CpbTelemetry), "Speed", 24);
            AssertOffset(typeof(CpbTelemetry), "Heading", 32);
            AssertOffset(typeof(CpbTelemetry), "Latitude", 40);
            AssertOffset(typeof(CpbTelemetry), "Longitude", 48);
            AssertOffset(typeof(CpbTelemetry), "Throttle", 96);
            AssertOffset(typeof(CpbTelemetry), "Buttons", 112);
            AssertOffset(typeof(CpbTelemetry), "DisplayWidth", 128);
            AssertOffset(typeof(CpbTelemetry), "TouchX", 144);
            AssertOffset(typeof(CpbTelemetry), "TouchDown", 152);
            AssertOffset(typeof(CpbTelemetry), "WheelNotches", 172);
            AssertOffset(typeof(CpbTelemetry), "Brightness", 192);
            AssertOffset(typeof(CpbTelemetry), "HeadX", 200);
            AssertOffset(typeof(CpbTelemetry), "HeadUpZ", 232);
            AssertOffset(typeof(CpbTelemetry), "CabLeft", 236);
            AssertOffset(typeof(CpbTelemetry), "CabHighStep", 252);
            AssertOffset(typeof(CpbTelemetry), "DisplayHeightMm", 254);
        }

        private static void AssertOffset(Type t, string field, int expected)
        {
            int actual = Marshal.OffsetOf(t, field).ToInt32();
            if (actual != expected)
                throw new InvalidOperationException(string.Format("{0}.{1} offset {2} != {3}", t.Name, field, actual, expected));
        }
    }
}
