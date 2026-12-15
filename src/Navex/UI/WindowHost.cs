using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Navex.Hosting;
using Navex.UI.Windows;

namespace Navex.UI;

internal sealed class WindowHost
(
    IDalamudPluginInterface pluginInterface,
    PluginConfigStore       configStore,
    UIFontService           fontService,
    MainWindow              mainWindow
)
    : IPluginLifecycle
{
    private readonly WindowSystem windowSystem = new("Navex");

    public bool IsOpen
    {
        get => mainWindow.IsOpen;
        set => mainWindow.IsOpen = value;
    }

    public void Start()
    {
        windowSystem.AddWindow(mainWindow);
        pluginInterface.UiBuilder.Draw         += Draw;
        pluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;
        configStore.Changed                    += OnConfigChanged;
        ApplyUIBuilderVisibilityOptions();
    }

    public void Stop()
    {
        configStore.Changed                    -= OnConfigChanged;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi;
        pluginInterface.UiBuilder.Draw         -= Draw;
        windowSystem.RemoveAllWindows();
    }

    private void OpenConfigUi() =>
        IsOpen = true;

    private void OnConfigChanged
    (
        PluginConfig config
    ) =>
        ApplyUIBuilderVisibilityOptions();

    private void Draw()
    {
        using var font = fontService.UIFont.Push();

        mainWindow.StartFrame();
        windowSystem.Draw();
        mainWindow.EndFrame();
    }

    private void ApplyUIBuilderVisibilityOptions() =>
        pluginInterface.UiBuilder.DisableUserUiHide = configStore.Current.RenderWhenGameUIHidden;
}
