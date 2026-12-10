using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Metagraph.Linq;

/// <summary>Registers the supported, non-indexed Queryable.Select operator.</summary>
public static class SelectTranslator<TElement>
{
    public static IReadOnlyDictionary<MethodInfo, Func<MethodCallExpression, StructuredQueryRequest, StructuredQueryRequest>>
        CreateHandlers()
    {
        Expression<Func<IQueryable<TElement>, IQueryable<string>>> sample = source => source.Select(x => "");
        var method = ((MethodCallExpression)sample.Body).Method.GetGenericMethodDefinition();
        return new Dictionary<MethodInfo, Func<MethodCallExpression, StructuredQueryRequest, StructuredQueryRequest>>
        {
            [method] = Apply
        };
    }

    public static StructuredQueryRequest Apply(MethodCallExpression call, StructuredQueryRequest request)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(request);
        var expected = CreateHandlers().Keys.Single();
        if (!call.Method.IsGenericMethod || call.Method.GetGenericMethodDefinition() != expected
            || call.Arguments[1] is not UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression selector })
        {
            throw new NotSupportedException("Select: expected a non-indexed Queryable.Select selector.");
        }

        return request with { SelectFields = ProjectionShape.Create(selector).Fields };
    }
}

internal sealed class ProjectionShape
{
    private readonly (string Name, Type Type)[] _columns;
    private readonly ConstructorInfo? _constructor;

    private ProjectionShape((string Name, Type Type)[] columns, ConstructorInfo? constructor)
    {
        _columns = columns;
        _constructor = constructor;
        Fields = Array.AsReadOnly(columns.Select(column => column.Name).Distinct(StringComparer.Ordinal).ToArray());
    }

    internal IReadOnlyList<string> Fields { get; }

    internal static ProjectionShape Create(LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (selector.Parameters.Count != 1)
            throw new NotSupportedException("Select: indexed selectors are not supported.");

        var readMethod = typeof(ProjectionShape).GetMethod(nameof(ReadColumn), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(selector.Parameters[0].Type);
        (string Name, Type Type) Read(Expression expression)
        {
            try { return ((string Name, Type Type))readMethod.Invoke(null, [expression, selector.Parameters[0]])!; }
            catch (TargetInvocationException error) when (error.InnerException is NotSupportedException inner)
            { throw new NotSupportedException(inner.Message, inner); }
        }

        if (selector.Body is NewExpression creation)
        {
            if (!creation.Type.IsDefined(typeof(CompilerGeneratedAttribute), false)
                || !creation.Type.Name.Contains("AnonymousType", StringComparison.Ordinal)
                || !creation.Type.IsSealed || creation.Constructor is null || creation.Arguments.Count == 0)
                throw new NotSupportedException("Select: only a direct field or an anonymous object of fields is supported.");

            return new ProjectionShape(creation.Arguments.Select(Read).ToArray(), creation.Constructor);
        }

        return new ProjectionShape([Read(selector.Body)], null);
    }

    private static (string Name, Type Type) ReadColumn<TElement>(Expression expression, ParameterExpression parameter)
    {
        var field = QueryFieldReader<TElement>.Read(expression, parameter, "Select")
            ?? throw new NotSupportedException("Select: expected a direct field or GetAttribute<T>(constantName).");
        var type = Nullable.GetUnderlyingType(field.Type) ?? field.Type;
        if (type != typeof(string) && type != typeof(long) && type != typeof(bool))
            throw new NotSupportedException($"Select: field '{field.Name}' has unsupported CLR type '{field.Type.FullName}'.");
        return (field.Name, field.Type);
    }

    internal object? Read(IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var values = new object?[_columns.Length];
        for (var index = 0; index < _columns.Length; index++)
        {
            var (name, type) = _columns[index];
            if (!row.TryGetValue(name, out var value))
                throw new KeyNotFoundException($"Projection field '{name}' is missing; expected '{type.FullName}'.");

            if (value is null ? type.IsValueType && Nullable.GetUnderlyingType(type) is null
                : !(Nullable.GetUnderlyingType(type) ?? type).IsInstanceOfType(value))
                throw new InvalidCastException($"Projection field '{name}': expected '{type.FullName}', " +
                    $"but received '{value?.GetType().FullName ?? "null"}'.");
            values[index] = value;
        }

        return _constructor is null ? values[0] : _constructor.Invoke(values);
    }
}
