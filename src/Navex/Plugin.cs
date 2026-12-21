using System.Reflection;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.Expansion;
using Microsoft.Extensions.DependencyInjection;
using Navex.Hosting;

namespace Navex;

public sealed class Plugin : IDalamudPlugin
{
    private readonly ServiceProvider serviceProvider;

    public Plugin
    (
        IDalamudPluginInterface dalamud,
        IPluginLog              log,
        ICommandManager         commandManager,
        IDataManager            dataManager,
        IObjectTable            objectTable,
        ITargetManager          targetManager,
        IClientState            clientState,
        ISigScanner             sigScanner,
        IGameInteropProvider    gameInteropProvider,
        ICondition              condition,
        IGameGui                gameGui,
        IChatGui                chatGui,
        ITextureProvider        textureProvider,
        IAddonLifecycle         addonLifecycle,
        IFramework              framework,
        IDtrBar                 dtrBar,
        IGameConfig             gameConfig
    )
    {
        MarkCurrentThreadAsMainThread(dalamud);

        ExpansionInterop.Init(sigScanner.SearchBase, out _);

        if (!dalamud.ConfigDirectory.Exists)
            dalamud.ConfigDirectory.Create();

        serviceProvider = new ServiceCollection()
                          .AddSingleton(dalamud)
                          .AddSingleton(log)
                          .AddSingleton(commandManager)
                          .AddSingleton(dataManager)
                          .AddSingleton(objectTable)
                          .AddSingleton(targetManager)
                          .AddSingleton(clientState)
                          .AddSingleton(sigScanner)
                          .AddSingleton(gameInteropProvider)
                          .AddSingleton(condition)
                          .AddSingleton(gameGui)
                          .AddSingleton(chatGui)
                          .AddSingleton(textureProvider)
                          .AddSingleton(addonLifecycle)
                          .AddSingleton(framework)
                          .AddSingleton(dtrBar)
                          .AddSingleton(gameConfig)
                          .AddNavexServices(dalamud)
                          .BuildServiceProvider
                          (
                              new ServiceProviderOptions
                              {
                                  ValidateOnBuild = true,
                                  ValidateScopes  = true
                              }
                          );
        serviceProvider.GetRequiredService<PluginHost>().Start();
    }

    public void Dispose()
    {
        serviceProvider.Dispose();
        ExpansionInterop.Uninit();
    }

    private static void MarkCurrentThreadAsMainThread
    (
        IDalamudPluginInterface dalamud
    )
    {
        var threadSafetyType = dalamud.GetType().Assembly.GetType("Dalamud.Utility.ThreadSafety", true);
        var markMainThread   = threadSafetyType?.GetMethod("MarkMainThread", BindingFlags.Static | BindingFlags.NonPublic);
        markMainThread?.Invoke(null, null);
    }
}
