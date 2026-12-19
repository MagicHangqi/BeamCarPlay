using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BeamCarPlayBridge
{
    public sealed class BridgeState
    {
        public readonly object FrameLock = new object();
        public byte[] LatestJpeg;
        public byte[] LatestCompactJpeg;
        public string LatestCompactBase64;
        public int LatestWidth;
        public int LatestHeight;
        public long FrameSeq;
        public bool IsRealCarPlay;

        public readonly object StatusLock = new object();
        public ChairPlayStatusSnapshot ChairPlay = new ChairPlayStatusSnapshot();
        public VehicleTelemetryInput Vehicle = new VehicleTelemetryInput();
        public double GpsLat = 37.7749;
        public double GpsLon = -122.4194;
        public double GpsHeading = 0.0;
        public float LastTouchX = 0.5f;
        public float LastTouchY = 0.5f;
        public DateTime LastTouchUtc = DateTime.MinValue;
        public string CaptureError = "";
        public double BridgeFps = 0.0;
    }

    public sealed class WebAndUdpServer : IDisposable
    {
        private readonly int _httpPort;
        private readonly int _udpPort;
        private readonly int _luaTcpPort;
        private readonly string _baseDir;
        private readonly BridgeState _state;
        private readonly SharedMemoryBridge _shm;

        private TcpListener _tcp;
        private TcpListener _luaTcp;
        private UdpClient _udp;
        private volatile bool _running;
        private Thread _acceptThread;
        private Thread _luaAcceptThread;
        private Thread _udpThread;

        private readonly object _wsLock = new object();
        private readonly List<WsVideoClient> _videoClients = new List<WsVideoClient>();
        private readonly object _luaLock = new object();
        private readonly List<LuaFrameClient> _luaClients = new List<LuaFrameClient>();

        private sealed class LuaFrameClient
        {
            public TcpClient Tcp;
            public NetworkStream Stream;
            public readonly object WriteLock = new object();
            public volatile bool Alive = true;
            public volatile bool Sending = false;
        }

        private sealed class WsVideoClient
        {
            public TcpClient Tcp;
            public NetworkStream Stream;
            public readonly object WriteLock = new object();
            public volatile bool Alive = true;
            public volatile bool Sending = false;
        }

        public WebAndUdpServer(int httpPort, int udpPort, int luaTcpPort, string baseDir, BridgeState state, SharedMemoryBridge shm)
        {
            _httpPort = httpPort;
            _udpPort = udpPort;
            _luaTcpPort = luaTcpPort;
            _baseDir = baseDir;
            _state = state;
            _shm = shm;
        }

        public void Start()
        {
            _running = true;

            _tcp = new TcpListener(IPAddress.Loopback, _httpPort);
            _tcp.Start(64);
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "HttpWsAccept" };
            _acceptThread.Start();

            _luaTcp = new TcpListener(IPAddress.Loopback, _luaTcpPort);
            _luaTcp.Start(16);
            _luaAcceptThread = new Thread(LuaAcceptLoop) { IsBackground = true, Name = "LuaFrameAccept" };
            _luaAcceptThread.Start();

            _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, _udpPort));
            _udpThread = new Thread(UdpLoop) { IsBackground = true, Name = "UdpTelemetry" };
            _udpThread.Start();
        }

        public void BroadcastLuaFrame(string base64Jpeg)
        {
            if (string.IsNullOrEmpty(base64Jpeg)) return;
            LuaFrameClient[] snapshot;
            lock (_luaLock)
            {
                if (_luaClients.Count == 0) return;
                snapshot = _luaClients.ToArray();
            }

            byte[] lineBytes = Encoding.ASCII.GetBytes(base64Jpeg + "\n");
            for (int i = 0; i < snapshot.Length; i++)
            {
                LuaFrameClient c = snapshot[i];
                if (!c.Alive || c.Sending) continue;
                c.Sending = true;
                ThreadPool.QueueUserWorkItem(SendLuaFrameWork, new object[] { c, lineBytes });
            }
        }

        private void SendLuaFrameWork(object arg)
        {
            object[] pair = (object[])arg;
            LuaFrameClient c = (LuaFrameClient)pair[0];
            byte[] data = (byte[])pair[1];
            try
            {
                lock (c.WriteLock)
                {
                    if (c.Alive)
                    {
                        c.Stream.Write(data, 0, data.Length);
                    }
                }
            }
            catch
            {
                c.Alive = false;
                RemoveLuaClient(c);
            }
            finally
            {
                c.Sending = false;
            }
        }

        private void RemoveLuaClient(LuaFrameClient c)
        {
            lock (_luaLock) { _luaClients.Remove(c); }
            try { c.Tcp.Close(); } catch { }
        }

        private void LuaAcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _luaTcp.AcceptTcpClient();
                    client.NoDelay = true;
                    client.SendTimeout = 2000;
                    LuaFrameClient lc = new LuaFrameClient { Tcp = client, Stream = client.GetStream() };
                    lock (_luaLock) { _luaClients.Add(lc); }

                    // Push current frame immediately on connect so 3D screen lights up instantly
                    string initB64;
                    lock (_state.FrameLock) { initB64 = _state.LatestCompactBase64; }
                    if (!string.IsNullOrEmpty(initB64))
                    {
                        byte[] initBytes = Encoding.ASCII.GetBytes(initB64 + "\n");
                        ThreadPool.QueueUserWorkItem(SendLuaFrameWork, new object[] { lc, initBytes });
                    }
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(50);
                }
            }
        }

        public bool HasWebVideoClients()
        {
            lock (_wsLock) { return _videoClients.Count > 0; }
        }

        public void BroadcastFrame(byte[] jpegBytes)
        {
            if (jpegBytes == null || jpegBytes.Length == 0) return;

            WsVideoClient[] snapshot;
            lock (_wsLock)
            {
                if (_videoClients.Count == 0) return;
                snapshot = _videoClients.ToArray();
            }

            byte[] wsPacket = BuildWsFrame(0x82, jpegBytes, 0, jpegBytes.Length); // binary frame
            for (int i = 0; i < snapshot.Length; i++)
            {
                WsVideoClient c = snapshot[i];
                if (!c.Alive || c.Sending) continue; // drop frame for slow client rather than lagging
                c.Sending = true;
                ThreadPool.QueueUserWorkItem(SendVideoWork, new object[] { c, wsPacket });
            }
        }

        private void SendVideoWork(object arg)
        {
            object[] pair = (object[])arg;
            WsVideoClient c = (WsVideoClient)pair[0];
            byte[] packet = (byte[])pair[1];
            try
            {
                lock (c.WriteLock)
                {
                    if (c.Alive)
                    {
                        c.Stream.Write(packet, 0, packet.Length);
                    }
                }
            }
            catch
            {
                c.Alive = false;
                RemoveVideoClient(c);
            }
            finally
            {
                c.Sending = false;
            }
        }

        private void RemoveVideoClient(WsVideoClient c)
        {
            lock (_wsLock) { _videoClients.Remove(c); }
            try { c.Tcp.Close(); } catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _tcp.AcceptTcpClient();
                    client.NoDelay = true;
                    ThreadPool.QueueUserWorkItem(HandleTcpClient, client);
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(50);
                }
            }
        }

        private void HandleTcpClient(object stateObj)
        {
            TcpClient client = (TcpClient)stateObj;
            bool keepOpen = false;
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 5000;
                NetworkStream stream = client.GetStream();

                string requestLine;
                Dictionary<string, string> headers;
                byte[] body;
                if (!ReadHttpRequest(stream, out requestLine, out headers, out body))
                    return;

                string[] parts = requestLine.Split(' ');
                if (parts.Length < 2) return;
                string method = parts[0].ToUpperInvariant();
                string rawTarget = parts[1];
                int qIdx = rawTarget.IndexOf('?');
                string path = qIdx >= 0 ? rawTarget.Substring(0, qIdx) : rawTarget;

                if (method == "OPTIONS")
                {
                    WriteHttpResponse(stream, "204 No Content", "text/plain", new byte[0]);
                    return;
                }

                string upgrade;
                if (headers.TryGetValue("upgrade", out upgrade) &&
                    upgrade.IndexOf("websocket", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string wsKey;
                    if (!headers.TryGetValue("sec-websocket-key", out wsKey))
                    {
                        WriteHttpText(stream, "400 Bad Request", "text/plain", "Missing Sec-WebSocket-Key");
                        return;
                    }
                    CompleteWsHandshake(stream, wsKey);
                    client.ReceiveTimeout = 0;

                    if (path == "/ws/video")
                    {
                        keepOpen = true;
                        HandleVideoWebSocket(client, stream);
                    }
                    else if (path == "/ws/control")
                    {
                        keepOpen = true;
                        HandleControlWebSocket(client, stream);
                    }
                    else
                    {
                        byte[] closeFrame = BuildWsFrame(0x88, new byte[0], 0, 0);
                        stream.Write(closeFrame, 0, closeFrame.Length);
                    }
                    return;
                }

                if (path == "/" || path == "/index.html")
                {
                    WriteHttpText(stream, "200 OK", "text/html; charset=utf-8", BuildDashboardHtml());
                    return;
                }
                if (path == "/status")
                {
                    WriteHttpText(stream, "200 OK", "application/json; charset=utf-8", BuildStatusJson());
                    return;
                }
                if (path == "/frame.jpg")
                {
                    byte[] jpg;
                    lock (_state.FrameLock) { jpg = _state.LatestJpeg; }
                    if (jpg == null || jpg.Length == 0)
                        WriteHttpText(stream, "503 Service Unavailable", "text/plain", "No frame yet");
                    else
                        WriteHttpResponse(stream, "200 OK", "image/jpeg", jpg);
                    return;
                }
                if (path == "/mjpeg")
                {
                    keepOpen = true;
                    HandleMjpegStream(client, stream);
                    return;
                }
                if (path == "/api/control" && method == "POST")
                {
                    string json = Encoding.UTF8.GetString(body ?? new byte[0]);
                    string res = HandleControlJson(json);
                    WriteHttpText(stream, "200 OK", "application/json; charset=utf-8", res);
                    return;
                }
                if (path == "/api/config" && method == "POST")
                {
                    string json = Encoding.UTF8.GetString(body ?? new byte[0]);
                    string res = HandleConfigJson(json);
                    WriteHttpText(stream, "200 OK", "application/json; charset=utf-8", res);
                    return;
                }
                if (path == "/api/chairplay/setup" && method == "POST")
                {
                    uint uiPort;
                    lock (_state.StatusLock) { uiPort = _state.ChairPlay.UiPort; }
                    string resp;
                    bool ok = ChairPlayApiClient.ConfigureIntegrations(uiPort, false, out resp);
                    string outJson = string.Format("{{\"ok\":{0},\"response\":{1}}}",
                        ok ? "true" : "false", EscapeJsonString(resp));
                    WriteHttpText(stream, ok ? "200 OK" : "502 Bad Gateway", "application/json; charset=utf-8", outJson);
                    return;
                }
                if (path == "/api/chairplay/launch" && method == "POST")
                {
                    string msg;
                    bool ok = ChairPlayApiClient.LaunchChairPlay(_baseDir, false, out msg);
                    string outJson = string.Format("{{\"ok\":{0},\"message\":{1}}}",
                        ok ? "true" : "false", EscapeJsonString(msg));
                    WriteHttpText(stream, ok ? "200 OK" : "500 Internal Server Error", "application/json; charset=utf-8", outJson);
                    return;
                }

                WriteHttpText(stream, "404 Not Found", "application/json", "{\"error\":\"not_found\"}");
            }
            catch
            {
            }
            finally
            {
                if (!keepOpen)
                {
                    try { client.Close(); } catch { }
                }
            }
        }

        private void HandleVideoWebSocket(TcpClient tcp, NetworkStream stream)
        {
            WsVideoClient vc = new WsVideoClient { Tcp = tcp, Stream = stream };
            lock (_wsLock) { _videoClients.Add(vc); }

            try
            {
                // Push current frame immediately on connect
                byte[] initJpg;
                lock (_state.FrameLock) { initJpg = _state.LatestJpeg; }
                if (initJpg != null && initJpg.Length > 0)
                {
                    byte[] pkt = BuildWsFrame(0x82, initJpg, 0, initJpg.Length);
                    lock (vc.WriteLock) { stream.Write(pkt, 0, pkt.Length); }
                }

                // Read loop for ping/pong/close (and optional touch commands over the same WS!)
                while (_running && vc.Alive)
                {
                    byte opcode;
                    byte[] payload;
                    if (!ReadWsMessage(stream, out opcode, out payload))
                        break;

                    if (opcode == 0x8) break; // close
                    if (opcode == 0x9) // ping -> pong
                    {
                        byte[] pong = BuildWsFrame(0x8A, payload, 0, payload.Length);
                        lock (vc.WriteLock) { stream.Write(pong, 0, pong.Length); }
                    }
                    else if (opcode == 0x1 && payload.Length > 0)
                    {
                        HandleControlJson(Encoding.UTF8.GetString(payload));
                    }
                }
            }
            catch
            {
            }
            finally
            {
                vc.Alive = false;
                RemoveVideoClient(vc);
            }
        }

        private void HandleControlWebSocket(TcpClient tcp, NetworkStream stream)
        {
            try
            {
                byte[] initStatus = Encoding.UTF8.GetBytes(BuildStatusJson());
                byte[] initPkt = BuildWsFrame(0x81, initStatus, 0, initStatus.Length);
                stream.Write(initPkt, 0, initPkt.Length);

                while (_running)
                {
                    byte opcode;
                    byte[] payload;
                    if (!ReadWsMessage(stream, out opcode, out payload))
                        break;

                    if (opcode == 0x8) break;
                    if (opcode == 0x9)
                    {
                        byte[] pong = BuildWsFrame(0x8A, payload, 0, payload.Length);
                        stream.Write(pong, 0, pong.Length);
                    }
                    else if (opcode == 0x1)
                    {
                        string text = Encoding.UTF8.GetString(payload);
                        string reply = HandleControlJson(text);
                        byte[] rb = Encoding.UTF8.GetBytes(reply);
                        byte[] pkt = BuildWsFrame(0x81, rb, 0, rb.Length);
                        stream.Write(pkt, 0, pkt.Length);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                try { tcp.Close(); } catch { }
            }
        }

        private void HandleMjpegStream(TcpClient tcp, NetworkStream stream)
        {
            try
            {
                string hdr =
                    "HTTP/1.1 200 OK\r\n" +
                    "Access-Control-Allow-Origin: *\r\n" +
                    "Cache-Control: no-cache, no-store, must-revalidate\r\n" +
                    "Pragma: no-cache\r\n" +
                    "Connection: close\r\n" +
                    "Content-Type: multipart/x-mixed-replace; boundary=beamcarplay\r\n\r\n";
                byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
                stream.Write(hdrBytes, 0, hdrBytes.Length);

                long lastSeq = -1;
                while (_running)
                {
                    byte[] jpg = null;
                    long seq;
                    lock (_state.FrameLock)
                    {
                        seq = _state.FrameSeq;
                        if (seq != lastSeq) jpg = _state.LatestJpeg;
                    }

                    if (jpg != null && jpg.Length > 0)
                    {
                        lastSeq = seq;
                        string partHdr = string.Format(
                            "--beamcarplay\r\nContent-Type: image/jpeg\r\nContent-Length: {0}\r\n\r\n",
                            jpg.Length);
                        byte[] phBytes = Encoding.ASCII.GetBytes(partHdr);
                        stream.Write(phBytes, 0, phBytes.Length);
                        stream.Write(jpg, 0, jpg.Length);
                        stream.Write(new byte[] { 13, 10 }, 0, 2);
                        stream.Flush();
                    }
                    else
                    {
                        Thread.Sleep(16);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                try { tcp.Close(); } catch { }
            }
        }

        private void UdpLoop()
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                try
                {
                    byte[] data = _udp.Receive(ref remote);
                    if (data == null || data.Length == 0) continue;
                    string msg = Encoding.UTF8.GetString(data);
                    Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(msg);
                    if (dict == null) continue;

                    string kind = GetString(dict, "type", "telemetry");
                    if (kind == "telemetry")
                    {
                        ApplyVehicleTelemetry(dict);
                        // Reply compact status packet back to BeamNG Lua
                        string reply = BuildCompactLuaReplyJson();
                        byte[] rb = Encoding.UTF8.GetBytes(reply);
                        _udp.Send(rb, rb.Length, remote);
                    }
                    else if (kind == "control")
                    {
                        HandleControlDict(dict);
                    }
                    else if (kind == "config")
                    {
                        HandleConfigDict(dict);
                    }
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void ApplyVehicleTelemetry(Dictionary<string, object> d)
        {
            lock (_state.StatusLock)
            {
                VehicleTelemetryInput v = _state.Vehicle;
                v.Connected = true;
                v.LastReceivedUtc = DateTime.UtcNow;

                v.LevelName = GetString(d, "level", v.LevelName);
                v.VehicleName = GetString(d, "veh", v.VehicleName);
                v.PosX = GetDouble(d, "x", v.PosX);
                v.PosY = GetDouble(d, "y", v.PosY);
                v.PosZ = GetDouble(d, "z", v.PosZ);
                v.HeadingDeg = GetDouble(d, "hdg", v.HeadingDeg);

                if (d.ContainsKey("lat") && d.ContainsKey("lon"))
                {
                    v.HasGeoOverride = true;
                    v.GeoLat = GetDouble(d, "lat", 0.0);
                    v.GeoLon = GetDouble(d, "lon", 0.0);
                }
                else
                {
                    v.HasGeoOverride = false;
                }

                v.SpeedMs = GetDouble(d, "spd", v.SpeedMs);
                v.Rpm = (float)GetDouble(d, "rpm", v.Rpm);
                v.Redline = (float)GetDouble(d, "redline", v.Redline);
                v.Gear = GetInt(d, "gear", v.Gear);
                v.Throttle = (float)GetDouble(d, "thr", v.Throttle);
                v.Brake = (float)GetDouble(d, "brk", v.Brake);
                v.SteerDeg = (float)GetDouble(d, "steer", v.SteerDeg);
                v.TopSpeedMs = (float)GetDouble(d, "topSpd", v.TopSpeedMs);
                v.Paused = GetBool(d, "paused", false);

                v.IgnitionLevel = GetInt(d, "ign", v.IgnitionLevel);
                v.LightsState = GetInt(d, "lights", v.LightsState);
                v.TimeOfDay = GetDouble(d, "tod", v.TimeOfDay);
                v.Reverse = GetBool(d, "rev", v.Gear < 0);
                v.Damage = (float)GetDouble(d, "dmg", v.Damage);
                v.PeakG = (float)GetDouble(d, "g", v.PeakG);
                v.ScreenActive = GetBool(d, "scrOn", true);
                v.RightHandDrive = GetBool(d, "rhd", false);
                v.ScreenWidth = GetInt(d, "scrW", v.ScreenWidth);
                v.ScreenHeight = GetInt(d, "scrH", v.ScreenHeight);

                if (d.ContainsKey("hx") && d.ContainsKey("hfx"))
                {
                    v.HasHeadPose = true;
                    v.HeadX = (float)GetDouble(d, "hx", 0.0);
                    v.HeadY = (float)GetDouble(d, "hy", 0.0);
                    v.HeadZ = (float)GetDouble(d, "hz", 0.0);
                    v.HeadFwdX = (float)GetDouble(d, "hfx", 0.0);
                    v.HeadFwdY = (float)GetDouble(d, "hfy", 0.0);
                    v.HeadFwdZ = (float)GetDouble(d, "hfz", -1.0);
                    v.HeadUpX = (float)GetDouble(d, "hux", 0.0);
                    v.HeadUpY = (float)GetDouble(d, "huy", 1.0);
                    v.HeadUpZ = (float)GetDouble(d, "huz", 0.0);
                }
                else
                {
                    v.HasHeadPose = false;
                }
            }
        }

        private string HandleControlJson(string json)
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(json);
                if (d == null) return "{\"ok\":false,\"error\":\"invalid_json\"}";
                HandleControlDict(d);
                return "{\"ok\":true}";
            }
            catch (Exception ex)
            {
                return string.Format("{{\"ok\":false,\"error\":{0}}}", EscapeJsonString(ex.Message));
            }
        }

        private void HandleControlDict(Dictionary<string, object> d)
        {
            string action = GetString(d, "action", GetString(d, "type", ""));
            switch (action.ToLowerInvariant())
            {
                case "touch":
                    float tx = (float)GetDouble(d, "x", 0.5);
                    float ty = (float)GetDouble(d, "y", 0.5);
                    bool down = GetBool(d, "down", true);
                    _shm.SetTouch(tx, ty, down);
                    lock (_state.StatusLock)
                    {
                        _state.LastTouchX = tx;
                        _state.LastTouchY = ty;
                        _state.LastTouchUtc = DateTime.UtcNow;
                    }
                    break;

                case "tap":
                    float tapX = (float)GetDouble(d, "x", 0.5);
                    float tapY = (float)GetDouble(d, "y", 0.5);
                    _shm.SetTouch(tapX, tapY, true);
                    lock (_state.StatusLock)
                    {
                        _state.LastTouchX = tapX;
                        _state.LastTouchY = tapY;
                        _state.LastTouchUtc = DateTime.UtcNow;
                    }
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        Thread.Sleep(70);
                        _shm.SetTouch(tapX, tapY, false);
                    });
                    break;

                case "button":
                    uint mask = BridgeConstants.ButtonFromName(GetString(d, "name", GetString(d, "btn", "")));
                    if (d.ContainsKey("down"))
                        _shm.SetButtonState(mask, GetBool(d, "down", false));
                    else
                        _shm.PulseButton(mask, GetInt(d, "ms", 90));
                    break;

                case "pulse":
                    uint pMask = BridgeConstants.ButtonFromName(GetString(d, "name", GetString(d, "btn", "")));
                    _shm.PulseButton(pMask, GetInt(d, "ms", 90));
                    break;

                case "knob":
                    _shm.AddKnobSteps(GetInt(d, "delta", 0));
                    break;

                case "zoom":
                    _shm.AddZoomSteps(GetInt(d, "delta", 0));
                    break;

                case "volume":
                    _shm.AddVolumeSteps(GetInt(d, "delta", 0));
                    break;

                case "wheel":
                    _shm.AddWheelNotches(GetInt(d, "delta", 0));
                    break;

                case "brightness":
                    _shm.SetBrightness((uint)Math.Max(1, Math.Min(100, GetInt(d, "percent", 100))));
                    break;

                case "launch_chairplay":
                    string launchMsg;
                    ChairPlayApiClient.LaunchChairPlay(_baseDir, false, out launchMsg);
                    Console.WriteLine("[Bridge] UDP launch_chairplay: " + launchMsg);
                    break;

                case "setup_chairplay":
                    uint port;
                    lock (_state.StatusLock) { port = _state.ChairPlay.UiPort; }
                    string setupResp;
                    ChairPlayApiClient.ConfigureIntegrations(port, false, out setupResp);
                    Console.WriteLine("[Bridge] UDP setup_chairplay: " + setupResp);
                    break;

                case "set_touch_swipe":
                    uint tPort;
                    lock (_state.StatusLock) { tPort = _state.ChairPlay.UiPort; }
                    string tResp;
                    ChairPlayApiClient.PostApi(tPort, "settings", "{\"changes\":{\"display.touch\":\"swipe\"}}", out tResp);
                    Console.WriteLine("[Bridge] UDP set_touch_swipe: " + tResp);
                    break;
            }
        }

        private string HandleConfigJson(string json)
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(json);
                if (d == null) return "{\"ok\":false,\"error\":\"invalid_json\"}";
                HandleConfigDict(d);
                return BuildStatusJson();
            }
            catch (Exception ex)
            {
                return string.Format("{{\"ok\":false,\"error\":{0}}}", EscapeJsonString(ex.Message));
            }
        }

        private void HandleConfigDict(Dictionary<string, object> d)
        {
            if (d.ContainsKey("gpsEnabled")) _shm.GpsEnabled = GetBool(d, "gpsEnabled", true);
            if (d.ContainsKey("gpsPreset")) _shm.ActiveGpsPreset = GetString(d, "gpsPreset", "auto");
            if (d.ContainsKey("customLat")) _shm.CustomAnchorLat = GetDouble(d, "customLat", _shm.CustomAnchorLat);
            if (d.ContainsKey("customLon")) _shm.CustomAnchorLon = GetDouble(d, "customLon", _shm.CustomAnchorLon);
            if (d.ContainsKey("forceGcj02")) _shm.ForceGcj02 = GetBool(d, "forceGcj02", false);
            if (d.ContainsKey("autoTheme")) _shm.AutoThemeEnabled = GetBool(d, "autoTheme", true);
            if (d.ContainsKey("spatialAudio")) _shm.SpatialAudioEnabled = GetBool(d, "spatialAudio", true);
            if (d.ContainsKey("autoPlay")) _shm.AutoPlayOnIgnition = GetBool(d, "autoPlay", false);
            if (d.ContainsKey("displayOverride")) _shm.DisplayOverrideEnabled = GetBool(d, "displayOverride", false);
        }

        private string BuildCompactLuaReplyJson()
        {
            lock (_state.StatusLock)
            {
                ChairPlayStatusSnapshot cp = _state.ChairPlay;
                return string.Format(CultureInfo.InvariantCulture,
                    "{{\"cpAlive\":{0},\"cpState\":{1},\"cpScreen\":{2},\"cpW\":{3},\"cpH\":{4},\"cpFps\":{5},\"real\":{6},\"lat\":{7:F6},\"lon\":{8:F6} }}",
                    cp.ChairPlayAlive ? "true" : "false",
                    cp.State,
                    cp.Screen,
                    cp.Width,
                    cp.Height,
                    cp.StreamFps,
                    _state.IsRealCarPlay ? "true" : "false",
                    _state.GpsLat,
                    _state.GpsLon);
            }
        }

        private string BuildStatusJson()
        {
            lock (_state.StatusLock)
            {
                ChairPlayStatusSnapshot cp = _state.ChairPlay;
                VehicleTelemetryInput v = _state.Vehicle;
                bool beamAlive = v.Connected && (DateTime.UtcNow - v.LastReceivedUtc).TotalSeconds < 2.5;

                StringBuilder sb = new StringBuilder(1024);
                sb.Append("{");
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"chairplayAlive\":{0},", cp.ChairPlayAlive ? "true" : "false");
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"state\":{0},\"stateName\":{1},", cp.State, EscapeJsonString(BridgeConstants.StateToString(cp.State)));
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"isRealCarPlay\":{0},", _state.IsRealCarPlay ? "true" : "false");
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"width\":{0},\"height\":{1},\"streamFps\":{2},\"bridgeFps\":{3:F1},",
                    _state.LatestWidth, _state.LatestHeight, cp.StreamFps, _state.BridgeFps);
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"screen\":{0},\"uiPort\":{1},\"appVersion\":{2},\"producerPid\":{3},",
                    cp.Screen, cp.UiPort, EscapeJsonString(cp.AppVersion), cp.ProducerPid);
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"captureError\":{0},", EscapeJsonString(_state.CaptureError));
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"beamngConnected\":{0},\"level\":{1},\"vehicle\":{2},",
                    beamAlive ? "true" : "false", EscapeJsonString(v.LevelName), EscapeJsonString(v.VehicleName));
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"speedKmh\":{0:F1},\"rpm\":{1:F0},\"gear\":{2},\"ignition\":{3},\"reverse\":{4},\"damage\":{5:F2},",
                    Math.Abs(v.SpeedMs * 3.6), v.Rpm, v.Gear, v.IgnitionLevel, v.Reverse ? "true" : "false", v.Damage);
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"gps\":{{\"enabled\":{0},\"preset\":{1},\"gcj02\":{2},\"lat\":{3:F6},\"lon\":{4:F6},\"heading\":{5:F1} }},",
                    _shm.GpsEnabled ? "true" : "false", EscapeJsonString(_shm.ActiveGpsPreset),
                    _shm.ForceGcj02 ? "true" : "false", _state.GpsLat, _state.GpsLon, _state.GpsHeading);
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"config\":{{\"autoTheme\":{0},\"spatialAudio\":{1},\"autoPlay\":{2},\"displayOverride\":{3} }}",
                    _shm.AutoThemeEnabled ? "true" : "false", _shm.SpatialAudioEnabled ? "true" : "false",
                    _shm.AutoPlayOnIgnition ? "true" : "false", _shm.DisplayOverrideEnabled ? "true" : "false");
                sb.Append("}");
                return sb.ToString();
            }
        }

        private string BuildDashboardHtml()
        {
            return @"<!doctype html>
<html lang='zh-CN'>
<head>
<meta charset='utf-8'>
<title>BeamCarPlay Bridge Console</title>
<style>
  body { margin:0; background:#0b0f18; color:#e6edf7; font-family:'Segoe UI',sans-serif; display:flex; flex-direction:column; align-items:center; padding:18px; }
  .bar { width:min(960px,96vw); display:flex; justify-content:space-between; align-items:center; margin-bottom:12px; gap:10px; flex-wrap:wrap; }
  .pill { background:#182235; border:1px solid #2b3b5a; border-radius:999px; padding:6px 12px; font-size:13px; }
  .stage { position:relative; width:min(960px,96vw); aspect-ratio:2/1; background:#000; border-radius:16px; overflow:hidden; border:1px solid #2a3a58; box-shadow:0 16px 40px rgba(0,0,0,0.6); }
  canvas { width:100%; height:100%; display:block; cursor:pointer; touch-action:none; }
  .ctrls { width:min(960px,96vw); display:flex; flex-wrap:wrap; gap:8px; margin-top:12px; }
  button, select { background:#182438; color:#eaf1ff; border:1px solid #2d4268; border-radius:10px; padding:8px 13px; font-size:13px; cursor:pointer; }
  button:hover { background:#233655; }
  button.primary { background:#0a84ff; border-color:#389cff; }
</style>
</head>
<body>
  <div class='bar'>
    <strong>BeamCarPlay Bridge</strong>
    <div id='st' class='pill'>Connecting...</div>
    <div>
      <button class='primary' onclick='post(""/api/chairplay/launch"")'>启动 ChairPlay</button>
      <button onclick='post(""/api/chairplay/setup"")'>一键开启共享纹理/遥测</button>
    </div>
  </div>
  <div class='stage'><canvas id='cv' width='960' height='480'></canvas></div>
  <div class='ctrls'>
    <button onclick='btn(""home"")'>Home</button>
    <button onclick='btn(""back"")'>Back</button>
    <button onclick='knob(-1)'>旋钮 ⟲</button>
    <button onclick='btn(""select"")'>确认</button>
    <button onclick='knob(1)'>旋钮 ⟳</button>
    <button onclick='btn(""previous"")'>上一曲</button>
    <button onclick='btn(""play_pause"")'>播放/暂停</button>
    <button onclick='btn(""next"")'>下一曲</button>
    <button onclick='btn(""siri"")'>Siri</button>
    <button onclick='vol(-1)'>音量 -</button>
    <button onclick='vol(1)'>音量 +</button>
    <select id='gps' onchange='setGps(this.value)'>
      <option value='auto'>GPS: 按地图自动</option>
      <option value='west_coast_usa'>旧金山 (West Coast)</option>
      <option value='italy'>意大利阿马尔菲 (Italy)</option>
      <option value='shanghai'>上海陆家嘴 (GCJ-02)</option>
      <option value='beijing'>北京长安街 (GCJ-02)</option>
      <option value='tokyo'>东京涉谷 / 首都高</option>
      <option value='nurburgring'>纽博格林北环</option>
    </select>
  </div>
<script>
const cv = document.getElementById('cv');
const ctx = cv.getContext('2d');
let ws = null;
function connectWs() {
  ws = new WebSocket('ws://' + location.host + '/ws/video');
  ws.binaryType = 'blob';
  ws.onmessage = async (ev) => {
    const bmp = await createImageBitmap(ev.data);
    if (cv.width !== bmp.width || cv.height !== bmp.height) { cv.width = bmp.width; cv.height = bmp.height; }
    ctx.drawImage(bmp, 0, 0);
    bmp.close();
  };
  ws.onclose = () => setTimeout(connectWs, 1000);
}
connectWs();
let down = false;
function sendTouch(ev, isDown) {
  const r = cv.getBoundingClientRect();
  const x = Math.max(0, Math.min(1, (ev.clientX - r.left) / r.width));
  const y = Math.max(0, Math.min(1, (ev.clientY - r.top) / r.height));
  if (ws && ws.readyState === 1) ws.send(JSON.stringify({action:'touch', x, y, down: isDown}));
}
cv.addEventListener('pointerdown', e => { down = true; cv.setPointerCapture(e.pointerId); sendTouch(e, true); });
cv.addEventListener('pointermove', e => { if (down) sendTouch(e, true); });
cv.addEventListener('pointerup', e => { if (down) { down = false; sendTouch(e, false); } });
cv.addEventListener('wheel', e => { e.preventDefault(); ctrl({action:'wheel', delta: e.deltaY > 0 ? 1 : -1}); });
async function ctrl(obj) { await fetch('/api/control', {method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify(obj)}); }
async function post(url) { const r = await fetch(url, {method:'POST', body:'{}'}); alert(await r.text()); }
function btn(name) { ctrl({action:'pulse', name}); }
function knob(delta) { ctrl({action:'knob', delta}); }
function vol(delta) { ctrl({action:'volume', delta}); }
async function setGps(preset) { await fetch('/api/config', {method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify({gpsPreset:preset})}); }
setInterval(async () => {
  try {
    const s = await (await fetch('/status')).json();
    document.getElementById('st').textContent =
      `ChairPlay: ${s.chairplayAlive ? s.stateName + ' (' + s.streamFps + 'fps)' : 'Offline'} | BeamNG: ${s.beamngConnected ? s.speedKmh + ' km/h' : 'Standby'} | GPS: ${s.gps.lat.toFixed(4)}, ${s.gps.lon.toFixed(4)}`;
  } catch {}
}, 800);
</script>
</body>
</html>";
        }

        // --- Low-level HTTP & RFC 6455 WebSocket Helpers ---
        private static bool ReadHttpRequest(NetworkStream stream, out string requestLine, out Dictionary<string, string> headers, out byte[] body)
        {
            requestLine = null;
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            body = null;

            MemoryStream ms = new MemoryStream();
            byte[] buf = new byte[4096];
            int headerEnd = -1;

            while (headerEnd < 0 && ms.Length < 65536)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) return false;
                ms.Write(buf, 0, n);
                byte[] cur = ms.GetBuffer();
                int len = (int)ms.Length;
                for (int i = 0; i <= len - 4; i++)
                {
                    if (cur[i] == 13 && cur[i + 1] == 10 && cur[i + 2] == 13 && cur[i + 3] == 10)
                    {
                        headerEnd = i;
                        break;
                    }
                }
            }
            if (headerEnd < 0) return false;

            byte[] all = ms.ToArray();
            string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
            string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return false;
            requestLine = lines[0];

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    string k = lines[i].Substring(0, colon).Trim();
                    string v = lines[i].Substring(colon + 1).Trim();
                    headers[k] = v;
                }
            }

            int contentLength = 0;
            string clStr;
            if (headers.TryGetValue("content-length", out clStr))
                int.TryParse(clStr, out contentLength);

            int bodyStart = headerEnd + 4;
            int already = all.Length - bodyStart;
            if (contentLength > 0 && contentLength <= 1024 * 1024)
            {
                body = new byte[contentLength];
                int copied = Math.Min(already, contentLength);
                if (copied > 0) Buffer.BlockCopy(all, bodyStart, body, 0, copied);
                int offset = copied;
                while (offset < contentLength)
                {
                    int n = stream.Read(body, offset, contentLength - offset);
                    if (n <= 0) break;
                    offset += n;
                }
            }
            else
            {
                body = new byte[0];
            }
            return true;
        }

        private static void CompleteWsHandshake(NetworkStream stream, string secKey)
        {
            string concat = secKey.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
            byte[] hash;
            using (SHA1 sha1 = SHA1.Create())
                hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(concat));
            string accept = Convert.ToBase64String(hash);

            string resp =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
            byte[] bytes = Encoding.ASCII.GetBytes(resp);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        private static byte[] BuildWsFrame(byte firstByte, byte[] data, int offset, int length)
        {
            int hdrLen;
            if (length < 126) hdrLen = 2;
            else if (length <= 65535) hdrLen = 4;
            else hdrLen = 10;

            byte[] frame = new byte[hdrLen + length];
            frame[0] = firstByte;
            if (length < 126)
            {
                frame[1] = (byte)length;
            }
            else if (length <= 65535)
            {
                frame[1] = 126;
                frame[2] = (byte)((length >> 8) & 0xFF);
                frame[3] = (byte)(length & 0xFF);
            }
            else
            {
                frame[1] = 127;
                ulong ulen = (ulong)length;
                for (int i = 0; i < 8; i++)
                    frame[2 + i] = (byte)((ulen >> (56 - i * 8)) & 0xFF);
            }
            if (length > 0)
                Buffer.BlockCopy(data, offset, frame, hdrLen, length);
            return frame;
        }

        private static bool ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buf, offset + read, count - read);
                if (n <= 0) return false;
                read += n;
            }
            return true;
        }

        private static bool ReadWsMessage(NetworkStream stream, out byte opcode, out byte[] payload)
        {
            opcode = 0;
            payload = null;
            byte[] hdr = new byte[2];
            if (!ReadExact(stream, hdr, 0, 2)) return false;

            opcode = (byte)(hdr[0] & 0x0F);
            bool masked = (hdr[1] & 0x80) != 0;
            ulong len = (ulong)(hdr[1] & 0x7F);

            if (len == 126)
            {
                byte[] ext = new byte[2];
                if (!ReadExact(stream, ext, 0, 2)) return false;
                len = (ulong)((ext[0] << 8) | ext[1]);
            }
            else if (len == 127)
            {
                byte[] ext = new byte[8];
                if (!ReadExact(stream, ext, 0, 8)) return false;
                len = 0;
                for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
            }

            if (len > 4 * 1024 * 1024) return false;

            byte[] mask = null;
            if (masked)
            {
                mask = new byte[4];
                if (!ReadExact(stream, mask, 0, 4)) return false;
            }

            payload = new byte[(int)len];
            if (len > 0 && !ReadExact(stream, payload, 0, (int)len)) return false;

            if (masked)
            {
                for (int i = 0; i < payload.Length; i++)
                    payload[i] = (byte)(payload[i] ^ mask[i & 3]);
            }
            return true;
        }

        private static void WriteHttpText(NetworkStream stream, string status, string contentType, string text)
        {
            WriteHttpResponse(stream, status, contentType, Encoding.UTF8.GetBytes(text ?? ""));
        }

        private static void WriteHttpResponse(NetworkStream stream, string status, string contentType, byte[] body)
        {
            string hdr = string.Format(
                "HTTP/1.1 {0}\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                "Access-Control-Allow-Headers: Content-Type\r\n" +
                "Access-Control-Allow-Private-Network: true\r\n" +
                "Cache-Control: no-cache\r\n" +
                "Content-Type: {1}\r\n" +
                "Content-Length: {2}\r\n" +
                "Connection: close\r\n\r\n",
                status, contentType, body.Length);
            byte[] hb = Encoding.ASCII.GetBytes(hdr);
            stream.Write(hb, 0, hb.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string EscapeJsonString(string s)
        {
            if (s == null) return "\"\"";
            StringBuilder sb = new StringBuilder(s.Length + 4);
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.AppendFormat("\\u{0:X4}", (int)c);
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string GetString(Dictionary<string, object> d, string key, string def)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null) return Convert.ToString(v, CultureInfo.InvariantCulture);
            return def;
        }

        private static double GetDouble(Dictionary<string, object> d, string key, double def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch { return def; }
        }

        private static int GetInt(Dictionary<string, object> d, string key, int def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
            catch { return def; }
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            if (v is bool) return (bool)v;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0.0; }
            catch { return def; }
        }

        public void Dispose()
        {
            _running = false;
            try { if (_tcp != null) _tcp.Stop(); } catch { }
            try { if (_luaTcp != null) _luaTcp.Stop(); } catch { }
            try { if (_udp != null) _udp.Close(); } catch { }
            lock (_wsLock)
            {
                for (int i = 0; i < _videoClients.Count; i++)
                {
                    _videoClients[i].Alive = false;
                    try { _videoClients[i].Tcp.Close(); } catch { }
                }
                _videoClients.Clear();
            }
            lock (_luaLock)
            {
                for (int i = 0; i < _luaClients.Count; i++)
                {
                    _luaClients[i].Alive = false;
                    try { _luaClients[i].Tcp.Close(); } catch { }
                }
                _luaClients.Clear();
            }
        }
    }
}
