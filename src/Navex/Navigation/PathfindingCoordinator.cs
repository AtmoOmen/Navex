using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision.Math;
using Navex.Core.Navigation.Enums;
using Navex.Core.Navigation.Models;
using Navex.Core.Navigation.Planning;
using Navex.Navigation.Ground;

namespace Navex.Navigation;

public sealed class PathfindingCoordinator
(
    ActiveNavmeshState navmeshState,
    IPluginLog         log
)
    : IDisposable
{
    private readonly Lock                    cancelLock   = new();
    private          CancellationTokenSource cancelSource = new();
    private          Task                    queueTask    = Task.CompletedTask;
    private          int                     activeCount;

    public bool PathfindInProgress => activeCount > 0;

    public int NumQueuedPathfindRequests => activeCount > 0 ?
                                                activeCount - 1 :
                                                0;

    public void Dispose() =>
        CancelAll();

    public void CancelAll()
    {
        CancellationTokenSource previous;

        lock (cancelLock)
        {
            previous     = cancelSource;
            cancelSource = new();
        }

        previous.Cancel();
    }

    public async Task<List<Vector3>> QueryPathAsync
    (
        Vector3           from,
        Vector3           to,
        bool              flying,
        float             range          = 0,
        Vector3?          avoidCenter    = null,
        float             avoidRadius    = 0,
        CancellationToken externalCancel = default
    ) =>
        (await QueryPathDetailedAsync(from, to, flying, range, avoidCenter, avoidRadius, externalCancel)).Waypoints;

    public Task<PostprocessedPath> QueryPathDetailedAsync
    (
        Vector3           from,
        Vector3           to,
        bool              flying,
        float             range          = 0,
        Vector3?          avoidCenter    = null,
        float             avoidRadius    = 0,
        CancellationToken externalCancel = default
    ) =>
        RunPathQueryAsync
        (
            (combined, planner) =>
            {
                var plannerResult = flying ?
                                        planner.PlanVolumePathDetailed(from, to, combined.Token, avoidCenter, avoidRadius) :
                                        planner.PlanMeshPathDetailed(from, to, range, combined.Token, avoidCenter, avoidRadius);
                return planner.Postprocess(plannerResult, combined.Token);
            },
            $"发起算路。起点: {from} 终点: {to}",
            $"执行算路。起点: {from:f3} 终点: {to:f3}",
            externalCancel
        );

    public Task<PostprocessedPath> QueryFlagPathDetailedAsync
    (
        Vector3           from,
        Vector3           flagMarker,
        bool              flying,
        float             range          = 0,
        CancellationToken externalCancel = default
    ) =>
        RunPathQueryAsync
        (
            (combined, planner) =>
            {
                var dest = planner.FindReachablePointOnFloor(from, flagMarker, 0);
                if (dest == null)
                    return new()
                    {
                        Status = PathfindStatus.Failed,
                        RequestedMode = flying ?
                                            NavigationMode.Flight :
                                            NavigationMode.Ground,
                        RequestedDestination = flagMarker,
                        FinalDestination     = flagMarker,
                        DestinationTolerance = 0
                    };

                var plannerResult = flying ?
                                        planner.PlanVolumePathDetailed(from, dest.Value, combined.Token) :
                                        planner.PlanMeshPathDetailed(from, dest.Value, range, combined.Token);
                return planner.Postprocess(plannerResult, combined.Token);
            },
            $"发起旗标算路。起点: {from} 旗标: {flagMarker}",
            $"执行旗标算路。起点: {from:f3} 旗标: {flagMarker:f3}",
            externalCancel
        );

    public Task<PostprocessedPath> QueryStraightPathDetailedAsync
    (
        Vector3           from,
        Vector3           to,
        bool              flying,
        float             range               = 0,
        int               straightPathOptions = 0,
        CancellationToken externalCancel      = default
    ) =>
        RunPathQueryAsync
        (
            (combined, planner) =>
            {
                var plannerResult = flying ?
                                        planner.PlanVolumePathDetailed(from, to, combined.Token) :
                                        planner.PlanMeshPathDetailed(from, to, range, combined.Token);
                return planner.PostprocessStraightPath(plannerResult, combined.Token, straightPathOptions);
            },
            $"发起 straight path 查询。起点: {from} 终点: {to}",
            $"执行 straight path 查询。起点: {from:f3} 终点: {to:f3}",
            externalCancel
        );

    public (Vector3 Min, Vector3 Max) BuildBitmap
    (
        List<Vector3> startingPositions,
        string        filename,
        float         pixelSize,
        AABB?         mapBounds = null
    )
    {
        var navmesh = navmeshState.Navmesh;
        var planner = navmeshState.Planner;

        if (navmesh == null ||
            planner == null)
            throw new InvalidOperationException("无法生成位图。导航路网数据未就绪");

        var           startPolys     = startingPositions.Select(position => planner.FindNearestMeshPoly(position));
        var           reachablePolys = planner.FindReachableMeshPolys([.. startPolys]);
        HashSet<long> polysInBounds  = [];
        Vector3       min            = new(1024);
        Vector3       max            = new(-1024);

        foreach (var polyRef in reachablePolys)
        {
            navmesh.Mesh.GetTileAndPolyByRefUnsafe(polyRef, out var tile, out var poly);
            var inside = true;

            for (var i = 0; i < poly.vertCount; ++i)
            {
                var vertex = NavmeshBitmap.GetVertex(tile, poly.verts[i]);

                if (!AreInBounds(vertex))
                {
                    inside = false;
                    break;
                }

                min = Vector3.Min(min, vertex);
                max = Vector3.Max(max, vertex);
            }

            if (inside)
                polysInBounds.Add(polyRef);
        }

        var bitmap = new NavmeshBitmap(min, max, pixelSize);
        foreach (var polyRef in polysInBounds)
            bitmap.RasterizePolygon(navmesh.Mesh, polyRef);
        bitmap.Save(filename);
        Log($"已生成位图。文件名: {filename} 中心点: {string.Join(", ", startingPositions)} 范围: {bitmap.MinBounds}-{bitmap.MaxBounds}");
        return (bitmap.MinBounds, bitmap.MaxBounds);

        bool AreInBounds
        (
            Vector3 vert
        ) =>
            mapBounds is not { } aabb ||
            (
                vert.X >= aabb.Min.X &&
                vert.Y >= aabb.Min.Y &&
                vert.Z >= aabb.Min.Z &&
                vert.X <= aabb.Max.X &&
                vert.Y <= aabb.Max.Y &&
                vert.Z <= aabb.Max.Z
            );
    }

    private Task<PostprocessedPath> RunPathQueryAsync
    (
        Func<CancellationTokenSource, RoutePlanner, PostprocessedPath> execute,
        string                                                         startLog,
        string                                                         runLog,
        CancellationToken                                              externalCancel
    )
    {
        var planner = navmeshState.Planner ?? throw new InvalidOperationException("无法发起算路。导航路网数据未就绪");
        Log(startLog);
        Interlocked.Increment(ref activeCount);

        CancellationTokenSource combined;

        lock (cancelLock)
            combined = CancellationTokenSource.CreateLinkedTokenSource(cancelSource.Token, externalCancel);

        var tcs = new TaskCompletionSource<PostprocessedPath>(TaskCreationOptions.RunContinuationsAsynchronously);

        queueTask = queueTask.ContinueWith
        (
            _ =>
            {
                try
                {
                    combined.Token.ThrowIfCancellationRequested();
                    Log(runLog);
                    var result = execute(combined, planner);
                    tcs.TrySetResult(result);
                }
                catch (OperationCanceledException oce)
                {
                    tcs.TrySetCanceled(oce.CancellationToken);
                }
                catch (Exception ex)
                {
                    Log($"算路任务异常: {ex}");
                    tcs.TrySetException(ex);
                }
                finally
                {
                    combined.Dispose();
                    Interlocked.Decrement(ref activeCount);
                }
            },
            TaskScheduler.Default
        );

        return tcs.Task;
    }

    private void Log
    (
        string message
    ) =>
        log.Debug($"[PathfindingCoordinator] [{Environment.CurrentManagedThreadId}] {message}");
}
