using System.Linq.Expressions;
using System.Reflection;

namespace Metagraph.Linq;

public static class MetagraphQueryRoot
{
    public static IQueryable<MetagraphElement> Create(IMetagraphQuerySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new MetagraphQueryable<MetagraphElement>(new MetagraphQueryProvider(source), null);
    }
}

// Queryable.OrderBy requires the provider's query object to implement IOrderedQueryable<T>.
internal sealed class MetagraphQueryable<T> : IOrderedQueryable<T>
{
    private readonly MetagraphQueryProvider _provider;

    internal MetagraphQueryable(MetagraphQueryProvider provider, Expression? expression)
    {
        _provider = provider;
        Expression = expression ?? Expression.Constant(this);
    }

    public Type ElementType => typeof(T);
    public Expression Expression { get; }
    public IQueryProvider Provider => _provider;
    public IEnumerator<T> GetEnumerator() => _provider.ExecuteSequence<T>(Expression).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class MetagraphQueryProvider : IQueryProvider
{
    private static readonly MethodInfo CreateQueryCoreMethod = typeof(MetagraphQueryProvider)
        .GetMethod(nameof(CreateQueryCore), BindingFlags.Instance | BindingFlags.NonPublic)!;
    private readonly IMetagraphQuerySource _source;
    private readonly QueryTranslator<MetagraphElement> _translator = new(CreateHandlers());

    internal MetagraphQueryProvider(IMetagraphQuerySource source) => _source = source;

    private static IReadOnlyDictionary<MethodInfo, Func<MethodCallExpression, StructuredQueryRequest, StructuredQueryRequest>> CreateHandlers()
    {
        var handlers = SelectTranslator<MetagraphElement>.CreateHandlers().ToDictionary(x => x.Key, x => x.Value);
        // Build only the expression marker; no data source or user selector is executed.
        var traversal = (MethodCallExpression)Array.Empty<MetagraphElement>().AsQueryable().Traverse("Attends").Expression;
        handlers[traversal.Method.GetGenericMethodDefinition()] = (call, request) => request with
        { Traversals = [MetagraphTraversalExtensions.ReadTraversal(call)!] };
        return handlers;
    }

    public IQueryable CreateQuery(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var queryableType = expression.Type.GetInterfaces().Append(expression.Type).FirstOrDefault(type =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IQueryable<>));
        if (queryableType is null)
            throw new NotSupportedException($"Expression type '{expression.Type}' is not an IQueryable<T>.");
        return (IQueryable)CreateQueryCoreMethod.MakeGenericMethod(queryableType.GetGenericArguments()[0])
            .Invoke(this, [expression])!;
    }

    public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return new MetagraphQueryable<TElement>(this, expression);
    }

    public object? Execute(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return ExecuteScalar(expression);
    }

    public TResult Execute<TResult>(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var result = ExecuteScalar(expression);
        return result is TResult typed ? typed
            : throw new InvalidOperationException($"The query returned '{result.GetType()}', not '{typeof(TResult)}'.");
    }

    internal IEnumerable<TElement> ExecuteSequence<TElement>(Expression expression)
    {
        var (response, projection) = ExecuteResponse(expression);
        return ResultMaterializer.Materialize<TElement>(response, projection);
    }

    internal Task<List<T>> ExecuteListAsync<T>(Expression expression, CancellationToken cancellationToken)
    {
        var (response, projection) = ExecuteResponse(expression, cancellationToken);
        var result = ResultMaterializer.Materialize<T>(response, projection).ToList();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(result);
    }

    internal Task<int> ExecuteCountAsync<T>(Expression expression, CancellationToken cancellationToken)
    {
        var (response, projection) = ExecuteResponse(expression, cancellationToken);
        return Task.FromResult(ResultMaterializer.GetPageSize(response, projection is not null));
    }

    internal Task<bool> ExecuteAnyAsync(Expression expression, CancellationToken cancellationToken) =>
        Task.FromResult(ExecuteAny(expression, cancellationToken));

    private object ExecuteScalar(Expression expression)
    {
        if (expression is not MethodCallExpression { Method.DeclaringType: var declaringType, Arguments.Count: 1 } call
            || declaringType != typeof(Queryable)
            || call.Method.Name is not (nameof(Queryable.Count) or nameof(Queryable.Any)))
            throw new NotSupportedException($"Terminal operator '{expression}' is not supported yet.");

        if (call.Method.Name == nameof(Queryable.Any))
        {
            return ExecuteAny(call.Arguments[0]);
        }

        var (response, projection) = ExecuteResponse(call.Arguments[0]);
        return ResultMaterializer.GetPageSize(response, projection is not null);
    }

    private bool ExecuteAny(Expression expression, CancellationToken cancellationToken = default)
    {
        var (response, projection) = ExecuteResponse(expression, cancellationToken, atMostOne: true);
        return ResultMaterializer.GetPageSize(response, projection is not null) > 0;
    }

    private (StructuredQueryResponse Response, LambdaExpression? Projection) ExecuteResponse(
        Expression expression, CancellationToken cancellationToken = default, bool atMostOne = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var translation = _translator.Translate(expression);
        var request = translation.Request;
        if (atMostOne && request.Take is (null or > 1))
        {
            request = request with { Take = 1 };
        }

        var response = _source.Execute(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return (response, translation.Projection);
    }

    private IQueryable<TElement> CreateQueryCore<TElement>(Expression expression) => CreateQuery<TElement>(expression);
}
