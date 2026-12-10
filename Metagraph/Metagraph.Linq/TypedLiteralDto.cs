namespace Metagraph.Linq;

public sealed record TypedLiteralDto(string DataType, object Value)
{
    public static TypedLiteralDto From(string value) => new("string", value);

    public static TypedLiteralDto From(long value) => new("int64", value);

    public static TypedLiteralDto From(bool value) => new("bool", value);
}
