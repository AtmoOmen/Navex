namespace Navex.Hosting;

public sealed class PluginInfo
(
    Version version,
    string  name
)
{
    public Version Version { get; } = version;

    public string Name { get; } = name;
}
