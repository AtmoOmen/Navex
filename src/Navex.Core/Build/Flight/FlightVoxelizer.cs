using System.Numerics;
using System.Runtime.InteropServices;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Models;
using Navex.Core.Data.Flight;
using Navex.Core.Geometry;
using Navex.Core.World;

namespace Navex.Core.Build.Flight;

internal static class FlightVoxelizer
{
    private const float LEAF_CELL_SIZE = 0.5f;

    private const float LEAF_CELL_HEIGHT = 0.5f;

    private const float VERTICAL_PADDING = 4f;

    private readonly record struct RegionJob
    (
        MeshPart     Part,
        MeshInstance Instance,
        AABB         WorldBounds
    );

    private sealed class RegionBuildResult
    (
        int      l0Value,
        int[]?   l1Cells,
        ulong[]? l2Bits
    )
    {
        public int L0Value { get; } = l0Value;

        public int[]? L1Cells { get; } = l1Cells;

        public ulong[]? L2Bits { get; } = l2Bits;
    }

    private readonly record struct GridSpec
    (
        Vector3 BoundsMin,
        float   LeafCellSize,
        float   LeafCellHeight,
        float   InvLeafCellSize,
        float   InvLeafCellHeight,
        float   CapsuleRadius,
        float   CapsuleBottomCenterY,
        float   CapsuleTopCenterY,
        float   CapsuleMidCenterY,
        float   CapsuleHalfSegmentY,
        float   CapsuleBottomOffset,
        float   CapsuleTopOffset,
        float   RegionSizeX,
        float   RegionSizeY,
        float   RegionSizeZ,
        int     L0CountX,
        int     L0CountY,
        int     L0CountZ
    );

    public static FlightVolume Build
    (
        BuildScene              scene,
        IBuildProgressReporter? progress,
        CancellationToken       cancel,
        int                     maxDegreeOfParallelism = 0,
        SemaphoreSlim?          concurrencySlots       = null
    )
    {
        var spec    = CreateGridSpec();
        var l0Total = spec.L0CountX * spec.L0CountY * spec.L0CountZ;
        var buckets = BucketScene(scene, spec, l0Total);

        var activeRegions = new List<int>();

        for (var i = 0; i < l0Total; ++i)
            if (buckets[i] is { Count: > 0 })
                activeRegions.Add(i);

        activeRegions.Sort((lhs, rhs) => buckets[rhs]!.Count.CompareTo(buckets[lhs]!.Count));

        var results   = new RegionBuildResult?[activeRegions.Count];
        var completed = 0;

        if (activeRegions.Count > 0)
        {
            var nextRegion = -1;
            var maxParallelism = maxDegreeOfParallelism > 0 ?
                                     maxDegreeOfParallelism :
                                     Math.Max(1, Environment.ProcessorCount);
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = maxParallelism,
                CancellationToken      = cancel
            };

            Parallel.For
            (
                0,
                Math.Min(activeRegions.Count, maxParallelism),
                parallelOptions,
                (_, state) =>
                {
                    concurrencySlots?.Wait(cancel);

                    try
                    {
                        if (Volatile.Read(ref nextRegion) >= activeRegions.Count - 1)
                            return;

                        var bricks     = new ulong[FlightVolume.BLOCK_CELL_COUNT * FlightVolume.LEAF_WORDS_PER_BRICK];
                        var worldVerts = Array.Empty<Vector3>();

                        while (!state.ShouldExitCurrentIteration)
                        {
                            var index = Interlocked.Increment(ref nextRegion);

                            if (index >= activeRegions.Count)
                                break;

                            cancel.ThrowIfCancellationRequested();
                            var l0Index = activeRegions[index];
                            DecodeL0Index(l0Index, spec.L0CountX, spec.L0CountZ, out var l0X, out var l0Y, out var l0Z);
                            results[index] = BuildRegion(l0X, l0Y, l0Z, buckets[l0Index]!, spec, bricks, ref worldVerts);

                            var done = Interlocked.Increment(ref completed);
                            progress?.Report(done / (double)activeRegions.Count * 0.75d);
                        }
                    }
                    finally
                    {
                        concurrencySlots?.Release();
                    }
                }
            );
        }
        else
            progress?.Report(0.75d);

        var l0Cells     = new int[l0Total];
        var l1BlockList = new List<int[]>();
        var l2WordCount = 0;

