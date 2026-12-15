using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Navex.Hosting;

namespace Navex.UI.Views;

internal sealed class SettingsView
(
    PluginConfigStore configStore
)
{
    private const float              CONFIG_VALUE_WIDTH    = 260f;
    private const ImGuiTreeNodeFlags DEFAULT_SECTION_FLAGS = ImGuiTreeNodeFlags.DefaultOpen;

    public void Draw()
    {
        var config        = configStore.Current;
        var text          = new Localization(config.UILanguage);
        var languageIndex = text.LanguageIndex;

        ImGui.SetNextItemWidth(CONFIG_VALUE_WIDTH);

        if (ImGui.Combo($"{text.LanguageLabel}###UILanguage", ref languageIndex, Localization.LanguageNames, Localization.LanguageNames.Length))
        {
            config.UILanguage = Localization.Languages[languageIndex];
            configStore.Save();
            text = new Localization(config.UILanguage);
        }

        ImGui.Spacing();
        DrawSection(text.NavigationAndDisplay, DrawNavigationAndDisplaySection);
        DrawSection(text.MovementAndCamera,    DrawMovementAndCameraSection);
    }

    private void DrawNavigationAndDisplaySection()
    {
        var config = configStore.Current;
        var text   = new Localization(config.UILanguage);

        DrawCheckbox(text.AutoLoadNavmesh, config.AutoLoadNavmesh, value => config.AutoLoadNavmesh = value, text.AutoLoadNavmeshHelp);
        DrawSliderInt(text.CacheRetentionDays, config.CacheRetentionDays, value => config.CacheRetentionDays = value, 0, 90, "%d", text.CacheRetentionDaysHelp);
        DrawCheckbox(text.ShowWaypoints,          config.ShowWaypoints,          value => config.ShowWaypoints = value, text.ShowWaypointsHelp);
        DrawCheckbox(text.RenderWhenGameUIHidden, config.RenderWhenGameUIHidden, value => config.RenderWhenGameUIHidden = value, text.RenderWhenGameUIHiddenHelp);
        DrawCheckbox(text.EnableDTR,              config.EnableDTR,              value => config.EnableDTR = value, text.EnableDTRHelp);
    }

    private void DrawMovementAndCameraSection()
    {
        var config = configStore.Current;
        var text   = new Localization(config.UILanguage);

        DrawCheckbox(text.CancelMoveOnUserInput, config.CancelMoveOnUserInput, value => config.CancelMoveOnUserInput = value, text.CancelMoveOnUserInputHelp);
        DrawSliderFloat(text.PathTolerance, config.PathTolerance, value => config.PathTolerance = value, 0.01f, 1f, "%.2f", text.PathToleranceHelp);

        ImGui.Spacing();
        DrawCheckbox
        (
            text.AlignCameraToMovement,
            config.AlignCameraToMovement,
            value => config.AlignCameraToMovement = value,
            text.AlignCameraToMovementHelp
        );

        if (config.AlignCameraToMovement)
        {
            DrawSliderFloat
            (
                text.AlignCameraHeight,
                config.AlignCameraHeight,
                value => config.AlignCameraHeight = value,
                -75,
                75,
                "%.0f",
                text.AlignCameraHeightHelp
            );
        }

        DrawCheckbox
        (
            text.HandlePlayerStuck,
            config.HandlePlayerStuck,
            value => config.HandlePlayerStuck = value,
            text.HandlePlayerStuckHelp
        );

        ImGui.Spacing();
        using var indent = ImRaii.PushIndent();
        DrawSliderFloat
        (
            text.UnstuckDetectionSeconds,
            config.UnstuckDetectionSeconds,
            value => config.UnstuckDetectionSeconds = value,
            0.5f,
            10f,
            "%.1f",
            text.UnstuckDetectionSecondsHelp
        );
        DrawSliderFloat
        (
            text.UnstuckCooldownSeconds,
            config.UnstuckCooldownSeconds,
            value => config.UnstuckCooldownSeconds = value,
            0.5f,
            10f,
            "%.1f",
            text.UnstuckCooldownSecondsHelp
        );
    }

    private static void DrawSection
    (
        string title,
        Action drawContent
    )
    {
        if (!ImGui.CollapsingHeader(title, DEFAULT_SECTION_FLAGS))
            return;

        using var id = ImRaii.PushId(title);
        ImGui.Spacing();
        using var indent = ImRaii.PushIndent();
        drawContent();
        ImGui.Spacing();
    }

    private void DrawCheckbox
    (
        string       label,
        bool         currentValue,
        Action<bool> setter,
        string?      help = null
    )
    {
        var value = currentValue;

        if (ImGui.Checkbox(label, ref value))
        {
            setter(value);
            configStore.Save();
        }

        DrawHelp(help);
    }

    private void DrawSliderFloat
    (
        string        label,
        float         currentValue,
        Action<float> setter,
        float         min,
        float         max,
        string        format,
        string?       help = null
    )
    {
        var value = currentValue;
        ImGui.SetNextItemWidth(CONFIG_VALUE_WIDTH);

        if (ImGui.SliderFloat(label, ref value, min, max, format))
        {
            setter(value);
            configStore.Save();
        }

        DrawHelp(help);
    }

    private void DrawSliderInt
    (
        string      label,
        int         currentValue,
        Action<int> setter,
        int         min,
        int         max,
        string      format,
        string?     help = null
    )
    {
        var value = currentValue;
        ImGui.SetNextItemWidth(CONFIG_VALUE_WIDTH);

        if (ImGui.SliderInt(label, ref value, min, max, format))
        {
            setter(value);
            configStore.Save();
        }

        DrawHelp(help);
    }

    private static void DrawHelp
    (
        string? help
    )
    {
        if (string.IsNullOrWhiteSpace(help))
            return;

        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled)))
            ImGui.TextWrapped(help);
    }
}
