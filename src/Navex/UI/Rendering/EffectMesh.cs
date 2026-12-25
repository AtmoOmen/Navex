using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision.Math;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Matrix4x4 = System.Numerics.Matrix4x4;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace Navex.UI.Rendering;

public class EffectMesh : IDisposable
{
    public record struct Mesh
    (
        int FirstVertex,
        int FirstPrimitive,
        int NumPrimitives,
        int FirstInstance,
        int NumInstances
    );

    [StructLayout(LayoutKind.Sequential)]
    public struct Constants
    {
        public  Matrix4x4 ViewProj;
        public  Vector3   CameraPos;
        public  float     LightingWorldYThreshold; // to match recast demo, this should be equal to cos of max walkable angle
        public  Vector3   ClipCenter;
        public  float     ClipMaxHorizontalDistSq;
        public  float     ClipMaxVerticalDist;
        private Vector3   _padding;
    }

    // can't use tuple of 3 ints directly because of alignment :(
    [StructLayout(LayoutKind.Sequential)]
    public struct Triangle
    {
        public int V1;
        public int V2;
        public int V3;

        public Triangle
        (
            (int v1, int v2, int v3) tuple
        ) => (V1, V2, V3) = tuple;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Instance
    {
        public Vector4 WorldColX;
        public Vector4 WorldColY;
        public Vector4 WorldColZ;
        public Vector4 Color;

        public Instance
        (
            Matrix4x3 world,
            Vector4   color
        )
        {
            WorldColX = new(world.M11, world.M21, world.M31, world.M41);
            WorldColY = new(world.M12, world.M22, world.M32, world.M42);
            WorldColZ = new(world.M13, world.M23, world.M33, world.M43);
            Color     = color;
        }
    }

    public class Data : IDisposable
    {
        public class Builder : IDisposable
        {
            private readonly Data                           data;
            private readonly RenderBuffer<Vector3>.Builder  vertices;
            private readonly RenderBuffer<Triangle>.Builder primitives;
            private readonly RenderBuffer<Instance>.Builder instances;

            public int NumVertices   => vertices.CurElements;
            public int NumPrimitives => primitives.CurElements;
            public int NumInstances  => instances.CurElements;

            internal Builder
            (
                RenderContext ctx,
                Data          data
            )
            {
                this.data  = data;
                vertices   = data.vertexBuffer.Map(ctx);
                primitives = data.primBuffer.Map(ctx);
                instances  = data.instanceBuffer.Map(ctx);

                data.meshes.Clear();
            }

            public void Dispose()
            {
                vertices.Dispose();
                primitives.Dispose();
                instances.Dispose();
                GC.SuppressFinalize(this);
            }

            // manually fill the mesh
            public void AddVertex
            (
                Vector3 v
            ) => vertices.Add(v);

            public void AddTriangle
            (
                int v1,
                int v2,
                int v3
            ) => primitives.Add(new((v1, v2, v3)));

            public void AddInstance
            (
                Instance i
            ) => instances.Add(ref i);

            public void AddMesh
            (
                int firstVertex,
                int firstPrimitive,
                int numPrimitives,
                int firstInstance,
                int numInstances
            ) => data.meshes.Add
                (new(firstVertex, firstPrimitive, numPrimitives, firstInstance, numInstances));
        }

        private readonly RenderBuffer<Vector3>  vertexBuffer;
        private readonly RenderBuffer<Triangle> primBuffer;
        private readonly RenderBuffer<Instance> instanceBuffer;
        private readonly List<Mesh>             meshes = [];

        public IReadOnlyList<Mesh> Meshes => meshes;

        public Data
        (
            RenderContext ctx,
            int           maxVertices,
            int           maxPrimitives,
            int           maxInstances,
            bool          dynamic
        )
        {
            vertexBuffer   = new(ctx, maxVertices, BindFlags.VertexBuffer, dynamic);
            primBuffer     = new(ctx, maxPrimitives, BindFlags.IndexBuffer, dynamic);
            instanceBuffer = new(ctx, maxInstances, BindFlags.VertexBuffer, dynamic);
        }

