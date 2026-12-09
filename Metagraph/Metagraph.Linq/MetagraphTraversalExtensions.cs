using System.Linq.Expressions;
using System.Reflection;

namespace Metagraph.Linq;

public enum TraversalDirection
{
    Outbound,
    Inbound
}

public static class MetagraphTraversalExtensions
{
    private static readonly MethodInfo StepMethod = typeof(MetagraphTraversalExtensions)
        .GetMethod(nameof(TraversalExpression), BindingFlags.Static | BindingFlags.NonPublic)!;

    /// <summary>Returns neighbors linked by the specified relation in one direction.</summary>
    public static IQueryable<T> Neighbors<T>(
        this IQueryable<T> source,
        string linkKind,
        TraversalDirection direction = TraversalDirection.Outbound) =>
        Traverse(source, linkKind, direction: direction);

    /// <summary>Returns immediate children, optionally restricted to an element type.</summary>
    public static IQueryable<T> Children<T>(this IQueryable<T> source, string? targetType = null) =>
        AddTraversal(source, "children", "Contains", targetType);

    /// <summary>Follows one relation step, optionally restricting the result to an element type.</summary>
    public static IQueryable<T> Traverse<T>(
        this IQueryable<T> source,
        string linkKind,
        string? targetType = null,
        TraversalDirection direction = TraversalDirection.Outbound)
    {
        var directionName = direction switch
        {
            TraversalDirection.Outbound => "outbound",
            TraversalDirection.Inbound => "inbound",
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Unknown traversal direction.")
        };

        return AddTraversal(source, directionName, linkKind, targetType);
    }

    private static IQueryable<T> AddTraversal<T>(
        IQueryable<T> source, string direction, string linkKind, string? targetType)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(linkKind);
        if (targetType is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetType);
        }

        var call = Expression.Call(
            StepMethod.MakeGenericMethod(typeof(T)),
            source.Expression,
            Expression.Constant(direction),
            Expression.Constant(linkKind),
            Expression.Constant(targetType, typeof(string)));

        return source.Provider.CreateQuery<T>(call);
    }

    // One expression form for all three public operators. The query provider translates it.
    private static IQueryable<T> TraversalExpression<T>(
        IQueryable<T> source, string direction, string linkKind, string? targetType) =>
        throw new NotSupportedException("Traversal requires the Metagraph LINQ provider.");

    internal static bool IsTraversal(MethodCallExpression call) =>
        call.Method.IsGenericMethod && call.Method.GetGenericMethodDefinition() == StepMethod;

    // The full expression is scanned from the final operation back to the source.
    internal static TraversalStepDto? ReadTraversal(Expression expression)
    {
        TraversalStepDto? step = null;
        var hasWhereAfterTraversal = false;

        while (expression is MethodCallExpression call && call.Arguments.Count > 0 &&
               typeof(IQueryable).IsAssignableFrom(call.Arguments[0].Type))
        {
            var isWhere = call.Method.DeclaringType == typeof(Queryable) &&
                          call.Method.Name == nameof(Queryable.Where);

            if (IsTraversal(call))
            {
                if (step is not null)
                {
                    throw new NotSupportedException("Only one traversal step is supported per query.");
                }

                if (hasWhereAfterTraversal)
                {
                    throw new NotSupportedException("Where after traversal is not supported. Filter the source before traversal.");
                }

                step = new TraversalStepDto(
                    ReadString(call.Arguments[1])!,
                    ReadString(call.Arguments[2])!,
                    ReadString(call.Arguments[3]),
                    MaxDepth: 1);
            }
            else if (step is not null && !isWhere)
            {
                throw new NotSupportedException($"Traversal after {call.Method.Name} is not supported.");
            }
            else if (isWhere && step is null)
            {
                hasWhereAfterTraversal = true;
            }

            expression = call.Arguments[0];
        }

        return step;
    }

    private static string? ReadString(Expression expression) =>
        expression is ConstantExpression { Type: var type, Value: var value } && type == typeof(string)
            ? (string?)value
            : throw new NotSupportedException("Traversal arguments must be string constants.");
}
