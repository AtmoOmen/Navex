using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Navex.UI;

internal static class NavexTheme
{
    public static readonly Vector4 WindowBg = new(0.082f, 0.106f, 0.149f, 0.97f);

    public static readonly Vector4 SurfaceBg = new(0.118f, 0.149f, 0.212f, 1.00f);

    public static readonly Vector4 SurfaceElevatedBg = new(0.149f, 0.188f, 0.267f, 1.00f);

    public static readonly Vector4 SidebarBg = new(0.067f, 0.086f, 0.125f, 1.00f);

    public static readonly Vector4 InputBg = new(0.075f, 0.098f, 0.141f, 1.00f);

    public static readonly Vector4 InputHoverBg = new(0.102f, 0.133f, 0.192f, 1.00f);

    public static readonly Vector4 Border = new(0.180f, 0.227f, 0.310f, 0.90f);

    public static readonly Vector4 Divider = new(0.180f, 0.227f, 0.310f, 0.65f);

    public static readonly Vector4 TextPrimary = new(0.929f, 0.945f, 0.969f, 1.00f);

    public static readonly Vector4 TextSecondary = new(0.580f, 0.639f, 0.722f, 1.00f);

    public static readonly Vector4 Accent = new(0.145f, 0.388f, 0.922f, 1.00f);

    public static readonly Vector4 AccentHover = new(0.231f, 0.510f, 0.965f, 1.00f);

    public static readonly Vector4 AccentActive = new(0.114f, 0.306f, 0.847f, 1.00f);

    public static readonly Vector4 AccentSoft = new(0.145f, 0.388f, 0.922f, 0.22f);

    public static readonly Vector4 AccentSoftHover = new(0.231f, 0.510f, 0.965f, 0.30f);

    public static readonly Vector4 Success = new(0.133f, 0.773f, 0.369f, 1.00f);

    public static readonly Vector4 Warning = new(0.961f, 0.620f, 0.043f, 1.00f);

    public static readonly Vector4 Danger = new(0.937f, 0.267f, 0.267f, 1.00f);

    public static readonly Vector4 DangerSoft = new(0.937f, 0.267f, 0.267f, 0.22f);

    public static readonly Vector4 DangerSoftHover = new(0.937f, 0.267f, 0.267f, 0.34f);

    public static ThemeScope PushWindowTheme() =>
        new();

    public static void DrawStatusPill
    (
        string  text,
        Vector4 color
    )
    {
        var scale    = ImGuiHelpers.GlobalScale;
        var textSize = ImGui.CalcTextSize(text);
        var padX     = 8f   * scale;
        var padY     = 3f   * scale;
        var dotR     = 3.5f * scale;
        var gap      = 6f   * scale;
        var width    = (padX * 2f) + (dotR * 2f) + gap + textSize.X;
        var height   = MathF.Max(textSize.Y + (padY * 2f), ImGui.GetFrameHeight() * 0.86f);

        var pos  = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var max  = new Vector2(pos.X + width, pos.Y + height);
        var bg = color with
        {
            W = 0.16f
        };
        var bd = color with
        {
            W = 0.45f
        };

        draw.AddRectFilled(pos, max, ImGui.GetColorU32(bg), height * 0.5f);
        draw.AddRect(pos, max, ImGui.GetColorU32(bd), height       * 0.5f, ImDrawFlags.None, 1f);
        draw.AddCircleFilled(new(pos.X + padX + dotR, pos.Y + (height * 0.5f)), dotR, ImGui.GetColorU32(color));
        draw.AddText(new(pos.X         + padX + (dotR                 * 2f) + gap, pos.Y + ((height - textSize.Y) * 0.5f)), ImGui.GetColorU32(TextPrimary), text);

        ImGui.Dummy(new(width, height));
    }

