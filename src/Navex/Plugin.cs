using System.Reflection;
using Dalamud.Plugin;
using Microsoft.Extensions.DependencyInjection;
using Navex.Hosting;

namespace Navex;

public sealed class Plugin : IDalamudPlugin
{
    private readonly ServiceProvider serviceProvider;

    public Plugin
    (
        IDalamudPluginInterface dalamud
    )
    {
        MarkCurrentThreadAsMainThread(dalamud);

        if (!dalamud.ConfigDirectory.Exists)
            dalamud.ConfigDirectory.Create();

        var dalamudServices = dalamud.Create<DalamudServiceBridge>() ?? throw new InvalidOperationException("无法初始化 Dalamud 服务桥接");
        serviceProvider = new ServiceCollection()
                          .AddDalamudServices(dalamudServices)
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

    public void Dispose() =>
        serviceProvider.Dispose();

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
