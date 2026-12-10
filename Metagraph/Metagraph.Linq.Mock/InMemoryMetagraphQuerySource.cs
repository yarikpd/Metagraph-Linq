using System.Collections.Frozen;

namespace Metagraph.Linq.Mock;

public sealed class InMemoryMetagraphQuerySource : IMetagraphQuerySource
{
    private static readonly IComparer<object?> FieldComparer = Comparer<object?>.Create(
        (left, right) => left is string leftText && right is string rightText
            ? StringComparer.Ordinal.Compare(leftText, rightText)
            : Comparer<object?>.Default.Compare(left, right));

    private readonly IReadOnlyList<MetagraphElementDto> _elements;
    private readonly IReadOnlyDictionary<string, MetagraphElementDto> _elementsById;

    public InMemoryMetagraphQuerySource() : this(SampleMetagraph.Elements)
    {
    }

    private InMemoryMetagraphQuerySource(IReadOnlyList<MetagraphElementDto> elements)
    {
        _elements = elements;
        _elementsById = elements.ToFrozenDictionary(element => element.Id, StringComparer.Ordinal);
    }

    /// <summary>Creates the two-element snapshot used for the first project milestone.</summary>
    public static InMemoryMetagraphQuerySource CreateMinimal() => new(SampleMetagraph.MinimalElements);

    public StructuredQueryResponse Execute(
        StructuredQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRequest(request);

        IEnumerable<MetagraphElementDto> matches = _elements.Where(element =>
            (request.ElementType is null || element.Type == request.ElementType) &&
            request.Filters.All(filter => MatchesFilter(ReadField(element, filter.Field), filter)));

        if (request.Traversals.Count == 1)
        {
            matches = Traverse(matches, request.Traversals[0]);
        }

        var candidates = matches.ToArray();
        IEnumerable<MetagraphElementDto> ordered = candidates;
        if (request.OrderBy.Count == 1)
        {
            var sort = request.OrderBy[0];
            ordered = sort.Descending
                ? candidates.OrderByDescending(element => ReadSortKey(element, sort), FieldComparer)
                : candidates.OrderBy(element => ReadSortKey(element, sort), FieldComparer);
        }

        var page = ordered.Skip(request.Skip);
        if (request.Take is { } limit)
        {
            page = page.Take(limit);
        }

        var response = new StructuredQueryResponse
        {
            Revision = SampleMetagraph.Revision,
            TotalCount = candidates.Length,
            Elements = request.SelectFields.Count == 0 ? page.ToArray() : [],
            Rows = request.SelectFields.Count == 0
                ? []
                : page.Select(element => Project(element, request.SelectFields)).ToArray()
        };
        cancellationToken.ThrowIfCancellationRequested();
        return response;
    }

    private static void ValidateRequest(StructuredQueryRequest request)
    {
        if (request.Revision is { } revision && revision != SampleMetagraph.Revision)
        {
            throw new ArgumentOutOfRangeException(nameof(request.Revision), revision,
                $"The mock only contains revision {SampleMetagraph.Revision}.");
        }

        if (request.OrderBy.Count > 1)
        {
            throw new NotSupportedException("The mock supports sorting by one field.");
        }

        if (request.OrderBy.Count == 1 && request.OrderBy[0].KeyDataType is { } keyType &&
            keyType is not ("string" or "int64" or "bool"))
        {
            throw new NotSupportedException($"Sort key type '{keyType}' is not supported.");
        }

        if (request.Traversals.Count > 1)
        {
            throw new NotSupportedException("The mock supports one traversal step.");
        }

        foreach (var step in request.Traversals)
        {
            if (step.MaxDepth != 1)
            {
                throw new NotSupportedException("The mock supports a traversal depth of one.");
            }

            if (step.Direction is not ("outbound" or "inbound" or "children"))
            {
                throw new NotSupportedException($"Traversal direction '{step.Direction}' is not supported.");
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(step.LinkKind, nameof(step.LinkKind));
            if (step.Direction == "children" && step.LinkKind != SampleMetagraph.Contains)
            {
                throw new NotSupportedException("Child traversal requires a Contains link.");
            }
        }

        foreach (var filter in request.Filters)
        {
            var validLiteral = (filter.Value.DataType, filter.Value.Value) is
                ("string", string) or ("int64", long) or ("bool", bool);
            if (!validLiteral)
            {
                throw new NotSupportedException(
                    $"The filter on '{filter.Field}' has an unsupported literal or a value that does not match '{filter.Value.DataType}'.");
            }

            var validOperator = filter.Operator == "eq" ||
                (filter.Value.Value is long && filter.Operator is ("gt" or "gte" or "lt" or "lte"));
            if (!validOperator)
            {
                throw new NotSupportedException(
                    $"Filter operator '{filter.Operator}' is not supported for '{filter.Value.DataType}'.");
            }
        }
    }

    private static bool MatchesFilter(object? actual, FilterClauseDto filter)
    {
        if (filter.Operator == "eq")
        {
            return Equals(actual, filter.Value.Value);
        }

        return (actual, filter.Value.Value, filter.Operator) switch
        {
            (long left, long right, "gt") => left > right,
            (long left, long right, "gte") => left >= right,
            (long left, long right, "lt") => left < right,
            (long left, long right, "lte") => left <= right,
            _ => false
        };
    }

    private IEnumerable<MetagraphElementDto> Traverse(
        IEnumerable<MetagraphElementDto> origins, TraversalStepDto step)
    {
        var inbound = step.Direction == "inbound";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var origin in origins)
        {
            foreach (var link in origin.Links)
            {
                var originId = inbound ? link.ToId : link.FromId;
                if (!link.Active || link.Kind != step.LinkKind || originId != origin.Id)
                {
                    continue;
                }

                var targetId = inbound ? link.FromId : link.ToId;
                var target = _elementsById[targetId];
                if ((step.TargetType is null || target.Type == step.TargetType) && seen.Add(targetId))
                {
                    yield return target;
                }
            }
        }
    }

    private static IReadOnlyDictionary<string, object?> Project(
        MetagraphElementDto element, IReadOnlyList<string> fields)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            row[field] = ReadField(element, field);
        }

        return row;
    }

    private static object? ReadSortKey(MetagraphElementDto element, SortClauseDto sort)
    {
        var key = ReadField(element, sort.Field);
        if (sort.KeyDataType is null || key is null ||
            (sort.KeyDataType, key) is ("string", string) or ("int64", long) or ("bool", bool))
        {
            return key;
        }

        throw new InvalidCastException(
            $"Sort field '{sort.Field}' on element '{element.Id}': expected '{sort.KeyDataType}', " +
            $"but received CLR type '{key.GetType().FullName}'.");
    }

    private static object? ReadField(MetagraphElementDto element, string field) => field switch
    {
        "$id" => element.Id,
        "$type" => element.Type,
        "$parentId" => element.Links.FirstOrDefault(link =>
            link.Active && link.Kind == SampleMetagraph.Contains && link.ToId == element.Id)?.FromId,
        _ => element.Attributes.GetValueOrDefault(field)?.Value
    };
}
