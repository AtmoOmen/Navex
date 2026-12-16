using System.Numerics;
using Dalamud.Bindings.ImGui;
using Navex.Core.Data;
using Navex.Core.Plan;
using Navex.Runtime;
using Navex.UI.Debug.Common;
using Navex.UI.Debug.Common.Components;

namespace Navex.UI.Debug.Mesh;

internal sealed class DebugNavmeshManager : IDisposable
{
    private readonly DebugDrawer            dd;
    private readonly NavDataStore           dataStore;
    private readonly NavDataLoader          dataLoader;
    private readonly NavigationService      navigationService;
    private readonly NavigationMoveExecutor moveExecutor;
    private readonly UITree                 tree = new();

    private DebugDetourNavmesh? drawNavmesh;
    private DebugLinks?         debugLinks;
    private Vector3             target;
    private bool                preferFlight;
    private NavigationPath?     previewPath;

    public DebugNavmeshManager
    (
        DebugDrawer            dd,
        NavDataStore           dataStore,
        NavDataLoader          dataLoader,
        NavigationService      navigationService,
        NavigationMoveExecutor moveExecutor
    )
    {
        this.dd                = dd;
        this.dataStore         = dataStore;
        this.dataLoader        = dataLoader;
        this.navigationService = navigationService;
        this.moveExecutor      = moveExecutor;

        this.dataStore.Changed += OnNavDataChanged;
        OnNavDataChanged(this.dataStore.Current);
    }

    public void Dispose()
    {
        dataStore.Changed -= OnNavDataChanged;
        drawNavmesh?.Dispose();
    }

    public void Draw()
    {
        var current = dataStore.Current;
        ImGui.TextUnformatted($"当前场景键: {(string.IsNullOrEmpty(dataStore.CurrentSceneKey) ? "<无>" : dataStore.CurrentSceneKey)}");
        ImGui.TextUnformatted($"地面导航: {(current?.HasGround == true ? "就绪" : "未就绪")} | 飞行导航: {(current?.HasFlight == true ? "就绪" : "未就绪")}");
        ImGui.TextUnformatted($"并发算路数: {navigationService.ActiveQueryCount} | 移动状态: {moveExecutor.GetState()}");

        if (current?.Ground is { } ground)
        {
            ImGui.TextUnformatted
            (
                $"地面自动链接: 跳落 {ground.GeneratedClimbDownLinkCount} | 边缘跳 {ground.GeneratedEdgeJumpLinkCount} | 向上跳 {ground.GeneratedUpwardJumpLinkCount} | 逻辑边 {current.Links.Count}"
            );
        }

        if (current?.Flight is { } flight)
        {
            ImGui.TextUnformatted
            (
                $"飞行稀疏体素: L0={flight.Volume.L0Cells.Length}, L1={flight.Volume.L1Cells.Length}, L2Words={flight.Volume.L2Bits.Length} | 高层图: 节点 {flight.Graph.Nodes.Length}, 门户 {flight.Graph.Portals.Length}, 连通分量 {flight.Graph.ComponentCount}"
            );
        }

        if (ImGui.Button("重载缓存"))
        {
            dataLoader.Reload(true);
        }

        ImGui.SameLine();

        if (ImGui.Button("强制重建"))
        {
            dataLoader.Reload(false);
        }

        ImGui.SameLine();

        if (ImGui.Button("停止移动"))
        {
            moveExecutor.Stop();
        }

        ImGui.Separator();
        ImGui.InputFloat3("测试目标", ref target);
        ImGui.SameLine();

        if (ImGui.Button("设为当前位置"))
        {
            target = dd.WorldState.ReferencePosition;
        }

        ImGui.Checkbox("优先飞行", ref preferFlight);

        if (ImGui.Button("测试算路") &&
            current != null)
        {
            var start = dd.WorldState.ReferencePosition;
            _ = navigationService.PlanHybridAsync(new(start, target, preferFlight)).ContinueWith
            (
                t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        previewPath = t.Result;
                    }
                },
                TaskScheduler.Default
            );
        }

        ImGui.SameLine();

        if (ImGui.Button("移动到目标"))
        {
            moveExecutor.MoveTo(target, preferFlight);
        }

        if (previewPath is { } path)
        {
            ImGui.TextUnformatted($"测试结果: {path.Status}，步骤数: {path.Steps.Count}");
        }

        ImGui.Separator();
        drawNavmesh?.Draw();
        debugLinks?.Draw();
    }

    public void DrawRenderedPaths()
    {
        if (previewPath is not { } path)
        {
            return;
        }

        foreach (var step in path.Steps)
        {
            var color = step.Action switch
            {
                NavigationActionKind.Fly      => 0xFF00FFFFu,
                NavigationActionKind.Jump     => 0xFF3498DBu,
                NavigationActionKind.Drop     => 0xFF2ECC71u,
                NavigationActionKind.Takeoff  => 0xFFF1C40Fu,
                NavigationActionKind.Land     => 0xFFE67E22u,
                NavigationActionKind.Teleport => 0xFFE74C3Cu,
                _                             => 0xFF00FF00u
            };
            dd.DrawWorldLine(step.Start, step.End, color, 2);
            dd.DrawWorldPointFilled(step.End, 3f, color);
        }
    }

    private void OnNavDataChanged
    (
        NavData? data
    )
    {
        drawNavmesh?.Dispose();
        drawNavmesh = data?.Ground is { } ground ?
                          new DebugDetourNavmesh(ground.Mesh, null, [], tree, dd) :
                          null;
        debugLinks = data != null ?
                         new DebugLinks(data.Links, dd) :
                         null;
        previewPath = null;
    }
}