        for (var i = 0; i < activeRegions.Count; ++i)
        {
            var region = results[i];

            if (region == null)
                continue;

            var l0Index = activeRegions[i];

            if (region.L1Cells == null)
            {
                l0Cells[l0Index] = region.L0Value;
                continue;
            }

            var l1BlockIndex = l1BlockList.Count;
            l0Cells[l0Index] = l1BlockIndex + 1;
            l1BlockList.Add(region.L1Cells);

            if (region.L2Bits != null)
                l2WordCount += region.L2Bits.Length;
        }

        var l1Cells      = new int[l1BlockList.Count * FlightVolume.BLOCK_CELL_COUNT];
        var l2Bits       = new ulong[l2WordCount];
        var l2BrickCount = 0;

        for (var i = 0; i < activeRegions.Count; ++i)
        {
            var region = results[i];

            if (region?.L1Cells == null)
                continue;

            var l0Index      = activeRegions[i];
            var l1BlockIndex = l0Cells[l0Index] - 1;
            var l1Base       = l1BlockIndex * FlightVolume.BLOCK_CELL_COUNT;
            var srcL1        = region.L1Cells;

            for (var local = 0; local < FlightVolume.BLOCK_CELL_COUNT; ++local)
            {
                var val = srcL1[local];
                l1Cells[l1Base + local] = val > 0 ?
                                              val + l2BrickCount :
                                              val;
            }

            if (region.L2Bits is { Length: > 0 } srcL2)
            {
                Array.Copy(srcL2, 0, l2Bits, l2BrickCount * FlightVolume.LEAF_WORDS_PER_BRICK, srcL2.Length);
                l2BrickCount += srcL2.Length / FlightVolume.LEAF_WORDS_PER_BRICK;
            }
        }

