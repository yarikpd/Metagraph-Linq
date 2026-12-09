using System.Linq;

namespace Metagraph.Linq;

public static class MetagraphQueryableAsyncExtensions
{
    public static Task<List<T>> ToListAsync<T>(
        this IQueryable<T> source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Provider is MetagraphQueryProvider provider)
            return provider.ExecuteListAsync<T>(source.Expression, cancellationToken);

        throw new NotSupportedException("The query provider does not support asynchronous execution.");
    }

    public static Task<int> CountAsync<T>(
        this IQueryable<T> source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Provider is MetagraphQueryProvider provider)
            return provider.ExecuteCountAsync<T>(source.Expression, cancellationToken);

        throw new NotSupportedException("The query provider does not support asynchronous execution.");
    }

    public static Task<bool> AnyAsync<T>(
        this IQueryable<T> source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Provider is MetagraphQueryProvider provider)
            return provider.ExecuteAnyAsync<T>(source.Expression, cancellationToken);

        throw new NotSupportedException("The query provider does not support asynchronous execution.");
    }
}