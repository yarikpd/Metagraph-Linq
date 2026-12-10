namespace Metagraph.Linq;

public sealed record StructuredQueryResponse
{
    public required ulong Revision { get; init; }

    /// <summary>The number of matches after filtering and traversal, before pagination.</summary>
    public required int TotalCount { get; init; }

    public IReadOnlyList<MetagraphElementDto> Elements { get; init; } = [];

    /// <summary>Projected CLR values keyed by the requested field names.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows { get; init; } = [];
}

public sealed record MetagraphElementDto(
    string Id,
    string Kind,
    string Type,
    ulong Revision,
    IReadOnlyDictionary<string, TypedLiteralDto> Attributes,
    IReadOnlyList<string> Children,
    IReadOnlyList<LinkDto> Links);

public sealed record LinkDto(string Kind, string FromId, string ToId, bool Active, ulong Revision);
