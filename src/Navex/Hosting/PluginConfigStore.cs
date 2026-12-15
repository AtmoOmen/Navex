using Dalamud.Plugin;
using Lumina.Data;

namespace Navex.Hosting;

public sealed class PluginConfigStore
{
    private readonly IDalamudPluginInterface pluginInterface;

    public PluginConfig Current { get; }

    public event Action<PluginConfig>? Changed;

    public PluginConfigStore
    (
        IDalamudPluginInterface pluginInterface,
        Language                defaultLanguage
    )
    {
        this.pluginInterface = pluginInterface;

        if (pluginInterface.GetPluginConfig() is PluginConfig existing)
        {
            Current = existing;
        }
        else
        {
            Current = new()
            {
                UILanguage = defaultLanguage
            };
        }
    }

    public void Save()
    {
        pluginInterface.SavePluginConfig(Current);
        Changed?.Invoke(Current);
    }
}