    public static bool DrawNavButton
    (
        string          id,
        FontAwesomeIcon icon,
        string          label,
        bool            selected,
        float           width = -1f
    )
    {
        var scale  = ImGuiHelpers.GlobalScale;
        var height = 34f * scale;
        var availW = width > 0f ?
                         width :
                         ImGui.GetContentRegionAvail().X;

        var pos     = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new(availW, height));
        var hovered = ImGui.IsItemHovered();
        var draw    = ImGui.GetWindowDrawList();
        var max     = new Vector2(pos.X + availW, pos.Y + height);

        if (selected)
        {
            draw.AddRectFilled(pos, max, ImGui.GetColorU32(AccentSoft), 6f * scale);
            draw.AddRectFilled
            (
                pos with
                {
                    Y = pos.Y + (6f * scale)
                },
                new(pos.X + (3f * scale), max.Y - (6f * scale)),
                ImGui.GetColorU32(AccentHover),
                2f * scale
            );
        }
        else if (hovered)
            draw.AddRectFilled(pos, max, ImGui.GetColorU32(SurfaceElevatedBg), 6f * scale);

        var iconColor = selected ?
                            AccentHover :
                            TextSecondary;
        var textColor = selected ||
                        hovered ?
                            TextPrimary :
                            TextSecondary;

