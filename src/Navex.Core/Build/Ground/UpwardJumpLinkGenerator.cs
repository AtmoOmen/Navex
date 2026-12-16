using System.Numerics;
using DotRecast.Recast;
using Navex.Core.World;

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

    private const float BODY_BOTTOM_CLEARANCE = 0.30f;

    private const float MIN_TAKEOFF_BACK_DIST = 0.40f;

    private const float MAX_TAKEOFF_BACK_DIST = 2.00f;

    private const float TAKEOFF_SAFETY_MARGIN = 0.25f;

    private static readonly int[] DirOffsetX = [1, 0, -1, 0];
    private static readonly int[] DirOffsetZ = [0, 1, 0, -1];

    public static List<UpwardJumpLink> Generate
    (
        RcCompactHeightfield chf
    )
    {
        var results = new List<UpwardJumpLink>();

        if (chf.spanCount == 0)
        {
            return results;
        }

        var cs                     = chf.cs;
        var ch                     = chf.ch;
        var border                 = chf.borderSize;
        var walkableClimbVoxels    = (int)MathF.Floor(WorldCharacterPhysics.MAX_CLIMB_HEIGHT / ch);
        var minJumpVoxels          = walkableClimbVoxels + 1;
        var maxJumpVoxels          = (int)MathF.Floor(WorldCharacterPhysics.MAX_SAFE_JUMP_HEIGHT / ch);
        var clearanceVoxels        = (int)MathF.Ceiling(WorldCharacterPhysics.CHARACTER_HEIGHT   / ch);
        var bodyBottomOffsetVoxels = (int)MathF.Floor(BODY_BOTTOM_CLEARANCE                      / ch);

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
                                clearanceVoxels,
                                out var landX,
                                out var landZ,
                                out var landY
                            ))
                        {
                            continue;
                        }

                        var edgeDeltaY = (landY - span.y) * ch;

                        if (!WorldCharacterPhysics.TryComputeJumpTakeoffDistanceWindow
                            (
                                edgeDeltaY,
                                WorldCharacterPhysics.MOVE_SPEED,
                                out var minDist,
                                out var maxDist
                            ))
                        {
                            continue;
                        }

                        var edgeToLandCells = Math.Abs(landX - x) + Math.Abs(landZ - z);
                        var edgeToLandDist  = edgeToLandCells * cs;
                        var idealTotalDist  = Math.Clamp(minDist        + TAKEOFF_SAFETY_MARGIN, minDist,               MathF.Max(minDist, maxDist - 0.2f));
                        var desiredBackDist = Math.Clamp(idealTotalDist - edgeToLandDist,        MIN_TAKEOFF_BACK_DIST, MAX_TAKEOFF_BACK_DIST);
                        var backSteps       = Math.Clamp((int)MathF.Round(desiredBackDist / cs), 2,                     10);

                        if (!TryFindRunUpTakeoffSpan
                            (
                                chf,
                                x,
                                z,
                                span.y,
                                -dx,
                                -dz,
                                backSteps,
                                walkableClimbVoxels,
                                clearanceVoxels,
                                out var takeoffX,
                                out var takeoffZ,
                                out var takeoffY
                            ))
                        {
                            continue;
                        }

                        var totalDeltaY = (landY - takeoffY) * ch;

                        if (totalDeltaY <= WorldCharacterPhysics.MAX_CLIMB_HEIGHT    ||
                            totalDeltaY > WorldCharacterPhysics.MAX_SAFE_JUMP_HEIGHT ||
                            !WorldCharacterPhysics.TryComputeJumpTakeoffDistanceWindow
                            (
                                totalDeltaY,
                                WorldCharacterPhysics.MOVE_SPEED,
                                out var actualMinDist,
                                out var actualMaxDist
                            ))
                        {
                            continue;
                        }

                        var totalSteps = Math.Abs(landX - takeoffX) + Math.Abs(landZ - takeoffZ);
                        var totalDist  = totalSteps * cs;

                        if (totalDist < actualMinDist ||
                            totalDist > actualMaxDist)
                        {
                            continue;
                        }

                        if (!HasClearParabolicTrajectory
                            (
                                chf,
                                takeoffX,
                                takeoffZ,
                                takeoffY,
                                dx,
                                dz,
                                totalSteps,
                                clearanceVoxels,
                                bodyBottomOffsetVoxels
                            ))
                        {
                            continue;
                        }

                        var start = new Vector3
                        (
                            chf.bmin.X + ((takeoffX + 0.5f) * cs),
                            chf.bmin.Y + (takeoffY          * ch),
                            chf.bmin.Z + ((takeoffZ + 0.5f) * cs)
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

    private static bool TryFindRunUpTakeoffSpan
    (
        RcCompactHeightfield chf,
        int                  edgeX,
        int                  edgeZ,
        int                  edgeY,
        int                  backDx,
        int                  backDz,
        int                  backSteps,
        int                  walkableClimbVoxels,
        int                  clearanceVoxels,
        out int              takeoffX,
        out int              takeoffZ,
        out int              takeoffY
    )
    {
        takeoffX = edgeX;
        takeoffZ = edgeZ;
        takeoffY = edgeY;

        var prevY = edgeY;

        for (var step = 1; step <= backSteps; ++step)
        {
            var cx = edgeX + (backDx * step);
            var cz = edgeZ + (backDz * step);

            if (cx < chf.borderSize              ||
                cx >= chf.width - chf.borderSize ||
                cz < chf.borderSize              ||
                cz >= chf.height - chf.borderSize)
            {
                return false;
            }

            ref readonly var cell      = ref chf.cells[(cz * chf.width) + cx];
            var              found     = false;
            var              bestY     = 0;
            var              bestDelta = int.MaxValue;

            for (int i = cell.index, end = cell.index + cell.count; i < end; ++i)
            {
                if (chf.areas[i] == RcRecast.RC_NULL_AREA)
                {
                    continue;
                }

                ref readonly var s = ref chf.spans[i];

                if (s.h < clearanceVoxels)
                {
                    continue;
                }

                var delta = Math.Abs(s.y - prevY);

                if (delta <= walkableClimbVoxels &&
                    delta < bestDelta)
                {
                    bestDelta = delta;
                    bestY     = s.y;
                    found     = true;
                }
            }

            if (!found)
            {
                return false;
            }

            prevY    = bestY;
            takeoffX = cx;
            takeoffZ = cz;
            takeoffY = bestY;
        }

        return true;
    }

    private static bool HasClearParabolicTrajectory
    (
        RcCompactHeightfield chf,
        int                  takeoffX,
        int                  takeoffZ,
        int                  takeoffY,
        int                  dx,
        int                  dz,
        int                  totalSteps,
        int                  clearanceVoxels,
        int                  bodyBottomOffsetVoxels
    )
    {
        var cs = chf.cs;
        var ch = chf.ch;

        for (var step = 1; step < totalSteps; ++step)
        {
            var cx = takeoffX + (dx * step);
            var cz = takeoffZ + (dz * step);

            if (cx < chf.borderSize              ||
                cx >= chf.width - chf.borderSize ||
                cz < chf.borderSize              ||
                cz >= chf.height - chf.borderSize)
            {
                return false;
            }

            var elapsedTime = step * cs / WorldCharacterPhysics.MOVE_SPEED;
            var arcDeltaY   = WorldCharacterPhysics.EvaluateJumpHeight(elapsedTime);
            var arcFootY    = takeoffY + (int)MathF.Floor(arcDeltaY / ch);
            var bodyMinY    = arcFootY + bodyBottomOffsetVoxels;
            var bodyMaxY    = arcFootY + clearanceVoxels;

            ref readonly var cell = ref chf.cells[(cz * chf.width) + cx];

            if (cell.count == 0)
            {
                continue;
            }

            var hasClearSpan = false;

            for (int i = cell.index, end = cell.index + cell.count; i < end; ++i)
            {
                ref readonly var s = ref chf.spans[i];

                if (s.y       <= bodyMinY &&
                    s.y + s.h >= bodyMaxY)
                {
                    hasClearSpan = true;
                    break;
                }
            }

            if (!hasClearSpan)
            {
                return false;
            }
        }

        return true;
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
