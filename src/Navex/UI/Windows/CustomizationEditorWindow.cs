using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Navex.Editor.View;

namespace Navex.UI.Windows;

internal sealed class CustomizationEditorWindow : Window
{
    private readonly CustomizationEditorView editorView;

    private NavexTheme.ThemeScope? activeTheme;

    public CustomizationEditorWindow
    (
        CustomizationEditorView editorView
    )
        : base("Navex 区域自定义编辑器###Navex.CustomizationEditorWindow")
    {
        this.editorView = editorView;
        Size            = new(960f, 640f);
        SizeCondition   = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(680f,           460f),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
        };
    }

    public void Tick() =>
        editorView.Update();

    public override void PreDraw() =>
        activeTheme = NavexTheme.PushWindowTheme();

    public override void PostDraw()
    {
        activeTheme?.Dispose();
        activeTheme = null;
    }

    public override void Draw() =>
        editorView.Draw();
}
