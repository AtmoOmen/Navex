using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Navex.Editor.View;
using Navex.Hosting;
using Navex.UI.Debug.Collision;
using Navex.UI.Debug.Common;
using Navex.UI.Debug.Layout;
using Navex.UI.Debug.Mesh;
using Navex.UI.Views;

namespace Navex.UI.Windows;

internal sealed class MainWindow : Window
{
    private readonly DebugDrawer             debugDrawer;
    private readonly SettingsView            settingsView;
    private readonly WaypointOverlayRenderer waypointOverlay;
    private readonly DebugLayout             debugLayout;
    private readonly DebugGameCollision      debugGameColl;
    private readonly DebugNavmeshManager     debugNavmeshManager;
    private readonly CustomizationEditorView customizationEditor;

    public MainWindow
    (
        PluginInfo              pluginInfo,
        DebugDrawer             debugDrawer,
        SettingsView            settingsView,
        WaypointOverlayRenderer waypointOverlay,
        DebugLayout             debugLayout,
        DebugGameCollision      debugGameColl,
        DebugNavmeshManager     debugNavmeshManager,
        CustomizationEditorView customizationEditor
    ) : base($"Navex {pluginInfo.Version}###Navex.MainWindow")
    {
        this.debugDrawer         = debugDrawer;
        this.settingsView        = settingsView;
        this.waypointOverlay     = waypointOverlay;
        this.debugLayout         = debugLayout;
        this.debugGameColl       = debugGameColl;
        this.debugNavmeshManager = debugNavmeshManager;
        this.customizationEditor = customizationEditor;
    }

    public void StartFrame()
    {
        customizationEditor.Update();
        debugDrawer.StartFrame();
    }

    public void EndFrame()
    {
        debugGameColl.DrawVisualizers();
        debugNavmeshManager.DrawRenderedPaths();
        waypointOverlay.Draw();
        debugDrawer.EndFrame();
    }

    public override void Draw()
    {
        using var tabs = ImRaii.TabBar("Tabs");
        if (!tabs)
            return;

        using (var tab = ImRaii.TabItem("配置"))
        {
            if (tab)
                settingsView.Draw();
        }

        using (var tab = ImRaii.TabItem("布局"))
        {
            if (tab)
                debugLayout.Draw();
        }

        using (var tab = ImRaii.TabItem("碰撞"))
        {
            if (tab)
                debugGameColl.Draw();
        }

        using (var tab = ImRaii.TabItem("管理"))
        {
            if (tab)
                debugNavmeshManager.Draw();
        }

        using (var tab = ImRaii.TabItem("自定义编辑器"))
        {
            if (tab)
                customizationEditor.Draw();
        }
    }
}
