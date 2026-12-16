using System.Numerics;
using DotRecast.Recast;
using Navex.Core.Build.Abstractions;

namespace Navex.Core.Build.Ground;

internal static class UpwardJumpLinkGenerator
{
    public readonly record struct UpwardJumpLink
    (
        Vector3 Start,
        Vector3 End
    );

    private readonly record struct EdgeClusterKey
    (
        int Dir,
        int StartX,
        int StartY,
        int StartZ,
        int EndX,
        int EndY,
        int EndZ
    );

    private static readonly int[] DirOffsetX = [1, 0, -1, 0];
    private static readonly int[] DirOffsetZ = [0, 1, 0, -1];

    public static List<UpwardJumpLink> Generate
    (
        RcCompactHeightfield chf,
        GroundBuildOptions   options
    )
    {
        var results = new List<UpwardJumpLink>();

        if (chf.spanCount               == 0 ||
            options.MaxUpwardJumpHeight <= options.AgentMaxClimb)
        {
            return results;
        }

        var cs             = chf.cs;
        var ch             = chf.ch;
        var border         = chf.borderSize;
        var minJumpVoxels  = (int)MathF.Floor(options.AgentMaxClimb / ch) + 1;
        var maxJumpVoxels  = (int)MathF.Floor(options.MaxUpwardJumpHeight / ch);
        var clearanceVoxel = (int)MathF.Ceiling(options.AgentHeight       / ch);

        if (maxJumpVoxels < minJumpVoxels)
        {
            return results;
        }

        var         maxStepCells  = Math.Clamp((int)MathF.Ceiling(1.0f / cs), 1, 4);
        const float CLUSTER_SCALE = 1.0f;
        var         visited       = new HashSet<EdgeClusterKey>();
        var         maxX          = chf.width  - border;
        var         maxZ          = chf.height - border;

        for (var z = border; z < maxZ; ++z)
        {
            for (var x = border; x < maxX; ++x)
            {
                ref readonly var cell = ref chf.cells[(z * chf.width) + x];

                for (int i = cell.index, end = cell.index + cell.count; i < end; ++i)
                {
                    if (chf.areas[i] == RcRecast.RC_NULL_AREA)
                    {
                        continue;
                    }

                    ref readonly var span = ref chf.spans[i];

                    for (var dir = 0; dir < 4; ++dir)
                    {
                        if (RcRecast.GetCon(in chf.spans[i], dir) != RcRecast.RC_NOT_CONNECTED)
                        {
                            continue;
                        }

                        var dx = DirOffsetX[dir];
                        var dz = DirOffsetZ[dir];

                        if (!TryFindLandingSpan
                            (
                                chf,
                                x,
                                z,
                                span.y,
                                span.h,
                                dx,
                                dz,
                                maxStepCells,
                                minJumpVoxels,
                                maxJumpVoxels,
                                clearanceVoxel,
                                out var landX,
                                out var landZ,
                                out var landY
                            ))
                        {
                            continue;
                        }

                        var start = new Vector3
                        (
                            chf.bmin.X + ((x + 0.5f) * cs),
                            chf.bmin.Y + (span.y     * ch),
                            chf.bmin.Z + ((z + 0.5f) * cs)
                        );
                        var target = new Vector3
                        (
                            chf.bmin.X + ((landX + 0.5f) * cs),
                            chf.bmin.Y + (landY          * ch),
                            chf.bmin.Z + ((landZ + 0.5f) * cs)
                        );

                        var key = new EdgeClusterKey
                        (
                            dir,
                            Quantize(start.X,  CLUSTER_SCALE),
                            Quantize(start.Y,  CLUSTER_SCALE),
                            Quantize(start.Z,  CLUSTER_SCALE),
                            Quantize(target.X, CLUSTER_SCALE),
                            Quantize(target.Y, CLUSTER_SCALE),
                            Quantize(target.Z, CLUSTER_SCALE)
                        );

                        if (!visited.Add(key))
                        {
                            continue;
                        }

                        results.Add(new(start, target));
                    }
                }
            }
        }

        return results;
    }

    private static bool TryFindLandingSpan
    (
        RcCompactHeightfield chf,
        int                  startX,
        int                  startZ,
        int                  startY,
        int                  startH,
        int                  dx,
        int                  dz,
        int                  maxStepCells,
        int                  minJumpVoxels,
        int                  maxJumpVoxels,
        int                  clearanceVoxels,
        out int              landX,
        out int              landZ,
        out int              landY
    )
    {
        landX = 0;
        landZ = 0;
        landY = 0;

        var startCeiling = startY + startH;

        for (var step = 1; step <= maxStepCells; ++step)
        {
            var nx = startX + (dx * step);
            var nz = startZ + (dz * step);

            if (nx < chf.borderSize              ||
                nx >= chf.width - chf.borderSize ||
                nz < chf.borderSize              ||
                nz >= chf.height - chf.borderSize)
            {
                return false;
            }

            ref readonly var neighborCell = ref chf.cells[(nz * chf.width) + nx];
            var              bestY        = int.MaxValue;

            for (int ni = neighborCell.index, nEnd = neighborCell.index + neighborCell.count; ni < nEnd; ++ni)
            {
                if (chf.areas[ni] == RcRecast.RC_NULL_AREA)
                {
                    continue;
                }

                ref readonly var nSpan = ref chf.spans[ni];
                var              dy    = nSpan.y - startY;

                if (dy < minJumpVoxels ||
                    dy > maxJumpVoxels)
                {
                    continue;
                }

                if (nSpan.h      < clearanceVoxels ||
                    startCeiling < nSpan.y + clearanceVoxels)
                {
                    continue;
                }

                if (nSpan.y < bestY)
                {
                    bestY = nSpan.y;
                }
            }

            if (bestY != int.MaxValue)
            {
                landX = nx;
                landZ = nz;
                landY = bestY;
                return true;
            }
        }

        return false;
    }

    private static int Quantize
    (
        float value,
        float scale
    ) =>
        (int)MathF.Floor(value / scale);
}
