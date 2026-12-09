using System.Linq.Expressions;
using System.Reflection;

namespace Metagraph.Linq;

internal sealed record QueryTranslation(StructuredQueryRequest Request, LambdaExpression? Projection);

internal sealed class QueryTranslator<TElement>
{
    private static readonly MethodInfo WhereMethod =
        ((Func<IQueryable<TElement>, Expression<Func<TElement, bool>>, IQueryable<TElement>>)Queryable.Where)
        .Method.GetGenericMethodDefinition();

    private readonly Dictionary<MethodInfo, Func<MethodCallExpression, StructuredQueryRequest, StructuredQueryRequest>>
        _operatorHandlers;

    // Standard Queryable operators have fixed stages. Registered extension methods are traversals.
    internal QueryTranslator(
        IReadOnlyDictionary<MethodInfo, Func<MethodCallExpression, StructuredQueryRequest, StructuredQueryRequest>>?
            operatorHandlers = null)
    {
        _operatorHandlers = operatorHandlers?.ToDictionary(entry => GetDefinition(entry.Key), entry => entry.Value)
            ?? [];
    }

    internal QueryTranslation Translate(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        var calls = new Stack<MethodCallExpression>();
        while (expression is MethodCallExpression { Object: null, Arguments.Count: > 0 } call)
        {
            calls.Push(call);
            expression = call.Arguments[0];
        }

        if (expression is not ConstantExpression { Value: IQueryable<TElement> })
        {
            throw new NotSupportedException(
                $"Query source '{expression.NodeType}' must be a root IQueryable<{typeof(TElement).Name}>.");
        }

        ValidateOrder(calls);

        string? elementType = null;
        var filters = new List<FilterClauseDto>();
        while (calls.TryPeek(out var filterCall) && GetDefinition(filterCall.Method) == WhereMethod)
        {
            calls.Pop();
            WhereTranslator<TElement>.Append(GetLambda(filterCall), ref elementType, filters);
        }

        // Resolve every handler before invoking any of them.
        var boundCalls = calls.Select(call => (Call: call, Translate: ResolveHandler(call))).ToArray();
        var request = new StructuredQueryRequest { ElementType = elementType, Filters = filters.AsReadOnly() };
        LambdaExpression? projection = null;
        foreach (var (call, translate) in boundCalls)
        {
            request = translate(call, request);
            if (GetStage(call) == QueryStage.Select)
            {
                projection = GetLambda(call);
            }
        }

        return new QueryTranslation(request, projection);
    }

    private Func<MethodCallExpression, StructuredQueryRequest, StructuredQueryRequest> ResolveHandler(
        MethodCallExpression call) =>
        _operatorHandlers.TryGetValue(GetDefinition(call.Method), out var translate)
            ? translate
            : throw new NotSupportedException($"{call.Method.Name}: no translation handler is registered.");

    private void ValidateOrder(IEnumerable<MethodCallExpression> calls)
    {
        QueryStage? previousStage = null;
        string? previousOperator = null;
        foreach (var call in calls)
        {
            var stage = GetStage(call);
            if (previousStage is { } previous &&
                (stage < previous || (stage == previous && stage != QueryStage.Where)))
            {
                var reason = stage == previous
                    ? $"Only one {stage} stage is supported."
                    : $"The {stage} stage must precede the {previous} stage.";
                throw new NotSupportedException(
                    $"{call.Method.Name} cannot follow {previousOperator} in a structured query. {reason}");
            }

            previousStage = stage;
            previousOperator = call.Method.Name;
        }
    }

    private QueryStage GetStage(MethodCallExpression call)
    {
        var method = GetDefinition(call.Method);
        if (method == WhereMethod)
        {
            return QueryStage.Where;
        }

        if (method.DeclaringType == typeof(Queryable) && call.Arguments.Count == 2)
        {
            var argument = call.Arguments[1];
            switch (method.Name)
            {
                case nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending)
                    when argument is UnaryExpression
                    { NodeType: ExpressionType.Quote, Operand: LambdaExpression { Parameters.Count: 1 } }:
                    return QueryStage.OrderBy;
                case nameof(Queryable.Select) when argument is UnaryExpression
                    { NodeType: ExpressionType.Quote, Operand: LambdaExpression { Parameters.Count: 1 } }:
                    return QueryStage.Select;
                case nameof(Queryable.Skip) when argument.Type == typeof(int):
                    return QueryStage.Skip;
                case nameof(Queryable.Take) when argument.Type == typeof(int):
                    return QueryStage.Take;
            }
        }
        else if (method.DeclaringType != typeof(Queryable) && _operatorHandlers.ContainsKey(method))
        {
            return QueryStage.Traversal;
        }

        throw new NotSupportedException($"{method.Name}: this query operator or overload is not supported.");
    }

    private static LambdaExpression GetLambda(MethodCallExpression call) =>
        call.Arguments[1] is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression lambda }
            ? lambda
            : throw new NotSupportedException($"{call.Method.Name}: expected a quoted lambda.");

    private static MethodInfo GetDefinition(MethodInfo method) =>
        method.IsGenericMethod ? method.GetGenericMethodDefinition() : method;

    private enum QueryStage
    {
        Where,
        Traversal,
        OrderBy,
        Skip,
        Take,
        Select
    }
}
