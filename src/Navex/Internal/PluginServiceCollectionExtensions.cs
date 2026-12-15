using Microsoft.Extensions.DependencyInjection;
using Navex.Build;
using Navex.Build.Custom;
using Navex.Build.Custom.Abstractions;
using Navex.Build.Scene;
using Navex.Movement;
using Navex.Movement.Execution;
using Navex.UI.Debug.Collision;
using Navex.UI.Debug.Common;
using Navex.UI.Debug.Layout;
using Navex.UI.Debug.Mesh;
using Navex.UI.Editor;
using Navex.UI.Views;
using Navex.UI.Windows;

namespace Navex.Internal;

public static class PluginServiceCollectionExtensions
{
    public static IServiceCollection AddPluginServices
    (
        this IServiceCollection services
    )
    {
        var pluginFile      = new FileInfo(Service.PluginInterface.AssemblyLocation.FullName);
        var pluginDirectory = pluginFile.Directory ?? throw new InvalidOperationException("无法定位插件目录");
        services.AddSingleton(new PluginPaths(pluginDirectory, Service.PluginInterface.ConfigDirectory));
        services.AddSingleton(Service.PluginInterface.GetPluginConfig() as PluginConfig ?? new());

        services.AddSingleton<SceneKeyMonitor>();
        services.AddSingleton<NavmeshCacheStore>();
        services.AddSingleton<ExternalNavmeshBuildClient>();
        services.AddSingleton<INavmeshCustomizationSource, DefaultNavmeshCustomizationSource>();
        services.AddSingleton<NavmeshManager>();
        services.AddSingleton<PathPlanStore>();
        services.AddSingleton<MovementPlanExecutor>();
        services.AddSingleton<AsyncMoveRequest>();
        services.AddSingleton<SceneTransitionPathCleaner>();
        services.AddSingleton<PluginDTR>();
        services.AddSingleton<DebugDrawer>();
        services.AddSingleton<SettingsView>();
        services.AddSingleton<WaypointOverlayRenderer>();
        services.AddSingleton<DebugGameCollision>();
        services.AddSingleton<DebugNavmeshManager>();
        services.AddSingleton<DebugLayout>();
        services.AddSingleton
        (sp => new CustomizationEditorView
         (
             sp.GetRequiredService<PluginConfig>(),
             sp.GetRequiredService<DebugDrawer>(),
             sp.GetRequiredService<DebugGameCollision>(),
             sp.GetRequiredService<NavmeshManager>(),
             sp.GetRequiredService<PluginPaths>().ConfigDirectory
         )
        );
        services.AddSingleton<MainWindow>();
        services.AddSingleton<PluginWindows>();
        services.AddSingleton<PluginCommands>();
        services.AddSingleton<PluginIPC>();
        services.AddSingleton<PluginRuntime>();

        return services;
    }

    public static void ActivatePluginServices
    (
        this IServiceProvider serviceProvider
    )
    {
        PluginFont.Init();
        serviceProvider.GetRequiredService<PluginRuntime>();
        serviceProvider.GetRequiredService<SceneTransitionPathCleaner>();
        serviceProvider.GetRequiredService<PluginWindows>();
        serviceProvider.GetRequiredService<PluginCommands>();
        serviceProvider.GetRequiredService<PluginIPC>();
    }
}
