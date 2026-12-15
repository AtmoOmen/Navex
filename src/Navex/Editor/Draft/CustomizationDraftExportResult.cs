namespace Navex.Editor.Draft;

internal sealed record CustomizationDraftExportResult
(
    FileInfo File,
    string   ClassName,
    int      Version,
    string   ContentHash
);