        public void Dispose()
        {
            vertexBuffer.Dispose();
            primBuffer.Dispose();
            instanceBuffer.Dispose();
            GC.SuppressFinalize(this);
        }

        public Builder Map
        (
            RenderContext ctx
        ) => new(ctx, this);

        // bind buffers without drawing - useful for drawing multiple meshes manually in a loop
        public void Bind
        (
            RenderContext ctx
        )
        {
            ctx.Context.InputAssembler.SetVertexBuffers
            (
                0,
                new VertexBufferBinding(vertexBuffer.Buffer,   vertexBuffer.ElementSize,   0),
                new VertexBufferBinding(instanceBuffer.Buffer, instanceBuffer.ElementSize, 0)
            );
            ctx.Context.InputAssembler.SetIndexBuffer(primBuffer.Buffer, Format.R32_UInt, 0);
        }

        // draw custom mesh; assumes both effect and data were bound
        public static void DrawManual
        (
            RenderContext ctx,
            Mesh          mesh
        ) => ctx.Context.DrawIndexedInstanced
            (mesh.NumPrimitives * 3, mesh.NumInstances, mesh.FirstPrimitive * 3, mesh.FirstVertex, mesh.FirstInstance);

        // Draw* should be called after Bind set up its state
        public void DrawSubset
        (
            RenderContext ctx,
            int           firstMesh,
            int           numMeshes
        )
        {
            Bind(ctx);
            foreach (var m in meshes.Skip(firstMesh).Take(numMeshes))
                DrawManual(ctx, m);
        }

        public void DrawAll
        (
            RenderContext ctx
        )
        {
            Bind(ctx);
            foreach (var m in meshes)
                DrawManual(ctx, m);
        }
    }

    private readonly Buffer          constantBuffer;
    private readonly InputLayout     il;
    private readonly VertexShader    vs;
    private readonly PixelShader     psUnlit;
    private readonly PixelShader     ps;
    private readonly RasterizerState rsWireframe;

