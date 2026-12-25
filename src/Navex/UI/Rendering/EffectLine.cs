using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Matrix4x4 = System.Numerics.Matrix4x4;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace Navex.UI.Rendering;

public class EffectLine : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Constants
    {
        public Matrix4x4 ViewProj;
        public Vector3   CameraPos;
        public float     ClipMaxHorizontalDistSq;
        public Vector3   ClipCenter;
        public float     ClipMaxVerticalDist;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Vertex
    {
        public Vector3 Position;
        public Vector4 Color;

        public Vertex
        (
            Vector3 position,
            Vector4 color
        )
        {
            Position = position;
            Color    = color;
        }
    }

    public class Data : IDisposable
    {
        public class Builder : IDisposable
        {
            private readonly RenderBuffer<Vertex>.Builder vertices;

            public int NumVertices => vertices.CurElements;

            internal Builder
            (
                RenderContext ctx,
                Data          data
            ) => vertices = data.vertexBuffer.Map(ctx);

            public void Dispose()
            {
                vertices.Dispose();
                GC.SuppressFinalize(this);
            }

            public void AddLine
            (
                Vector3 start,
                Vector3 end,
                Vector4 color
            )
            {
                vertices.Add(new(start, color));
                vertices.Add(new(end, color));
            }
        }

        private readonly RenderBuffer<Vertex> vertexBuffer;

        public int VertexCount => vertexBuffer.CurElements;

        public Data
        (
            RenderContext ctx,
            int           maxLines,
            bool          dynamic
        ) => vertexBuffer = new(ctx, maxLines * 2, BindFlags.VertexBuffer, dynamic);

        public void Dispose()
        {
            vertexBuffer.Dispose();
            GC.SuppressFinalize(this);
        }

        public Builder Map
        (
            RenderContext ctx
        ) => new(ctx, this);

        public void Draw
        (
            RenderContext ctx
        )
        {
            var count = vertexBuffer.CurElements;
            if (count <= 0)
                return;

            ctx.Context.InputAssembler.SetVertexBuffers
            (
                0,
                new VertexBufferBinding(vertexBuffer.Buffer, vertexBuffer.ElementSize, 0)
            );
            ctx.Context.Draw(count, 0);
        }
    }

    private readonly Buffer       constantBuffer;
    private readonly InputLayout  il;
    private readonly VertexShader vs;
    private readonly PixelShader  ps;

    public EffectLine
    (
        RenderContext ctx,
        IPluginLog    log
    )
    {
        const string SHADER = """
                              struct Vertex
                              {
                                  float3 pos : Position;
                                  float4 color : Color;
                              };

                              struct VSOutput
                              {
                                  float3 worldPos : TexCoord0;
                                  float4 color : Color;
                                  float4 projPos : SV_Position;
                              };

                              struct Constants
                              {
                                  float4x4 viewProj;
                                  float3 cameraPos;
                                  float clipMaxHorizontalDistSq;
                                  float3 clipCenter;
                                  float clipMaxVerticalDist;
                              };
                              Constants k : register(c0);

                              VSOutput vs(Vertex v)
                              {
                                  VSOutput res;
                                  res.worldPos = v.pos;
                                  res.color = v.color;

                                  float3 toCam = k.cameraPos - v.pos;
                                  float dist = length(toCam);
                                  float3 biasedPos = v.pos + toCam * min(0.015 / max(dist, 0.001), 0.1);
                                  res.projPos = mul(float4(biasedPos, 1.0), k.viewProj);
                                  return res;
                              }

                              float4 ps(VSOutput input) : SV_Target
                              {
                                  if (k.clipMaxHorizontalDistSq > 0.0)
                                  {
                                      float3 delta = input.worldPos - k.clipCenter;
                                      float horizDistSq = delta.x * delta.x + delta.z * delta.z;
                                      if (horizDistSq > k.clipMaxHorizontalDistSq || abs(delta.y) > k.clipMaxVerticalDist)
                                          discard;
                                  }

                                  return input.color;
                              }
                              """;

        var vsCode = ShaderBytecode.Compile(SHADER, "vs", "vs_5_0");
        log.Debug($"Line VS compile: {vsCode.Message}");
        vs = new(ctx.Device, vsCode.Bytecode);

        var psCode = ShaderBytecode.Compile(SHADER, "ps", "ps_5_0");
        log.Debug($"Line PS compile: {psCode.Message}");
        ps = new(ctx.Device, psCode.Bytecode);

        constantBuffer = new
        (
            ctx.Device,
            Unsafe.SizeOf<Constants>(),
            ResourceUsage.Default,
            BindFlags.ConstantBuffer,
            CpuAccessFlags.None,
            ResourceOptionFlags.None,
            0
        );

        il = new
        (
            ctx.Device,
            vsCode.Bytecode,
            [
                new InputElement("Position", 0, Format.R32G32B32_Float,    0),
                new InputElement("Color",    0, Format.R32G32B32A32_Float, 12)
            ]
        );
    }

    public void Dispose()
    {
        constantBuffer.Dispose();
        il.Dispose();
        vs.Dispose();
        ps.Dispose();
        GC.SuppressFinalize(this);
    }

    public void UpdateConstants
    (
        RenderContext ctx,
        Constants     consts
    )
    {
        consts.ViewProj = Matrix4x4.Transpose(consts.ViewProj);
        ctx.Context.UpdateSubresource(ref consts, constantBuffer);
    }

    public void Bind
    (
        RenderContext ctx
    )
    {
        ctx.Context.InputAssembler.PrimitiveTopology = PrimitiveTopology.LineList;
        ctx.Context.InputAssembler.InputLayout       = il;
        ctx.Context.VertexShader.Set(vs);
        ctx.Context.VertexShader.SetConstantBuffer(0, constantBuffer);
        ctx.Context.Rasterizer.State = null;
        ctx.Context.PixelShader.Set(ps);
        ctx.Context.PixelShader.SetConstantBuffer(0, constantBuffer);
    }
}
