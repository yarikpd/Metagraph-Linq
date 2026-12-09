using System.Linq.Expressions;
using System.Reflection;

namespace Metagraph.Linq;

public static class MetagraphQueryRoot
{
    public static IQueryable<MetagraphElementDto> Create(IMetagraphQuerySource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var provider = new MetagraphQueryProvider(source);
        return new MetagraphQueryable<MetagraphElementDto>(
            provider,
            expression: null);
    }
}

internal sealed class MetagraphQueryable<T> : IQueryable<T>
{
    private readonly MetagraphQueryProvider _provider;

    internal MetagraphQueryable(
        MetagraphQueryProvider provider,
        Expression? expression)
    {
        _provider = provider;
        Expression = expression ?? Expression.Constant(this);
    }

    public Type ElementType => typeof(T);

    public Expression Expression { get; }

    public IQueryProvider Provider => _provider;

    public IEnumerator<T> GetEnumerator() =>
        _provider.ExecuteSequence<T>(Expression).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        GetEnumerator();
}

internal sealed class MetagraphQueryProvider : IQueryProvider
{
    private static readonly MethodInfo CreateQueryCoreMethod =
        typeof(MetagraphQueryProvider).GetMethod(
            nameof(CreateQueryCore),
            BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly IMetagraphQuerySource _source;
    private readonly QueryTranslator<MetagraphElementDto> _translator = new();

    internal MetagraphQueryProvider(IMetagraphQuerySource source)
    {
        _source = source;
    }

    public IQueryable CreateQuery(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        var queryableType = expression.Type
            .GetInterfaces()
            .Append(expression.Type)
            .FirstOrDefault(type =>
                type.IsGenericType &&
                type.GetGenericTypeDefinition() == typeof(IQueryable<>));

        if (queryableType is null)
        {
            throw new NotSupportedException(
                $"Expression type '{expression.Type}' is not an IQueryable<T>.");
        }

        var elementType = queryableType.GetGenericArguments()[0];

        return (IQueryable)CreateQueryCoreMethod
            .MakeGenericMethod(elementType)
            .Invoke(this, [expression])!;
    }

    public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        if (typeof(TElement) != typeof(MetagraphElementDto))
        {
            throw new NotSupportedException(
                "Projected query results will be enabled when the result materializer is integrated.");
        }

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
        return result is TResult typed
            ? typed
            : throw new InvalidOperationException(
                $"The query returned '{result?.GetType()}', not '{typeof(TResult)}'.");
    }

    internal IEnumerable<TElement> ExecuteSequence<TElement>(Expression expression)
    {
        if (typeof(TElement) != typeof(MetagraphElementDto))
        {
            throw new NotSupportedException(
                "Projected query results will be enabled when the result materializer is integrated.");
        }

        var response = ExecuteResponse(expression);
        return response.Elements.Cast<TElement>().ToArray();
    }

    internal Task<List<T>> ExecuteListAsync<T>(
    Expression expression,
    CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureElementResult<T>();

        var response = ExecuteResponse(expression, cancellationToken);
        return Task.FromResult(response.Elements.Cast<T>().ToList());
    }

    internal Task<int> ExecuteCountAsync<T>(
        Expression expression,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureElementResult<T>();

        var response = ExecuteResponse(expression, cancellationToken);
        return Task.FromResult(response.Elements.Count);
    }

    internal Task<bool> ExecuteAnyAsync<T>(
        Expression expression,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureElementResult<T>();

        var response = ExecuteResponse(expression, cancellationToken);
        return Task.FromResult(response.Elements.Count > 0);
    }

    private static void EnsureElementResult<T>()
    {
        if (typeof(T) != typeof(MetagraphElementDto))
        {
            throw new NotSupportedException(
                "Projected query results will be enabled when the result materializer is integrated.");
        }
    }
    private object ExecuteScalar(Expression expression)
    {
        if (expression is not MethodCallExpression
            {
                Method.DeclaringType: var declaringType,
                Arguments.Count: 1
            } call ||
            declaringType != typeof(Queryable) ||
            call.Method.Name is not (nameof(Queryable.Count) or nameof(Queryable.Any)))
        {
            throw new NotSupportedException(
                $"Terminal operator '{expression}' is not supported yet.");
        }

        // Translate the sequence before Count()/Any(); the terminal call itself is not
        // part of the structured request.
        var response = ExecuteResponse(call.Arguments[0]);

        return call.Method.Name == nameof(Queryable.Count)
            ? response.Elements.Count
            : response.Elements.Count > 0;
    }

    private StructuredQueryResponse ExecuteResponse(
    Expression expression,
    CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var translation = _translator.Translate(expression);
        return _source.Execute(translation.Request, cancellationToken);
    }

    private IQueryable<TElement> CreateQueryCore<TElement>(Expression expression) =>
        CreateQuery<TElement>(expression);
}