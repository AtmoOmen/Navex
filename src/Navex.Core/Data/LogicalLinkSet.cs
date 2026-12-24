using System.Collections.Immutable;

namespace Navex.Core.Data;

public sealed class LogicalLinkSet
{
    public static LogicalLinkSet Empty { get; } = new([]);

    public ImmutableArray<LogicalLink> Links { get; }

    public int Count =>
        Links.Length;

    public LogicalLinkSet
    (
        IEnumerable<LogicalLink> links
    ) =>
        Links = [.. links];

    public LogicalLinkSet AddRange
    (
        IEnumerable<LogicalLink> additionalLinks
    ) =>
        new(Links.AddRange(additionalLinks));

    public LogicalLinkSet Filter
    (
        Func<LogicalLink, bool> predicate
    ) =>
        new(Links.Where(predicate));
}
