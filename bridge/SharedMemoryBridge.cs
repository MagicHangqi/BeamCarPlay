using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BeamCarPlayBridge
{
    public sealed class GpsAnchor
    {
        public string Id;
        public string Name;
        public double Lat;
        public double Lon;
        public double HeadingOffsetDeg;
        public bool ApplyGcj02;
    }

    public sealed class VehicleTelemetryInput
    {
        public DateTime LastReceivedUtc = DateTime.MinValue;
        public bool Connected;
        public string LevelName = "west_coast_usa";
        public string VehicleName = "";

        public double PosX;
        public double PosY;
        public double PosZ;
        public double HeadingDeg;
        public bool HasGeoOverride;
        public double GeoLat;
        public double GeoLon;

        public double SpeedMs;
        public float Rpm;
        public float Redline = 7000f;
        public int Gear;
        public float Throttle;
        public float Brake;
        public float SteerDeg;
        public float TopSpeedMs = 70f;
        public bool Paused;

        public int IgnitionLevel = 2; // 0=off, 1=acc, 2=on, 3=starter
        public int LightsState;       // 0=off, 1=low, 2=high
        public double TimeOfDay = 0.25; // BeamNG tod: 0=noon, 0.5=midnight
        public bool Reverse;
        public float Damage;          // 0..1
        public float PeakG;           // recent impact G-force
        public bool ScreenActive = true;
        public bool RightHandDrive;
        public int ScreenWidth = 960;
        public int ScreenHeight = 480;

        // Optional 3D binaural head pose relative to vehicle driver seat (meters)
        public bool HasHeadPose;
        public float HeadX, HeadY, HeadZ;
        public float HeadFwdX, HeadFwdY = 0f, HeadFwdZ = -1f;
        public float HeadUpX, HeadUpY = 1f, HeadUpZ;
    }

    public sealed class ChairPlayStatusSnapshot
    {
        public bool MappingOpen;
        public bool ChairPlayAlive;
        public uint State;
        public uint Generation;
        public uint Width;
        public uint Height;
        public int SafeX;
        public int SafeY;
        public int SafeW;
        public int SafeH;
        public uint DxgiFormat;
        public uint AdapterLuidLow;
        public int AdapterLuidHigh;
        public ulong FrameCounter;
        public uint StreamFps;
        public uint ProducerPid;
        public string TextureName = "";
        public uint Screen;
        public uint UiPort;
        public string AppVersion = "";
        public uint Brightness;
    }

    public sealed unsafe class SharedMemoryBridge : IDisposable
    {
        private const uint FILE_MAP_WRITE = 0x0002;
        private const uint FILE_MAP_READ = 0x0004;
        private const uint PAGE_READWRITE = 0x04;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint STILL_ACTIVE = 259;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenFileMappingW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileMappingW(
            IntPtr hFile, IntPtr lpAttributes, uint flProtect,
            uint dwMaximumSizeHigh, uint dwMaximumSizeLow, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(
            IntPtr hFileMappingObject, uint dwDesiredAccess,
            uint dwFileOffsetHigh, uint dwFileOffsetLow, UIntPtr dwNumberOfBytesToMap);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        private IntPtr _statusMapping = IntPtr.Zero;
        private CpbStatus* _statusView = null;
        private uint _lastAlivePid = 0;
        private DateTime _lastAliveCheck = DateTime.MinValue;
        private bool _lastAliveResult = false;

        private IntPtr _telemetryMapping = IntPtr.Zero;
        private CpbTelemetry* _telemetryView = null;
        private uint _telemetryCounter = 0;

        // Control accumulators & timed pulse buttons (ChairPlay requires >= 50ms hold)
        private readonly object _ctrlLock = new object();
        private uint _heldButtons = 0;
        private readonly Dictionary<uint, DateTime> _pulseButtonUntil = new Dictionary<uint, DateTime>();
        private int _knobSteps = 0;
        private int _zoomSteps = 0;
        private int _volumeSteps = 0;
        private int _wheelNotches = 0;
        private bool _touchActive = false;
        private float _touchX = 0.5f;
        private float _touchY = 0.5f;
        private bool _touchDown = false;
        private DateTime _touchReleaseAt = DateTime.MinValue;

        // Configurable behavior options
        public volatile bool GpsEnabled = true;
        public volatile bool DisplayOverrideEnabled = false; // off by default to avoid unexpected CarPlay reconnects
        public volatile bool SpatialAudioEnabled = true;
        public volatile bool AutoThemeEnabled = true;
        public volatile bool AutoPlayOnIgnition = false;
        public volatile bool ForceGcj02 = false;
        public string ActiveGpsPreset = "auto";
        public double CustomAnchorLat = 37.7749;
        public double CustomAnchorLon = -122.4194;
        private uint _brightness = 0;
        private uint _brightnessSeq = 0;

        private readonly Dictionary<string, GpsAnchor> _anchors = new Dictionary<string, GpsAnchor>(StringComparer.OrdinalIgnoreCase);

        public SharedMemoryBridge()
        {
            RegisterAnchor("west_coast_usa", "West Coast USA -> San Francisco", 37.7749, -122.4194, 0.0, false);
            RegisterAnchor("italy", "Italy -> Amalfi Coast", 40.6333, 14.6029, 0.0, false);
            RegisterAnchor("east_coast_usa", "East Coast USA -> Bar Harbor, ME", 44.3876, -68.2039, 0.0, false);
            RegisterAnchor("utah", "Utah -> Moab", 38.5733, -109.5498, 0.0, false);
            RegisterAnchor("hirochi_raceway", "Hirochi Raceway -> Suzuka", 34.8431, 136.5410, 0.0, false);
            RegisterAnchor("johnson_valley", "Johnson Valley -> California", 34.4394, -116.5789, 0.0, false);
            RegisterAnchor("jungle_rock_island", "Jungle Rock -> Kauai, HI", 22.0964, -159.5261, 0.0, false);
            RegisterAnchor("shanghai", "Shanghai -> Lujiazui (GCJ-02)", 31.2397, 121.4998, 0.0, true);
            RegisterAnchor("beijing", "Beijing -> Chang'an Ave (GCJ-02)", 39.9087, 116.3975, 0.0, true);
            RegisterAnchor("tokyo", "Tokyo -> Shibuya / C1", 35.6595, 139.7004, 0.0, false);
            RegisterAnchor("nurburgring", "Nurburgring Nordschleife", 50.3356, 6.9475, 0.0, false);
            RegisterAnchor("default", "Default -> San Francisco", 37.7749, -122.4194, 0.0, false);
        }

        private void RegisterAnchor(string id, string name, double lat, double lon, double headingOff, bool gcj02)
        {
            _anchors[id] = new GpsAnchor
            {
                Id = id,
                Name = name,
                Lat = lat,
                Lon = lon,
                HeadingOffsetDeg = headingOff,
                ApplyGcj02 = gcj02
            };
        }

        public IEnumerable<GpsAnchor> GetAnchors()
        {
            return _anchors.Values;
        }

        public bool EnsureTelemetryOpen(string sourceName)
        {
            if (_telemetryView != null) return true;
            IntPtr hMap = CreateFileMappingW(
                new IntPtr(-1), IntPtr.Zero, PAGE_READWRITE,
                0, BridgeConstants.FileSize, BridgeConstants.TelemetryMappingName);
            if (hMap == IntPtr.Zero) return false;

            IntPtr view = MapViewOfFile(hMap, FILE_MAP_WRITE, 0, 0, new UIntPtr(BridgeConstants.FileSize));
            if (view == IntPtr.Zero)
            {
                CloseHandle(hMap);
                return false;
            }

            _telemetryMapping = hMap;
            _telemetryView = (CpbTelemetry*)view.ToPointer();

            // Initialize header using seqlock
            int* seqPtr = (int*)&_telemetryView->Seq;
            Interlocked.Increment(ref *seqPtr);
            Thread.MemoryBarrier();

            _telemetryView->Magic = BridgeConstants.TelemetryMagic;
            _telemetryView->Version = BridgeConstants.Version;
            _telemetryView->Size = BridgeConstants.FileSize;
            _telemetryView->Reserved = 0;

            byte[] srcBytes = Encoding.UTF8.GetBytes(sourceName ?? "BeamNG.drive");
            int copyLen = Math.Min(srcBytes.Length, 31);
            for (int i = 0; i < 32; i++)
                _telemetryView->Source[i] = i < copyLen ? srcBytes[i] : (byte)0;

            Thread.MemoryBarrier();
            Interlocked.Increment(ref *seqPtr);
            return true;
        }

        public ChairPlayStatusSnapshot ReadStatus()
        {
            ChairPlayStatusSnapshot snap = new ChairPlayStatusSnapshot();

            if (_statusView == null)
            {
                IntPtr hMap = OpenFileMappingW(FILE_MAP_READ, false, BridgeConstants.StatusMappingName);
                if (hMap == IntPtr.Zero)
                    return snap;

                IntPtr view = MapViewOfFile(hMap, FILE_MAP_READ, 0, 0, new UIntPtr(BridgeConstants.FileSize));
                if (view == IntPtr.Zero)
                {
                    CloseHandle(hMap);
                    return snap;
                }

                _statusMapping = hMap;
                _statusView = (CpbStatus*)view.ToPointer();
            }

            snap.MappingOpen = true;
            CpbStatus copy = default(CpbStatus);
            bool ok = false;
            byte* dst = (byte*)&copy;
            byte* src = (byte*)_statusView;

            for (int attempt = 0; attempt < 4; attempt++)
            {
                uint before = Thread.VolatileRead(ref _statusView->Seq);
                Thread.MemoryBarrier();
                for (int i = 0; i < BridgeConstants.FileSize; i++) dst[i] = src[i];
                Thread.MemoryBarrier();
                uint after = Thread.VolatileRead(ref _statusView->Seq);
                if ((before & 1u) == 0u && before == after)
                {
                    ok = true;
                    break;
                }
                Thread.SpinWait(16);
            }

            if (!ok) return snap;
            if (copy.Magic != BridgeConstants.StatusMagic || copy.Version != BridgeConstants.Version)
                return snap;

            bool alive = IsProcessAliveCached(copy.ProducerPid);
            snap.ChairPlayAlive = alive;
            snap.ProducerPid = copy.ProducerPid;
            if (!alive)
            {
                snap.State = BridgeConstants.StateNone;
                return snap;
            }

            snap.State = copy.State;
            snap.Generation = copy.Generation;
            snap.Width = copy.Width;
            snap.Height = copy.Height;
            snap.SafeX = copy.SafeX;
            snap.SafeY = copy.SafeY;
            snap.SafeW = copy.SafeW;
            snap.SafeH = copy.SafeH;
            snap.DxgiFormat = copy.DxgiFormat;
            snap.AdapterLuidLow = copy.AdapterLuidLow;
            snap.AdapterLuidHigh = copy.AdapterLuidHigh;
            snap.FrameCounter = copy.FrameCounter;
            snap.StreamFps = copy.StreamFps;
            snap.TextureName = copy.GetTextureName();
            snap.Screen = copy.Size >= 140 ? copy.Screen : BridgeConstants.ScreenCarPlay;
            snap.UiPort = copy.Size >= 144 ? copy.UiPort : 0u;
            snap.AppVersion = copy.Size >= 160 ? copy.GetAppVersion() : "";
            snap.Brightness = copy.Size >= 164 ? copy.Brightness : 0u;

            return snap;
        }

        private bool IsProcessAliveCached(uint pid)
        {
            if (pid == 0) return false;
            DateTime now = DateTime.UtcNow;
            if (pid == _lastAlivePid && (now - _lastAliveCheck).TotalMilliseconds < 400)
                return _lastAliveResult;

            _lastAlivePid = pid;
            _lastAliveCheck = now;
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero)
            {
                _lastAliveResult = false;
                return false;
            }
            uint code;
            bool running = GetExitCodeProcess(hProc, out code) && code == STILL_ACTIVE;
            CloseHandle(hProc);
            _lastAliveResult = running;
            return running;
        }

        // Control inputs from BeamNG Lua, HUD app, or Web UI
        public void SetButtonState(uint buttonMask, bool down)
        {
            if (buttonMask == 0) return;
            lock (_ctrlLock)
            {
                if (down)
                    _heldButtons |= buttonMask;
                else
                    _heldButtons &= ~buttonMask;
            }
        }

        public void PulseButton(uint buttonMask, int durationMs)
        {
            if (buttonMask == 0) return;
            if (durationMs < 75) durationMs = 75; // INTEGRATIONS.md requires >= 50ms hold
            lock (_ctrlLock)
            {
                DateTime until = DateTime.UtcNow.AddMilliseconds(durationMs);
                _pulseButtonUntil[buttonMask] = until;
            }
        }

        public void AddKnobSteps(int delta)
        {
            if (delta == 0) return;
            lock (_ctrlLock) { _knobSteps += delta; }
        }

        public void AddZoomSteps(int delta)
        {
            if (delta == 0) return;
            lock (_ctrlLock) { _zoomSteps += delta; }
        }

        public void AddVolumeSteps(int delta)
        {
            if (delta == 0) return;
            lock (_ctrlLock) { _volumeSteps += delta; }
        }

        public void AddWheelNotches(int delta)
        {
            if (delta == 0) return;
            lock (_ctrlLock) { _wheelNotches += delta; }
        }

        public void SetTouch(float x, float y, bool down)
        {
            if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y))
                return;
            x = Math.Max(0f, Math.Min(1f, x));
            y = Math.Max(0f, Math.Min(1f, y));
            lock (_ctrlLock)
            {
                _touchActive = true;
                _touchX = x;
                _touchY = y;
                _touchDown = down;
                if (!down)
                    _touchReleaseAt = DateTime.UtcNow.AddMilliseconds(180);
                else
                    _touchReleaseAt = DateTime.MaxValue;
            }
        }

        public void SetBrightness(uint percent)
        {
            if (percent < 1) percent = 1;
            if (percent > 100) percent = 100;
            lock (_ctrlLock)
            {
                _brightness = percent;
                _brightnessSeq++;
            }
        }

        public void ComputeGps(VehicleTelemetryInput v, out double lat, out double lon, out double heading)
        {
            heading = ((v.HeadingDeg % 360.0) + 360.0) % 360.0;

            if (v.HasGeoOverride && !double.IsNaN(v.GeoLat) && !double.IsNaN(v.GeoLon))
            {
                lat = v.GeoLat;
                lon = v.GeoLon;
                if (ForceGcj02) Wgs84ToGcj02(ref lat, ref lon);
                return;
            }

            GpsAnchor anchor = ResolveAnchor(v.LevelName);
            double originLat = anchor.Lat;
            double originLon = anchor.Lon;
            heading = (((v.HeadingDeg + anchor.HeadingOffsetDeg) % 360.0) + 360.0) % 360.0;

            // BeamNG coordinate convention: +X = East, +Y = North (meters)
            const double metersPerDegLat = 111320.0;
            double cosLat = Math.Cos(originLat * Math.PI / 180.0);
            if (Math.Abs(cosLat) < 0.01) cosLat = 0.01;

            lat = originLat + (v.PosY / metersPerDegLat);
            lon = originLon + (v.PosX / (metersPerDegLat * cosLat));

            if (ForceGcj02 || anchor.ApplyGcj02)
                Wgs84ToGcj02(ref lat, ref lon);
        }

        private GpsAnchor ResolveAnchor(string levelName)
        {
            if (!string.IsNullOrEmpty(ActiveGpsPreset))
            {
                if (string.Equals(ActiveGpsPreset, "custom", StringComparison.OrdinalIgnoreCase))
                {
                    return new GpsAnchor
                    {
                        Id = "custom",
                        Name = "Custom",
                        Lat = CustomAnchorLat,
                        Lon = CustomAnchorLon,
                        ApplyGcj02 = ForceGcj02
                    };
                }
                if (!string.Equals(ActiveGpsPreset, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    GpsAnchor chosen;
                    if (_anchors.TryGetValue(ActiveGpsPreset, out chosen))
                        return chosen;
                }
            }

            if (!string.IsNullOrEmpty(levelName))
            {
                GpsAnchor byLevel;
                if (_anchors.TryGetValue(levelName, out byLevel))
                    return byLevel;
            }
            return _anchors["default"];
        }

        public void WriteTelemetry(VehicleTelemetryInput v)
        {
            if (_telemetryView == null && !EnsureTelemetryOpen("BeamNG.drive"))
                return;

            DateTime now = DateTime.UtcNow;
            uint buttons = 0;
            int knob, zoom, vol, wheel;
            bool touchActive, touchDown;
            float touchX, touchY;
            uint bright, brightSeq;

            lock (_ctrlLock)
            {
                buttons = _heldButtons;
                List<uint> expired = null;
                foreach (KeyValuePair<uint, DateTime> kv in _pulseButtonUntil)
                {
                    if (now <= kv.Value)
                        buttons |= kv.Key;
                    else
                    {
                        if (expired == null) expired = new List<uint>();
                        expired.Add(kv.Key);
                    }
                }
                if (expired != null)
                {
                    for (int i = 0; i < expired.Count; i++)
                        _pulseButtonUntil.Remove(expired[i]);
                }

                knob = _knobSteps;
                zoom = _zoomSteps;
                vol = _volumeSteps;
                wheel = _wheelNotches;

                if (_touchActive && !_touchDown && now > _touchReleaseAt)
                    _touchActive = false;

                touchActive = _touchActive;
                touchDown = _touchDown;
                touchX = _touchX;
                touchY = _touchY;
                bright = _brightness;
                brightSeq = _brightnessSeq;
            }

            bool beamAlive = v != null && v.Connected && (now - v.LastReceivedUtc).TotalSeconds < 2.5;
            uint flags = BridgeConstants.FlagControls;

            if (touchActive)
                flags |= BridgeConstants.FlagTouch;

            double lat = 37.7749, lon = -122.4194, heading = 0.0, speed = 0.0;
            float rpm = 0f, redline = 7000f, throttle = 0f, brake = 0f, steer = 0f, topSpeed = 70f;
            int gear = 0;

            if (beamAlive)
            {
                speed = v.SpeedMs;
                rpm = v.Rpm;
                redline = v.Redline > 1000f && v.Redline <= 20000f ? v.Redline : 7000f;
                gear = v.Gear;
                throttle = Clamp01(v.Throttle);
                brake = Clamp01(v.Brake);
                steer = v.SteerDeg;
                topSpeed = v.TopSpeedMs > 1f ? v.TopSpeedMs : 70f;

                flags |= BridgeConstants.FlagRpm
                       | BridgeConstants.FlagGear
                       | BridgeConstants.FlagRedline
                       | BridgeConstants.FlagThrottle
                       | BridgeConstants.FlagBrake
                       | BridgeConstants.FlagSteer
                       | BridgeConstants.FlagTopSpeed;

                if (v.Paused)
                    flags |= BridgeConstants.FlagPaused;

                if (GpsEnabled)
                {
                    ComputeGps(v, out lat, out lon, out heading);
                    flags |= BridgeConstants.FlagPosition;
                }
                else
                {
                    flags |= BridgeConstants.FlagGauges;
                }

                if (AutoThemeEnabled)
                {
                    flags |= BridgeConstants.FlagTheme;
                    bool isNight = (v.TimeOfDay > 0.28 && v.TimeOfDay < 0.72);
                    if (v.LightsState > 0 || isNight)
                        flags |= BridgeConstants.FlagDark;
                }

                if (AutoPlayOnIgnition && v.IgnitionLevel >= 1 && v.Damage < 0.85f)
                    flags |= BridgeConstants.FlagPlay;

                if (!v.ScreenActive || v.IgnitionLevel <= 0 || v.Damage >= 0.85f)
                    flags |= BridgeConstants.FlagScreenOff;

                if (DisplayOverrideEnabled && v.ScreenWidth >= 400 && v.ScreenHeight >= 240)
                    flags |= BridgeConstants.FlagDisplay;

                if (SpatialAudioEnabled && v.HasHeadPose)
                    flags |= BridgeConstants.FlagHead | BridgeConstants.FlagCab;
            }

            int* seqPtr = (int*)&_telemetryView->Seq;
            Interlocked.Increment(ref *seqPtr); // odd = writing
            Thread.MemoryBarrier();

            _telemetryView->Magic = BridgeConstants.TelemetryMagic;
            _telemetryView->Version = BridgeConstants.Version;
            _telemetryView->Size = BridgeConstants.FileSize;
            _telemetryView->Flags = flags;

            _telemetryView->Gear = gear;
            _telemetryView->Speed = speed;
            _telemetryView->Heading = heading;
            _telemetryView->Latitude = lat;
            _telemetryView->Longitude = lon;
            _telemetryView->Rpm = rpm;
            _telemetryView->Redline = redline;
            _telemetryView->Throttle = throttle;
            _telemetryView->Brake = brake;
            _telemetryView->SteerDegrees = steer;
            _telemetryView->TopSpeed = topSpeed;

            _telemetryView->Buttons = buttons;
            _telemetryView->KnobSteps = knob;
            _telemetryView->ZoomSteps = zoom;
            _telemetryView->VolumeSteps = vol;
            _telemetryView->WheelNotches = wheel;

            if (touchActive)
            {
                _telemetryView->TouchX = touchX;
                _telemetryView->TouchY = touchY;
                _telemetryView->TouchDown = touchDown ? 1u : 0u;
            }
            else
            {
                _telemetryView->TouchDown = 0u;
            }

            if (beamAlive && DisplayOverrideEnabled)
            {
                uint dw = (uint)(v.ScreenWidth & ~1);
                uint dh = (uint)(v.ScreenHeight & ~1);
                _telemetryView->DisplayWidth = dw;
                _telemetryView->DisplayHeight = dh;
                _telemetryView->DisplayWidthMm = 220u;
                _telemetryView->DisplayHeightMm = 0;
                uint dispOpts = BridgeConstants.DisplayDockAuto | BridgeConstants.DisplayRounded;
                if (v.RightHandDrive) dispOpts |= BridgeConstants.DisplayRightHandDrive;
                _telemetryView->DisplayOptions = dispOpts;
            }

            if (bright > 0)
            {
                _telemetryView->Brightness = bright;
                _telemetryView->BrightnessSeq = brightSeq;
            }

            if (beamAlive && SpatialAudioEnabled && v.HasHeadPose)
            {
                _telemetryView->HeadX = v.HeadX;
                _telemetryView->HeadY = v.HeadY;
                _telemetryView->HeadZ = v.HeadZ;
                _telemetryView->HeadForwardX = v.HeadFwdX;
                _telemetryView->HeadForwardY = v.HeadFwdY;
                _telemetryView->HeadForwardZ = v.HeadFwdZ;
                _telemetryView->HeadUpX = v.HeadUpX;
                _telemetryView->HeadUpY = v.HeadUpY;
                _telemetryView->HeadUpZ = v.HeadUpZ;

                // Generous cabin box in mm relative to calibrated driver head rest position
                _telemetryView->CabLeft = -550;
                _telemetryView->CabRight = 1150;
                _telemetryView->CabBottom = -950;
                _telemetryView->CabTop = 450;
                _telemetryView->CabFront = -1050;
                _telemetryView->CabBack = 1350;
                // Natural outside-door 3-band EQ (only applied when camera leaves the cabin!)
                _telemetryView->CabLowDb = -2;
                _telemetryView->CabMidDb = -13;
                _telemetryView->CabHighDb = -22;
                _telemetryView->CabLowStep = 50;  // ~180 Hz
                _telemetryView->CabHighStep = 86; // ~1440 Hz
            }

            _telemetryCounter++;
            _telemetryView->Counter = _telemetryCounter;

            Thread.MemoryBarrier();
            Interlocked.Increment(ref *seqPtr); // even = committed
        }

        private static float Clamp01(float v)
        {
            if (float.IsNaN(v) || v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        // Standard WGS-84 -> GCJ-02 offset for China mainland maps (Amap / Gaode / Apple Maps CN)
        private static void Wgs84ToGcj02(ref double lat, ref double lon)
        {
            if (lon < 72.004 || lon > 137.8347 || lat < 0.8293 || lat > 55.8271)
                return;

            const double a = 6378245.0;
            const double ee = 0.00669342162296594323;
            double x = lon - 105.0;
            double y = lat - 35.0;

            double dLat = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * Math.Sqrt(Math.Abs(x));
            dLat += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
            dLat += (20.0 * Math.Sin(y * Math.PI) + 40.0 * Math.Sin(y / 3.0 * Math.PI)) * 2.0 / 3.0;
            dLat += (160.0 * Math.Sin(y / 12.0 * Math.PI) + 320.0 * Math.Sin(y * Math.PI / 30.0)) * 2.0 / 3.0;

            double dLon = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * Math.Sqrt(Math.Abs(x));
            dLon += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
            dLon += (20.0 * Math.Sin(x * Math.PI) + 40.0 * Math.Sin(x / 3.0 * Math.PI)) * 2.0 / 3.0;
            dLon += (150.0 * Math.Sin(x / 12.0 * Math.PI) + 300.0 * Math.Sin(x / 30.0 * Math.PI)) * 2.0 / 3.0;

            double radLat = lat / 180.0 * Math.PI;
            double magic = Math.Sin(radLat);
            magic = 1.0 - ee * magic * magic;
            double sqrtMagic = Math.Sqrt(magic);
            dLat = (dLat * 180.0) / ((a * (1.0 - ee)) / (magic * sqrtMagic) * Math.PI);
            dLon = (dLon * 180.0) / (a / sqrtMagic * Math.Cos(radLat) * Math.PI);

            lat += dLat;
            lon += dLon;
        }

        public void Dispose()
        {
            if (_statusView != null)
            {
                UnmapViewOfFile(new IntPtr(_statusView));
                _statusView = null;
            }
            if (_statusMapping != IntPtr.Zero)
            {
                CloseHandle(_statusMapping);
                _statusMapping = IntPtr.Zero;
            }
            if (_telemetryView != null)
            {
                UnmapViewOfFile(new IntPtr(_telemetryView));
                _telemetryView = null;
            }
            if (_telemetryMapping != IntPtr.Zero)
            {
                CloseHandle(_telemetryMapping);
                _telemetryMapping = IntPtr.Zero;
            }
        }
    }
}
