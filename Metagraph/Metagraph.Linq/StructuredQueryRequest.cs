namespace Metagraph.Linq;

public sealed record StructuredQueryRequest
{
    public string? ElementType { get; init; }
    public IReadOnlyList<FilterClauseDto> Filters { get; init; } = [];
    public IReadOnlyList<TraversalStepDto> Traversals { get; init; } = [];
    public IReadOnlyList<SortClauseDto> OrderBy { get; init; } = [];
    public int Skip { get; init; }

    /// <summary>A null limit returns all remaining matches.</summary>
    public int? Take { get; init; }

    public IReadOnlyList<string> SelectFields { get; init; } = [];
    public ulong? Revision { get; init; }
}

public sealed record FilterClauseDto(string Field, string Operator, TypedLiteralDto Value);

public sealed record TraversalStepDto(
    string Direction,
    string LinkKind,
    string? TargetType = null,
    int MaxDepth = 1);

public sealed record SortClauseDto(string Field, bool Descending = false)
{
    /// <summary>The expected literal type of the sort key, if specified.</summary>
    public string? KeyDataType { get; init; }
}
