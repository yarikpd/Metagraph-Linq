using System.Linq.Expressions;

namespace Metagraph.Linq;

/// <summary>Converts full-element responses into public library objects.</summary>
public static class ResultMaterializer
{
    /// <summary>Reads full elements or projected rows using the translator's selector.</summary>
    public static IReadOnlyList<T> Materialize<T>(StructuredQueryResponse response, LambdaExpression? projection = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (projection is null)
        {
            if (!typeof(T).IsAssignableFrom(typeof(MetagraphElement)))
                throw new NotSupportedException($"Materializing '{typeof(T).FullName}' requires a compatible result type or a Select description.");
            return Array.AsReadOnly(MaterializeElements(response).Select(element => (T)(object)element).ToArray());
        }

        if (!typeof(T).IsAssignableFrom(projection.ReturnType))
            throw new ArgumentException($"Select returns '{projection.ReturnType.FullName}', which is not assignable to '{typeof(T).FullName}'.", nameof(projection));
        var shape = ProjectionShape.Create(projection);
        EnsureResponseShape(response, projected: true);
        return Array.AsReadOnly(response.Rows.Select(row => (T)shape.Read(row)!).ToArray());
    }

    public static IReadOnlyList<TResult> Materialize<TElement, TResult>(
        StructuredQueryResponse response, Expression<Func<TElement, TResult>> selector) =>
        Materialize<TResult>(response, (LambdaExpression)selector);

    public static MetagraphElement FromDto(MetagraphElementDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new MetagraphElement(dto);
    }

    /// <summary>
    /// Materializes the returned page in source order. TotalCount is not the page size.
    /// Projected rows require a selector and are handled separately from full elements.
    /// </summary>
    public static IReadOnlyList<MetagraphElement> MaterializeElements(StructuredQueryResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        EnsureResponseShape(response, projected: false);
        return Array.AsReadOnly(response.Elements.Select(FromDto).ToArray());
    }

    internal static int GetPageSize(StructuredQueryResponse response, bool projected)
    {
        EnsureResponseShape(response, projected);
        return projected ? response.Rows.Count : response.Elements.Count;
    }

    private static void EnsureResponseShape(StructuredQueryResponse response, bool projected)
    {
        if (projected && response.Elements.Count != 0)
        {
            throw new InvalidOperationException("Select requires projected rows; the response contains full elements.");
        }

        if (!projected && response.Rows.Count != 0)
        {
            throw new NotSupportedException(
                "A full-element query cannot read projected rows. Use the projection materializer with the Select description.");
        }
    }
}
