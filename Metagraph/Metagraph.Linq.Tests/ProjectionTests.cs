using System.Linq.Expressions;
using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class ProjectionTests
{
    private static IQueryable<MetagraphElement> Root => Array.Empty<MetagraphElement>().AsQueryable();
    private static QueryTranslator<MetagraphElement> Translator => new(SelectTranslator<MetagraphElement>.CreateHandlers());

    [Fact]
    public void ScenarioAUsesRealTranslatorSortingPagingAndMock()
    {
        var course = 2L;
        var query = Root.Where(x => x.Type == "Student")
            .Where(x => x.GetAttribute<long>("Course") == course)
            .OrderBy(x => x.Name).Skip(1).Take(2).Select(x => new { x.Id, x.Name });
        var translation = Translator.Translate(query.Expression);
        Assert.Equal(new[] { "$id", "Name" }, translation.Request.SelectFields);
        var response = new InMemoryMetagraphQuerySource().Execute(translation.Request);
        var result = Read(response, query, translation.Projection!);
        Assert.Equal(5, response.TotalCount);
        Assert.Collection(result,
            x => { Assert.Equal("student-boris", x.Id); Assert.Equal("Anna", x.Name); },
            x => { Assert.Equal("student-dima", x.Id); Assert.Equal("Dima", x.Name); });
    }

    [Fact]
    public void ScenarioBProjectsTargetIdsAfterTheActualTraversalOperator()
    {
        var courses = Root.Where(x => x.Type == "Student" && x.GetAttribute<long>("Course") == 2L)
            .Traverse("Attends", "Course");
        var query = courses.Select(x => x.Id);
        var handlers = SelectTranslator<MetagraphElement>.CreateHandlers().ToDictionary(x => x.Key, x => x.Value);
        handlers[((MethodCallExpression)courses.Expression).Method] = (call, request) => request with
        { Traversals = [MetagraphTraversalExtensions.ReadTraversal(call)!] };
        var translation = new QueryTranslator<MetagraphElement>(handlers).Translate(query.Expression);
        Assert.Equal(new[] { "$id" }, translation.Request.SelectFields);
        Assert.Equal(new TraversalStepDto("outbound", "Attends", "Course", 1), Assert.Single(translation.Request.Traversals));
        var response = new InMemoryMetagraphQuerySource().Execute(translation.Request);
        Assert.Equal("course-dotnet", Assert.Single(ResultMaterializer.Materialize<string>(response, translation.Projection)));
    }

    [Fact]
    public void DirectTypedAttributesKeepLongAndBooleanTypes()
    {
        Expression<Func<MetagraphElement, long>> course = x => x.GetAttribute<long>("Course");
        Expression<Func<MetagraphElement, bool>> active = x => x.GetAttribute<bool>("IsActive");
        Assert.Equal(2L, Assert.Single(ResultMaterializer.Materialize(Response(("Course", 2L)), course)));
        Assert.True(Assert.Single(ResultMaterializer.Materialize(Response(("IsActive", true)), active)));
    }

    [Fact]
    public void AliasesAndRepeatedFieldsUseSourceKeysAndPreserveResultMembers()
    {
        var query = Root.Select(x => new { StudentId = x.Id, Again = x.Id, Label = x.Name });
        var translation = Translator.Translate(query.Expression);
        Assert.Equal(new[] { "$id", "Name" }, translation.Request.SelectFields);
        var result = Assert.Single(Read(Response(("$id", "s"), ("Name", "Anna")), query, translation.Projection!));
        Assert.Equal("s", result.StudentId);
        Assert.Equal("s", result.Again);
        Assert.Equal("Anna", result.Label);
    }

    [Fact]
    public void NullReferenceAndNullableValueAreAllowedButMissingKeysAreDifferent()
    {
        Expression<Func<MetagraphElement, string?>> parent = x => x.ParentId;
        Expression<Func<MetagraphElement, long?>> course = x => x.GetAttribute<long?>("Course");
        Assert.Null(Assert.Single(ResultMaterializer.Materialize(Response(("$parentId", null)), parent)));
        Assert.Null(Assert.Single(ResultMaterializer.Materialize(Response(("Course", null)), course)));
        Assert.Equal(2L, Assert.Single(ResultMaterializer.Materialize(Response(("Course", 2L)), course)));
        var error = Assert.Throws<KeyNotFoundException>(() => ResultMaterializer.Materialize(Response(), parent));
        Assert.Contains("$parentId", error.Message);
        Assert.Contains("System.String", error.Message);
    }

    [Theory]
    [InlineData("2")]
    [InlineData(2)]
    [InlineData(null)]
    public void IncompatibleValuesReportTheFieldAndExpectedType(object? value)
    {
        Expression<Func<MetagraphElement, long>> selector = x => x.GetAttribute<long>("Course");
        var error = Assert.Throws<InvalidCastException>(() => ResultMaterializer.Materialize(Response(("Course", value)), selector));
        Assert.Contains("Course", error.Message);
        Assert.Contains("System.Int64", error.Message);
    }

    [Fact]
    public void MissingAnonymousMemberIsNotReplacedByADefaultValue()
    {
        var query = Root.Select(x => new { x.Id, x.Name });
        var translation = Translator.Translate(query.Expression);
        var error = Assert.Throws<KeyNotFoundException>(() => Read(Response(("$id", "s")), query, translation.Projection!));
        Assert.Contains("Name", error.Message);
        Assert.Contains("System.String", error.Message);
    }

    [Fact]
    public void EmptyProjectionPreservesTheRequestedResultType()
    {
        var query = Root.Select(x => new { x.Id, x.Name });
        var translation = Translator.Translate(query.Expression);
        Assert.Empty(Read(new StructuredQueryResponse { Revision = 42, TotalCount = 5 }, query, translation.Projection!));
    }

    [Fact]
    public void RejectsComputedAndUserDefinedSelectorsBeforeCallingTheSource()
    {
        var badQueries = new Expression[]
        {
            Root.Select(x => x.Name.ToUpper()).Expression,
            Root.Select(x => x.GetAttribute<long>("Course") + 1).Expression,
            Root.Select(x => new NamedResult(x.Id)).Expression,
            Root.Select((x, index) => x.Id).Expression,
            Root.Select(x => x.GetAttribute<decimal>("Price")).Expression,
            Root.Select(x => new { Value = x.Name.Length }).Expression,
            Root.Select(x => "constant").Expression
        };
        foreach (var query in badQueries)
            Assert.Throws<NotSupportedException>(() => Translator.Translate(query));
    }

    [Fact]
    public void RejectsReservedAttributeNamesAndIncorrectOperatorOrder()
    {
        Assert.Throws<NotSupportedException>(() => Translator.Translate(Root.Select(x => x.GetAttribute<string>("$id")).Expression));
        Assert.Throws<NotSupportedException>(() => Translator.Translate(Root.Select(x => x.Id).Where(x => x == "s").Expression));
        Assert.Throws<NotSupportedException>(() => Translator.Translate(Root.Select(x => x.Id).Select(x => x.Length).Expression));
    }

    [Fact]
    public void GenericFullElementPathWorksAndWrongResultTypeFails()
    {
        var response = new InMemoryMetagraphQuerySource().Execute(new StructuredQueryRequest { Take = 1 });
        Assert.Equal("course-dotnet", Assert.Single(ResultMaterializer.Materialize<MetagraphElement>(response)).Id);
        Assert.Throws<NotSupportedException>(() => ResultMaterializer.Materialize<string>(response));
        Expression<Func<MetagraphElement, string>> selector = x => x.Id;
        Assert.Throws<ArgumentException>(() => ResultMaterializer.Materialize<long>(Response(("$id", "s")), selector));
        Assert.Throws<InvalidOperationException>(() => ResultMaterializer.Materialize(response, selector));
    }

    [Fact]
    public void InvalidSelectorIsRejectedEvenForAnEmptyResponse()
    {
        Expression<Func<MetagraphElement, int>> selector = x => x.Name.Length;
        Assert.Throws<NotSupportedException>(() => ResultMaterializer.Materialize(
            new StructuredQueryResponse { Revision = 42, TotalCount = 0 }, selector));
    }

    private static IReadOnlyList<T> Read<T>(StructuredQueryResponse response, IQueryable<T> query, LambdaExpression selector) =>
        ResultMaterializer.Materialize<T>(response, selector);

    private static StructuredQueryResponse Response(params (string Name, object? Value)[] fields) => new()
    {
        Revision = 42,
        TotalCount = 100,
        Rows = [fields.ToDictionary(field => field.Name, field => field.Value)]
    };

    private sealed record NamedResult(string Id);
}
