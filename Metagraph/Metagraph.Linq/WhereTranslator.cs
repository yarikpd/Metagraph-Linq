using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Metagraph.Linq;

internal static class WhereTranslator<TElement>
{
    private static readonly MethodInfo? AttributeAccessor =
        typeof(TElement).GetMethod("GetAttribute", genericParameterCount: 1,
            bindingAttr: BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding,
            binder: null, types: [typeof(string)], modifiers: null);

    private static readonly MethodInfo StringEquality =
        typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!;

    internal static void Append(LambdaExpression predicate, ref string? elementType, List<FilterClauseDto> filters)
    {
        var parameter = predicate.Parameters[0];
        var conditions = new Stack<Expression>();
        conditions.Push(predicate.Body);
        while (conditions.TryPop(out var condition))
        {
            if (condition is BinaryExpression
                { NodeType: ExpressionType.AndAlso, Method: null, Type: var type } conjunction
                && type == typeof(bool))
            {
                conditions.Push(conjunction.Right);
                conditions.Push(conjunction.Left);
                continue;
            }

            AppendComparison(condition, parameter, ref elementType, filters);
        }
    }

    private static void AppendComparison(
        Expression condition, ParameterExpression parameter, ref string? elementType, List<FilterClauseDto> filters)
    {
        if (condition is not BinaryExpression comparison)
        {
            throw Error($"'{condition.NodeType}' is not a supported comparison.");
        }

        var comparisonOperator = comparison.NodeType;
        if (comparisonOperator is not (ExpressionType.Equal or ExpressionType.GreaterThan
            or ExpressionType.GreaterThanOrEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual))
        {
            throw Error($"'{comparisonOperator}' is not a supported comparison or conjunction.");
        }

        if (comparison.IsLifted || (comparison.Method is not null && comparison.Method != StringEquality))
        {
            throw Error("Nullable comparisons and user-defined comparison operators are not supported.");
        }

        if (comparison.Left.Type == typeof(string) && comparison.Method != StringEquality)
        {
            throw Error("Reference equality is not supported for strings.");
        }

        var valueExpression = comparison.Right;
        var field = ReadField(comparison.Left, parameter);
        if (field is null)
        {
            field = ReadField(comparison.Right, parameter);
            valueExpression = comparison.Left;
            comparisonOperator = Reverse(comparisonOperator);
        }

        if (field is not { } target)
        {
            throw Error("Expected a supported element property or GetAttribute<T>(name).");
        }

        if (comparisonOperator != ExpressionType.Equal && (!target.IsAttribute || target.Type != typeof(long)))
        {
            throw Error($"'{target.Name}': ordering comparisons require an attribute of type long.");
        }

        var value = ReadValue(valueExpression);
        var literal = value switch
        {
            string text when target.Type == typeof(string) => TypedLiteralDto.From(text),
            long number when target.Type == typeof(long) => TypedLiteralDto.From(number),
            bool boolean when target.Type == typeof(bool) => TypedLiteralDto.From(boolean),
            _ => throw Error($"'{target.Name}': expected a non-null string, long or bool matching the field type.")
        };

        if (target.Name == "$type" && elementType is null)
        {
            elementType = (string)literal.Value;
        }
        else
        {
            var code = comparisonOperator switch
            {
                ExpressionType.Equal => "eq",
                ExpressionType.GreaterThan => "gt",
                ExpressionType.GreaterThanOrEqual => "gte",
                ExpressionType.LessThan => "lt",
                ExpressionType.LessThanOrEqual => "lte",
                _ => throw Error($"'{comparisonOperator}' is not a supported comparison.")
            };
            filters.Add(new FilterClauseDto(target.Name, code, literal));
        }
    }

    private static FieldReference? ReadField(Expression expression, ParameterExpression parameter)
    {
        if (expression is MemberExpression { Member: PropertyInfo property } member && member.Expression == parameter
            && property.PropertyType == typeof(string))
        {
            return property.Name switch
            {
                "Id" => new("$id", property.PropertyType, false),
                "Type" => new("$type", property.PropertyType, false),
                "ParentId" => new("$parentId", property.PropertyType, false),
                "Name" => new("Name", property.PropertyType, true),
                _ => null
            };
        }

        if (expression is MethodCallExpression call && call.Object == parameter && call.Method.IsGenericMethod
            && AttributeAccessor is { } accessor
            && call.Method.GetGenericMethodDefinition().GetBaseDefinition()
                .HasSameMetadataDefinitionAs(accessor.GetBaseDefinition())
            && call.Type == call.Method.GetGenericArguments()[0])
        {
            if (call.Arguments[0] is not ConstantExpression { Value: string name })
            {
                throw Error("GetAttribute<T> requires a constant string attribute name.");
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                throw Error("GetAttribute<T> attribute name cannot be empty or whitespace.");
            }

            if (name is "$id" or "$type" or "$parentId")
            {
                throw Error($"'{name}' is reserved for a system field and cannot be queried as an attribute.");
            }

            return new FieldReference(name, call.Type, true);
        }

        return null;
    }

    private static object? ReadValue(Expression expression)
    {
        if (expression is ConstantExpression constant)
        {
            return constant.Value;
        }

        if (expression is MemberExpression { Member: FieldInfo { IsStatic: false } field, Expression: { } receiver }
            && field.DeclaringType?.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) == true
            && ReadValue(receiver) is { } closure && field.DeclaringType.IsInstanceOfType(closure))
        {
            return field.GetValue(closure);
        }

        if (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked,
                Method: null, Type: var type } conversion && type == typeof(long))
        {
            var operand = ReadValue(conversion.Operand);
            if (operand is sbyte or byte or short or ushort or int or uint or char or long
                && operand.GetType() == conversion.Operand.Type)
            {
                return Convert.ToInt64(operand);
            }

            throw Error("Only lossless integral conversions to long are supported.");
        }

        throw Error($"Expected a constant or captured local variable. Found '{expression.NodeType}'.");
    }

    private static ExpressionType Reverse(ExpressionType comparison) => comparison switch
    {
        ExpressionType.GreaterThan => ExpressionType.LessThan,
        ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
        ExpressionType.LessThan => ExpressionType.GreaterThan,
        ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
        _ => comparison
    };

    private static NotSupportedException Error(string reason) => new($"Where: {reason}");

    private readonly record struct FieldReference(string Name, Type Type, bool IsAttribute);
}