        return new
        (
            spec.BoundsMin,
            spec.LeafCellSize,
            spec.LeafCellHeight,
            spec.L0CountX,
            spec.L0CountY,
            spec.L0CountZ,
            l0Cells,
            l1Cells,
            l2Bits
        );
    }

    private static GridSpec CreateGridSpec()
    {
        const float EXTENT_Y      = WorldBounds.EXTENT + (2f * VERTICAL_PADDING);
        const float REGION_SIZE_X = LEAF_CELL_SIZE   * FlightVolume.REGION_VOXEL_DIM;
        const float REGION_SIZE_Y = LEAF_CELL_HEIGHT * FlightVolume.REGION_VOXEL_DIM;
        const float REGION_SIZE_Z = LEAF_CELL_SIZE   * FlightVolume.REGION_VOXEL_DIM;

        var boundsMin = new Vector3(WorldBounds.MIN, WorldBounds.MIN - VERTICAL_PADDING, WorldBounds.MIN);
        var l0CountX  = Math.Max(1, (int)MathF.Ceiling(WorldBounds.EXTENT / REGION_SIZE_X));
        var l0CountY  = Math.Max(1, (int)MathF.Ceiling(EXTENT_Y           / REGION_SIZE_Y));
        var l0CountZ  = Math.Max(1, (int)MathF.Ceiling(WorldBounds.EXTENT / REGION_SIZE_Z));

        return new
        (
            boundsMin,
            LEAF_CELL_SIZE,
            LEAF_CELL_HEIGHT,
            1f / LEAF_CELL_SIZE,
            1f / LEAF_CELL_HEIGHT,
            FlightBuildOptions.CAPSULE_RADIUS,
            FlightBuildOptions.CAPSULE_BOTTOM_CENTER_Y,
            FlightBuildOptions.CAPSULE_TOP_CENTER_Y,
            FlightBuildOptions.CAPSULE_MID_CENTER_Y,
            FlightBuildOptions.CAPSULE_HALF_SEGMENT_Y,
            -FlightBuildOptions.GROUND_CLEARANCE,
            FlightBuildOptions.HEAD_CLEARANCE,
            REGION_SIZE_X,
            REGION_SIZE_Y,
            REGION_SIZE_Z,
            l0CountX,
            l0CountY,
            l0CountZ
        );
    }

    private static List<RegionJob>?[] BucketScene
    (
        BuildScene scene,
        GridSpec   spec,
        int        l0Total
    )
    {
        var buckets = new List<RegionJob>?[l0Total];
        var invX    = 1f / spec.RegionSizeX;
        var invY    = 1f / spec.RegionSizeY;
        var invZ    = 1f / spec.RegionSizeZ;
        var maxPosX = spec.BoundsMin.X + (spec.L0CountX * spec.RegionSizeX);
        var maxPosY = spec.BoundsMin.Y + (spec.L0CountY * spec.RegionSizeY);
        var maxPosZ = spec.BoundsMin.Z + (spec.L0CountZ * spec.RegionSizeZ);

        foreach (var mesh in scene.Meshes.Values)
        {
            foreach (var instance in mesh.Instances)
            {
                foreach (var part in mesh.Parts)
                {
                    if (part.Vertices.Count   == 0 ||
                        part.Primitives.Count == 0)
                        continue;

                    var rawBounds = GroundRasterizer.TransformBounds(instance.WorldTransform, part.LocalBounds);
                    var worldBounds = new AABB
                    (
                        new(rawBounds.Min.X - spec.CapsuleRadius, rawBounds.Min.Y - spec.CapsuleTopOffset, rawBounds.Min.Z    - spec.CapsuleRadius),
                        new(rawBounds.Max.X + spec.CapsuleRadius, rawBounds.Max.Y - spec.CapsuleBottomOffset, rawBounds.Max.Z + spec.CapsuleRadius)
                    );

                    if (worldBounds.Max.X < spec.BoundsMin.X ||
                        worldBounds.Min.X > maxPosX          ||
                        worldBounds.Max.Y < spec.BoundsMin.Y ||
                        worldBounds.Min.Y > maxPosY          ||
                        worldBounds.Max.Z < spec.BoundsMin.Z ||
                        worldBounds.Min.Z > maxPosZ)
                        continue;

                    var minX = Math.Clamp((int)MathF.Floor((worldBounds.Min.X - spec.BoundsMin.X) * invX), 0, spec.L0CountX - 1);
                    var maxX = Math.Clamp((int)MathF.Floor((worldBounds.Max.X - spec.BoundsMin.X) * invX), 0, spec.L0CountX - 1);
                    var minY = Math.Clamp((int)MathF.Floor((worldBounds.Min.Y - spec.BoundsMin.Y) * invY), 0, spec.L0CountY - 1);
                    var maxY = Math.Clamp((int)MathF.Floor((worldBounds.Max.Y - spec.BoundsMin.Y) * invY), 0, spec.L0CountY - 1);
                    var minZ = Math.Clamp((int)MathF.Floor((worldBounds.Min.Z - spec.BoundsMin.Z) * invZ), 0, spec.L0CountZ - 1);
                    var maxZ = Math.Clamp((int)MathF.Floor((worldBounds.Max.Z - spec.BoundsMin.Z) * invZ), 0, spec.L0CountZ - 1);

                    var job = new RegionJob(part, instance, worldBounds);

                    for (var y = minY; y <= maxY; ++y)
                    {
                        var yBase = y * spec.L0CountZ;

                        for (var z = minZ; z <= maxZ; ++z)
                        {
                            var rowBase = (yBase + z) * spec.L0CountX;

                            for (var x = minX; x <= maxX; ++x)
                            {
                                var idx = rowBase + x;
                                buckets[idx] ??= [];
                                buckets[idx]!.Add(job);
                            }
                        }
                    }
                }
            }
        }

        return buckets;
    }

    private static RegionBuildResult BuildRegion
    (
        int             l0X,
        int             l0Y,
        int             l0Z,
        List<RegionJob> jobs,
        GridSpec        spec,
        Span<ulong>     bricks,
        ref Vector3[]   worldVerts
    )
    {
        var regMinX = spec.BoundsMin.X + (l0X * spec.RegionSizeX);
        var regMinY = spec.BoundsMin.Y + (l0Y * spec.RegionSizeY);
        var regMinZ = spec.BoundsMin.Z + (l0Z * spec.RegionSizeZ);
        var regMaxX = regMinX          + spec.RegionSizeX;
        var regMaxY = regMinY          + spec.RegionSizeY;
        var regMaxZ = regMinZ          + spec.RegionSizeZ;

        bricks.Clear();

        var origin    = new Vector3(regMinX,           regMinY,             regMinZ);
        var cellSize  = new Vector3(spec.LeafCellSize, spec.LeafCellHeight, spec.LeafCellSize);
        var brickSize = cellSize * FlightVolume.BLOCK_DIM;
        var brickSweepSize = brickSize with
        {
            Y = brickSize.Y + (2f * spec.CapsuleHalfSegmentY)
        };
        var firstCenter     = origin + (brickSize * 0.5f) + new Vector3(0f, spec.CapsuleMidCenterY, 0f);
        var capsuleRadius   = spec.CapsuleRadius;
        var capsuleRadiusSq = capsuleRadius * capsuleRadius;
        var capsuleHeight   = spec.CapsuleTopCenterY - spec.CapsuleBottomCenterY;
        var jobSpan         = CollectionsMarshal.AsSpan(jobs);

        foreach (ref readonly var job in jobSpan)
        {
            if (job.WorldBounds.Max.X < regMinX ||
                job.WorldBounds.Min.X > regMaxX ||
                job.WorldBounds.Max.Y < regMinY ||
                job.WorldBounds.Min.Y > regMaxY ||
                job.WorldBounds.Max.Z < regMinZ ||
                job.WorldBounds.Min.Z > regMaxZ)
                continue;

            var vertices   = job.Part.VertexSpan;
            var primitives = job.Part.PrimitiveSpan;

            if (worldVerts.Length < vertices.Length)
                worldVerts = new Vector3[Math.Max(vertices.Length, worldVerts.Length * 2)];

            var transform = job.Instance.WorldTransform;

            for (var i = 0; i < vertices.Length; ++i)
                worldVerts[i] = transform.TransformCoordinate(vertices[i]);

            foreach (ref readonly var prim in primitives)
            {
                var flags = job.Instance.GetPrimitiveFlags(prim);

                if ((flags & (PrimitiveFlags.Ignore | PrimitiveFlags.FlyThrough)) != 0)
                    continue;

                var v0 = worldVerts[prim.V1];
                var v1 = worldVerts[prim.V2];
                var v2 = worldVerts[prim.V3];

                var triMin = Vector3.Min(v0, Vector3.Min(v1, v2));
                var triMax = Vector3.Max(v0, Vector3.Max(v1, v2));

                if (triMax.X + capsuleRadius            < regMinX ||
                    triMin.X - capsuleRadius            > regMaxX ||
                    triMax.Y - spec.CapsuleBottomOffset < regMinY ||
                    triMin.Y - spec.CapsuleTopOffset    > regMaxY ||
                    triMax.Z + capsuleRadius            < regMinZ ||
                    triMin.Z - capsuleRadius            > regMaxZ)
                    continue;

                var minVx = Math.Clamp
                    ((int)MathF.Floor((triMin.X - capsuleRadius - regMinX) * spec.InvLeafCellSize), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                var maxVx = Math.Clamp
                    ((int)MathF.Floor((triMax.X + capsuleRadius - regMinX) * spec.InvLeafCellSize), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                var minVy = Math.Clamp
                    ((int)MathF.Floor((triMin.Y - spec.CapsuleTopOffset - regMinY) * spec.InvLeafCellHeight), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                var maxVy = Math.Clamp
                    ((int)MathF.Floor((triMax.Y - spec.CapsuleBottomOffset - regMinY) * spec.InvLeafCellHeight), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                var minVz = Math.Clamp
                    ((int)MathF.Floor((triMin.Z - capsuleRadius - regMinZ) * spec.InvLeafCellSize), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                var maxVz = Math.Clamp
                    ((int)MathF.Floor((triMax.Z + capsuleRadius - regMinZ) * spec.InvLeafCellSize), 0, FlightVolume.REGION_VOXEL_DIM - 1);

                var ab          = v1 - v0;
                var ac          = v2 - v0;
                var normal      = Vector3.Cross(ab, ac);
                var normalLenSq = normal.LengthSquared();
                var hasPlane    = normalLenSq > 1e-12f;
                var unitNormal = hasPlane ?
                                     normal * (1f / MathF.Sqrt(normalLenSq)) :
                                     Vector3.Zero;
                var planeD = hasPlane ?
                                 Vector3.Dot(unitNormal, v0) :
                                 0f;
                var planeStepY = unitNormal.Y * capsuleHeight;
                var bounds     = new TriangleProjections(v0, v1, v2, brickSweepSize, capsuleRadius);

                for (var by = minVy >> FlightVolume.BLOCK_SHIFT; by <= maxVy >> FlightVolume.BLOCK_SHIFT; ++by)
                {
                    var baseY   = by << FlightVolume.BLOCK_SHIFT;
                    var centerY = firstCenter.Y + (by * brickSize.Y);
                    var firstY  = Math.Max(minVy, baseY);
                    var lastY   = Math.Min(maxVy, baseY + FlightVolume.BLOCK_MASK);

                    for (var bz = minVz >> FlightVolume.BLOCK_SHIFT; bz <= maxVz >> FlightVolume.BLOCK_SHIFT; ++bz)
                    {
                        var baseZ   = bz << FlightVolume.BLOCK_SHIFT;
                        var centerZ = firstCenter.Z + (bz * brickSize.Z);
                        var firstZ  = Math.Max(minVz - baseZ, 0);
                        var lastZ   = Math.Min(maxVz - baseZ, FlightVolume.BLOCK_MASK);
                        var rows = (ulong.MaxValue << (firstZ                            * FlightVolume.BLOCK_DIM)) &
                                   (ulong.MaxValue >> ((FlightVolume.BLOCK_MASK - lastZ) * FlightVolume.BLOCK_DIM));

                        for (var bx = minVx >> FlightVolume.BLOCK_SHIFT; bx <= maxVx >> FlightVolume.BLOCK_SHIFT; ++bx)
                        {
                            var centerX = firstCenter.X + (bx * brickSize.X);

                            if (!bounds.Overlaps(new(centerX, centerY, centerZ)))
                                continue;

                            var baseX     = bx << FlightVolume.BLOCK_SHIFT;
                            var firstX    = Math.Max(minVx - baseX, 0);
                            var lastX     = Math.Min(maxVx - baseX, FlightVolume.BLOCK_MASK);
                            var rowMask   = (1UL << (lastX + 1)) - (1UL << firstX);
                            var layerMask = (rowMask * 0x0101010101010101UL) & rows;
                            var wordBase  = FlightVolume.GetLocalIndex(bx, by, bz) * FlightVolume.LEAF_WORDS_PER_BRICK;

                            for (var vy = firstY; vy <= lastY; ++vy)
                            {
                                var     voxelY         = regMinY + ((vy + 0.5f) * spec.LeafCellHeight);
                                var     capsuleBottomY = voxelY  + spec.CapsuleBottomCenterY;
                                var     capsuleTopY    = voxelY  + spec.CapsuleTopCenterY;
                                ref var layer          = ref bricks[wordBase + vy - baseY];
                                var     candidates     = layerMask & ~layer;
                                var     planeYTerm     = (unitNormal.Y * capsuleBottomY) - planeD;

                                while (candidates != 0)
                                {
                                    var bit = BitOperations.TrailingZeroCount(candidates);
                                    candidates &= candidates - 1;

                                    var vx       = baseX   + (bit & FlightVolume.BLOCK_MASK);
                                    var vz       = baseZ   + (bit >> FlightVolume.BLOCK_SHIFT);
                                    var capsuleX = regMinX + ((vx + 0.5f) * spec.LeafCellSize);
                                    var capsuleZ = regMinZ + ((vz + 0.5f) * spec.LeafCellSize);

                                    if (hasPlane)
                                    {
                                        var dBot = (unitNormal.X * capsuleX) + (unitNormal.Z * capsuleZ) + planeYTerm;
                                        var dTop = dBot                      + planeStepY;

                                        if ((dBot > capsuleRadius  && dTop > capsuleRadius) ||
                                            (dBot < -capsuleRadius && dTop < -capsuleRadius))
                                            continue;
                                    }

                                    if (TriangleIntersectsVerticalCapsule
                                        (
                                            v0,
                                            v1,
                                            v2,
                                            ab,
                                            ac,
                                            triMin.Y,
                                            triMax.Y,
                                            capsuleX,
                                            capsuleBottomY,
                                            capsuleTopY,
                                            capsuleZ,
                                            capsuleRadiusSq
                                        ))
                                        layer |= 1UL << bit;
                                }
                            }
                        }
                    }
                }
            }
        }

        var l1Cells    = new int[FlightVolume.BLOCK_CELL_COUNT];
        var solidCount = 0;
        var mixedCount = 0;

        for (var local = 0; local < l1Cells.Length; ++local)
        {
            var brick = bricks.Slice(local * FlightVolume.LEAF_WORDS_PER_BRICK, FlightVolume.LEAF_WORDS_PER_BRICK);

            if (!brick.ContainsAnyExcept(0UL))
                continue;

            if (!brick.ContainsAnyExcept(ulong.MaxValue))
            {
                l1Cells[local] = FlightVolume.CELL_SOLID;
                ++solidCount;
                continue;
            }

            brick.CopyTo(bricks[(mixedCount * FlightVolume.LEAF_WORDS_PER_BRICK)..]);
            l1Cells[local] = ++mixedCount;
        }

        if (solidCount == FlightVolume.BLOCK_CELL_COUNT)
            return new(FlightVolume.CELL_SOLID, null, null);

        if (mixedCount == 0 &&
            solidCount == 0)
            return new(FlightVolume.CELL_EMPTY, null, null);

        var bits = bricks[..(mixedCount * FlightVolume.LEAF_WORDS_PER_BRICK)].ToArray();
        return new(1, l1Cells, bits);
    }

    private readonly struct TriangleProjections
    {
        private readonly Vector4 axisX;
        private readonly Vector4 axisY;
        private readonly Vector4 axisZ;

        private readonly Vector4 min;
        private readonly Vector4 max;

        public TriangleProjections
        (
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 brickSize,
            float   radius
        )
        {
            // 同时投影到面法线和三条边的面内法线，整块分离时跳过精确碰撞检测。
            var normal = Vector3.Cross(b - a,  c - a);
            var ab     = Vector3.Cross(normal, b - a);
            var bc     = Vector3.Cross(normal, c - b);
            var ca     = Vector3.Cross(normal, a - c);
            axisX = new(normal.X, ab.X, bc.X, ca.X);
            axisY = new(normal.Y, ab.Y, bc.Y, ca.Y);
            axisZ = new(normal.Z, ab.Z, bc.Z, ca.Z);

            var extent = (Vector4.Abs(axisX) * brickSize.X) +
                         (Vector4.Abs(axisY) * brickSize.Y) +
                         (Vector4.Abs(axisZ) * brickSize.Z);
            var lengths = Vector4.SquareRoot((axisX * axisX) + (axisY * axisY) + (axisZ * axisZ));
            var padding = (extent * 0.5f) + (lengths * radius);
            var pa      = Project(a);
            var pb      = Project(b);
            var pc      = Project(c);
            min = Vector4.Min(pa, Vector4.Min(pb, pc)) - padding;
            max = Vector4.Max(pa, Vector4.Max(pb, pc)) + padding;
        }

        public bool Overlaps
        (
            Vector3 center
        )
        {
            var projection = Project(center);
            return !Vector4.LessThanAny(projection, min) &&
                   !Vector4.GreaterThanAny(projection, max);
        }

        private Vector4 Project
        (
            Vector3 point
        ) =>
            (axisX * point.X) + (axisY * point.Y) + (axisZ * point.Z);
    }

    private static bool TriangleIntersectsVerticalCapsule
    (
        Vector3 a,
        Vector3 b,
        Vector3 c,
        Vector3 ab,
        Vector3 ac,
        float   triMinY,
        float   triMaxY,
        float   x,
        float   yBottom,
        float   yTop,
        float   z,
        float   radiusSq
    )
    {
        if (TriangleIntersectsSphere(a, b, c, ab, ac, new(x, yBottom, z), radiusSq) ||
            TriangleIntersectsSphere(a, b, c, ab, ac, new(x, yTop, z),    radiusSq))
            return true;

        if (yTop    < triMinY ||
            yBottom > triMaxY)
            return false;

        if (VerticalSegmentIntersectsTriangle(a, b, c, x, yBottom, yTop, z))
            return true;

        return VerticalSegmentNearEdge(a, b, x, yBottom, yTop, z, radiusSq) ||
               VerticalSegmentNearEdge(b, c, x, yBottom, yTop, z, radiusSq) ||
               VerticalSegmentNearEdge(c, a, x, yBottom, yTop, z, radiusSq);
    }

    private static bool VerticalSegmentIntersectsTriangle
    (
        Vector3 a,
        Vector3 b,
        Vector3 c,
        float   x,
        float   yBottom,
        float   yTop,
        float   z
    )
    {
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

        if (u is < 0f or > 1f)
            return false;

        var v = ((abX * apZ) - (abZ * apX)) * invDet;

        if (v     < 0f ||
            u + v > 1f)
            return false;

        var hitY = a.Y + (u * (b.Y - a.Y)) + (v * (c.Y - a.Y));
        return hitY >= yBottom &&
               hitY <= yTop;
    }

    private static bool VerticalSegmentNearEdge
    (
        Vector3 p,
        Vector3 q,
        float   x,
        float   yBottom,
        float   yTop,
        float   z,
        float   radiusSq
    )
    {
        var   dy = q.Y - p.Y;
        float tMin;
        float tMax;

        if (MathF.Abs(dy) <= 1e-8f)
        {
            if (p.Y < yBottom ||
                p.Y > yTop)
                return false;

            tMin = 0f;
            tMax = 1f;
        }
        else
        {
            var invDy = 1f              / dy;
            var t0    = (yBottom - p.Y) * invDy;
            var t1    = (yTop    - p.Y) * invDy;

            if (t0 > t1)
                (t0, t1) = (t1, t0);

            tMin = MathF.Max(0f, t0);
            tMax = MathF.Min(1f, t1);

            if (tMin > tMax)
                return false;
        }

        var dx      = q.X       - p.X;
        var dz      = q.Z       - p.Z;
        var horizSq = (dx * dx) + (dz * dz);
        var t = horizSq > 1e-8f ?
                    Math.Clamp((((x - p.X) * dx) + ((z - p.Z) * dz)) / horizSq, tMin, tMax) :
                    tMin;

        var closestX = p.X + (dx * t) - x;
        var closestZ = p.Z + (dz * t) - z;
        return (closestX * closestX) + (closestZ * closestZ) <= radiusSq;
    }

    private static bool TriangleIntersectsSphere
    (
        Vector3 a,
        Vector3 b,
        Vector3 c,
        Vector3 ab,
        Vector3 ac,
        Vector3 center,
        float   radiusSq
    )
    {
        var ap = center - a;

        var d1 = Vector3.Dot(ab, ap);
        var d2 = Vector3.Dot(ac, ap);

        if (d1 <= 0f &&
            d2 <= 0f)
            return Vector3.DistanceSquared(center, a) <= radiusSq;

        var bp = center - b;
        var d3 = Vector3.Dot(ab, bp);
        var d4 = Vector3.Dot(ac, bp);

        if (d3 >= 0f &&
            d4 <= d3)
            return Vector3.DistanceSquared(center, b) <= radiusSq;

        var vc = (d1 * d4) - (d3 * d2);

        if (vc <= 0f &&
            d1 >= 0f &&
            d3 <= 0f)
        {
            var v = d1 / (d1 - d3);
            return Vector3.DistanceSquared(center, a + (ab * v)) <= radiusSq;
        }

        var cp = center - c;
        var d5 = Vector3.Dot(ab, cp);
        var d6 = Vector3.Dot(ac, cp);

        if (d6 >= 0f &&
            d5 <= d6)
            return Vector3.DistanceSquared(center, c) <= radiusSq;

        var vb = (d5 * d2) - (d1 * d6);

        if (vb <= 0f &&
            d2 >= 0f &&
            d6 <= 0f)
        {
            var w = d2 / (d2 - d6);
            return Vector3.DistanceSquared(center, a + (ac * w)) <= radiusSq;
        }

        var va = (d3 * d6) - (d5 * d4);

        if (va      <= 0f &&
            d4 - d3 >= 0f &&
            d5 - d6 >= 0f)
        {
            var w = (d4 - d3) / (d4 - d3 + d5 - d6);
            return Vector3.DistanceSquared(center, b + ((c - b) * w)) <= radiusSq;
        }

        var denom   = 1f / (va + vb + vc);
        var vCoord  = vb * denom;
        var wCoord  = vc * denom;
        var closest = a + (ab * vCoord) + (ac * wCoord);
        return Vector3.DistanceSquared(center, closest) <= radiusSq;
    }

    private static void DecodeL0Index
    (
        int     index,
        int     countX,
        int     countZ,
        out int l0X,
        out int l0Y,
        out int l0Z
    )
    {
        l0X = index % countX;
        var rem = index / countX;
        l0Z = rem % countZ;
        l0Y = rem / countZ;
    }
}