        var iconText = icon.ToIconString();

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconSize = ImGui.CalcTextSize(iconText);
            var iconPos  = new Vector2(pos.X + (12f * scale), pos.Y + ((height - iconSize.Y) * 0.5f));
            draw.AddText(iconPos, ImGui.GetColorU32(iconColor), iconText);
        }

        var textSize     = ImGui.CalcTextSize(label);
        var textPos      = new Vector2(pos.X + (40f * scale), pos.Y + ((height - textSize.Y) * 0.5f));
        var textClipMaxX = max.X - (8f * scale);

        draw.PushClipRect
        (
            pos,
            max with
            {
                X = textClipMaxX
            },
            true
        );
        draw.AddText(textPos, ImGui.GetColorU32(textColor), label);
        draw.PopClipRect();

        if (hovered &&
            textPos.X + textSize.X > textClipMaxX)
            ImGui.SetTooltip(label);

        return clicked;
    }

    public static void DrawCard
    (
        string title,
        Action drawContent
    )
    {
        var scale  = ImGuiHelpers.GlobalScale;
        var padX   = 14f * scale;
        var padY   = 11f * scale;
        var availW = ImGui.GetContentRegionAvail().X;
        var draw   = ImGui.GetWindowDrawList();

        using var id = ImRaii.PushId(title);

        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);

        var localStartX = ImGui.GetCursorPosX();
        var startPos    = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new(startPos.X + padX, startPos.Y + padY));
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(localStartX + MathF.Max(availW - padX, 120f * scale));

        using (ImRaii.PushColor(ImGuiCol.Text, AccentHover))
            ImGui.TextUnformatted(title);

        ImGui.Spacing();
        var sepY = ImGui.GetCursorScreenPos().Y;
        draw.AddLine
        (
            new(startPos.X          + padX, sepY),
            new(startPos.X + availW - padX, sepY),
            ImGui.GetColorU32(Divider),
            1f
        );
        ImGui.Dummy(new(0f, 5f * scale));

        drawContent();

        ImGui.PopTextWrapPos();
        ImGui.EndGroup();

        var rectMax = new Vector2
        (
            startPos.X               + availW,
            ImGui.GetItemRectMax().Y + padY
        );

        draw.ChannelsSetCurrent(0);
        draw.AddRectFilled(startPos, rectMax, ImGui.GetColorU32(SurfaceBg), 8f * scale);
        draw.AddRect(startPos, rectMax, ImGui.GetColorU32(Border), 8f          * scale, ImDrawFlags.None, 1f);
        draw.ChannelsMerge();

        ImGui.SetCursorScreenPos
        (
            startPos with
            {
                Y = rectMax.Y
            }
        );
        ImGui.Dummy(new(0f, 1f * scale));
    }

    public static bool DrawAccentButton
    (
        string  label,
        Vector2 size = default
    )
    {
        using var normal = ImRaii.PushColor(ImGuiCol.Button,        Accent);
        using var hover  = ImRaii.PushColor(ImGuiCol.ButtonHovered, AccentHover);
        using var active = ImRaii.PushColor(ImGuiCol.ButtonActive,  AccentActive);
        return ImGui.Button(label, size);
    }

    public static bool DrawDangerButton
    (
        string  label,
        Vector2 size = default
    )
    {
        using var normal = ImRaii.PushColor(ImGuiCol.Button,        DangerSoft);
        using var hover  = ImRaii.PushColor(ImGuiCol.ButtonHovered, DangerSoftHover);
        using var active = ImRaii.PushColor(ImGuiCol.ButtonActive,  Danger);
        using var border = ImRaii.PushColor
        (
            ImGuiCol.Border,
            Danger with
            {
                W = 0.55f
            }
        );
        return ImGui.Button(label, size);
    }

    public static void DrawHelpText
    (
        string? text
    )
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        using var color = ImRaii.PushColor(ImGuiCol.Text, TextSecondary);
        ImGui.TextWrapped(text);
    }

    public readonly struct ThemeScope : IDisposable
    {
        private readonly int colorCount;
        private readonly int styleCount;

        public ThemeScope()
        {
            var scale = ImGuiHelpers.GlobalScale;

            ImGui.PushStyleColor(ImGuiCol.WindowBg,             WindowBg);
            ImGui.PushStyleColor(ImGuiCol.ChildBg,              Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.PopupBg,              SurfaceElevatedBg);
            ImGui.PushStyleColor(ImGuiCol.Border,               Border);
            ImGui.PushStyleColor(ImGuiCol.Separator,            Divider);
            ImGui.PushStyleColor(ImGuiCol.Text,                 TextPrimary);
            ImGui.PushStyleColor(ImGuiCol.TextDisabled,         TextSecondary);
            ImGui.PushStyleColor(ImGuiCol.TitleBg,              SidebarBg);
            ImGui.PushStyleColor(ImGuiCol.TitleBgActive,        SidebarBg);
            ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed,     SidebarBg);
            ImGui.PushStyleColor(ImGuiCol.FrameBg,              InputBg);
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered,       InputHoverBg);
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive,        SurfaceElevatedBg);
            ImGui.PushStyleColor(ImGuiCol.CheckMark,            AccentHover);
            ImGui.PushStyleColor(ImGuiCol.SliderGrab,           Accent);
            ImGui.PushStyleColor(ImGuiCol.SliderGrabActive,     AccentHover);
            ImGui.PushStyleColor(ImGuiCol.Button,               SurfaceElevatedBg);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered,        AccentSoftHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive,         Accent);
            ImGui.PushStyleColor(ImGuiCol.Header,               AccentSoft);
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered,        AccentSoftHover);
            ImGui.PushStyleColor(ImGuiCol.HeaderActive,         Accent);
            ImGui.PushStyleColor(ImGuiCol.Tab,                  SurfaceBg);
            ImGui.PushStyleColor(ImGuiCol.TabHovered,           AccentSoftHover);
            ImGui.PushStyleColor(ImGuiCol.TabActive,            Accent);
            ImGui.PushStyleColor(ImGuiCol.PlotHistogram,        AccentHover);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarBg,          SidebarBg);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab,        Border);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, TextSecondary);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive,  AccentHover);
            colorCount = 30;

            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,   10f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding,    8f  * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,    6f  * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding,    8f  * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding,     5f  * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.TabRounding,      6f  * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,  1f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,    new Vector2(12f * scale, 10f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,     new Vector2(9f  * scale, 5f  * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,      new Vector2(8f  * scale, 7f  * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize,    10f * scale);
            styleCount = 12;
        }

        public void Dispose()
        {
            if (styleCount > 0)
                ImGui.PopStyleVar(styleCount);

            if (colorCount > 0)
                ImGui.PopStyleColor(colorCount);
        }
    }
}