    public EffectMesh
    (
        RenderContext ctx,
        IPluginLog    log
    )
    {
        const string SHADER = """
                              struct Vertex
                              {
                                  float3 pos : Position;
                              };

                              struct Instance
                              {
                                  float4 worldColX : World0;
                                  float4 worldColY : World1;
                                  float4 worldColZ : World2;
                                  float4 color : Color;
                              };

                              struct VSOutput
                              {
                                  float3 worldPos : TexCoord0;
                                  float3 relPos : Position;
                                  float4 color : Color;
                                  float4 projPos : SV_Position;
                              };

                              struct Constants
                              {
                                  float4x4 viewProj;
                                  float3 cameraPos;
                                  float lightingWorldYThreshold;
                                  float3 clipCenter;
                                  float clipMaxHorizontalDistSq;
                                  float clipMaxVerticalDist;
                                  float3 padding;
                              };
                              Constants k : register(c0);

                              VSOutput vs(Vertex v, Instance i)
                              {
                                  VSOutput res;
                                  float4 lp = float4(v.pos, 1.0);
                                  float wx = dot(lp, i.worldColX);
                                  float wy = dot(lp, i.worldColY);
                                  float wz = dot(lp, i.worldColZ);
                                  res.worldPos = float3(wx, wy, wz);
                                  res.relPos = res.worldPos - k.cameraPos;
                                  res.color = i.color;
                                  res.projPos = mul(float4(wx, wy, wz, 1), k.viewProj);
                                  return res;
                              }

                              float4 psUnlit(VSOutput input) : SV_Target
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

                              float4 ps(VSOutput input) : SV_Target
                              {
                                  if (k.clipMaxHorizontalDistSq > 0.0)
                                  {
                                      float3 delta = input.worldPos - k.clipCenter;
                                      float horizDistSq = delta.x * delta.x + delta.z * delta.z;
                                      if (horizDistSq > k.clipMaxHorizontalDistSq || abs(delta.y) > k.clipMaxVerticalDist)
                                          discard;
                                  }

                                  // calculate world-space triangle normal
                                  float3 ab = ddx(input.relPos);
                                  float3 ac = ddy(input.relPos);
                                  float3 normal = normalize(cross(ab, ac));

                                  // lighting calculations are taken from recast demo
                                  float tint = 0.216 * (2 + normal.x + normal.z);
                                  float3 lighting = float3(tint, tint, tint);
                                  if (-normal.y < k.lightingWorldYThreshold)
                                      lighting = /*float3(0,0,0);*/lerp(lighting, float3(0.45, 0.15, 0), 0.4);

                                  float4 color = input.color;
                                  color.rgb *= lighting;

                                  // to give some idea of depth, attenuate color by z-based 'fog'
                                  //float fogStart = 0.1;
                                  //float fogEnd = 1.25;
                                  //float fogFactor = saturate((input.projPos.w / 500 - fogStart) / (fogEnd - fogStart));
                                  //float fogFactor = input.projPos.w < 100 ? 0 : 1;
                                  //float3 color = lerp(input.color.rgb, float3(0.3, 0.3, 0.32), fogFactor);
                                  //return float4(color, input.color.a);
                                  return color;
                              }
                              """;
        var vsCode = ShaderBytecode.Compile(SHADER, "vs", "vs_5_0");
        log.Debug($"VS compile: {vsCode.Message}");
        vs = new(ctx.Device, vsCode.Bytecode);

        var psUnlitCode = ShaderBytecode.Compile(SHADER, "psUnlit", "ps_5_0");
        log.Debug($"PS Unlit compile: {psUnlitCode.Message}");
        psUnlit = new(ctx.Device, psUnlitCode.Bytecode);

        var psCode = ShaderBytecode.Compile(SHADER, "ps", "ps_5_0");
        log.Debug($"PS compile: {psCode.Message}");
        ps = new(ctx.Device, psCode.Bytecode);

        constantBuffer = new(ctx.Device, 4 * 64, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);

        il = new
        (
            ctx.Device,
            vsCode.Bytecode,
            [
                new InputElement("Position", 0, Format.R32G32B32_Float,    0),
                new InputElement("World",    0, Format.R32G32B32A32_Float, -1, 1, InputClassification.PerInstanceData, 1),
                new InputElement("World",    1, Format.R32G32B32A32_Float, -1, 1, InputClassification.PerInstanceData, 1),
                new InputElement("World",    2, Format.R32G32B32A32_Float, -1, 1, InputClassification.PerInstanceData, 1),
                new InputElement("Color",    0, Format.R32G32B32A32_Float, -1, 1, InputClassification.PerInstanceData, 1)
            ]
        );

        var rsDesc = RasterizerStateDescription.Default();
        rsDesc.FillMode = FillMode.Wireframe;
        rsWireframe     = new(ctx.Device, rsDesc);
    }

    public void Dispose()
    {
        constantBuffer.Dispose();
        il.Dispose();
        vs.Dispose();
        psUnlit.Dispose();
        ps.Dispose();
        rsWireframe.Dispose();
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
        RenderContext ctx,
        bool          unlit,
        bool          wireframe
    )
    {
        ctx.Context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
        ctx.Context.InputAssembler.InputLayout       = il;
        ctx.Context.VertexShader.Set(vs);
        ctx.Context.VertexShader.SetConstantBuffer(0, constantBuffer);
        ctx.Context.Rasterizer.State = wireframe ?
                                           rsWireframe :
                                           null;
        ctx.Context.PixelShader.Set
        (
            unlit ?
                psUnlit :
                ps
        );
        ctx.Context.PixelShader.SetConstantBuffer(0, constantBuffer);
    }

    // shortcut to bind + draw
    public void Draw
    (
        RenderContext ctx,
        Data          data
    )
    {
        Bind(ctx, false, false);
        data.DrawAll(ctx);
    }

    public void DrawSubset
    (
        RenderContext ctx,
        Data          data,
        int           firstMesh,
        int           numMeshes
    )
    {
        Bind(ctx, false, false);
        data.DrawSubset(ctx, firstMesh, numMeshes);
    }

    public void DrawSingle
    (
        RenderContext ctx,
        Data          data,
        int           index
    )
    {
        Bind(ctx, false, false);
        data.DrawSubset(ctx, index, 1);
    }
}
