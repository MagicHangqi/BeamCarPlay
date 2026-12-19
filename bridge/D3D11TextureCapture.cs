using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace BeamCarPlayBridge
{
    public sealed unsafe class D3D11TextureCapture : IDisposable
    {
        private static readonly Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        private static readonly Guid IID_ID3D11Device1 = new Guid("a04bfb29-08ef-43d6-a49c-a9bdbdcbe686");
        private static readonly Guid IID_ID3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        private static readonly Guid IID_IDXGIResource1 = new Guid("30961379-4609-4a41-998e-54fe567ee0c1");

        private const uint DXGI_SHARED_RESOURCE_READ = 0x80000000u;
        private const uint D3D_DRIVER_TYPE_UNKNOWN = 0u;
        private const uint D3D_DRIVER_TYPE_HARDWARE = 1u;
        private const uint D3D11_SDK_VERSION = 7u;
        private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20u;
        private const uint D3D11_USAGE_DEFAULT = 0u;
        private const uint D3D11_USAGE_STAGING = 3u;
        private const uint D3D11_CPU_ACCESS_READ = 0x20000u;
        private const uint D3D11_MAP_READ = 1u;
        private const uint D3D11_BIND_SHADER_RESOURCE = 0x8u;
        private const uint D3D11_RESOURCE_MISC_SHARED = 0x2u;
        private const uint D3D11_RESOURCE_MISC_SHARED_NTHANDLE = 0x800u;
        private const uint GENERIC_ALL = 0x10000000u;

        // Verified exact COM vtable indices (Windows x64 d3d11.h / d3d11_1.h / dxgi.h)
        private const int VTBL_IUnknown_QueryInterface = 0;
        private const int VTBL_IUnknown_Release = 2;
        private const int VTBL_IDXGIFactory1_EnumAdapters1 = 12;
        private const int VTBL_IDXGIAdapter1_GetDesc1 = 10;
        private const int VTBL_ID3D11Device_CreateTexture2D = 5;
        private const int VTBL_ID3D11Device1_OpenSharedResourceByName = 49;
        private const int VTBL_ID3D11DeviceContext_Map = 14;
        private const int VTBL_ID3D11DeviceContext_Unmap = 15;
        private const int VTBL_ID3D11DeviceContext_CopyResource = 47;
        private const int VTBL_ID3D11DeviceContext_Flush = 111;
        private const int VTBL_ID3D11Texture2D_GetDesc = 10;
        private const int VTBL_IDXGIResource1_CreateSharedHandle = 13;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public uint AdapterLuidLow;
            public int AdapterLuidHigh;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DXGI_SAMPLE_DESC
        {
            public uint Count;
            public uint Quality;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_TEXTURE2D_DESC
        {
            public uint Width;
            public uint Height;
            public uint MipLevels;
            public uint ArraySize;
            public uint Format;
            public DXGI_SAMPLE_DESC SampleDesc;
            public uint Usage;
            public uint BindFlags;
            public uint CPUAccessFlags;
            public uint MiscFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_SUBRESOURCE_DATA
        {
            public IntPtr pSysMem;
            public uint SysMemPitch;
            public uint SysMemSlicePitch;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_MAPPED_SUBRESOURCE
        {
            public IntPtr pData;
            public uint RowPitch;
            public uint DepthPitch;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryInterfaceDelegate(IntPtr self, ref Guid riid, out IntPtr ppvObject);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ReleaseDelegate(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1Delegate(IntPtr self, uint adapterIndex, out IntPtr ppAdapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1Delegate(IntPtr self, out DXGI_ADAPTER_DESC1 pDesc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateTexture2DDelegate(IntPtr self, ref D3D11_TEXTURE2D_DESC pDesc, IntPtr pInitialData, out IntPtr ppTexture2D);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int OpenSharedResourceByNameDelegate(
            IntPtr self,
            [MarshalAs(UnmanagedType.LPWStr)] string lpName,
            uint dwDesiredAccess,
            ref Guid returnedInterface,
            out IntPtr ppResource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void GetTextureDescDelegate(IntPtr self, out D3D11_TEXTURE2D_DESC pDesc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void CopyResourceDelegate(IntPtr self, IntPtr pDstResource, IntPtr pSrcResource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MapDelegate(IntPtr self, IntPtr pResource, uint subresource, uint mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE pMappedResource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void UnmapDelegate(IntPtr self, IntPtr pResource, uint subresource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void FlushDelegate(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateSharedHandleDelegate(
            IntPtr self,
            IntPtr pAttributes,
            uint dwAccess,
            [MarshalAs(UnmanagedType.LPWStr)] string lpName,
            out IntPtr pHandle);

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(
            IntPtr pAdapter,
            uint driverType,
            IntPtr software,
            uint flags,
            uint[] pFeatureLevels,
            uint featureLevels,
            uint sdkVersion,
            out IntPtr ppDevice,
            out uint pFeatureLevel,
            out IntPtr ppImmediateContext);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private IntPtr _device = IntPtr.Zero;
        private IntPtr _device1 = IntPtr.Zero;
        private IntPtr _context = IntPtr.Zero;
        private uint _deviceLuidLow;
        private int _deviceLuidHigh;
        private bool _hasDeviceLuid;

        private IntPtr _sharedTex = IntPtr.Zero;
        private IntPtr _stagingTex = IntPtr.Zero;
        private uint _openedGeneration;
        private uint _openedPid;
        private string _openedTextureName = "";
        private uint _stagingWidth;
        private uint _stagingHeight;
        private ulong _lastCapturedFrameCounter;

        private readonly ImageCodecInfo _jpegCodec;
        private readonly EncoderParameters _jpegParams;
        private readonly EncoderParameters _compactJpegParams;
        private readonly MemoryStream _jpegStream = new MemoryStream(128 * 1024);
        private readonly MemoryStream _compactStream = new MemoryStream(64 * 1024);
        private Bitmap _scaledBmp;

        public string LastError { get; private set; }
        public int JpegQuality { get; set; }

        public D3D11TextureCapture(int jpegQuality)
        {
            JpegQuality = Math.Max(40, Math.Min(95, jpegQuality));
            _jpegCodec = FindJpegCodec();
            _jpegParams = new EncoderParameters(1);
            _jpegParams.Param[0] = new EncoderParameter(Encoder.Quality, (long)JpegQuality);
            _compactJpegParams = new EncoderParameters(1);
            _compactJpegParams.Param[0] = new EncoderParameter(Encoder.Quality, 72L);
        }

        private static ImageCodecInfo FindJpegCodec()
        {
            ImageCodecInfo[] encoders = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < encoders.Length; i++)
            {
                if (encoders[i].MimeType == "image/jpeg")
                    return encoders[i];
            }
            throw new InvalidOperationException("JPEG encoder not available");
        }

        private static T GetVtbl<T>(IntPtr comObj, int slot) where T : class
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObj);
            IntPtr fnPtr = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fnPtr, typeof(T));
        }

        private static void SafeRelease(ref IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                GetVtbl<ReleaseDelegate>(ptr, VTBL_IUnknown_Release)(ptr);
                ptr = IntPtr.Zero;
            }
        }

        private bool EnsureDeviceForLuid(uint luidLow, int luidHigh)
        {
            if (_device1 != IntPtr.Zero && _hasDeviceLuid &&
                _deviceLuidLow == luidLow && _deviceLuidHigh == luidHigh)
            {
                return true;
            }

            ReleaseTextures();
            SafeRelease(ref _context);
            SafeRelease(ref _device1);
            SafeRelease(ref _device);
            _hasDeviceLuid = false;

            IntPtr factory = IntPtr.Zero;
            IntPtr matchedAdapter = IntPtr.Zero;
            try
            {
                Guid fid = IID_IDXGIFactory1;
                int hr = CreateDXGIFactory1(ref fid, out factory);
                if (hr < 0)
                {
                    LastError = string.Format("CreateDXGIFactory1 failed: 0x{0:X8}", hr);
                    return false;
                }

                EnumAdapters1Delegate enumAdapters = GetVtbl<EnumAdapters1Delegate>(factory, VTBL_IDXGIFactory1_EnumAdapters1);
                for (uint i = 0; i < 16; i++)
                {
                    IntPtr adapter;
                    int ehr = enumAdapters(factory, i, out adapter);
                    if (ehr < 0) break;

                    DXGI_ADAPTER_DESC1 desc;
                    GetVtbl<GetDesc1Delegate>(adapter, VTBL_IDXGIAdapter1_GetDesc1)(adapter, out desc);

                    if ((luidLow == 0 && luidHigh == 0) ||
                        (desc.AdapterLuidLow == luidLow && desc.AdapterLuidHigh == luidHigh))
                    {
                        matchedAdapter = adapter;
                        _deviceLuidLow = desc.AdapterLuidLow;
                        _deviceLuidHigh = desc.AdapterLuidHigh;
                        break;
                    }
                    SafeRelease(ref adapter);
                }

                uint[] levels = new uint[] { 0xb100u, 0xb000u }; // 11.1, 11.0
                uint chosenLevel;
                uint driverType = matchedAdapter != IntPtr.Zero ? D3D_DRIVER_TYPE_UNKNOWN : D3D_DRIVER_TYPE_HARDWARE;
                hr = D3D11CreateDevice(
                    matchedAdapter, driverType, IntPtr.Zero,
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    levels, (uint)levels.Length, D3D11_SDK_VERSION,
                    out _device, out chosenLevel, out _context);

                if (hr < 0)
                {
                    LastError = string.Format("D3D11CreateDevice failed: 0x{0:X8}", hr);
                    return false;
                }

                Guid dev1Guid = IID_ID3D11Device1;
                hr = GetVtbl<QueryInterfaceDelegate>(_device, VTBL_IUnknown_QueryInterface)(_device, ref dev1Guid, out _device1);
                if (hr < 0 || _device1 == IntPtr.Zero)
                {
                    LastError = string.Format("QueryInterface(ID3D11Device1) failed: 0x{0:X8}", hr);
                    SafeRelease(ref _context);
                    SafeRelease(ref _device);
                    return false;
                }

                _hasDeviceLuid = true;
                LastError = null;
                return true;
            }
            finally
            {
                SafeRelease(ref matchedAdapter);
                SafeRelease(ref factory);
            }
        }

        private void ReleaseTextures()
        {
            SafeRelease(ref _sharedTex);
            SafeRelease(ref _stagingTex);
            _openedGeneration = 0;
            _openedPid = 0;
            _openedTextureName = "";
            _stagingWidth = 0;
            _stagingHeight = 0;
            _lastCapturedFrameCounter = 0;
        }

        public bool TryCaptureFrame(
            ChairPlayStatusSnapshot status,
            bool forceCapture,
            bool needFullRes,
            int compactMaxW,
            int compactMaxH,
            out byte[] fullJpegBytes,
            out byte[] compactJpegBytes,
            out int width,
            out int height)
        {
            fullJpegBytes = null;
            compactJpegBytes = null;
            width = 0;
            height = 0;

            bool ready = status != null && status.ChairPlayAlive &&
                         (status.State == BridgeConstants.StateFlowing || status.State == BridgeConstants.StateFrozen) &&
                         !string.IsNullOrEmpty(status.TextureName);

            if (!ready)
            {
                if (_sharedTex != IntPtr.Zero) ReleaseTextures();
                return false;
            }

            if (!EnsureDeviceForLuid(status.AdapterLuidLow, status.AdapterLuidHigh))
                return false;

            bool needReopen = _sharedTex == IntPtr.Zero ||
                              status.Generation != _openedGeneration ||
                              status.ProducerPid != _openedPid ||
                              !string.Equals(status.TextureName, _openedTextureName, StringComparison.Ordinal);

            if (needReopen)
            {
                ReleaseTextures();
                Guid texGuid = IID_ID3D11Texture2D;
                int hr = GetVtbl<OpenSharedResourceByNameDelegate>(_device1, VTBL_ID3D11Device1_OpenSharedResourceByName)(
                    _device1, status.TextureName, DXGI_SHARED_RESOURCE_READ, ref texGuid, out _sharedTex);
                if (hr < 0 || _sharedTex == IntPtr.Zero)
                {
                    LastError = string.Format("OpenSharedResourceByName({0}) failed: 0x{1:X8}", status.TextureName, hr);
                    return false;
                }

                D3D11_TEXTURE2D_DESC srcDesc;
                GetVtbl<GetTextureDescDelegate>(_sharedTex, VTBL_ID3D11Texture2D_GetDesc)(_sharedTex, out srcDesc);

                D3D11_TEXTURE2D_DESC stgDesc = new D3D11_TEXTURE2D_DESC
                {
                    Width = srcDesc.Width,
                    Height = srcDesc.Height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = srcDesc.Format,
                    SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                    Usage = D3D11_USAGE_STAGING,
                    BindFlags = 0,
                    CPUAccessFlags = D3D11_CPU_ACCESS_READ,
                    MiscFlags = 0
                };

                hr = GetVtbl<CreateTexture2DDelegate>(_device, VTBL_ID3D11Device_CreateTexture2D)(
                    _device, ref stgDesc, IntPtr.Zero, out _stagingTex);
                if (hr < 0 || _stagingTex == IntPtr.Zero)
                {
                    LastError = string.Format("CreateTexture2D(staging) failed: 0x{0:X8}", hr);
                    ReleaseTextures();
                    return false;
                }

                _openedGeneration = status.Generation;
                _openedPid = status.ProducerPid;
                _openedTextureName = status.TextureName;
                _stagingWidth = srcDesc.Width;
                _stagingHeight = srcDesc.Height;
                forceCapture = true;
            }

            if (!forceCapture && status.FrameCounter == _lastCapturedFrameCounter && _lastCapturedFrameCounter != 0)
                return false;

            GetVtbl<CopyResourceDelegate>(_context, VTBL_ID3D11DeviceContext_CopyResource)(_context, _stagingTex, _sharedTex);

            D3D11_MAPPED_SUBRESOURCE mapped;
            int mapHr = GetVtbl<MapDelegate>(_context, VTBL_ID3D11DeviceContext_Map)(
                _context, _stagingTex, 0, D3D11_MAP_READ, 0, out mapped);
            if (mapHr < 0)
            {
                LastError = string.Format("ID3D11DeviceContext::Map failed: 0x{0:X8}", mapHr);
                return false;
            }

            try
            {
                int sw = (int)_stagingWidth;
                int sh = (int)_stagingHeight;
                using (Bitmap rawBmp = new Bitmap(sw, sh, (int)mapped.RowPitch, PixelFormat.Format32bppRgb, mapped.pData))
                {
                    bool keepNative = (compactMaxW <= 0 || compactMaxH <= 0 || (sw <= compactMaxW && sh <= compactMaxH));
                    if (keepNative)
                    {
                        // 1:1 native resolution direct GPU staging -> JPEG encode (zero rescale, zero double copy!)
                        _compactStream.SetLength(0);
                        rawBmp.Save(_compactStream, _jpegCodec, _compactJpegParams);
                        compactJpegBytes = _compactStream.ToArray();
                        fullJpegBytes = compactJpegBytes;
                    }
                    else
                    {
                        double scale = Math.Min((double)compactMaxW / sw, (double)compactMaxH / sh);
                        int tw = Math.Max(64, (int)Math.Round(sw * scale));
                        int th = Math.Max(64, (int)Math.Round(sh * scale));

                        if (_scaledBmp == null || _scaledBmp.Width != tw || _scaledBmp.Height != th)
                        {
                            if (_scaledBmp != null) _scaledBmp.Dispose();
                            _scaledBmp = new Bitmap(tw, th, PixelFormat.Format32bppRgb);
                        }
                        using (Graphics g = Graphics.FromImage(_scaledBmp))
                        {
                            g.InterpolationMode = InterpolationMode.Low;
                            g.CompositingQuality = CompositingQuality.HighSpeed;
                            g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                            g.DrawImage(rawBmp, 0, 0, tw, th);
                        }
                        _compactStream.SetLength(0);
                        _scaledBmp.Save(_compactStream, _jpegCodec, _compactJpegParams);
                        compactJpegBytes = _compactStream.ToArray();

                        if (needFullRes)
                        {
                            _jpegStream.SetLength(0);
                            rawBmp.Save(_jpegStream, _jpegCodec, _jpegParams);
                            fullJpegBytes = _jpegStream.ToArray();
                        }
                        else
                        {
                            fullJpegBytes = compactJpegBytes;
                        }
                    }
                }
                width = sw;
                height = sh;
                _lastCapturedFrameCounter = status.FrameCounter;
                LastError = null;
                return true;
            }
            finally
            {
                GetVtbl<UnmapDelegate>(_context, VTBL_ID3D11DeviceContext_Unmap)(_context, _stagingTex, 0);
            }
        }

        private byte[] EncodeBgraToJpeg(IntPtr dataPtr, int width, int height, int stride)
        {
            _jpegStream.SetLength(0);
            using (Bitmap bmp = new Bitmap(width, height, stride, PixelFormat.Format32bppRgb, dataPtr))
            {
                bmp.Save(_jpegStream, _jpegCodec, _jpegParams);
            }
            return _jpegStream.ToArray();
        }

        // Clean Apple CarPlay-inspired standby/diagnostic card when ChairPlay hasn't streamed a real iPhone frame yet
        public byte[] RenderStandbyCard(
            ChairPlayStatusSnapshot cpStatus,
            VehicleTelemetryInput veh,
            double gpsLat, double gpsLon,
            float lastTouchX, float lastTouchY, DateTime lastTouchUtc,
            int targetWidth, int targetHeight)
        {
            int w = Math.Max(640, Math.Min(1280, targetWidth > 0 ? targetWidth : 960));
            int h = Math.Max(320, Math.Min(720, targetHeight > 0 ? targetHeight : 480));

            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

                bool dark = veh == null || veh.LightsState > 0 || (veh.TimeOfDay > 0.28 && veh.TimeOfDay < 0.72);
                Color bgTop = dark ? Color.FromArgb(14, 20, 34) : Color.FromArgb(228, 236, 248);
                Color bgBot = dark ? Color.FromArgb(8, 12, 22) : Color.FromArgb(204, 218, 238);
                using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), bgTop, bgBot, 45f))
                {
                    g.FillRectangle(bg, 0, 0, w, h);
                }

                // Left CarPlay-style dock bar
                int dockW = (int)(w * 0.115);
                using (SolidBrush dockBrush = new SolidBrush(dark ? Color.FromArgb(170, 22, 28, 42) : Color.FromArgb(195, 245, 248, 255)))
                {
                    g.FillRectangle(dockBrush, 0, 0, dockW, h);
                }

                Color fg = dark ? Color.FromArgb(242, 246, 255) : Color.FromArgb(20, 28, 44);
                Color sub = dark ? Color.FromArgb(155, 172, 200) : Color.FromArgb(75, 92, 120);
                Color cardBg = dark ? Color.FromArgb(180, 28, 36, 54) : Color.FromArgb(215, 255, 255, 255);

                using (Font timeFont = new Font("Segoe UI Semibold", h * 0.052f, GraphicsUnit.Pixel))
                using (Font smallFont = new Font("Segoe UI", h * 0.036f, GraphicsUnit.Pixel))
                using (Font titleFont = new Font("Segoe UI Bold", h * 0.068f, GraphicsUnit.Pixel))
                using (Font metricFont = new Font("Segoe UI Bold", h * 0.095f, GraphicsUnit.Pixel))
                using (SolidBrush fgBrush = new SolidBrush(fg))
                using (SolidBrush subBrush = new SolidBrush(sub))
                using (SolidBrush cardBrush = new SolidBrush(cardBg))
                {
                    // Clock on dock
                    string clock = DateTime.Now.ToString("HH:mm");
                    g.DrawString(clock, timeFont, fgBrush, 14, 18);
                    g.DrawString("5G", smallFont, subBrush, 20, 18 + h * 0.068f);

                    // Dock app icon dots
                    Color[] dotCols = new Color[] {
                        Color.FromArgb(52, 199, 89),
                        Color.FromArgb(10, 132, 255),
                        Color.FromArgb(255, 55, 95)
                    };
                    int iconSz = Math.Max(28, (int)(dockW * 0.48));
                    int iconX = (dockW - iconSz) / 2;
                    for (int i = 0; i < dotCols.Length; i++)
                    {
                        int iconY = (int)(h * 0.28) + i * (iconSz + 18);
                        using (SolidBrush b = new SolidBrush(dotCols[i]))
                            FillRoundedRect(g, b, iconX, iconY, iconSz, iconSz, 10);
                    }

                    // Main cards area
                    int pad = 22;
                    int contentX = dockW + pad;
                    int contentW = w - contentX - pad;
                    int leftCardW = (int)(contentW * 0.56);
                    int rightCardX = contentX + leftCardW + 16;
                    int rightCardW = contentW - leftCardW - 16;
                    int cardH = h - pad * 2;

                    // Left card: Connection status & pairing prompt
                    FillRoundedRect(g, cardBrush, contentX, pad, leftCardW, cardH, 22);
                    g.DrawString("BeamCarPlay", titleFont, fgBrush, contentX + 24, pad + 22);

                    bool cpAlive = cpStatus != null && cpStatus.ChairPlayAlive;
                    string statusText = !cpAlive
                        ? "ChairPlay 未运行 — 启动后连接 iPhone 12 mini"
                        : (cpStatus.State == BridgeConstants.StateNone
                            ? "ChairPlay 已运行 — 请开启 Shared Texture"
                            : "ChairPlay 待机中 — 等待 iPhone 无线 CarPlay 连接");

                    Color badgeColor = cpAlive ? Color.FromArgb(255, 159, 10) : Color.FromArgb(10, 132, 255);
                    using (SolidBrush bb = new SolidBrush(badgeColor))
                        FillRoundedRect(g, bb, contentX + 24, pad + (int)(h * 0.16), 14, 14, 7);
                    g.DrawString(statusText, smallFont, subBrush, contentX + 48, pad + (int)(h * 0.15));

                    string stepInfo =
                        "1. 启动 ChairPlay (内置于 vendor\\ChairPlay)\n" +
                        "2. iPhone 12 mini 蓝牙配对并允许 CarPlay\n" +
                        "3. 本桥接器会自动接管共享纹理并无缝切入真机画面\n\n" +
                        string.Format("Bridge: 127.0.0.1:28765  |  ChairPlay: {0}",
                            cpAlive ? ("v" + cpStatus.AppVersion + " (PID " + cpStatus.ProducerPid + ")") : "Offline");
                    g.DrawString(stepInfo, smallFont, fgBrush, new RectangleF(contentX + 24, pad + h * 0.27f, leftCardW - 44, cardH * 0.62f));

                    // Right top card: Live BeamNG Telemetry
                    int topH = (int)(cardH * 0.54);
                    FillRoundedRect(g, cardBrush, rightCardX, pad, rightCardW, topH, 22);
                    bool beamOn = veh != null && veh.Connected && (DateTime.UtcNow - veh.LastReceivedUtc).TotalSeconds < 2.5;
                    double kmh = beamOn ? Math.Abs(veh.SpeedMs * 3.6) : 0.0;
                    string gearStr = !beamOn ? "-" : (veh.Gear < 0 ? "R" : (veh.Gear == 0 ? "N" : "D" + veh.Gear));
                    g.DrawString(beamOn ? "BEAMNG LIVE" : "BEAMNG STANDBY", smallFont, subBrush, rightCardX + 20, pad + 16);
                    g.DrawString(string.Format("{0:0} km/h", kmh), metricFont, fgBrush, rightCardX + 18, pad + h * 0.11f);
                    g.DrawString(string.Format("Gear {0}  |  {1:0} RPM", gearStr, beamOn ? veh.Rpm : 0f),
                        smallFont, subBrush, rightCardX + 20, pad + h * 0.34f);

                    // Right bottom card: GPS Projection readout
                    int botY = pad + topH + 14;
                    int botH = cardH - topH - 14;
                    FillRoundedRect(g, cardBrush, rightCardX, botY, rightCardW, botH, 22);
                    g.DrawString("GPS BRIDGE", smallFont, subBrush, rightCardX + 20, botY + 14);
                    g.DrawString(string.Format("{0:F5}, {1:F5}", gpsLat, gpsLon), smallFont, fgBrush, rightCardX + 20, botY + h * 0.11f);
                    g.DrawString(string.Format("Map: {0}", (veh != null && !string.IsNullOrEmpty(veh.LevelName)) ? veh.LevelName : "—"),
                        smallFont, subBrush, rightCardX + 20, botY + h * 0.21f);
                }

                // Touch feedback ripple (proves HUD / touch bridge works even before iPhone connects)
                if ((DateTime.UtcNow - lastTouchUtc).TotalMilliseconds < 900)
                {
                    float tx = lastTouchX * w;
                    float ty = lastTouchY * h;
                    using (Pen pen = new Pen(Color.FromArgb(220, 10, 132, 255), 4f))
                    {
                        g.DrawEllipse(pen, tx - 22, ty - 22, 44, 44);
                    }
                }

                _jpegStream.SetLength(0);
                bmp.Save(_jpegStream, _jpegCodec, _jpegParams);
                return _jpegStream.ToArray();
            }
        }

        private static void FillRoundedRect(Graphics g, Brush brush, int x, int y, int width, int height, int radius)
        {
            int d = radius * 2;
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddArc(x, y, d, d, 180, 90);
                path.AddArc(x + width - d, y, d, d, 270, 90);
                path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
                path.AddArc(x, y + height - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(brush, path);
            }
        }

        // Real GPU self-test: creates a named NT shared BGRA8 texture on Producer D3D11 device,
        // opens it via OpenSharedResourceByName on our Consumer D3D11TextureCapture, reads back pixels, and JPEG encodes!
        public static void RunGpuSharedTextureSelfTest()
        {
            const uint testW = 128;
            const uint testH = 64;
            string texName = "BeamCarPlay.SelfTest.v1." + System.Diagnostics.Process.GetCurrentProcess().Id;

            IntPtr factory = IntPtr.Zero;
            IntPtr adapter = IntPtr.Zero;
            IntPtr prodDev = IntPtr.Zero;
            IntPtr prodCtx = IntPtr.Zero;
            IntPtr prodTex = IntPtr.Zero;
            IntPtr dxgiRes1 = IntPtr.Zero;
            IntPtr sharedHandle = IntPtr.Zero;

            try
            {
                Guid fid = IID_IDXGIFactory1;
                int hr = CreateDXGIFactory1(ref fid, out factory);
                if (hr < 0) throw new Exception(string.Format("SelfTest CreateDXGIFactory1 failed: 0x{0:X8}", hr));

                hr = GetVtbl<EnumAdapters1Delegate>(factory, VTBL_IDXGIFactory1_EnumAdapters1)(factory, 0, out adapter);
                if (hr < 0) throw new Exception(string.Format("SelfTest EnumAdapters1 failed: 0x{0:X8}", hr));

                DXGI_ADAPTER_DESC1 desc;
                GetVtbl<GetDesc1Delegate>(adapter, VTBL_IDXGIAdapter1_GetDesc1)(adapter, out desc);
                Console.WriteLine(string.Format("[SelfTest] GPU[0]: {0} (LUID {1:X8}:{2:X8})",
                    desc.Description, desc.AdapterLuidHigh, desc.AdapterLuidLow));

                uint[] levels = new uint[] { 0xb100u, 0xb000u };
                uint level;
                hr = D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    levels, (uint)levels.Length, D3D11_SDK_VERSION, out prodDev, out level, out prodCtx);
                if (hr < 0) throw new Exception(string.Format("SelfTest Producer D3D11CreateDevice failed: 0x{0:X8}", hr));

                // Fill known BGRA pattern: B=0x33, G=0x99, R=0xEE, A=0xFF
                uint[] pixels = new uint[testW * testH];
                for (int i = 0; i < pixels.Length; i++) pixels[i] = 0xFFEE9933u;

                GCHandle pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    D3D11_TEXTURE2D_DESC td = new D3D11_TEXTURE2D_DESC
                    {
                        Width = testW,
                        Height = testH,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = BridgeConstants.DxgiFormatB8G8R8A8Unorm,
                        SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                        Usage = D3D11_USAGE_DEFAULT,
                        BindFlags = D3D11_BIND_SHADER_RESOURCE,
                        CPUAccessFlags = 0,
                        MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE
                    };
                    D3D11_SUBRESOURCE_DATA initData = new D3D11_SUBRESOURCE_DATA
                    {
                        pSysMem = pinned.AddrOfPinnedObject(),
                        SysMemPitch = testW * 4,
                        SysMemSlicePitch = 0
                    };
                    IntPtr initPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(D3D11_SUBRESOURCE_DATA)));
                    try
                    {
                        Marshal.StructureToPtr(initData, initPtr, false);
                        hr = GetVtbl<CreateTexture2DDelegate>(prodDev, VTBL_ID3D11Device_CreateTexture2D)(prodDev, ref td, initPtr, out prodTex);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(initPtr);
                    }
                }
                finally
                {
                    pinned.Free();
                }

                if (hr < 0) throw new Exception(string.Format("SelfTest CreateTexture2D failed: 0x{0:X8}", hr));

                Guid res1Guid = IID_IDXGIResource1;
                hr = GetVtbl<QueryInterfaceDelegate>(prodTex, VTBL_IUnknown_QueryInterface)(prodTex, ref res1Guid, out dxgiRes1);
                if (hr < 0) throw new Exception(string.Format("SelfTest QI(IDXGIResource1) failed: 0x{0:X8}", hr));

                hr = GetVtbl<CreateSharedHandleDelegate>(dxgiRes1, VTBL_IDXGIResource1_CreateSharedHandle)(
                    dxgiRes1, IntPtr.Zero, GENERIC_ALL, texName, out sharedHandle);
                if (hr < 0) throw new Exception(string.Format("SelfTest CreateSharedHandle failed: 0x{0:X8}", hr));

                GetVtbl<FlushDelegate>(prodCtx, VTBL_ID3D11DeviceContext_Flush)(prodCtx);

                using (D3D11TextureCapture cap = new D3D11TextureCapture(85))
                {
                    ChairPlayStatusSnapshot fakeStatus = new ChairPlayStatusSnapshot
                    {
                        MappingOpen = true,
                        ChairPlayAlive = true,
                        State = BridgeConstants.StateFlowing,
                        Generation = 1,
                        Width = testW,
                        Height = testH,
                        DxgiFormat = BridgeConstants.DxgiFormatB8G8R8A8Unorm,
                        AdapterLuidLow = desc.AdapterLuidLow,
                        AdapterLuidHigh = desc.AdapterLuidHigh,
                        FrameCounter = 1,
                        ProducerPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id,
                        TextureName = texName
                    };

                    byte[] jpg, compactJpg;
                    int outW, outH;
                    if (!cap.TryCaptureFrame(fakeStatus, true, true, 640, 360, out jpg, out compactJpg, out outW, out outH))
                        throw new Exception("SelfTest TryCaptureFrame failed: " + cap.LastError);

                    if (outW != testW || outH != testH || jpg == null || jpg.Length < 100 || jpg[0] != 0xFF || jpg[1] != 0xD8)
                        throw new Exception("SelfTest captured invalid JPEG output");

                    // Decode back center pixel to verify GPU readback integrity
                    using (MemoryStream ms = new MemoryStream(jpg))
                    using (Bitmap decoded = new Bitmap(ms))
                    {
                        Color px = decoded.GetPixel((int)testW / 2, (int)testH / 2);
                        if (Math.Abs(px.R - 0xEE) > 15 || Math.Abs(px.G - 0x99) > 15 || Math.Abs(px.B - 0x33) > 15)
                            throw new Exception(string.Format("SelfTest pixel color mismatch: got RGB({0},{1},{2})", px.R, px.G, px.B));
                        Console.WriteLine(string.Format("[SelfTest] D3D11 OpenSharedResourceByName + Readback + JPEG OK! ({0}x{1}, {2} bytes, center RGB=({3},{4},{5}))",
                            outW, outH, jpg.Length, px.R, px.G, px.B));
                    }
                }
            }
            finally
            {
                if (sharedHandle != IntPtr.Zero) CloseHandle(sharedHandle);
                SafeRelease(ref dxgiRes1);
                SafeRelease(ref prodTex);
                SafeRelease(ref prodCtx);
                SafeRelease(ref prodDev);
                SafeRelease(ref adapter);
                SafeRelease(ref factory);
            }
        }

        public byte[] EncodeCompactForBeamNg(byte[] fullJpegBytes, int maxW, int maxH)
        {
            if (fullJpegBytes == null || fullJpegBytes.Length == 0) return null;
            using (MemoryStream inMs = new MemoryStream(fullJpegBytes))
            using (Bitmap src = new Bitmap(inMs))
            {
                int w = src.Width;
                int h = src.Height;
                if (w > maxW || h > maxH)
                {
                    double scale = Math.Min((double)maxW / w, (double)maxH / h);
                    w = Math.Max(64, (int)Math.Round(w * scale));
                    h = Math.Max(64, (int)Math.Round(h * scale));
                }

                if (_scaledBmp == null || _scaledBmp.Width != w || _scaledBmp.Height != h)
                {
                    if (_scaledBmp != null) _scaledBmp.Dispose();
                    _scaledBmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                }

                using (Graphics g = Graphics.FromImage(_scaledBmp))
                {
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.CompositingQuality = CompositingQuality.HighSpeed;
                    g.DrawImage(src, 0, 0, w, h);
                }

                _compactStream.SetLength(0);
                _scaledBmp.Save(_compactStream, _jpegCodec, _compactJpegParams);
                return _compactStream.ToArray();
            }
        }

        public void Dispose()
        {
            ReleaseTextures();
            SafeRelease(ref _context);
            SafeRelease(ref _device1);
            SafeRelease(ref _device);
            if (_scaledBmp != null) { _scaledBmp.Dispose(); _scaledBmp = null; }
            _jpegParams.Dispose();
            _compactJpegParams.Dispose();
            _jpegStream.Dispose();
            _compactStream.Dispose();
        }
    }
}
