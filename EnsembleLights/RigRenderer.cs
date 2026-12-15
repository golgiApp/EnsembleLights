using System;
using System.Numerics;
using System.Runtime.InteropServices;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using Format = SharpDX.DXGI.Format;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace EnsembleLights {
    // Draws the rig's triangles into a texture. The rig has a depth buffer of its own, so nearer parts cover farther ones
    // from every angle, and each pixel is also compared with the game's depth so the scene can hide the rig.
    // Solid triangles are drawn first and write depth. Light is drawn after them in the order given, and only tests depth.
    // The scene comparison, alpha correction and UI mask follow Pictomancy by sourpuh (AGPL-3.0, see ThirdParty.txt).
    internal sealed class RigRenderer : IDisposable {
        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex { public Vector3 Position; public uint Color; public float Tolerance; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Constants { public Matrix4x4 ViewProjection; public Vector2 PixelToUv; public float Near, UseMask; }

        private const int MaxVertices = 600000;
        private const string Shader = @"
            cbuffer Constants : register(b0) { row_major float4x4 viewProjection; float2 pixelToUv; float near; float useMask; };
            Texture2D<float4> first : register(t0);
            Texture2D<float4> second : register(t1);
            struct Input { float3 position : POSITION; float4 color : COLOR; float tolerance : TOLERANCE; };
            struct Point { float4 position : SV_POSITION; float4 color : COLOR; nointerpolation float tolerance : TOLERANCE; };

            Point World(Input v) {
                Point p; p.position = mul(float4(v.position, 1), viewProjection); p.color = v.color; p.tolerance = v.tolerance; return p;
            }
            // Cut-outs are given in screen coordinates and sit on the near plane.
            Point Screen(Input v) {
                Point p; p.position = float4(v.position, 1); p.color = v.color; p.tolerance = v.tolerance; return p;
            }
            // Depth runs from 1 at the near plane to 0 at infinity, so near / depth is the distance in metres.
            float4 Rig(Point p) : SV_TARGET {
                uint w, h; first.GetDimensions(w, h);
                int2 at = min(int2(p.position.xy * pixelToUv * float2(w, h)), int2(w, h) - 1);
                float scene = near / max(first.Load(int3(at, 0)).r, 1e-6), here = near / max(p.position.z, 1e-6);
                clip(here - scene <= p.tolerance ? 1 : -1);
                return p.color;
            }
            float4 Whole(uint id : SV_VertexID) : SV_POSITION {
                float2 uv = float2((id << 1) & 2, id & 2);
                return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
            }
            // The overlay multiplies by alpha once more, so divide by it here. The mask is the alpha the game's UI left behind.
            float4 Finish(float4 position : SV_POSITION) : SV_TARGET {
                float4 color = first.Load(int3(position.xy, 0));
                if (color.a > 0) color.rgb /= color.a;
                if (useMask > .5) { float clear = 1 - second.Load(int3(position.xy, 0)).a; color.a *= clear * clear; }
                return color;
            }";

        private readonly Device device;
        private readonly DeviceContext context;
        private readonly VertexShader world, screen, whole;
        private readonly PixelShader rig, finish;
        private readonly InputLayout layout;
        private readonly Buffer constants;
        private readonly DepthStencilState solidDepth, lightDepth, noDepth;
        private readonly RasterizerState bothSides;
        private readonly BlendState blend, opaque;

        private Buffer vertices; private int capacity;
        private Texture2D colorTexture, depthTexture, resultTexture, maskTexture;
        private RenderTargetView colorTarget, resultTarget;
        private ShaderResourceView colorView, resultView, maskView;
        private DepthStencilView depthTarget;
        private int width, height;

        private Vertex[] cuts = new Vertex[600], solids = new Vertex[60000], lights = new Vertex[60000];
        private int cutCount, solidCount, lightCount;
        public Device Device { get { return device; } }
        public bool Any { get { return solidCount + lightCount > 0; } }

        public RigRenderer(Device device) {
            this.device = device;
            context = new DeviceContext(device);
            byte[] code = Compile("World", "vs_5_0");
            world = new VertexShader(device, code);
            layout = new InputLayout(device, code, new[] {
                new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                new InputElement("COLOR", 0, Format.R8G8B8A8_UNorm, 12, 0),
                new InputElement("TOLERANCE", 0, Format.R32_Float, 16, 0) });
            screen = new VertexShader(device, Compile("Screen", "vs_5_0"));
            whole = new VertexShader(device, Compile("Whole", "vs_5_0"));
            rig = new PixelShader(device, Compile("Rig", "ps_5_0"));
            finish = new PixelShader(device, Compile("Finish", "ps_5_0"));
            constants = new Buffer(device, Marshal.SizeOf<Constants>(), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);

            var depth = DepthStencilStateDescription.Default();
            depth.IsStencilEnabled = false; depth.IsDepthEnabled = true; depth.DepthComparison = Comparison.GreaterEqual;
            depth.DepthWriteMask = DepthWriteMask.All; solidDepth = new DepthStencilState(device, depth);
            depth.DepthWriteMask = DepthWriteMask.Zero; lightDepth = new DepthStencilState(device, depth);
            depth.IsDepthEnabled = false; noDepth = new DepthStencilState(device, depth);
            var raster = RasterizerStateDescription.Default(); raster.CullMode = CullMode.None;
            bothSides = new RasterizerState(device, raster);
            var mix = BlendStateDescription.Default();
            opaque = new BlendState(device, mix);
            mix.RenderTarget[0].IsBlendEnabled = true;
            mix.RenderTarget[0].SourceBlend = BlendOption.SourceAlpha; mix.RenderTarget[0].DestinationBlend = BlendOption.InverseSourceAlpha;
            mix.RenderTarget[0].SourceAlphaBlend = BlendOption.One; mix.RenderTarget[0].DestinationAlphaBlend = BlendOption.InverseSourceAlpha;
            blend = new BlendState(device, mix);
        }
        private static byte[] Compile(string entry, string profile) {
            using (var result = ShaderBytecode.Compile(Shader, entry, profile)) {
                if (result.Bytecode == null) throw new InvalidOperationException("Shader " + entry + ": " + result.Message);
                return result.Bytecode.Data;
            }
        }

        public void Clear() { cutCount = solidCount = lightCount = 0; }
        private static void Add(ref Vertex[] list, ref int count, Vector3 position, uint color, float tolerance) {
            if (count == list.Length) Array.Resize(ref list, count * 2);
            list[count++] = new Vertex { Position = position, Color = color, Tolerance = tolerance };
        }
        // World coordinates; a triangle with full alpha at every corner is solid.
        public void Triangle(Vector3 a, Vector3 b, Vector3 c, uint colorA, uint colorB, uint colorC, float tolerance) {
            if (solidCount + lightCount + 3 > MaxVertices) return;
            if ((colorA & colorB & colorC) >> 24 == 255) {
                Add(ref solids, ref solidCount, a, colorA, tolerance); Add(ref solids, ref solidCount, b, colorB, tolerance); Add(ref solids, ref solidCount, c, colorC, tolerance);
            } else {
                Add(ref lights, ref lightCount, a, colorA, tolerance); Add(ref lights, ref lightCount, b, colorB, tolerance); Add(ref lights, ref lightCount, c, colorC, tolerance);
            }
        }
        // A screen rectangle, in pixels of a picture of this size, that the rig leaves free.
        public void Cut(float left, float top, float right, float bottom, float screenWidth, float screenHeight) {
            float l = left / screenWidth * 2 - 1, r = right / screenWidth * 2 - 1, t = 1 - top / screenHeight * 2, b = 1 - bottom / screenHeight * 2;
            var p = new Vector3(l, t, 1); var q = new Vector3(r, t, 1); var s = new Vector3(r, b, 1); var u = new Vector3(l, b, 1);
            foreach (var v in new[] { p, q, s, p, s, u }) Add(ref cuts, ref cutCount, v, 0, 0);
        }

        // Returns the texture to show. backBuffer is the finished game picture when its alpha says where the UI is, or null.
        // sceneScale is the used share of the scene depth texture.
        public IntPtr Render(int newWidth, int newHeight, Matrix4x4 viewProjection, ShaderResourceView sceneDepth, Vector2 sceneScale, Texture2D backBuffer) {
            Resize(newWidth, newHeight);
            int total = cutCount + solidCount + lightCount;
            if (total > capacity) {
                if (vertices != null) vertices.Dispose();
                capacity = Math.Max(total * 3 / 2, 30000);
                vertices = new Buffer(device, capacity * Marshal.SizeOf<Vertex>(), ResourceUsage.Dynamic, BindFlags.VertexBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0);
            }
            bool done = false;
            try {
                if (total > 0) Upload();
                var values = new Constants { ViewProjection = viewProjection, PixelToUv = sceneScale / new Vector2(width, height), Near = viewProjection.M43, UseMask = backBuffer != null ? 1 : 0 };
                context.UpdateSubresource(ref values, constants);
                context.ClearRenderTargetView(colorTarget, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                context.ClearDepthStencilView(depthTarget, DepthStencilClearFlags.Depth, 0, 0);
                context.Rasterizer.SetViewport(0, 0, width, height);
                context.Rasterizer.State = bothSides;
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.InputAssembler.InputLayout = layout;
                context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(vertices, Marshal.SizeOf<Vertex>(), 0));
                context.VertexShader.SetConstantBuffer(0, constants);
                context.PixelShader.SetConstantBuffer(0, constants);

                context.OutputMerger.SetDepthStencilState(solidDepth, 0);
                if (cutCount > 0) {
                    context.OutputMerger.SetTargets(depthTarget);
                    context.VertexShader.Set(screen); context.PixelShader.Set(null);
                    context.Draw(cutCount, 0);
                }
                context.OutputMerger.SetTargets(depthTarget, colorTarget);
                context.OutputMerger.SetBlendState(blend);
                context.VertexShader.Set(world); context.PixelShader.Set(rig);
                context.PixelShader.SetShaderResource(0, sceneDepth);
                if (solidCount > 0) context.Draw(solidCount, cutCount);
                context.OutputMerger.SetDepthStencilState(lightDepth, 0);
                if (lightCount > 0) context.Draw(lightCount, cutCount + solidCount);

                if (backBuffer != null) CopyMask(backBuffer);
                context.OutputMerger.SetTargets(resultTarget);
                context.OutputMerger.SetBlendState(opaque);
                context.OutputMerger.SetDepthStencilState(noDepth, 0);
                context.InputAssembler.InputLayout = null;
                context.VertexShader.Set(whole); context.PixelShader.Set(finish);
                context.PixelShader.SetShaderResource(0, colorView);
                context.PixelShader.SetShaderResource(1, backBuffer != null ? maskView : null);
                context.Draw(3, 0);
                done = true;
            } finally {
                // Always finish the list, so a failed frame cannot leak into the next one.
                using (var commands = context.FinishCommandList(false)) if (done) device.ImmediateContext.ExecuteCommandList(commands, true);
            }
            return resultView.NativePointer;
        }

        private void Upload() {
            int size = Marshal.SizeOf<Vertex>();
            var box = context.MapSubresource(vertices, 0, MapMode.WriteDiscard, MapFlags.None);
            try {
                var to = box.DataPointer;
                Copy(cuts, cutCount, to); Copy(solids, solidCount, to + cutCount * size); Copy(lights, lightCount, to + (cutCount + solidCount) * size);
            } finally { context.UnmapSubresource(vertices, 0); }
        }
        private static unsafe void Copy(Vertex[] from, int count, IntPtr to) { new ReadOnlySpan<Vertex>(from, 0, count).CopyTo(new Span<Vertex>((void*)to, count)); }

        private void Resize(int newWidth, int newHeight) {
            if (newWidth == width && newHeight == height && resultView != null) return;
            DisposeTargets();
            var description = new Texture2DDescription {
                Width = newWidth, Height = newHeight, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource };
            colorTexture = new Texture2D(device, description); colorTarget = new RenderTargetView(device, colorTexture); colorView = new ShaderResourceView(device, colorTexture);
            resultTexture = new Texture2D(device, description); resultTarget = new RenderTargetView(device, resultTexture); resultView = new ShaderResourceView(device, resultTexture);
            description.Format = Format.D32_Float; description.BindFlags = BindFlags.DepthStencil;
            depthTexture = new Texture2D(device, description); depthTarget = new DepthStencilView(device, depthTexture);
            width = newWidth; height = newHeight;
        }
        private void CopyMask(Texture2D backBuffer) {
            var description = backBuffer.Description;
            if (maskTexture == null || maskTexture.Description.Width != description.Width || maskTexture.Description.Height != description.Height) {
                if (maskView != null) maskView.Dispose();
                if (maskTexture != null) maskTexture.Dispose();
                maskView = null; maskTexture = null;
                description.BindFlags = BindFlags.ShaderResource; description.Usage = ResourceUsage.Default;
                description.CpuAccessFlags = CpuAccessFlags.None; description.OptionFlags = ResourceOptionFlags.None;
                if (description.Format == Format.B8G8R8A8_Typeless) description.Format = Format.B8G8R8A8_UNorm;
                else if (description.Format == Format.R8G8B8A8_Typeless) description.Format = Format.R8G8B8A8_UNorm;
                else if (description.Format == Format.R10G10B10A2_Typeless) description.Format = Format.R10G10B10A2_UNorm;
                maskTexture = new Texture2D(device, description); maskView = new ShaderResourceView(device, maskTexture);
            }
            context.CopyResource(backBuffer, maskTexture);
        }

        private void DisposeTargets() {
            foreach (var d in new IDisposable[] { colorTarget, colorView, colorTexture, resultTarget, resultView, resultTexture, depthTarget, depthTexture }) if (d != null) d.Dispose();
            colorTarget = resultTarget = null; colorView = resultView = null; colorTexture = resultTexture = depthTexture = null; depthTarget = null;
        }
        public void Dispose() {
            DisposeTargets();
            foreach (var d in new IDisposable[] { maskView, maskTexture, vertices, constants, layout, world, screen, whole, rig, finish, solidDepth, lightDepth, noDepth, bothSides, blend, opaque, context }) if (d != null) d.Dispose();
        }
    }
}
