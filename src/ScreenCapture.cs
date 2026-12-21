using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace LegionAmbient
{
    // ------------------------------------------------------------------ COM / D3D11 / DXGI plumbing

    internal static class Com
    {
        public static IntPtr Slot(IntPtr obj, int index)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(obj);
            return Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
        }

        public static T Fn<T>(IntPtr obj, int index) where T : class
        {
            return Marshal.GetDelegateForFunctionPointer(Slot(obj, index), typeof(T)) as T;
        }

        public static void Release(ref IntPtr p)
        {
            if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; }
        }

        public static IntPtr QI(IntPtr obj, Guid iid)
        {
            IntPtr r;
            return Marshal.QueryInterface(obj, ref iid, out r) == 0 ? r : IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public LUID AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DXGI_OUTDUPL_DESC
    {
        public uint Width, Height, RefreshNumerator, RefreshDenominator;
        public int Format, ScanlineOrdering, Scaling;
        public int Rotation;
        public int DesktopImageInSystemMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedContentMaskedOut;
        public int PointerX, PointerY, PointerVisible;
        public uint TotalMetadataBufferSize, PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize;
        public int Format;
        public uint SampleCount, SampleQuality;
        public int Usage;
        public uint BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_SAMPLER_DESC
    {
        public int Filter, AddressU, AddressV, AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public int ComparisonFunc;
        public float Border0, Border1, Border2, Border3, MinLOD, MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_BUFFER_DESC { public uint ByteWidth; public int Usage; public uint BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_SUBRESOURCE_DATA { public IntPtr pSysMem; public uint SysMemPitch, SysMemSlicePitch; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_MAPPED_SUBRESOURCE { public IntPtr pData; public uint RowPitch, DepthPitch; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_VIEWPORT { public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth; }

    internal static class D3D
    {
        // DXGI
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int EnumAdapters1(IntPtr self, uint index, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int EnumOutputs(IntPtr self, uint index, out IntPtr output);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int AdapterGetDesc1(IntPtr self, out DXGI_ADAPTER_DESC1 desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int OutputGetDesc(IntPtr self, out DXGI_OUTPUT_DESC desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DuplicateOutput(IntPtr self, IntPtr device, out IntPtr dupl);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DuplicateOutput1(IntPtr self, IntPtr device, uint flags, uint count, [In] int[] formats, out IntPtr dupl);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void DuplGetDesc(IntPtr self, out DXGI_OUTDUPL_DESC desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int AcquireNextFrame(IntPtr self, uint timeoutMs, out DXGI_OUTDUPL_FRAME_INFO info, out IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int ReleaseFrame(IntPtr self);
        // ID3D11Device
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int CreateBuffer(IntPtr self, ref D3D11_BUFFER_DESC desc, ref D3D11_SUBRESOURCE_DATA init, out IntPtr buffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int CreateTexture2D(IntPtr self, ref D3D11_TEXTURE2D_DESC desc, IntPtr init, out IntPtr tex);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int CreateView(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr view);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int CreateShader(IntPtr self, [In] byte[] code, UIntPtr length, IntPtr linkage, out IntPtr shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int CreateSamplerState(IntPtr self, ref D3D11_SAMPLER_DESC desc, out IntPtr sampler);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetDeviceRemovedReason(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Texture2DGetDesc(IntPtr self, out D3D11_TEXTURE2D_DESC desc);
        // ID3D11DeviceContext
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void SetArray(IntPtr self, uint start, uint count, [In] IntPtr[] items);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void SetShader(IntPtr self, IntPtr shader, IntPtr classInstances, uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Draw(IntPtr self, uint vertexCount, uint startVertex);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Map(IntPtr self, IntPtr resource, uint subresource, int mapType, uint flags, out D3D11_MAPPED_SUBRESOURCE mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Unmap(IntPtr self, IntPtr resource, uint subresource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void SetPtr(IntPtr self, IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void SetInt(IntPtr self, int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void OMSetRenderTargets(IntPtr self, uint count, [In] IntPtr[] rtvs, IntPtr dsv);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void RSSetViewports(IntPtr self, uint count, ref D3D11_VIEWPORT vp);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void CopyResource(IntPtr self, IntPtr dst, IntPtr src);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void NoArgs(IntPtr self);
        // ID3DBlob
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate IntPtr BlobPointer(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate UIntPtr BlobSize(IntPtr self);
        // d3dcompiler_47!D3DCompile
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int D3DCompile([In] byte[] src, UIntPtr srcLen, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines, IntPtr include,
            [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);

        [DllImport("d3d11.dll")]
        public static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, [In] int[] featureLevels, uint numLevels,
            uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

        [DllImport("dxgi.dll")] public static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        public static readonly Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        public static readonly Guid IID_IDXGIOutput1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
        public static readonly Guid IID_IDXGIOutput5 = new Guid("80a07424-ab52-42eb-833c-0c42fd282d98");
        public static readonly Guid IID_ID3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        public const int DXGI_FORMAT_R16G16B16A16_FLOAT = 10, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB = 29, DXGI_FORMAT_B8G8R8A8_UNORM = 87;
        public const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
        public const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
        public const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
        public const int E_ACCESSDENIED = unchecked((int)0x80070005);
        public const uint BIND_SHADER_RESOURCE = 0x8, BIND_RENDER_TARGET = 0x20, BIND_CONSTANT_BUFFER = 0x4;
    }

    // ------------------------------------------------------------------ the capturer

    /// <summary>
    /// Captures one monitor with DXGI Desktop Duplication and shrinks it on the GPU to a small grid
    /// (default 128 px wide), averaging in linear light. Only that tiny grid is ever read back to the CPU.
    /// </summary>
    internal sealed class ScreenCapture : IDisposable
    {
        public int GridW, GridH;
        public byte[] Grid;              // RGBA8, sRGB encoded, GridW*GridH*4
        public string OutputName = "", AdapterName = "";
        public int DesktopW, DesktopH, Rotation;
        public bool Hdr;
        public float SdrScale = 1f;
        public bool ProtectedContentSeen;

        IntPtr device, context, output, dupl;
        IntPtr vs, ps, sampler, cbuffer, rtTex, rtv, staging, copyTex;
        bool needCopy;

        D3D.AcquireNextFrame acquire;
        D3D.ReleaseFrame releaseFrame;
        D3D.CreateView createSrv;
        D3D.CreateTexture2D createTex;
        D3D.SetArray psSetSrv, psSetSamplers, psSetCb;
        D3D.SetShader psSetShader, vsSetShader;
        D3D.Draw draw;
        D3D.Map map;
        D3D.Unmap unmap;
        D3D.SetPtr iaSetLayout;
        D3D.SetInt iaSetTopology;
        D3D.OMSetRenderTargets omSetRt;
        D3D.RSSetViewports rsSetVp;
        D3D.CopyResource copyResource;
        D3D.GetDeviceRemovedReason removedReason;

        readonly IntPtr[] one = new IntPtr[1];
        readonly IntPtr[] none = new IntPtr[1];
        D3D11_VIEWPORT viewport;

        static byte[] vsCode, psCode;
        static string shaderError;

        const string ShaderSource = @"
Texture2D tex : register(t0);
SamplerState smp : register(s0);
cbuffer Params : register(b0)
{
    float2 cellSize;   // one grid cell, in desktop UV
    float2 stepUV;     // distance between taps, in desktop UV
    int taps;          // taps per axis
    int rot;           // DXGI_MODE_ROTATION
    float hdr;         // 1 = scRGB FP16 source
    float sdrScale;    // scRGB -> SDR-white-relative
};
struct VSOut { float4 pos : SV_Position; };
VSOut VS(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}
float2 MapUV(float2 d)
{
    if (rot == 2) return float2(d.y, 1 - d.x);
    if (rot == 3) return float2(1 - d.x, 1 - d.y);
    if (rot == 4) return float2(1 - d.y, d.x);
    return d;
}
float3 ToLinear(float3 c)
{
    c = saturate(c);
    return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4);
}
float4 PS(VSOut i) : SV_Target
{
    float2 origin = (i.pos.xy - 0.5) * cellSize;
    float3 acc = 0;
    [loop] for (int y = 0; y < taps; y++)
    {
        [loop] for (int x = 0; x < taps; x++)
        {
            float2 d = origin + (float2(x, y) + 0.5) * stepUV;
            float3 c = tex.SampleLevel(smp, MapUV(d), 0).rgb;
            acc += hdr > 0.5 ? saturate(c * sdrScale) : ToLinear(c);
        }
    }
    return float4(acc / (taps * taps), 1);
}
";

        static bool EnsureShaders(out string error)
        {
            error = null;
            if (vsCode != null && psCode != null) return true;
            if (shaderError != null) { error = shaderError; return false; }
            IntPtr lib = Native.LoadLibrary("d3dcompiler_47.dll");
            if (lib == IntPtr.Zero) { error = shaderError = "d3dcompiler_47.dll not found"; return false; }
            try
            {
                IntPtr fn = Native.GetProcAddress(lib, "D3DCompile");
                if (fn == IntPtr.Zero) { error = shaderError = "D3DCompile not found"; return false; }
                var compile = (D3D.D3DCompile)Marshal.GetDelegateForFunctionPointer(fn, typeof(D3D.D3DCompile));
                byte[] src = Encoding.ASCII.GetBytes(ShaderSource);
                vsCode = CompileOne(compile, src, "VS", "vs_4_0", out error);
                if (vsCode == null) { shaderError = error; return false; }
                psCode = CompileOne(compile, src, "PS", "ps_4_0", out error);
                if (psCode == null) { shaderError = error; vsCode = null; return false; }
                return true;
            }
            finally { Native.FreeLibrary(lib); }
        }

        static byte[] CompileOne(D3D.D3DCompile compile, byte[] src, string entry, string target, out string error)
        {
            error = null;
            IntPtr code, errors;
            int hr = compile(src, (UIntPtr)src.Length, "ambient.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, 1u << 15, 0, out code, out errors);
            try
            {
                if (hr < 0 || code == IntPtr.Zero)
                {
                    error = "shader compile failed (0x" + hr.ToString("X8") + ")";
                    if (errors != IntPtr.Zero)
                    {
                        IntPtr p = Com.Fn<D3D.BlobPointer>(errors, 3)(errors);
                        error += ": " + Marshal.PtrToStringAnsi(p);
                    }
                    return null;
                }
                IntPtr ptr = Com.Fn<D3D.BlobPointer>(code, 3)(code);
                int size = (int)Com.Fn<D3D.BlobSize>(code, 4)(code).ToUInt64();
                byte[] bytes = new byte[size];
                Marshal.Copy(ptr, bytes, 0, size);
                return bytes;
            }
            finally
            {
                Com.Release(ref code);
                Com.Release(ref errors);
            }
        }

        struct OutputInfo { public IntPtr Adapter; public IntPtr Output; public DXGI_OUTPUT_DESC Desc; public string AdapterName; }

        /// <summary>monitor: 0 = primary display, 1..n = n-th attached display.</summary>
        public bool Init(int monitor, int gridWidth, out string error)
        {
            error = null;
            if (!EnsureShaders(out error)) return false;

            IntPtr factory = IntPtr.Zero;
            var outputs = new List<OutputInfo>();
            try
            {
                Guid iid = D3D.IID_IDXGIFactory1;
                int hr = D3D.CreateDXGIFactory1(ref iid, out factory);
                if (hr < 0) { error = "CreateDXGIFactory1 0x" + hr.ToString("X8"); return false; }
                var enumAdapters = Com.Fn<D3D.EnumAdapters1>(factory, 12);
                for (uint a = 0; ; a++)
                {
                    IntPtr adapter;
                    if (enumAdapters(factory, a, out adapter) < 0) break;
                    DXGI_ADAPTER_DESC1 ad;
                    string adName = Com.Fn<D3D.AdapterGetDesc1>(adapter, 10)(adapter, out ad) >= 0 ? ad.Description : "?";
                    var enumOutputs = Com.Fn<D3D.EnumOutputs>(adapter, 7);
                    for (uint o = 0; ; o++)
                    {
                        IntPtr outp;
                        if (enumOutputs(adapter, o, out outp) < 0) break;
                        DXGI_OUTPUT_DESC od;
                        if (Com.Fn<D3D.OutputGetDesc>(outp, 7)(outp, out od) >= 0 && od.AttachedToDesktop != 0)
                        {
                            Marshal.AddRef(adapter);
                            var info = new OutputInfo(); info.Adapter = adapter; info.Output = outp; info.Desc = od; info.AdapterName = adName;
                            outputs.Add(info);
                        }
                        else Marshal.Release(outp);
                    }
                    Marshal.Release(adapter);
                }
                if (outputs.Count == 0) { error = "no active display found"; return false; }

                int pick = 0;
                if (monitor <= 0)
                {
                    for (int i = 0; i < outputs.Count; i++)
                        if (outputs[i].Desc.DesktopCoordinates.Left == 0 && outputs[i].Desc.DesktopCoordinates.Top == 0) { pick = i; break; }
                }
                else pick = Math.Min(monitor - 1, outputs.Count - 1);

                OutputInfo chosen = outputs[pick];
                OutputName = chosen.Desc.DeviceName;
                AdapterName = chosen.AdapterName;

                int[] levels = { 0xb000, 0xa100, 0xa000 };
                int fl;
                hr = D3D.D3D11CreateDevice(chosen.Adapter, 0 /*UNKNOWN*/, IntPtr.Zero, 0, levels, (uint)levels.Length, 7, out device, out fl, out context);
                if (hr < 0) { error = "D3D11CreateDevice 0x" + hr.ToString("X8"); return false; }

                output = chosen.Output;
                Marshal.AddRef(output);

                // Prefer DuplicateOutput1 (HDR aware); fall back to DuplicateOutput.
                IntPtr out5 = Com.QI(output, D3D.IID_IDXGIOutput5);
                hr = -1;
                if (out5 != IntPtr.Zero)
                {
                    int[] formats = { D3D.DXGI_FORMAT_R16G16B16A16_FLOAT, D3D.DXGI_FORMAT_B8G8R8A8_UNORM };
                    hr = Com.Fn<D3D.DuplicateOutput1>(out5, 26)(out5, device, 0, (uint)formats.Length, formats, out dupl);
                    Com.Release(ref out5);
                }
                if (hr < 0)
                {
                    IntPtr out1 = Com.QI(output, D3D.IID_IDXGIOutput1);
                    if (out1 == IntPtr.Zero) { error = "IDXGIOutput1 unavailable"; return false; }
                    hr = Com.Fn<D3D.DuplicateOutput>(out1, 22)(out1, device, out dupl);
                    Com.Release(ref out1);
                }
                if (hr < 0)
                {
                    error = hr == D3D.E_ACCESSDENIED ? "screen is protected right now (lock screen / UAC)" : "DuplicateOutput 0x" + hr.ToString("X8");
                    return false;
                }

                DXGI_OUTDUPL_DESC dd;
                Com.Fn<D3D.DuplGetDesc>(dupl, 7)(dupl, out dd);
                Rotation = dd.Rotation;
                bool swap = dd.Rotation == 2 || dd.Rotation == 4;
                DesktopW = (int)(swap ? dd.Height : dd.Width);
                DesktopH = (int)(swap ? dd.Width : dd.Height);
                Hdr = dd.Format == D3D.DXGI_FORMAT_R16G16B16A16_FLOAT;
                SdrScale = Hdr ? QuerySdrScale(OutputName) : 1f;
                if (DesktopW <= 0 || DesktopH <= 0) { error = "invalid desktop size"; return false; }

                GridW = Math.Max(16, Math.Min(256, gridWidth));
                GridH = Math.Max(8, Math.Min(256, (int)Math.Round(GridW * (double)DesktopH / DesktopW)));
                Grid = new byte[GridW * GridH * 4];

                if (!CreateResources(out error)) return false;
                BindDelegates();
                return true;
            }
            finally
            {
                foreach (var o in outputs) { Marshal.Release(o.Adapter); Marshal.Release(o.Output); }
                Com.Release(ref factory);
            }
        }

        bool CreateResources(out string error)
        {
            error = null;
            int hr;
            createTex = Com.Fn<D3D.CreateTexture2D>(device, 5);

            var td = new D3D11_TEXTURE2D_DESC();
            td.Width = (uint)GridW; td.Height = (uint)GridH; td.MipLevels = 1; td.ArraySize = 1;
            td.Format = D3D.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB; td.SampleCount = 1; td.Usage = 0; td.BindFlags = D3D.BIND_RENDER_TARGET;
            hr = createTex(device, ref td, IntPtr.Zero, out rtTex);
            if (hr < 0) { error = "create grid texture 0x" + hr.ToString("X8"); return false; }
            hr = Com.Fn<D3D.CreateView>(device, 9)(device, rtTex, IntPtr.Zero, out rtv);
            if (hr < 0) { error = "create RTV 0x" + hr.ToString("X8"); return false; }

            td.Usage = 3 /*STAGING*/; td.BindFlags = 0; td.CPUAccessFlags = 0x20000 /*READ*/;
            hr = createTex(device, ref td, IntPtr.Zero, out staging);
            if (hr < 0) { error = "create staging texture 0x" + hr.ToString("X8"); return false; }

            var createShader = Com.Fn<D3D.CreateShader>(device, 12);
            hr = createShader(device, vsCode, (UIntPtr)vsCode.Length, IntPtr.Zero, out vs);
            if (hr < 0) { error = "create VS 0x" + hr.ToString("X8"); return false; }
            createShader = Com.Fn<D3D.CreateShader>(device, 15);
            hr = createShader(device, psCode, (UIntPtr)psCode.Length, IntPtr.Zero, out ps);
            if (hr < 0) { error = "create PS 0x" + hr.ToString("X8"); return false; }

            var sd = new D3D11_SAMPLER_DESC();
            sd.Filter = 0x14; /*MIN_MAG_LINEAR_MIP_POINT*/
            sd.AddressU = sd.AddressV = sd.AddressW = 3; /*CLAMP*/
            sd.MaxAnisotropy = 1; sd.ComparisonFunc = 1; sd.MaxLOD = float.MaxValue;
            hr = Com.Fn<D3D.CreateSamplerState>(device, 23)(device, ref sd, out sampler);
            if (hr < 0) { error = "create sampler 0x" + hr.ToString("X8"); return false; }

            // taps per axis: one bilinear tap covers 2x2 source pixels
            double cellPx = Math.Max(DesktopW / (double)GridW, DesktopH / (double)GridH);
            int taps = Math.Max(1, Math.Min(16, (int)Math.Ceiling(cellPx / 2.0)));
            float[] cb = new float[8];
            cb[0] = 1f / GridW; cb[1] = 1f / GridH;
            cb[2] = cb[0] / taps; cb[3] = cb[1] / taps;
            cb[4] = BitConverter.ToSingle(BitConverter.GetBytes(taps), 0);
            cb[5] = BitConverter.ToSingle(BitConverter.GetBytes(Rotation), 0);
            cb[6] = Hdr ? 1f : 0f;
            cb[7] = SdrScale;
            var bd = new D3D11_BUFFER_DESC(); bd.ByteWidth = 32; bd.Usage = 1 /*IMMUTABLE*/; bd.BindFlags = D3D.BIND_CONSTANT_BUFFER;
            GCHandle pin = GCHandle.Alloc(cb, GCHandleType.Pinned);
            try
            {
                var init = new D3D11_SUBRESOURCE_DATA(); init.pSysMem = pin.AddrOfPinnedObject();
                hr = Com.Fn<D3D.CreateBuffer>(device, 3)(device, ref bd, ref init, out cbuffer);
            }
            finally { pin.Free(); }
            if (hr < 0) { error = "create constant buffer 0x" + hr.ToString("X8"); return false; }

            viewport.Width = GridW; viewport.Height = GridH; viewport.MaxDepth = 1;
            return true;
        }

        void BindDelegates()
        {
            acquire = Com.Fn<D3D.AcquireNextFrame>(dupl, 8);
            releaseFrame = Com.Fn<D3D.ReleaseFrame>(dupl, 14);
            createSrv = Com.Fn<D3D.CreateView>(device, 7);
            removedReason = Com.Fn<D3D.GetDeviceRemovedReason>(device, 39);
            psSetSrv = Com.Fn<D3D.SetArray>(context, 8);
            psSetShader = Com.Fn<D3D.SetShader>(context, 9);
            psSetSamplers = Com.Fn<D3D.SetArray>(context, 10);
            vsSetShader = Com.Fn<D3D.SetShader>(context, 11);
            draw = Com.Fn<D3D.Draw>(context, 13);
            map = Com.Fn<D3D.Map>(context, 14);
            unmap = Com.Fn<D3D.Unmap>(context, 15);
            psSetCb = Com.Fn<D3D.SetArray>(context, 16);
            iaSetLayout = Com.Fn<D3D.SetPtr>(context, 17);
            iaSetTopology = Com.Fn<D3D.SetInt>(context, 24);
            omSetRt = Com.Fn<D3D.OMSetRenderTargets>(context, 33);
            rsSetVp = Com.Fn<D3D.RSSetViewports>(context, 44);
            copyResource = Com.Fn<D3D.CopyResource>(context, 47);
        }

        /// <summary>
        /// Waits up to timeoutMs for a new desktop image.
        /// Returns 1 = Grid updated, 0 = nothing new, -1 = capture lost (dispose and re-init).
        /// </summary>
        public int Acquire(uint timeoutMs)
        {
            DXGI_OUTDUPL_FRAME_INFO info;
            IntPtr resource;
            int hr = acquire(dupl, timeoutMs, out info, out resource);
            if (hr == D3D.DXGI_ERROR_WAIT_TIMEOUT) return 0;
            if (hr < 0) { LastError = "AcquireNextFrame 0x" + hr.ToString("X8"); return -1; }

            IntPtr tex = IntPtr.Zero, srv = IntPtr.Zero;
            bool drew = false;
            try
            {
                if (info.ProtectedContentMaskedOut != 0) ProtectedContentSeen = true;
                if (info.LastPresentTime == 0) return 0; // only the mouse pointer moved
                LastPresentQpc = info.LastPresentTime;
                LastFrameProtected = info.ProtectedContentMaskedOut != 0;

                tex = Com.QI(resource, D3D.IID_ID3D11Texture2D);
                if (tex == IntPtr.Zero) { LastError = "frame is not a texture"; return -1; }

                IntPtr src = tex;
                if (copyTex == IntPtr.Zero && !needCopy)
                {
                    D3D11_TEXTURE2D_DESC fd;
                    Com.Fn<D3D.Texture2DGetDesc>(tex, 10)(tex, out fd);
                    if ((fd.BindFlags & D3D.BIND_SHADER_RESOURCE) == 0)
                    {
                        needCopy = true;
                        fd.BindFlags = D3D.BIND_SHADER_RESOURCE; fd.Usage = 0; fd.CPUAccessFlags = 0; fd.MiscFlags = 0; fd.MipLevels = 1; fd.ArraySize = 1;
                        if (createTex(device, ref fd, IntPtr.Zero, out copyTex) < 0) { LastError = "create copy texture failed"; return -1; }
                    }
                }
                if (needCopy) { copyResource(context, copyTex, tex); src = copyTex; }

                hr = createSrv(device, src, IntPtr.Zero, out srv);
                if (hr < 0) { LastError = "CreateShaderResourceView 0x" + hr.ToString("X8"); return -1; }

                one[0] = rtv; omSetRt(context, 1, one, IntPtr.Zero);
                rsSetVp(context, 1, ref viewport);
                iaSetLayout(context, IntPtr.Zero);
                iaSetTopology(context, 4 /*TRIANGLELIST*/);
                vsSetShader(context, vs, IntPtr.Zero, 0);
                psSetShader(context, ps, IntPtr.Zero, 0);
                one[0] = srv; psSetSrv(context, 0, 1, one);
                one[0] = sampler; psSetSamplers(context, 0, 1, one);
                one[0] = cbuffer; psSetCb(context, 0, 1, one);
                draw(context, 3, 0);
                psSetSrv(context, 0, 1, none);
                none[0] = IntPtr.Zero; omSetRt(context, 1, none, IntPtr.Zero);
                drew = true;
            }
            finally
            {
                Com.Release(ref srv);
                Com.Release(ref tex);
                Com.Release(ref resource);
                releaseFrame(dupl);
            }
            if (!drew) return 0;

            copyResource(context, staging, rtTex);
            D3D11_MAPPED_SUBRESOURCE m;
            hr = map(context, staging, 0, 1 /*READ*/, 0, out m);
            if (hr < 0) { LastError = "Map 0x" + hr.ToString("X8") + " removed=0x" + removedReason(device).ToString("X8"); return -1; }
            try
            {
                int row = GridW * 4;
                for (int y = 0; y < GridH; y++)
                    Marshal.Copy(new IntPtr(m.pData.ToInt64() + (long)y * m.RowPitch), Grid, y * row, row);
            }
            finally { unmap(context, staging, 0); }
            return 1;
        }

        public string LastError = "";

        /// <summary>QueryPerformanceCounter time at which the last captured image was presented (same clock as Stopwatch.GetTimestamp).</summary>
        public long LastPresentQpc;

        /// <summary>True when Windows blacked out copy-protected content (DRM video) in the last captured image.</summary>
        public bool LastFrameProtected;

        /// <summary>scRGB multiplier so that the user's "SDR content brightness" maps to 1.0.</summary>
        static float QuerySdrScale(string gdiName)
        {
            try
            {
                uint np, nm;
                if (Native.GetDisplayConfigBufferSizes(2 /*QDC_ONLY_ACTIVE_PATHS*/, out np, out nm) != 0 || np == 0) return 0.4f;
                var paths = new DISPLAYCONFIG_PATH_INFO[np];
                IntPtr modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * 64);
                try
                {
                    if (Native.QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return 0.4f;
                }
                finally { Marshal.FreeHGlobal(modes); }
                for (int i = 0; i < np; i++)
                {
                    var sn = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                    sn.header.type = 1; sn.header.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME));
                    sn.header.adapterId = paths[i].sourceInfo.adapterId; sn.header.id = paths[i].sourceInfo.id;
                    if (Native.DisplayConfigGetDeviceInfo(ref sn) != 0) continue;
                    if (!string.Equals(sn.viewGdiDeviceName, gdiName, StringComparison.OrdinalIgnoreCase)) continue;
                    var wl = new DISPLAYCONFIG_SDR_WHITE_LEVEL();
                    wl.header.type = 11; wl.header.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_SDR_WHITE_LEVEL));
                    wl.header.adapterId = paths[i].targetInfo.adapterId; wl.header.id = paths[i].targetInfo.id;
                    if (Native.DisplayConfigGetDeviceInfo(ref wl) == 0 && wl.SDRWhiteLevel >= 1000)
                        return 1000f / wl.SDRWhiteLevel;
                }
            }
            catch { }
            return 0.4f; // ~200 nits, a typical SDR content brightness
        }

        public void Dispose()
        {
            Com.Release(ref dupl);
            Com.Release(ref copyTex);
            Com.Release(ref cbuffer);
            Com.Release(ref sampler);
            Com.Release(ref ps);
            Com.Release(ref vs);
            Com.Release(ref staging);
            Com.Release(ref rtv);
            Com.Release(ref rtTex);
            if (context != IntPtr.Zero)
            {
                Com.Fn<D3D.NoArgs>(context, 110)(context); // ClearState
                Com.Fn<D3D.NoArgs>(context, 111)(context); // Flush
            }
            Com.Release(ref context);
            Com.Release(ref output);
            Com.Release(ref device);
        }
    }
}
