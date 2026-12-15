using System.Reflection;
using Dalamud.Plugin;
using Microsoft.Extensions.DependencyInjection;
using Navex.Core.Logging;
using Navex.Customization;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Editor.Draft;
using Navex.Editor.View;
using Navex.Game;
using Navex.Integration;
using Navex.Movement;
using Navex.Movement.Drivers;
using Navex.Movement.Execution;
using Navex.Movement.Planning;
using Navex.Navigation;
using Navex.Navigation.Ground;
using Navex.UI;
using Navex.UI.Debug.Collision;
using Navex.UI.Debug.Common;
using Navex.UI.Debug.Layout;
using Navex.UI.Debug.Mesh;
using Navex.UI.Views;
using Navex.UI.Windows;

namespace Navex.Hosting;

internal static class ServiceCollectionExtensions
{
    extension
    (
        IServiceCollection services
    )
    {
        public IServiceCollection AddDalamudServices
        (
            DalamudServiceBridge bridge
        )
        {
            services.AddSingleton(bridge.Log);
            services.AddSingleton(bridge.CommandManager);
            services.AddSingleton(bridge.DataManager);
            services.AddSingleton(bridge.ObjectTable);
            services.AddSingleton(bridge.TargetManager);
            services.AddSingleton(bridge.ClientState);
            services.AddSingleton(bridge.SigScanner);
            services.AddSingleton(bridge.GameInteropProvider);
            services.AddSingleton(bridge.Condition);
            services.AddSingleton(bridge.GameGui);
            services.AddSingleton(bridge.ChatGui);
            services.AddSingleton(bridge.TextureProvider);
            services.AddSingleton(bridge.AddonLifecycle);
            services.AddSingleton(bridge.Framework);
            services.AddSingleton(bridge.DtrBar);
            services.AddSingleton(bridge.PluginInterface);
            services.AddSingleton(bridge.GameConfig);
            return services;
        }

        public IServiceCollection AddNavexServices
        (
            IDalamudPluginInterface pluginInterface
        )
        {
            var assembly        = Assembly.GetExecutingAssembly();
            var version         = assembly.GetName().Version ?? new Version(1, 0, 0, 0);
            var pluginFile      = new FileInfo(pluginInterface.AssemblyLocation.FullName);
            var pluginDirectory = pluginFile.Directory ?? throw new InvalidOperationException("无法定位插件目录");

            services.AddSingleton(new PluginInfo(version, pluginInterface.Manifest.Name));
            services.AddSingleton(new PluginPaths(pluginDirectory, pluginInterface.ConfigDirectory));

            services.AddSingleton<GameWorldState>();
            services.AddSingleton<GameLayoutService>();
            services.AddSingleton<GameControlService>();
            services.AddSingleton<CameraAlignmentHook>();
            services.AddSingleton<MovementInputHook>();

            services.AddSingleton
                (sp => new PluginConfigStore(sp.GetRequiredService<IDalamudPluginInterface>(), sp.GetRequiredService<GameWorldState>().ClientLanguage));
            services.AddSingleton<DalamudNavigationLogger>();
            services.AddSingleton<INavigationLogger>(sp => sp.GetRequiredService<DalamudNavigationLogger>());

            RegisterCustomizations(services, assembly);
            services.AddSingleton<INavmeshCustomizationSource, CustomizationRegistry>();

            services.AddSingleton<ActiveNavmeshState>();
            services.AddSingleton<NavmeshCacheStore>();
            services.AddSingleton<ExternalNavmeshBuildClient>();
            services.AddSingleton<FloodFill>();
            services.AddSingleton<NavmeshUnreachablePruner>();
            services.AddSingleton<PathfindingCoordinator>();
            services.AddSingleton<NavmeshLoadPipeline>();
            services.AddSingleton<PathPlanStore>();

            services.AddSingleton<TraverseDriver>();
            services.AddSingleton<TakeoffDriver>();
            services.AddSingleton<MovementPlanBuilder>();
            services.AddSingleton<MovementUnstuckController>();
            services.AddSingleton<MovementPlanExecutor>();
            services.AddSingleton<AsyncMoveRequest>();
            services.AddSingleton<SceneTransitionPathCleaner>();

            services.AddSingleton<PluginDTR>();
            services.AddSingleton<PluginCommands>();
            services.AddSingleton<PluginIPC>();

            services.AddSingleton<UIFontService>();
            services.AddSingleton<DebugDrawer>();
            services.AddSingleton<SettingsView>();
            services.AddSingleton<WaypointOverlayRenderer>();
            services.AddSingleton<DebugGameCollision>();
            services.AddSingleton<DebugNavmeshManager>();
            services.AddSingleton<DebugLayout>();
            services.AddSingleton<MainWindow>();
            services.AddSingleton<WindowHost>();

            services.AddSingleton<CustomizationPreviewBuilder>();
            services.AddSingleton<WorldEditor>();
            services.AddSingleton<DraftInspector>();
            services.AddSingleton<CustomizationEditorView>();

            services.AddSingleton<IPluginLifecycle>(sp => sp.GetRequiredService<UIFontService>());
            services.AddSingleton<IPluginLifecycle>(sp => sp.GetRequiredService<SceneTransitionPathCleaner>());
            services.AddSingleton<IPluginLifecycle>(sp => sp.GetRequiredService<PluginDTR>());
            services.AddSingleton<IPluginLifecycle>(sp => sp.GetRequiredService<WindowHost>());
            services.AddSingleton<IPluginLifecycle>(sp => sp.GetRequiredService<PluginCommands>());
            services.AddSingleton<IPluginLifecycle>(sp => sp.GetRequiredService<PluginIPC>());
            services.AddSingleton<PluginHost>();

            return services;
        }
    }

    private static void RegisterCustomizations
    (
        IServiceCollection services,
        Assembly           assembly
    )
    {
        var baseType = typeof(NavmeshCustomization);

        foreach (var type in assembly.DefinedTypes)
        {
            if (!type.IsSubclassOf(baseType) ||
                type.IsAbstract              ||
                type.IsDefined(typeof(CustomizationIgnoreAttribute), false))
                continue;

            services.AddSingleton(baseType, type.AsType());
        }
    }
}
