using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BeamCarPlayBridge
{
    public static class Program
    {
        private static volatile bool _stop = false;

        public static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            int httpPort = 28765;
            int udpPort = 28766;
            int luaTcpPort = 28767;
            int targetFps = 35;
            int jpegQuality = 82;
            bool runSelfTest = false;
            bool autoSetupChairPlay = true;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--selftest") runSelfTest = true;
                else if (a == "--no-autosetup") autoSetupChairPlay = false;
                else if (a == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out httpPort);
                else if (a == "--udp" && i + 1 < args.Length) int.TryParse(args[++i], out udpPort);
                else if (a == "--luatcp" && i + 1 < args.Length) int.TryParse(args[++i], out luaTcpPort);
                else if (a == "--fps" && i + 1 < args.Length) int.TryParse(args[++i], out targetFps);
                else if (a == "--quality" && i + 1 < args.Length) int.TryParse(args[++i], out jpegQuality);
            }

            // Always verify our 256-byte C struct offsets match ChairPlay's bridge_layout.h
            CpbTelemetry.VerifyStructLayouts();

            if (runSelfTest)
            {
                return RunAllSelfTests();
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            Console.WriteLine("============================================================");
            Console.WriteLine("  BeamCarPlay Bridge  (BeamNG.drive x ChairPlay v1)");
            Console.WriteLine("============================================================");
            Console.WriteLine(string.Format("  HTTP / WS Video : http://127.0.0.1:{0}/", httpPort));
            Console.WriteLine(string.Format("  UDP Telemetry   : 127.0.0.1:{0}", udpPort));
            Console.WriteLine(string.Format("  Lua TCP Video   : 127.0.0.1:{0}", luaTcpPort));
            Console.WriteLine(string.Format("  Target FPS / Q  : {0} fps / JPEG Q{1}", targetFps, jpegQuality));
            Console.WriteLine("  Press Ctrl+C to stop.");
            Console.WriteLine("============================================================");

            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                _stop = true;
            };

            BridgeState state = new BridgeState();
            using (SharedMemoryBridge shm = new SharedMemoryBridge())
            using (D3D11TextureCapture capture = new D3D11TextureCapture(jpegQuality))
            using (WebAndUdpServer server = new WebAndUdpServer(httpPort, udpPort, luaTcpPort, baseDir, state, shm))
            {
                shm.EnsureTelemetryOpen("BeamNG.drive");
                server.Start();

                uint configuredPid = 0;
                DateTime lastAutoSetupAttempt = DateTime.MinValue;
                DateTime lastStandbyRender = DateTime.MinValue;
                DateTime fpsWindowStart = DateTime.UtcNow;
                int framesInWindow = 0;
                int minFrameIntervalMs = Math.Max(14, 1000 / Math.Max(10, Math.Min(60, targetFps)));
                DateTime lastRealCaptureUtc = DateTime.MinValue;

                while (!_stop)
                {
                    DateTime loopStart = DateTime.UtcNow;

                    // 1. Read ChairPlay shared-memory status
                    ChairPlayStatusSnapshot cp = shm.ReadStatus();

                    // Auto-enable ChairPlay Integrations (bridge.picture + bridge.telemetry) with retry while ChairPlay HTTP boots
                    if (autoSetupChairPlay && cp.ChairPlayAlive && cp.UiPort > 0 && cp.ProducerPid != configuredPid)
                    {
                        if (cp.State != BridgeConstants.StateNone)
                        {
                            configuredPid = cp.ProducerPid;
                        }
                        else if ((loopStart - lastAutoSetupAttempt).TotalSeconds >= 2.0)
                        {
                            lastAutoSetupAttempt = loopStart;
                            string apiResp;
                            bool ok = ChairPlayApiClient.ConfigureIntegrations(cp.UiPort, false, out apiResp);
                            Console.WriteLine(string.Format("[Bridge] Auto-configured ChairPlay PID {0} (port {1}): ok={2} {3}",
                                cp.ProducerPid, cp.UiPort, ok, apiResp));
                            if (ok) configuredPid = cp.ProducerPid;
                        }
                    }

                    // 2. Write BeamNG telemetry + controls + GPS + 3D spatial head pose into ChairPlay.Telemetry.v1
                    VehicleTelemetryInput vehCopy;
                    double lat, lon, hdg;
                    float lastTx, lastTy;
                    DateTime lastTouchUtc;
                    lock (state.StatusLock)
                    {
                        state.ChairPlay = cp;
                        vehCopy = state.Vehicle;
                        shm.ComputeGps(vehCopy, out lat, out lon, out hdg);
                        state.GpsLat = lat;
                        state.GpsLon = lon;
                        state.GpsHeading = hdg;
                        lastTx = state.LastTouchX;
                        lastTy = state.LastTouchY;
                        lastTouchUtc = state.LastTouchUtc;
                    }
                    shm.WriteTelemetry(vehCopy);

                    // 3. Capture real CarPlay D3D11 shared texture (single-pass direct GPU -> JPEG, zero double decode!)
                    byte[] newJpeg = null;
                    byte[] newCompactJpeg = null;
                    int frameW = 0, frameH = 0;
                    bool isReal = false;

                    bool cpStreaming = cp.ChairPlayAlive &&
                                       (cp.State == BridgeConstants.StateFlowing || cp.State == BridgeConstants.StateFrozen) &&
                                       !string.IsNullOrEmpty(cp.TextureName);

                    if (cpStreaming)
                    {
                        if ((loopStart - lastRealCaptureUtc).TotalMilliseconds >= minFrameIntervalMs)
                        {
                            bool needFull = server.HasWebVideoClients();
                            // 0, 0 => keep 1:1 native ChairPlay resolution without downscaling!
                            bool captured = capture.TryCaptureFrame(
                                cp, !state.IsRealCarPlay, needFull, 0, 0,
                                out newJpeg, out newCompactJpeg, out frameW, out frameH);
                            if (captured)
                            {
                                lastRealCaptureUtc = loopStart;
                                isReal = true;
                            }
                            else if (state.IsRealCarPlay)
                            {
                                isReal = true; // still holding last real frame (CarPlay picture unchanged)
                            }
                            lock (state.StatusLock) { state.CaptureError = capture.LastError ?? ""; }
                        }
                        else if (state.IsRealCarPlay)
                        {
                            isReal = true;
                        }
                    }
                    else
                    {
                        // Standby card at ~4 FPS (or faster right after a touch ripple)
                        int standbyInterval = (loopStart - lastTouchUtc).TotalMilliseconds < 1000 ? 60 : 250;
                        if ((loopStart - lastStandbyRender).TotalMilliseconds >= standbyInterval)
                        {
                            int sw = 576;
                            int sh = 324;
                            newJpeg = capture.RenderStandbyCard(cp, vehCopy, lat, lon, lastTx, lastTy, lastTouchUtc, sw, sh);
                            newCompactJpeg = newJpeg;
                            frameW = sw;
                            frameH = sh;
                            lastStandbyRender = loopStart;
                        }
                    }

                    if (newCompactJpeg != null)
                    {
                        string compactB64 = Convert.ToBase64String(newCompactJpeg);

                        lock (state.FrameLock)
                        {
                            state.LatestJpeg = newJpeg ?? newCompactJpeg;
                            state.LatestCompactJpeg = newCompactJpeg;
                            state.LatestCompactBase64 = compactB64;
                            state.LatestWidth = frameW;
                            state.LatestHeight = frameH;
                            state.FrameSeq++;
                            state.IsRealCarPlay = isReal;
                        }
                        if (server.HasWebVideoClients())
                            server.BroadcastFrame(newJpeg ?? newCompactJpeg);
                        server.BroadcastLuaFrame(compactB64);
                        framesInWindow++;
                    }
                    else if (!cpStreaming)
                    {
                        lock (state.FrameLock) { state.IsRealCarPlay = false; }
                    }

                    double elapsedSec = (DateTime.UtcNow - fpsWindowStart).TotalSeconds;
                    if (elapsedSec >= 1.0)
                    {
                        lock (state.StatusLock) { state.BridgeFps = framesInWindow / elapsedSec; }
                        framesInWindow = 0;
                        fpsWindowStart = DateTime.UtcNow;
                    }

                    // ~60 Hz telemetry tick rate
                    int spentMs = (int)(DateTime.UtcNow - loopStart).TotalMilliseconds;
                    int sleepMs = 16 - spentMs;
                    if (sleepMs > 0) Thread.Sleep(sleepMs);
                }
            }

            Console.WriteLine("[Bridge] Stopped cleanly.");
            return 0;
        }

        private static int RunAllSelfTests()
        {
            Console.WriteLine("[SelfTest] 1/4 Verifying 256-byte ChairPlay struct offsets...");
            CpbTelemetry.VerifyStructLayouts();
            Console.WriteLine("[SelfTest] Struct layout check PASSED (256 bytes, all offsets match bridge_layout.h).");

            Console.WriteLine("[SelfTest] 2/4 Running live GPU D3D11 Named Shared Texture round-trip test...");
            D3D11TextureCapture.RunGpuSharedTextureSelfTest();

            Console.WriteLine("[SelfTest] 3/4 Testing SharedMemory Telemetry writer & GPS projection...");
            using (SharedMemoryBridge shm = new SharedMemoryBridge())
            {
                if (!shm.EnsureTelemetryOpen("BeamNG.SelfTest"))
                    throw new Exception("EnsureTelemetryOpen failed");

                VehicleTelemetryInput sample = new VehicleTelemetryInput
                {
                    Connected = true,
                    LastReceivedUtc = DateTime.UtcNow,
                    LevelName = "west_coast_usa",
                    PosX = 150.0,
                    PosY = 250.0,
                    HeadingDeg = 45.0,
                    SpeedMs = 25.0,
                    Rpm = 3500f,
                    Gear = 3,
                    IgnitionLevel = 2
                };
                double lat, lon, hdg;
                shm.ComputeGps(sample, out lat, out lon, out hdg);
                if (lat < 37.77 || lat > 37.78 || lon > -122.41 || lon < -122.43)
                    throw new Exception("GPS projection out of expected range");
                shm.WriteTelemetry(sample);
                Console.WriteLine(string.Format("[SelfTest] Telemetry + GPS OK! (San Francisco anchor -> {0:F6}, {1:F6}, hdg={2:F1})", lat, lon, hdg));

                Console.WriteLine("[SelfTest] 4/4 Testing HTTP + /status + /frame.jpg + UDP telemetry loopback...");
                BridgeState st = new BridgeState();
                using (D3D11TextureCapture cap = new D3D11TextureCapture(80))
                using (WebAndUdpServer srv = new WebAndUdpServer(28795, 28796, 28797, AppDomain.CurrentDomain.BaseDirectory, st, shm))
                {
                    st.LatestJpeg = cap.RenderStandbyCard(new ChairPlayStatusSnapshot(), sample, lat, lon, 0.5f, 0.5f, DateTime.MinValue, 640, 320);
                    st.LatestCompactJpeg = cap.EncodeCompactForBeamNg(st.LatestJpeg, 640, 360);
                    st.LatestCompactBase64 = Convert.ToBase64String(st.LatestCompactJpeg);
                    st.LatestWidth = 640;
                    st.LatestHeight = 320;
                    st.FrameSeq = 1;
                    srv.Start();
                    Thread.Sleep(150);

                    // Lua TCP Base64 frame stream check
                    using (TcpClient tc = new TcpClient("127.0.0.1", 28797))
                    using (StreamReader sr = new StreamReader(tc.GetStream(), Encoding.ASCII))
                    {
                        tc.ReceiveTimeout = 2000;
                        string line = sr.ReadLine();
                        byte[] decoded = Convert.FromBase64String(line);
                        if (decoded.Length < 500 || decoded[0] != 0xFF || decoded[1] != 0xD8)
                            throw new Exception("Invalid Lua TCP Base64 JPEG frame");
                        Console.WriteLine(string.Format("[SelfTest] Lua TCP Base64 frame stream OK ({0} bytes JPEG -> {1} chars base64).", decoded.Length, line.Length));
                    }

                    // UDP telemetry loopback
                    using (UdpClient u = new UdpClient())
                    {
                        u.Client.ReceiveTimeout = 2000;
                        byte[] pkt = Encoding.UTF8.GetBytes("{\"type\":\"telemetry\",\"level\":\"italy\",\"x\":10,\"y\":20,\"spd\":20.5,\"rpm\":4200,\"gear\":4,\"ign\":2}");
                        u.Send(pkt, pkt.Length, "127.0.0.1", 28796);
                        IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                        byte[] reply = u.Receive(ref ep);
                        string replyStr = Encoding.UTF8.GetString(reply);
                        JavaScriptSerializer jss = new JavaScriptSerializer();
                        System.Collections.Generic.Dictionary<string, object> parsedReply =
                            jss.Deserialize<System.Collections.Generic.Dictionary<string, object>>(replyStr);
                        if (parsedReply == null || !parsedReply.ContainsKey("cpAlive") || !parsedReply.ContainsKey("lon"))
                            throw new Exception("Unexpected UDP reply: " + replyStr);
                        Console.WriteLine("[SelfTest] UDP telemetry loopback OK: " + replyStr);
                    }

                    // HTTP /status and /frame.jpg
                    using (WebClient wc = new WebClient())
                    {
                        wc.Proxy = null;
                        string statusJson = wc.DownloadString("http://127.0.0.1:28795/status");
                        JavaScriptSerializer jss2 = new JavaScriptSerializer();
                        System.Collections.Generic.Dictionary<string, object> parsedStatus =
                            jss2.Deserialize<System.Collections.Generic.Dictionary<string, object>>(statusJson);
                        if (parsedStatus == null || !statusJson.Contains("\"italy\"") || !statusJson.Contains("\"beamngConnected\":true"))
                            throw new Exception("Unexpected /status JSON: " + statusJson);
                        byte[] jpg = wc.DownloadData("http://127.0.0.1:28795/frame.jpg");
                        if (jpg.Length < 1000 || jpg[0] != 0xFF || jpg[1] != 0xD8)
                            throw new Exception("Invalid /frame.jpg response");
                        Console.WriteLine(string.Format("[SelfTest] HTTP /status & /frame.jpg OK ({0} bytes JPEG).", jpg.Length));
                    }
                }
            }

            Console.WriteLine("[SelfTest] ALL 4 SELF-TESTS PASSED!");
            return 0;
        }
    }
}
