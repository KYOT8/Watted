using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Watted.Module.Tests.Bench
{
    public sealed class GpuException : Exception
    {
        public GpuException(string message) : base(message) { }
    }

    /// <summary>
    /// Obliczenia na karcie graficznej przez DirectX 11 (compute shader), bez zewnętrznych bibliotek:
    /// bezpośrednie wywołania COM. Numery metod w tablicach wirtualnych (vtable) są sprawdzone z nagłówkami
    /// d3d11.h / dxgi.h / d3dcommon.h. Używane tylko w osobnym procesie (tryb --gpu-worker), więc ewentualny
    /// błąd sterownika nie zamyka Watted.
    /// </summary>
    internal sealed unsafe class GpuCompute : IDisposable
    {
        public sealed class AdapterInfo
        {
            public int Index { get; init; }
            public string Name { get; init; } = "";
            public long DedicatedBytes { get; init; }
            public long SharedBytes { get; init; }
            public uint VendorId { get; init; }
        }

        // ------------------------------------------------------------------ struktury (układ jak w nagłówkach)

        [StructLayout(LayoutKind.Sequential)]
        private struct AdapterDesc1
        {
            public fixed char Description[128];
            public uint VendorId, DeviceId, SubSysId, Revision;
            public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BufferDesc
        {
            public uint ByteWidth, Usage, BindFlags, CpuAccessFlags, MiscFlags, StructureByteStride;
        }

        // D3D11_UNORDERED_ACCESS_VIEW_DESC: Format, ViewDimension + unia (najwięcej 3 × UINT)
        [StructLayout(LayoutKind.Sequential)]
        private struct UavDesc
        {
            public uint Format, ViewDimension, FirstElement, NumElements, Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QueryDesc
        {
            public uint Query, MiscFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MappedSubresource
        {
            public void* Data;
            public uint RowPitch, DepthPitch;
        }

        internal static int SizeOfAdapterDesc1 => sizeof(AdapterDesc1);
        internal static int SizeOfUavDesc => sizeof(UavDesc);
        internal static int SizeOfMapped => sizeof(MappedSubresource);

        // ------------------------------------------------------------------ stałe

        private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;
        private const int D3D_FEATURE_LEVEL_11_0 = 0xb000, D3D_FEATURE_LEVEL_11_1 = 0xb100;
        private const uint D3D11_SDK_VERSION = 7;
        private const uint USAGE_DEFAULT = 0, USAGE_STAGING = 3;
        private const uint BIND_UNORDERED_ACCESS = 0x80;
        private const uint CPU_ACCESS_READ = 0x20000;
        private const uint MISC_BUFFER_STRUCTURED = 0x40;
        private const uint UAV_DIMENSION_BUFFER = 1;
        private const uint MAP_READ = 1;
        private const uint FEATURE_DOUBLES = 1;
        private const uint COMPILE_OPTIMIZATION_LEVEL3 = 0x8000, COMPILE_IEEE_STRICTNESS = 0x2000;

        // numery metod (vtable)
        private const int Release_ = 2;
        private const int Factory1_EnumAdapters1 = 12;
        private const int Adapter1_GetDesc1 = 10;
        private const int Blob_GetBufferPointer = 3, Blob_GetBufferSize = 4;
        private const int Device_CreateBuffer = 3, Device_CreateUnorderedAccessView = 8, Device_CreateComputeShader = 18,
                          Device_CreateQuery = 24, Device_CheckFeatureSupport = 33, Device_GetDeviceRemovedReason = 39;
        private const int Ctx_Map = 14, Ctx_Unmap = 15, Ctx_End = 28, Ctx_GetData = 29, Ctx_Dispatch = 41,
                          Ctx_CopyResource = 47, Ctx_CSSetUnorderedAccessViews = 68, Ctx_CSSetShader = 69, Ctx_ClearState = 110, Ctx_Flush = 111;

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(Guid* riid, void** factory);

        [DllImport("d3d11.dll", ExactSpelling = true)]
        private static extern int D3D11CreateDevice(void* adapter, int driverType, IntPtr software, uint flags,
            int* featureLevels, uint numLevels, uint sdkVersion, void** device, int* featureLevel, void** context);

        [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
        private static extern int D3DCompile(void* src, nuint srcSize, byte* sourceName, void* defines, void* include,
            byte* entryPoint, byte* target, uint flags1, uint flags2, void** code, void** errors);

        private static void* Fn(void* obj, int index) => (*(void***)obj)[index];

        private static void Release(ref void* obj)
        {
            if (obj == null) return;
            ((delegate* unmanaged<void*, uint>)Fn(obj, Release_))(obj);
            obj = null;
        }

        private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

        // ------------------------------------------------------------------ karty

        public static List<AdapterInfo> ListAdapters()
        {
            var list = new List<AdapterInfo>();
            void* factory = null;
            Guid iid = IID_IDXGIFactory1;
            int hr = CreateDXGIFactory1(&iid, &factory);
            if (hr < 0) throw new GpuException($"CreateDXGIFactory1 0x{hr:X8}");
            try
            {
                for (uint i = 0; i < 16; i++)
                {
                    void* adapter = null;
                    hr = ((delegate* unmanaged<void*, uint, void**, int>)Fn(factory, Factory1_EnumAdapters1))(factory, i, &adapter);
                    if (hr == DXGI_ERROR_NOT_FOUND || hr < 0) break;
                    try
                    {
                        AdapterDesc1 d;
                        if (((delegate* unmanaged<void*, AdapterDesc1*, int>)Fn(adapter, Adapter1_GetDesc1))(adapter, &d) < 0) continue;
                        if ((d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) continue; // "Microsoft Basic Render Driver"
                        list.Add(new AdapterInfo
                        {
                            Index = (int)i,
                            Name = new string(d.Description).Trim(),
                            DedicatedBytes = (long)d.DedicatedVideoMemory,
                            SharedBytes = (long)d.SharedSystemMemory,
                            VendorId = d.VendorId,
                        });
                    }
                    finally { Release(ref adapter); }
                }
            }
            finally { Release(ref factory); }
            return list;
        }

        // ------------------------------------------------------------------ urządzenie

        private void* _device, _ctx, _query;
        public AdapterInfo Adapter { get; }
        public bool SupportsDoubles { get; }

        private GpuCompute(AdapterInfo info, void* device, void* ctx)
        {
            Adapter = info;
            _device = device;
            _ctx = ctx;

            var qd = new QueryDesc { Query = 0 /* EVENT */ };
            void* q = null;
            Check(((delegate* unmanaged<void*, QueryDesc*, void**, int>)Fn(_device, Device_CreateQuery))(_device, &qd, &q), "CreateQuery");
            _query = q;

            int doubles = 0;
            if (((delegate* unmanaged<void*, uint, void*, uint, int>)Fn(_device, Device_CheckFeatureSupport))(_device, FEATURE_DOUBLES, &doubles, 4) >= 0)
                SupportsDoubles = doubles != 0;
        }

        public static GpuCompute Create(int adapterIndex)
        {
            void* factory = null;
            Guid iid = IID_IDXGIFactory1;
            int hr = CreateDXGIFactory1(&iid, &factory);
            if (hr < 0) throw new GpuException($"CreateDXGIFactory1 0x{hr:X8}");
            void* adapter = null;
            try
            {
                hr = ((delegate* unmanaged<void*, uint, void**, int>)Fn(factory, Factory1_EnumAdapters1))(factory, (uint)adapterIndex, &adapter);
                if (hr < 0) throw new GpuException("Adapter not found");
                AdapterDesc1 d;
                hr = ((delegate* unmanaged<void*, AdapterDesc1*, int>)Fn(adapter, Adapter1_GetDesc1))(adapter, &d);
                if (hr < 0) throw new GpuException($"GetDesc1 0x{hr:X8}");
                var info = new AdapterInfo
                {
                    Index = adapterIndex,
                    Name = new string(d.Description).Trim(),
                    DedicatedBytes = (long)d.DedicatedVideoMemory,
                    SharedBytes = (long)d.SharedSystemMemory,
                    VendorId = d.VendorId,
                };

                void* device = null, ctx = null;
                int level = 0;
                int* levels = stackalloc int[] { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
                // z konkretną kartą typ sterownika musi być UNKNOWN (0)
                hr = D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, levels, 2, D3D11_SDK_VERSION, &device, &level, &ctx);
                if (hr < 0) hr = D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, levels + 1, 1, D3D11_SDK_VERSION, &device, &level, &ctx);
                if (hr < 0) throw new GpuException($"D3D11CreateDevice 0x{hr:X8} (DirectX 11 required)");
                return new GpuCompute(info, device, ctx);
            }
            finally
            {
                Release(ref adapter);
                Release(ref factory);
            }
        }

        public void Dispose()
        {
            if (_ctx != null)
            {
                try { ((delegate* unmanaged<void*, void>)Fn(_ctx, Ctx_ClearState))(_ctx); } catch { }
            }
            Release(ref _query);
            Release(ref _ctx);
            Release(ref _device);
        }

        private void Check(int hr, string what)
        {
            if (hr >= 0) return;
            if (_device != null)
            {
                int reason = ((delegate* unmanaged<void*, int>)Fn(_device, Device_GetDeviceRemovedReason))(_device);
                if (reason < 0) throw new GpuException($"{what}: device removed 0x{reason:X8}");
            }
            throw new GpuException($"{what} 0x{hr:X8}");
        }

        // ------------------------------------------------------------------ zasoby

        private sealed class Kernel : IDisposable
        {
            public void* Shader;
            public void Dispose() => Release(ref Shader);
        }

        private Kernel CompileKernel(string source)
        {
            byte[] src = Encoding.ASCII.GetBytes(source);
            byte[] entry = Encoding.ASCII.GetBytes("main\0");
            byte[] target = Encoding.ASCII.GetBytes("cs_5_0\0");
            void* code = null, errors = null;
            int hr;
            fixed (byte* s = src, e = entry, t = target)
                hr = D3DCompile(s, (nuint)src.Length, null, null, null, e, t, COMPILE_OPTIMIZATION_LEVEL3 | COMPILE_IEEE_STRICTNESS, 0, &code, &errors);
            try
            {
                if (hr < 0)
                {
                    string msg = "";
                    if (errors != null)
                    {
                        var p = ((delegate* unmanaged<void*, void*>)Fn(errors, Blob_GetBufferPointer))(errors);
                        var n = ((delegate* unmanaged<void*, nuint>)Fn(errors, Blob_GetBufferSize))(errors);
                        msg = Marshal.PtrToStringAnsi((IntPtr)p, (int)n) ?? "";
                    }
                    throw new GpuException($"Shader compile 0x{hr:X8} {msg.Trim()}");
                }
                var ptr = ((delegate* unmanaged<void*, void*>)Fn(code, Blob_GetBufferPointer))(code);
                var size = ((delegate* unmanaged<void*, nuint>)Fn(code, Blob_GetBufferSize))(code);
                void* shader = null;
                Check(((delegate* unmanaged<void*, void*, nuint, void*, void**, int>)Fn(_device, Device_CreateComputeShader))(_device, ptr, size, null, &shader), "CreateComputeShader");
                return new Kernel { Shader = shader };
            }
            finally
            {
                Release(ref code);
                Release(ref errors);
            }
        }

        private sealed class GpuBuffer : IDisposable
        {
            public void* Buffer, Uav;
            public uint Bytes;
            public void Dispose()
            {
                Release(ref Uav);
                Release(ref Buffer);
            }
        }

        private GpuBuffer CreateUavBuffer(uint bytes)
        {
            var bd = new BufferDesc
            {
                ByteWidth = bytes,
                Usage = USAGE_DEFAULT,
                BindFlags = BIND_UNORDERED_ACCESS,
                MiscFlags = MISC_BUFFER_STRUCTURED,
                StructureByteStride = 4,
            };
            var gb = new GpuBuffer { Bytes = bytes };
            void* buf = null;
            Check(((delegate* unmanaged<void*, BufferDesc*, void*, void**, int>)Fn(_device, Device_CreateBuffer))(_device, &bd, null, &buf), "CreateBuffer");
            gb.Buffer = buf;
            var ud = new UavDesc { Format = 0, ViewDimension = UAV_DIMENSION_BUFFER, FirstElement = 0, NumElements = bytes / 4, Flags = 0 };
            void* uav = null;
            int hr = ((delegate* unmanaged<void*, void*, UavDesc*, void**, int>)Fn(_device, Device_CreateUnorderedAccessView))(_device, buf, &ud, &uav);
            if (hr < 0) { gb.Dispose(); Check(hr, "CreateUnorderedAccessView"); }
            gb.Uav = uav;
            return gb;
        }

        private void* CreateStaging(uint bytes)
        {
            var bd = new BufferDesc { ByteWidth = bytes, Usage = USAGE_STAGING, CpuAccessFlags = CPU_ACCESS_READ };
            void* buf = null;
            Check(((delegate* unmanaged<void*, BufferDesc*, void*, void**, int>)Fn(_device, Device_CreateBuffer))(_device, &bd, null, &buf), "CreateBuffer staging");
            return buf;
        }

        // ------------------------------------------------------------------ wykonanie

        private void Bind(Kernel k, GpuBuffer output)
        {
            ((delegate* unmanaged<void*, void*, void**, uint, void>)Fn(_ctx, Ctx_CSSetShader))(_ctx, k.Shader, null, 0);
            void* uav = output.Uav;
            ((delegate* unmanaged<void*, uint, uint, void**, uint*, void>)Fn(_ctx, Ctx_CSSetUnorderedAccessViews))(_ctx, 0, 1, &uav, null);
        }

        private void Dispatch(uint groups) =>
            ((delegate* unmanaged<void*, uint, uint, uint, void>)Fn(_ctx, Ctx_Dispatch))(_ctx, groups, 1, 1);

        private void CopyResource(void* dst, void* src) =>
            ((delegate* unmanaged<void*, void*, void*, void>)Fn(_ctx, Ctx_CopyResource))(_ctx, dst, src);

        /// <summary>Czeka, aż karta skończy wszystko, co do niej wysłano.</summary>
        private void Finish()
        {
            ((delegate* unmanaged<void*, void*, void>)Fn(_ctx, Ctx_End))(_ctx, _query);
            ((delegate* unmanaged<void*, void>)Fn(_ctx, Ctx_Flush))(_ctx);
            var sw = Stopwatch.StartNew();
            int spins = 0;
            while (true)
            {
                int done = 0;
                int hr = ((delegate* unmanaged<void*, void*, void*, uint, uint, int>)Fn(_ctx, Ctx_GetData))(_ctx, _query, &done, 4, 0);
                if (hr == 0) return;
                if (hr < 0) Check(hr, "GetData");
                if (sw.Elapsed.TotalSeconds > 20) throw new GpuException("GPU timeout");
                if (++spins < 200) Thread.SpinWait(50);
                else Thread.Sleep(1);
            }
        }

        /// <summary>Suma kontrolna wyniku (kopia do pamięci dostępnej dla procesora).</summary>
        private ulong ReadChecksum(GpuBuffer output, void* staging, uint count)
        {
            CopyResource(staging, output.Buffer);
            MappedSubresource m;
            Check(((delegate* unmanaged<void*, void*, uint, uint, uint, MappedSubresource*, int>)Fn(_ctx, Ctx_Map))(_ctx, staging, 0, MAP_READ, 0, &m), "Map");
            ulong h = 1469598103934665603UL;
            try
            {
                uint* p = (uint*)m.Data;
                for (uint i = 0; i < count; i++) h = (h ^ p[i]) * 1099511628211UL;
            }
            finally
            {
                ((delegate* unmanaged<void*, void*, uint, void>)Fn(_ctx, Ctx_Unmap))(_ctx, staging, 0);
            }
            return h;
        }

        // ------------------------------------------------------------------ shadery

        private const int Iterations = 512;
        private const int GroupSize = 256;
        private const uint MaxGroups = 4096;

        // odwzorowanie logistyczne x → r·x·(1−x): chaotyczne (błąd sprzętu szybko rośnie i widać go w wyniku),
        // ograniczone do (0, 1) i niemożliwe do uproszczenia przez kompilator. 8 niezależnych ciągów float4,
        // 2 kroki na iterację, krok = mnożenie + mad = 3 flop na liczbę.
        private const long FlopsPerThread = Iterations * 2L * 8 * 4 * 3;

        private static string Fp32Source => @"
RWStructuredBuffer<float> Out : register(u0);
#define STEP(x) t = x * R; x = mad(-t, x, t);
[numthreads(256, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    float s = (float)(id.x & 4095) * (0.5f / 4096.0f) + 0.2f;
    const float4 R = float4(3.91f, 3.93f, 3.95f, 3.97f);
    float4 a = float4(s, s + 0.011f, s + 0.023f, s + 0.037f);
    float4 b = a + 0.041f; float4 c = a + 0.053f; float4 d = a + 0.067f;
    float4 e = a + 0.071f; float4 f = a + 0.083f; float4 g = a + 0.097f; float4 h = a + 0.101f;
    float4 t;
    [loop] for (uint i = 0; i < " + Iterations + @"; i++)
    {
        STEP(a) STEP(b) STEP(c) STEP(d) STEP(e) STEP(f) STEP(g) STEP(h)
        STEP(a) STEP(b) STEP(c) STEP(d) STEP(e) STEP(f) STEP(g) STEP(h)
    }
    Out[id.x] = dot(a + b + c + d + e + f + g + h, float4(1, 1, 1, 1));
}";

        // FP64: bez mad (podwójna precyzja w podstawowym zakresie DirectX 11 ma tylko mnożenie i dodawanie)
        private static string Fp64Source => @"
RWStructuredBuffer<float> Out : register(u0);
#define STEP(x) t = x * R; x = t - t * x;
[numthreads(256, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    double s = (double)((float)(id.x & 4095) * (0.5f / 4096.0f) + 0.2f); // float -> double only (basic double instruction set)
    const double4 R = double4(3.91, 3.93, 3.95, 3.97);
    double4 a = double4(s, s + 0.011, s + 0.023, s + 0.037);
    double4 b = a + 0.041; double4 c = a + 0.053; double4 d = a + 0.067;
    double4 e = a + 0.071; double4 f = a + 0.083; double4 g = a + 0.097; double4 h = a + 0.101;
    double4 t;
    [loop] for (uint i = 0; i < " + Iterations + @"; i++)
    {
        STEP(a) STEP(b) STEP(c) STEP(d) STEP(e) STEP(f) STEP(g) STEP(h)
        STEP(a) STEP(b) STEP(c) STEP(d) STEP(e) STEP(f) STEP(g) STEP(h)
    }
    double4 sum = a + b + c + d + e + f + g + h;
    Out[id.x] = (float)(sum.x + sum.y + sum.z + sum.w);
}";

        /// <summary>
        /// Dobiera liczbę grup tak, żeby jedno wywołanie trwało ok. 15 ms (daleko od limitu 2 s, po którym
        /// Windows resetuje sterownik), a paczkę wywołań tak, żeby trwała ok. 100 ms.
        /// </summary>
        private (uint Groups, int Batch) Calibrate(Kernel k, GpuBuffer output, uint startGroups)
        {
            Bind(k, output);
            Dispatch(startGroups); // rozgrzewka (kompilacja w sterowniku)
            Finish();
            uint groups = startGroups;
            double ms;
            for (int attempt = 0; ; attempt++)
            {
                // pomiar zawsze dla ostatecznej liczby grup (paczka liczona z tego czasu)
                var sw = Stopwatch.StartNew();
                Dispatch(groups);
                Finish();
                ms = sw.Elapsed.TotalMilliseconds;
                if (ms >= 8 || groups >= MaxGroups || attempt >= 6) break;
                groups = (uint)Math.Min(MaxGroups, groups * Math.Clamp(15.0 / Math.Max(ms, 0.05), 2, 64));
            }
            int batch = (int)Math.Clamp(100.0 / Math.Max(ms, 0.5), 1, 200);
            return (groups, batch);
        }

        /// <summary>Szczytowa wydajność obliczeń (GFLOPS) - najlepsza z kilku serii.</summary>
        private double Measure(string source, uint startGroups, double seconds)
        {
            using var k = CompileKernel(source);
            using var output = CreateUavBuffer(MaxGroups * GroupSize * 4);
            var (groups, batch) = Calibrate(k, output, startGroups);
            double best = 0;
            var total = Stopwatch.StartNew();
            while (total.Elapsed.TotalSeconds < seconds)
            {
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < batch; i++) Dispatch(groups);
                Finish();
                double sec = sw.Elapsed.TotalSeconds;
                double flops = (double)groups * GroupSize * FlopsPerThread * batch;
                if (sec > 0) best = Math.Max(best, flops / sec / 1e9);
            }
            return best;
        }

        public double BenchFp32(double seconds = 3) => Measure(Fp32Source, 64, seconds);

        public double BenchFp64(double seconds = 2) => SupportsDoubles ? Measure(Fp64Source, 8, seconds) : -1;

        /// <summary>Przepustowość pamięci karty (GB/s, odczyt + zapis) - kopiowanie między dwoma dużymi buforami.</summary>
        public double BenchMemory(double seconds = 2)
        {
            long dedicated = Adapter.DedicatedBytes;
            uint size = dedicated >= (2L << 30) ? 256u << 20 : dedicated >= (512L << 20) ? 128u << 20 : 64u << 20;
            GpuBuffer? a = null, b = null;
            for (; size >= 16u << 20; size /= 2)
            {
                try
                {
                    a = CreateUavBuffer(size);
                    b = CreateUavBuffer(size);
                    break;
                }
                catch (GpuException)
                {
                    a?.Dispose(); b?.Dispose();
                    a = b = null;
                }
            }
            if (a == null || b == null) throw new GpuException("Not enough video memory");
            try
            {
                CopyResource(b.Buffer, a.Buffer);
                Finish();
                var sw1 = Stopwatch.StartNew();
                CopyResource(b.Buffer, a.Buffer);
                Finish();
                int batch = (int)Math.Clamp(0.1 / Math.Max(sw1.Elapsed.TotalSeconds, 0.0001), 1, 400);
                double best = 0;
                var total = Stopwatch.StartNew();
                while (total.Elapsed.TotalSeconds < seconds)
                {
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < batch; i++)
                    {
                        if ((i & 1) == 0) CopyResource(b.Buffer, a.Buffer);
                        else CopyResource(a.Buffer, b.Buffer);
                    }
                    Finish();
                    double sec = sw.Elapsed.TotalSeconds;
                    if (sec > 0) best = Math.Max(best, 2.0 * size * batch / sec / 1e9);
                }
                return best;
            }
            finally
            {
                a.Dispose();
                b.Dispose();
            }
        }

        /// <summary>
        /// Obciążenie ciągłe: obliczenia FP32 bez przerwy. Co sekundę podaje wydajność (GFLOPS), co ok. 3 s sprawdza,
        /// czy wynik jest identyczny jak na początku (inny wynik = błąd karty: niestabilne podkręcenie, przegrzana pamięć).
        /// </summary>
        public void Stress(Func<bool> shouldStop, Action<double> onRate, Action<bool> onCheck)
        {
            using var k = CompileKernel(Fp32Source);
            using var output = CreateUavBuffer(MaxGroups * GroupSize * 4);
            var (groups, batch) = Calibrate(k, output, 64);
            void* staging = CreateStaging(output.Bytes);
            try
            {
                uint count = groups * GroupSize;
                ulong reference = ReadChecksum(output, staging, count);
                var rateSw = Stopwatch.StartNew();
                var checkSw = Stopwatch.StartNew();
                double flops = 0;
                while (!shouldStop())
                {
                    for (int i = 0; i < batch; i++) Dispatch(groups);
                    Finish();
                    flops += (double)groups * GroupSize * FlopsPerThread * batch;
                    if (rateSw.Elapsed.TotalSeconds >= 1)
                    {
                        onRate(flops / rateSw.Elapsed.TotalSeconds / 1e9);
                        flops = 0;
                        rateSw.Restart();
                    }
                    if (checkSw.Elapsed.TotalSeconds >= 3)
                    {
                        onCheck(ReadChecksum(output, staging, count) == reference);
                        checkSw.Restart();
                        rateSw.Restart(); // czas kopiowania nie wlicza się do wydajności
                        flops = 0;
                    }
                }
            }
            finally
            {
                Release(ref staging);
            }
        }
    }
}
