using System.Collections.ObjectModel;

namespace Metagraph.Linq;

/// <summary>A materialized metagraph element with typed access to its attributes.</summary>
public sealed class MetagraphElement
{
    internal MetagraphElement(MetagraphElementDto dto)
    {
        Id = dto.Id;
        Kind = dto.Kind;
        Type = dto.Type;
        Revision = dto.Revision;
        Attributes = new ReadOnlyDictionary<string, TypedLiteralDto>(
            dto.Attributes.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
        Children = Array.AsReadOnly(dto.Children.ToArray());
        Links = Array.AsReadOnly(dto.Links.ToArray());
    }

    public string Id { get; }
    public string Kind { get; }
    public string Type { get; }
    public ulong Revision { get; }
    public IReadOnlyDictionary<string, TypedLiteralDto> Attributes { get; }
    public IReadOnlyList<string> Children { get; }
    public IReadOnlyList<LinkDto> Links { get; }

    /// <summary>Name is the ordinary, case-sensitive attribute named "Name".</summary>
    public string Name => GetAttribute<string>("Name");

    /// <summary>Matches the mock's $parentId field: the first active incoming Contains link.</summary>
    public string? ParentId => Links.FirstOrDefault(link =>
        link.Active && link.Kind == "Contains" && link.ToId == Id)?.FromId;

    /// <summary>
    /// Reads string, int64 (long), and bool literals without coercion.
    /// Missing fields, nulls, and incompatible values fail explicitly.
    /// </summary>
    public T GetAttribute<T>(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (!Attributes.TryGetValue(name, out var literal))
        {
            throw new KeyNotFoundException(
                $"Attribute '{name}' is missing on element '{Id}'; expected '{typeof(T).FullName}'.");
        }

        if (literal is null)
        {
            throw ConversionError<T>(name, null, null);
        }

        var matchesDeclaredType = (literal.DataType, literal.Value) switch
        {
            ("string", string) => true,
            ("int64", long) => true,
            ("bool", bool) => true,
            ("string" or "int64" or "bool", _) => false,
            _ => throw new NotSupportedException(
                $"Attribute '{name}' on element '{Id}' has unsupported data type '{literal.DataType}'; " +
                $"expected '{typeof(T).FullName}'. Supported literal types are string, int64 and bool.")
        };

        if (matchesDeclaredType && literal.Value is T value)
        {
            return value;
        }

        throw ConversionError<T>(name, literal.DataType, literal.Value);
    }

    private InvalidCastException ConversionError<T>(string name, string? dataType, object? value) =>
        new($"Attribute '{name}' on element '{Id}': expected '{typeof(T).FullName}', " +
            $"but received data type '{dataType ?? "null"}' with CLR type '{value?.GetType().FullName ?? "null"}'.");
}
