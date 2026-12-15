using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Plugin;
using Navex.Hosting;

namespace Navex.UI;

public sealed class UIFontService
    : IPluginLifecycle, IDisposable
{
    private readonly IFontAtlas  fontAtlas;
    private readonly IFontHandle defaultFont;

    private IFontHandle  uiFont;
    private IFontHandle? customFont;
    private bool         disposed;

    public IFontHandle UIFont => Volatile.Read(ref uiFont);

    public UIFontService
    (
        IDalamudPluginInterface pluginInterface
    )
    {
        fontAtlas   = pluginInterface.UiBuilder.CreateFontAtlas(FontAtlasAutoRebuildMode.Disable);
        defaultFont = fontAtlas.NewGameFontHandle(new(GameFontFamilyAndSize.Axis18));
        uiFont      = defaultFont;
    }

    public void Start() =>
        _ = InitializeFontAsync();

    public void Stop()
    {
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        customFont?.Dispose();
        defaultFont.Dispose();
        fontAtlas.Dispose();
    }

    private async Task InitializeFontAsync()
    {
        var defaultFontRange = BuildDefaultRange();

        var handle = await CreateFontHandleAsync(18f, defaultFontRange);

        if (disposed)
        {
            handle.Dispose();
            return;
        }

        customFont = handle;
        Volatile.Write(ref uiFont, handle);
    }

    private static unsafe ushort[] BuildDefaultRange() =>
        BuildRange
        (
            null,
            ImGui.GetIO().Fonts.GetGlyphRangesDefault(),
            ImGui.GetIO().Fonts.GetGlyphRangesChineseFull(),
            ImGui.GetIO().Fonts.GetGlyphRangesKorean()
        );

    private async Task<IFontHandle> CreateFontHandleAsync
    (
        float    size,
        ushort[] defaultFontRange
    )
    {
        var handle = fontAtlas.NewDelegateFontHandle
        (e =>
            {
                e.OnPreBuild
                (tk =>
                    {
                        var defaultFontPtr = tk.AddDalamudDefaultFont(size, defaultFontRange);

                        var mixedFontPtr0 = tk.AddGameSymbol
                        (
                            new()
                            {
                                SizePx     = size,
                                PixelSnapH = true,
                                MergeFont  = defaultFontPtr
                            }
                        );

                        tk.AddFontAwesomeIconFont
                        (
                            new()
                            {
                                SizePx     = size,
                                PixelSnapH = true,
                                MergeFont  = mixedFontPtr0
                            }
                        );
                    }
                );
            }
        );

        await fontAtlas.BuildFontsAsync();
        return handle;
    }

    private static unsafe ushort[] BuildRange
    (
        ushort[]?        extraRanges,
        params ushort*[] nativeRanges
    )
    {
        var builder = new ImFontGlyphRangesBuilderPtr(ImGuiNative.ImFontGlyphRangesBuilder());

        try
        {
            foreach (var range in nativeRanges)
                builder.AddRanges(range);

            if (extraRanges is { Length: > 0 })
            {
                fixed (ushort* p = extraRanges)
                    builder.AddRanges(p);
            }

            builder.AddText("ΑαΒβΓγΔδΕεΖζΗηΘθΙιΚκΛλΜμΝνΞξΟοΠπΡρΣσΤτΥυΦφΧχΨψΩω");
            builder.AddText("←→↑↓《》■※☀★★☆♥♡ヅツッシ☀☁☂℃℉°♀♂♠♣♦♣♧®©™€$£♯♭♪✓√◎◆◇♦■□〇●△▽▼▲‹›≤≥<«─＼～⅓½¼⅔¾✓✗");
            builder.AddText("ŒœĂăÂâÎîȘșȚț");
            builder.AddChar('⓪');

            Span<ushort> specificRange = [0x2460, 0x24B5, 0];
            fixed (ushort* p = specificRange)
                builder.AddRanges(p);

            return builder.BuildRangesToArray();
        }
        finally
        {
            builder.Destroy();
        }
    }
}
