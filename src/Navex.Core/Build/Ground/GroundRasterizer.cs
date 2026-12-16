using System.Buffers;
using System.Numerics;
using DotRecast.Core;
using DotRecast.Recast;
using Navex.Core.Build.Enums;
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
        RcContext             telemetry
    )
    {
        var tileMinX = heightfield.bmin.X;
        var tileMaxX = heightfield.bmax.X;
        var tileMinY = heightfield.bmin.Y;
        var tileMaxY = heightfield.bmax.Y;
        var tileMinZ = heightfield.bmin.Z;
        var tileMaxZ = heightfield.bmax.Z;

        foreach (ref readonly var job in jobs)
        {
            if (job.WorldBounds.Max.X < tileMinX ||
                job.WorldBounds.Min.X > tileMaxX ||
                job.WorldBounds.Max.Z < tileMinZ ||
                job.WorldBounds.Min.Z > tileMaxZ ||
                job.WorldBounds.Max.Y < tileMinY ||
                job.WorldBounds.Min.Y > tileMaxY)
            {
                continue;
            }

            var vertices   = job.Part.VertexSpan;
            var primitives = job.Part.PrimitiveSpan;

            if (vertices.IsEmpty ||
                primitives.IsEmpty)
            {
                continue;
            }

            var neededFloats = vertices.Length * 3;
            var vertexBuffer = ArrayPool<float>.Shared.Rent(neededFloats);

            try
            {
                var transform = job.Instance.WorldTransform;

                for (var i = 0; i < vertices.Length; ++i)
                {
                    var world = transform.TransformCoordinate(vertices[i]);
                    var o     = i * 3;
                    vertexBuffer[o]     = world.X;
                    vertexBuffer[o + 1] = world.Y;
                    vertexBuffer[o + 2] = world.Z;
                }

                foreach (ref readonly var prim in primitives)
                {
                    var flags = job.Instance.GetPrimitiveFlags(prim);

                    if ((flags & (PrimitiveFlags.Ignore | PrimitiveFlags.VolumeOnly)) != 0)
                    {
                        continue;
                    }

                    var o1  = prim.V1 * 3;
                    var o2  = prim.V2 * 3;
                    var o3  = prim.V3 * 3;
                    var v1X = vertexBuffer[o1];
                    var v1Y = vertexBuffer[o1 + 1];
                    var v1Z = vertexBuffer[o1 + 2];
                    var v2X = vertexBuffer[o2];
                    var v2Y = vertexBuffer[o2 + 1];
                    var v2Z = vertexBuffer[o2 + 2];
                    var v3X = vertexBuffer[o3];
                    var v3Y = vertexBuffer[o3 + 1];
                    var v3Z = vertexBuffer[o3 + 2];

                    var minX = MathF.Min(v1X, MathF.Min(v2X, v3X));
                    var maxX = MathF.Max(v1X, MathF.Max(v2X, v3X));
                    var minZ = MathF.Min(v1Z, MathF.Min(v2Z, v3Z));
                    var maxZ = MathF.Max(v1Z, MathF.Max(v2Z, v3Z));

                    if (maxX < tileMinX ||
                        minX > tileMaxX ||
                        maxZ < tileMinZ ||
                        minZ > tileMaxZ)
                    {
                        continue;
                    }

                    var e1X    = v2X               - v1X;
                    var e1Y    = v2Y               - v1Y;
                    var e1Z    = v2Z               - v1Z;
                    var e2X    = v3X               - v1X;
                    var e2Y    = v3Y               - v1Y;
                    var e2Z    = v3Z               - v1Z;
                    var crossX = (e1Y    * e2Z)    - (e1Z    * e2Y);
                    var crossY = (e1Z    * e2X)    - (e1X    * e2Z);
                    var crossZ = (e1X    * e2Y)    - (e1Y    * e2X);
                    var lenSq  = (crossX * crossX) + (crossY * crossY) + (crossZ * crossZ);

                    if (lenSq <= 0f)
                    {
                        continue;
                    }

                    var areaId = ResolveAreaId(flags, crossY, lenSq, walkableNormalThresholdSq);
                    RcRasterizations.RasterizeTriangle
                    (
                        telemetry,
                        vertexBuffer,
                        prim.V1,
                        prim.V2,
                        prim.V3,
                        areaId,
                        heightfield,
                        walkableClimbVoxels
                    );
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(vertexBuffer);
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
        {
            return RcRecast.RC_NULL_AREA;
        }

        if (flags.HasFlag(PrimitiveFlags.ForceWalkable))
        {
            return RcRecast.RC_WALKABLE_AREA;
        }

        if (crossY          <= 0f ||
            crossY * crossY < walkableNormalThresholdSq * lenSq)
        {
            return RcRecast.RC_NULL_AREA;
        }

        return RcRecast.RC_WALKABLE_AREA;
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
