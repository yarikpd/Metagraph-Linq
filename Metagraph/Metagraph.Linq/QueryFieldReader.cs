using System.Linq.Expressions;
using System.Reflection;

namespace Metagraph.Linq;

internal static class QueryFieldReader<TElement>
{
    private static readonly MethodInfo? AttributeAccessor =
        typeof(TElement).GetMethod("GetAttribute", genericParameterCount: 1,
            bindingAttr: BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding,
            binder: null, types: [typeof(string)], modifiers: null);

    internal static FieldReference? Read(Expression expression, ParameterExpression parameter, string operation)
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
                throw new NotSupportedException($"{operation}: GetAttribute<T> requires a constant string attribute name.");
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                throw new NotSupportedException($"{operation}: GetAttribute<T> requires a non-blank attribute name.");
            }

            if (name is "$id" or "$type" or "$parentId")
            {
                throw new NotSupportedException($"{operation}: '{name}' is reserved for a system field and cannot be queried as an attribute.");
            }

            return new FieldReference(name, call.Type, true);
        }

        return null;
    }

    internal readonly record struct FieldReference(string Name, Type Type, bool IsAttribute);
}
