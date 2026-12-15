using System.Text.Json;
using System.Text.Json.Serialization;

namespace Navex.Build.Custom.Editor;

internal static class CustomizationDraftExporter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields            = true,
        WriteIndented            = true,
        IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition   = JsonIgnoreCondition.WhenWritingNull
    };

    public static CustomizationDraftExportResult Export(CustomizationDraft draft, DirectoryInfo outputDirectory)
    {
        var className = $"Z{draft.TerritoryID:D4}TerritoryEditorDraft";
        var source = $$""""
                       using System.Text.Json;
                       using Navex.Build.Custom.Abstractions;
                       using Navex.Build.Custom.Attributes;
                       using Navex.Build.Custom.Editor;

                       namespace Navex.Build.Custom.Implementations.Territory.Generated;

                       [CustomizationTerritory({{draft.TerritoryID}})]
                       internal sealed class {{className}}() : CustomizationDraftCustomization(new NavmeshCustomization(), ReadDraft())
                       {
                           private static CustomizationDraft ReadDraft() =>
                               JsonSerializer.Deserialize<CustomizationDraft>(Source, new JsonSerializerOptions
                               {
                                   IncludeFields = true
                               })!;

                           private const string Source = """
                       {{JsonSerializer.Serialize(draft, Options)}}
                       """;
                       }

                       """";

        outputDirectory.Create();
        var file = new FileInfo(Path.Combine(outputDirectory.FullName, $"{className}.generated.cs"));
        File.WriteAllText(file.FullName, source.ReplaceLineEndings("\n"));
        return new(file, className, draft.ComputeVersion(), draft.ComputeContentHash());
    }
}
