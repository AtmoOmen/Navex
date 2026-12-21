using System.Numerics;
using DotRecast.Recast;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Build.Models;
using Navex.Core.Geometry;

namespace Navex.Core.Build.Ground;

internal static class GroundRasterizer
{
    public readonly record struct TileJob
    (
        MeshPart     Part,
        MeshInstance Instance,
        AABB         WorldBounds
    );

    public static void RasterizeJobs
    (
        ReadOnlySpan<TileJob> jobs,
        RcHeightfield         heightfield,
        float                 walkableNormalThresholdSq,
        int                   walkableClimbVoxels,
        Func<int, Vector3[]>  ensureVertexBuffer
    )
    {
        var tileMinX = heightfield.bmin.X;
        var tileMaxX = heightfield.bmax.X;
        var tileMinY = heightfield.bmin.Y;
        var tileMaxY = heightfield.bmax.Y;
        var tileMinZ = heightfield.bmin.Z;
        var tileMaxZ = heightfield.bmax.Z;
        var invCs    = 1.0f / heightfield.cs;
        var invCh    = 1.0f / heightfield.ch;

        foreach (ref readonly var job in jobs)
        {
            if (job.WorldBounds.Max.X < tileMinX ||
                job.WorldBounds.Min.X > tileMaxX ||
                job.WorldBounds.Max.Z < tileMinZ ||
                job.WorldBounds.Min.Z > tileMaxZ ||
                job.WorldBounds.Max.Y < tileMinY ||
                job.WorldBounds.Min.Y > tileMaxY)
                continue;

            var vertices   = job.Part.VertexSpan;
            var primitives = job.Part.PrimitiveSpan;

            if (vertices.IsEmpty ||
                primitives.IsEmpty)
                continue;

            var vertexBuffer = ensureVertexBuffer(vertices.Length);
            var transform    = job.Instance.WorldTransform;

            for (var i = 0; i < vertices.Length; ++i)
                vertexBuffer[i] = transform.TransformCoordinate(vertices[i]);

            foreach (ref readonly var prim in primitives)
            {
                var flags = job.Instance.GetPrimitiveFlags(prim);

                if ((flags & (PrimitiveFlags.Ignore | PrimitiveFlags.VolumeOnly)) != 0)
                    continue;

                var v1 = vertexBuffer[prim.V1];
                var v2 = vertexBuffer[prim.V2];
                var v3 = vertexBuffer[prim.V3];

                var minX = MathF.Min(v1.X, MathF.Min(v2.X, v3.X));
                var maxX = MathF.Max(v1.X, MathF.Max(v2.X, v3.X));
                var minZ = MathF.Min(v1.Z, MathF.Min(v2.Z, v3.Z));
                var maxZ = MathF.Max(v1.Z, MathF.Max(v2.Z, v3.Z));

                if (maxX < tileMinX ||
                    minX > tileMaxX ||
                    maxZ < tileMinZ ||
                    minZ > tileMaxZ)
                    continue;

                var minY = MathF.Min(v1.Y, MathF.Min(v2.Y, v3.Y));
                var maxY = MathF.Max(v1.Y, MathF.Max(v2.Y, v3.Y));

                if (maxY < tileMinY ||
                    minY > tileMaxY)
                    continue;

                var e1X    = v2.X              - v1.X;
                var e1Y    = v2.Y              - v1.Y;
                var e1Z    = v2.Z              - v1.Z;
                var e2X    = v3.X              - v1.X;
                var e2Y    = v3.Y              - v1.Y;
                var e2Z    = v3.Z              - v1.Z;
                var crossX = (e1Y    * e2Z)    - (e1Z    * e2Y);
                var crossY = (e1Z    * e2X)    - (e1X    * e2Z);
                var crossZ = (e1X    * e2Y)    - (e1Y    * e2X);
                var lenSq  = (crossX * crossX) + (crossY * crossY) + (crossZ * crossZ);

                if (lenSq <= 0f)
                    continue;

                var areaId = ResolveAreaId(flags, crossY, lenSq, walkableNormalThresholdSq);
                RcRasterizations.RasterizeTriangleDirect
                (
                    v1,
                    v2,
                    v3,
                    minX,
                    maxX,
                    minY,
                    maxY,
                    minZ,
                    maxZ,
                    areaId,
                    heightfield,
                    invCs,
                    invCh,
                    walkableClimbVoxels
                );
            }
        }
    }

    private static int ResolveAreaId
    (
        PrimitiveFlags flags,
        float          crossY,
        float          lenSq,
        float          walkableNormalThresholdSq
    )
    {
        if (flags.HasFlag(PrimitiveFlags.ForceUnwalkable))
            return RcRecast.RC_NULL_AREA;

        if (flags.HasFlag(PrimitiveFlags.SwimSurface))
        {
            return crossY > 0f ?
                       (int)NavmeshArea.Water :
                       RcRecast.RC_NULL_AREA;
        }

        if (flags.HasFlag(PrimitiveFlags.ForceWalkable))
            return (int)NavmeshArea.Ground;

        if (crossY          <= 0f ||
            crossY * crossY < walkableNormalThresholdSq * lenSq)
            return RcRecast.RC_NULL_AREA;

        return flags.HasFlag(PrimitiveFlags.Unlandable) ?
                   (int)NavmeshArea.UnlandableGround :
                   (int)NavmeshArea.Ground;
    }

    public static AABB TransformBounds
    (
        Matrix4x3 worldTransform,
        AABB      localBounds
    )
    {
        var localCenter = (localBounds.Min + localBounds.Max) * 0.5f;
        var localExtent = (localBounds.Max - localBounds.Min) * 0.5f;
        var axisX       = worldTransform.Row0;
        var axisY       = worldTransform.Row1;
        var axisZ       = worldTransform.Row2;
        var center      = (axisX              * localCenter.X) + (axisY              * localCenter.Y) + (axisZ              * localCenter.Z) + worldTransform.Row3;
        var extent      = (Vector3.Abs(axisX) * localExtent.X) + (Vector3.Abs(axisY) * localExtent.Y) + (Vector3.Abs(axisZ) * localExtent.Z);
        return new()
        {
            Min = center - extent,
            Max = center + extent
        };
    }
}
