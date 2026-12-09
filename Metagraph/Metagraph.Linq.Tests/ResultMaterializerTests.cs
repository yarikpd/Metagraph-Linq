using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class ResultMaterializerTests
{
    [Fact]
    public void ReadsTheFirstStudentFromTheActualMock()
    {
        var response = new InMemoryMetagraphQuerySource().Execute(new StructuredQueryRequest
        {
            ElementType = "Student",
            Take = 1
        });

        var student = Assert.Single(ResultMaterializer.MaterializeElements(response));

        Assert.Equal("student-anna", student.Id);
        Assert.Equal("Student", student.Type);
        Assert.Equal("Atom", student.Kind);
        Assert.Equal(response.Revision, student.Revision);
        Assert.Equal("Anna", student.Name);
        Assert.Equal(2L, student.GetAttribute<long>("Course"));
        Assert.True(student.GetAttribute<bool>("IsActive"));
        Assert.Contains(student.Links, link => link.Kind == "Attends" && link.ToId == "course-dotnet");
    }

    [Fact]
    public void UsesTheReturnedPageRatherThanTotalCountAndPreservesOrder()
    {
        var response = new InMemoryMetagraphQuerySource().Execute(new StructuredQueryRequest
        {
            ElementType = "Student",
            Filters = [new("Course", "eq", TypedLiteralDto.From(2L))],
            OrderBy = [new("Name")],
            Skip = 1,
            Take = 2
        });

        var result = ResultMaterializer.MaterializeElements(response);

        Assert.Equal(5, response.TotalCount);
        Assert.Equal(new[] { "student-boris", "student-dima" }, result.Select(element => element.Id));
        Assert.Equal(new[] { "Anna", "Dima" }, result.Select(element => element.Name));
    }

    [Fact]
    public void ReturnsAnEmptyPageEvenWhenTotalCountIsNonzero()
    {
        var response = new StructuredQueryResponse { Revision = 42, TotalCount = 5 };

        Assert.Empty(ResultMaterializer.MaterializeElements(response));
    }

    [Fact]
    public void CopiesAttributesChildrenAndLinksSoLaterDtoMutationCannotChangeTheResult()
    {
        var attributes = new Dictionary<string, TypedLiteralDto>
        {
            ["Name"] = TypedLiteralDto.From("Anna")
        };
        var children = new List<string> { "child-one" };
        var links = new List<LinkDto> { new("Contains", "parent", "student-anna", true, 17) };
        var dto = new MetagraphElementDto("student-anna", "Atom", "Student", 17, attributes, children, links);

        var element = ResultMaterializer.FromDto(dto);
        attributes["Name"] = TypedLiteralDto.From("Changed");
        children.Clear();
        links.Clear();

        Assert.Equal(17UL, element.Revision);
        Assert.Equal("Anna", element.Name);
        Assert.Equal("child-one", Assert.Single(element.Children));
        Assert.Equal("parent", element.ParentId);
        Assert.Single(element.Links);
        Assert.Throws<NotSupportedException>(() =>
            ((IDictionary<string, TypedLiteralDto>)element.Attributes).Add("Other", TypedLiteralDto.From("value")));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)element.Children).Add("other"));
    }

    [Fact]
    public void ParentIdIgnoresInactiveOutgoingAndOtherKindsOfLinks()
    {
        var element = ResultMaterializer.FromDto(Element() with
        {
            Links =
            [
                new("Contains", "inactive", "student-anna", false, 42),
                new("Attends", "course", "student-anna", true, 42),
                new("Contains", "student-anna", "child", true, 42),
                new("Contains", "parent", "student-anna", true, 42)
            ]
        });

        Assert.Equal("parent", element.ParentId);
        Assert.Null(ResultMaterializer.FromDto(Element()).ParentId);
    }

    [Fact]
    public void MissingAttributeReportsItsNameAndExpectedClrType()
    {
        var error = Assert.Throws<KeyNotFoundException>(() =>
            ResultMaterializer.FromDto(Element()).GetAttribute<long>("Course"));

        Assert.Contains("Course", error.Message);
        Assert.Contains("System.Int64", error.Message);
        Assert.Contains("student-anna", error.Message);
    }

    [Fact]
    public void AttributeNamesAreCaseSensitiveEvenIfTheDtoDictionaryIsNot()
    {
        var dto = Element() with
        {
            Attributes = new Dictionary<string, TypedLiteralDto>(StringComparer.OrdinalIgnoreCase)
            {
                ["Course"] = TypedLiteralDto.From(2L)
            }
        };
        var element = ResultMaterializer.FromDto(dto);

        Assert.Equal(2L, element.GetAttribute<long>("Course"));
        Assert.Throws<KeyNotFoundException>(() => element.GetAttribute<long>("course"));
    }

    [Fact]
    public void WrongRequestedTypeIsNotSilentlyConverted()
    {
        var element = ResultMaterializer.FromDto(WithAttribute("Course", TypedLiteralDto.From(2L)));

        var error = Assert.Throws<InvalidCastException>(() => element.GetAttribute<string>("Course"));

        Assert.Contains("Course", error.Message);
        Assert.Contains("System.String", error.Message);
        Assert.Contains("System.Int64", error.Message);
    }

    [Theory]
    [InlineData("string", "2")]
    [InlineData("int64", "2")]
    [InlineData("int64", 2)]
    [InlineData("bool", true)]
    public void LongAccessorRejectsWrongTagsAndWrongRuntimeTypes(string tag, object value)
    {
        var element = ResultMaterializer.FromDto(WithAttribute("Course", new TypedLiteralDto(tag, value)));

        var error = Assert.Throws<InvalidCastException>(() => element.GetAttribute<long>("Course"));

        Assert.Contains("Course", error.Message);
        Assert.Contains("System.Int64", error.Message);
    }

    [Fact]
    public void ADeclaredInt64CannotBeReadAsStringEvenWhenItsPayloadIsString()
    {
        var element = ResultMaterializer.FromDto(WithAttribute("Course", new TypedLiteralDto("int64", "2")));

        Assert.Throws<InvalidCastException>(() => element.GetAttribute<string>("Course"));
    }

    [Fact]
    public void NullDoesNotBecomeTheDefaultValueOfTheRequestedType()
    {
        var element = ResultMaterializer.FromDto(WithAttribute("Course", new TypedLiteralDto("int64", null!)));

        var error = Assert.Throws<InvalidCastException>(() => element.GetAttribute<long>("Course"));

        Assert.Contains("Course", error.Message);
        Assert.Contains("System.Int64", error.Message);
        Assert.Contains("null", error.Message);
    }

    [Fact]
    public void AnUnsupportedLiteralTypeFailsExplicitly()
    {
        var element = ResultMaterializer.FromDto(WithAttribute("Score", new TypedLiteralDto("decimal", 2m)));

        var error = Assert.Throws<NotSupportedException>(() => element.GetAttribute<decimal>("Score"));

        Assert.Contains("Score", error.Message);
        Assert.Contains("System.Decimal", error.Message);
        Assert.Contains("decimal", error.Message);
    }

    [Fact]
    public void ProjectedRowsAreNotMistakenForAnEmptyFullElementResponse()
    {
        var response = new StructuredQueryResponse
        {
            Revision = 42,
            TotalCount = 1,
            Rows = [new Dictionary<string, object?> { ["$id"] = "student-anna" }]
        };

        Assert.Throws<NotSupportedException>(() => ResultMaterializer.MaterializeElements(response));
    }

    [Fact]
    public void RejectsNullInputsAndInvalidAttributeNames()
    {
        Assert.Throws<ArgumentNullException>(() => ResultMaterializer.FromDto(null!));
        Assert.Throws<ArgumentNullException>(() => ResultMaterializer.MaterializeElements(null!));
        var element = ResultMaterializer.FromDto(Element());
        Assert.Throws<ArgumentNullException>(() => element.GetAttribute<long>(null!));
        Assert.Throws<ArgumentException>(() => element.GetAttribute<long>(" "));
    }

    private static MetagraphElementDto Element() =>
        new("student-anna", "Atom", "Student", 42,
            new Dictionary<string, TypedLiteralDto>(), [], []);

    private static MetagraphElementDto WithAttribute(string name, TypedLiteralDto value) =>
        Element() with { Attributes = new Dictionary<string, TypedLiteralDto> { [name] = value } };
}
