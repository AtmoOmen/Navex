using System.Buffers;
using System.Numerics;
using Navex.Core.Build.Enums;
using Navex.Core.Data.Ground;
using Navex.Core.World;

namespace Navex.Core.Build.Ground;

public static class DiveLayerBuilder
{
    private readonly record struct DiveTriangle
    (
        Vector3 V0,
        Vector3 V1,
        Vector3 V2,
        bool    IsEntry,
        bool    IsExit,
        bool    IsCeiling
    );

    public static DiveLayerData Build
    (
        BuildScene        scene,
        CancellationToken cancel = default
    )
    {
        var triangles = new List<DiveTriangle>();
        var minX      = float.PositiveInfinity;
        var minZ      = float.PositiveInfinity;
        var maxX      = float.NegativeInfinity;
        var maxZ      = float.NegativeInfinity;

        foreach (var mesh in scene.Meshes.Values)
        {
            cancel.ThrowIfCancellationRequested();

            foreach (var instance in mesh.Instances)
            {
                foreach (var part in mesh.Parts)
                {
                    var vertices   = part.VertexSpan;
                    var primitives = part.PrimitiveSpan;

                    if (vertices.IsEmpty ||
                        primitives.IsEmpty)
                        continue;

                    var hasDivePrimitives = false;

                    foreach (ref readonly var prim in primitives)
                    {
                        var mat = (CollisionMaterialFlags)instance.GetEffectiveMaterial(prim);

                        if ((mat & (CollisionMaterialFlags.DiveEntry | CollisionMaterialFlags.DiveExit | CollisionMaterialFlags.SwimSurface)) != 0)
                        {
                            hasDivePrimitives = true;
                            break;
                        }
                    }

                    if (!hasDivePrimitives)
                        continue;

                    var worldVerts = ArrayPool<Vector3>.Shared.Rent(vertices.Length);

                    try
                    {
                        var transform = instance.WorldTransform;

                        for (var i = 0; i < vertices.Length; ++i)
                            worldVerts[i] = transform.TransformCoordinate(vertices[i]);

                        foreach (ref readonly var prim in primitives)
                        {
                            var mat     = (CollisionMaterialFlags)instance.GetEffectiveMaterial(prim);
                            var isEntry = (mat & CollisionMaterialFlags.DiveEntry)   != 0;
                            var isExit  = (mat & CollisionMaterialFlags.DiveExit)    != 0;
                            var isSwim  = (mat & CollisionMaterialFlags.SwimSurface) != 0;

                            if (!isEntry &&
                                !isExit  &&
                                !isSwim)
                                continue;

                            var v0 = worldVerts[prim.V1];
                            var v1 = worldVerts[prim.V2];
                            var v2 = worldVerts[prim.V3];

                            var isCeiling = isExit;

                            if (!isCeiling &&
                                isSwim)
                            {
                                var crossY = ((v1.Z - v0.Z) * (v2.X - v0.X)) - ((v1.X - v0.X) * (v2.Z - v0.Z));
                                isCeiling = crossY < 0f;
                            }

                            if (!isEntry &&
                                !isCeiling)
                                continue;

                            var triMinX = MathF.Min(v0.X, MathF.Min(v1.X, v2.X));
                            var triMaxX = MathF.Max(v0.X, MathF.Max(v1.X, v2.X));
                            var triMinZ = MathF.Min(v0.Z, MathF.Min(v1.Z, v2.Z));
                            var triMaxZ = MathF.Max(v0.Z, MathF.Max(v1.Z, v2.Z));

                            if (triMaxX < WorldBounds.MIN ||
                                triMinX > WorldBounds.MAX ||
                                triMaxZ < WorldBounds.MIN ||
                                triMinZ > WorldBounds.MAX)
                                continue;

                            minX = MathF.Min(minX, MathF.Max(triMinX, WorldBounds.MIN));
                            minZ = MathF.Min(minZ, MathF.Max(triMinZ, WorldBounds.MIN));
                            maxX = MathF.Max(maxX, MathF.Min(triMaxX, WorldBounds.MAX));
                            maxZ = MathF.Max(maxZ, MathF.Min(triMaxZ, WorldBounds.MAX));

                            triangles.Add(new(v0, v1, v2, isEntry, isExit, isCeiling));
                        }
                    }
                    finally
                    {
                        ArrayPool<Vector3>.Shared.Return(worldVerts);
                    }
                }
            }
        }

        if (triangles.Count == 0 ||
            !float.IsFinite(minX))
            return DiveLayerData.Empty;

        const float CELL_SIZE = DiveLayerData.DEFAULT_CELL_SIZE;
        var         originX   = MathF.Floor(minX / CELL_SIZE) * CELL_SIZE;
        var         originZ   = MathF.Floor(minZ / CELL_SIZE) * CELL_SIZE;
        var         countX    = Math.Max(1, (int)MathF.Ceiling((maxX - originX) / CELL_SIZE) + 1);
        var         countZ    = Math.Max(1, (int)MathF.Ceiling((maxZ - originZ) / CELL_SIZE) + 1);

        var totalCells     = countX * countZ;
        var entryHeights   = new float[totalCells];
        var exitHeights    = new float[totalCells];
        var ceilingHeights = new float[totalCells];
        Array.Fill(entryHeights,   float.NaN);
        Array.Fill(exitHeights,    float.NaN);
        Array.Fill(ceilingHeights, float.NaN);

        const float INV_CELL = 1f / CELL_SIZE;

        foreach (var tri in triangles)
        {
            var triMinX = MathF.Min(tri.V0.X, MathF.Min(tri.V1.X, tri.V2.X));
            var triMaxX = MathF.Max(tri.V0.X, MathF.Max(tri.V1.X, tri.V2.X));
            var triMinZ = MathF.Min(tri.V0.Z, MathF.Min(tri.V1.Z, tri.V2.Z));
            var triMaxZ = MathF.Max(tri.V0.Z, MathF.Max(tri.V1.Z, tri.V2.Z));

            var gxMin = Math.Clamp((int)MathF.Floor((triMinX - originX) * INV_CELL), 0, countX - 1);
            var gxMax = Math.Clamp((int)MathF.Floor((triMaxX - originX) * INV_CELL), 0, countX - 1);
            var gzMin = Math.Clamp((int)MathF.Floor((triMinZ - originZ) * INV_CELL), 0, countZ - 1);
            var gzMax = Math.Clamp((int)MathF.Floor((triMaxZ - originZ) * INV_CELL), 0, countZ - 1);

            for (var gz = gzMin; gz <= gzMax; ++gz)
            {
                var sampleZ = originZ + ((gz + 0.5f) * CELL_SIZE);
                var rowBase = gz * countX;

                for (var gx = gxMin; gx <= gxMax; ++gx)
                {
                    var sampleX = originX + ((gx + 0.5f) * CELL_SIZE);

                    if (!TrySampleTriangleY(tri.V0, tri.V1, tri.V2, sampleX, sampleZ, out var sampleY))
                        continue;

                    var idx = rowBase + gx;

                    if (tri.IsEntry &&
                        (float.IsNaN(entryHeights[idx]) || sampleY > entryHeights[idx]))
                        entryHeights[idx] = sampleY;

                    if (tri.IsExit &&
                        (float.IsNaN(exitHeights[idx]) || sampleY > exitHeights[idx]))
                        exitHeights[idx] = sampleY;

                    if (tri.IsCeiling &&
                        (float.IsNaN(ceilingHeights[idx]) || sampleY > ceilingHeights[idx]))
                        ceilingHeights[idx] = sampleY;
                }
            }
        }

        var hasAnyTransition = false;

        for (var i = 0; i < totalCells; ++i)
            if (!float.IsNaN(entryHeights[i]) &&
                !float.IsNaN(exitHeights[i])  &&
                entryHeights[i] > exitHeights[i])
            {
                hasAnyTransition = true;
                break;
            }

        return hasAnyTransition ?
                   new(originX, originZ, CELL_SIZE, countX, countZ, entryHeights, exitHeights, ceilingHeights) :
                   DiveLayerData.Empty;
    }

    private static bool TrySampleTriangleY
    (
        Vector3   a,
        Vector3   b,
        Vector3   c,
        float     x,
        float     z,
        out float y
    )
    {
        y = 0f;

        var abX = b.X         - a.X;
        var abZ = b.Z         - a.Z;
        var acX = c.X         - a.X;
        var acZ = c.Z         - a.Z;
        var det = (abX * acZ) - (abZ * acX);

        if (MathF.Abs(det) <= 1e-8f)
            return false;

        var apX    = x - a.X;
        var apZ    = z - a.Z;
        var invDet = 1f                          / det;
        var u      = ((apX * acZ) - (apZ * acX)) * invDet;

        if (u is < -1e-4f or > 1.0001f)
            return false;

        var v = ((abX * apZ) - (abZ * apX)) * invDet;

        if (v     < -1e-4f ||
            u + v > 1.0001f)
            return false;

        y = a.Y + (u * (b.Y - a.Y)) + (v * (c.Y - a.Y));
        return true;
    }
}
