using System.Collections;
using System.Linq.Expressions;
using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class MetagraphTraversalTests
{
    private readonly InMemoryMetagraphQuerySource _source = new();
    private readonly ExpressionQuery<MetagraphElementDto> _query = new();

    [Theory]
    [InlineData("student-anna", TraversalDirection.Outbound, "outbound", "course-dotnet")]
    [InlineData("student-anna", TraversalDirection.Inbound, "inbound", "course-graphs")]
    [InlineData("student-oleg", TraversalDirection.Outbound, "outbound", null)]
    public void NeighborsTranslatesDirectionAndReturnsTheMatchingTargets(
        string sourceId, TraversalDirection direction, string expectedDirection, string? expectedId)
    {
        var query = _query.Where(element => element.Id == sourceId).Neighbors("Attends", direction);

        var step = MetagraphTraversalExtensions.ReadTraversal(query.Expression);
        Assert.Equal(new TraversalStepDto(expectedDirection, "Attends", null, 1), step);
        var result = _source.Execute(new StructuredQueryRequest
        {
            Filters = [new("$id", "eq", TypedLiteralDto.From(sourceId))],
            Traversals = [step!]
        });

        if (expectedId is null)
        {
            Assert.Empty(result.Elements);
            Assert.Equal(0, result.TotalCount);
        }
        else
        {
            Assert.Equal(expectedId, Assert.Single(result.Elements).Id);
        }
    }

    [Fact]
    public void ChildrenTranslatesContainmentAndRestrictsTheTargetType()
    {
        var query = _query.Where(element => element.Id == "course-dotnet").Children("Topic");

        var step = MetagraphTraversalExtensions.ReadTraversal(query.Expression);
        Assert.Equal(new TraversalStepDto("children", "Contains", "Topic", 1), step);
        var result = _source.Execute(new StructuredQueryRequest
        {
            Filters = [new("$id", "eq", TypedLiteralDto.From("course-dotnet"))],
            Traversals = [step!]
        });

        Assert.Equal("topic-linq", Assert.Single(result.Elements).Id);
    }

    [Theory]
    [InlineData("Course", "course-dotnet")]
    [InlineData("Topic", null)]
    public void TraverseComposesWithSourceFiltersAndTargetProjection(
        string targetType, string? expectedId)
    {
        var query = _query
            .Where(element => element.Type == "Student")
            .Where(element => (long)element.Attributes["Course"].Value! == 2L)
            .Traverse("Attends", targetType)
            .Select(element => element.Id);

        var step = MetagraphTraversalExtensions.ReadTraversal(query.Expression);
        Assert.Equal(new TraversalStepDto("outbound", "Attends", targetType, 1), step);

        // Only the traversal step is translated here. The other fields are the scenario's
        // expected request, supplied by the common translator once integrated.
        var result = _source.Execute(new StructuredQueryRequest
        {
            ElementType = "Student",
            Filters = [new("Course", "eq", TypedLiteralDto.From(2L))],
            Traversals = [step!],
            SelectFields = ["$id"]
        });

        Assert.Empty(result.Elements);
        if (expectedId is null)
        {
            Assert.Empty(result.Rows);
            Assert.Equal(0, result.TotalCount);
        }
        else
        {
            Assert.Equal(expectedId, Assert.Single(result.Rows)["$id"]);
            Assert.Equal(1, result.TotalCount);
        }
    }

    [Fact]
    public void RejectsFilteringAfterTraversal()
    {
        var query = _query.Traverse("Attends").Where(element => element.Type == "Course");

        var error = Assert.Throws<NotSupportedException>(() =>
            MetagraphTraversalExtensions.ReadTraversal(query.Expression));

        Assert.Contains("Where after traversal", error.Message);
    }

    [Fact]
    public void RejectsTraversalAfterPagination()
    {
        var query = _query.Take(1).Children();

        var error = Assert.Throws<NotSupportedException>(() =>
            MetagraphTraversalExtensions.ReadTraversal(query.Expression));

        Assert.Contains("Traversal after Take", error.Message);
    }

    [Fact]
    public void RejectsRepeatedTraversal()
    {
        var query = _query.Traverse("Attends").Children();

        var error = Assert.Throws<NotSupportedException>(() =>
            MetagraphTraversalExtensions.ReadTraversal(query.Expression));

        Assert.Contains("one traversal step", error.Message);
    }

    [Fact]
    public void ValidatesTraversalArguments()
    {
        Assert.Throws<ArgumentNullException>(() => _query.Neighbors(null!));
        Assert.Throws<ArgumentException>(() => _query.Neighbors(" "));
        Assert.Throws<ArgumentException>(() => _query.Children(" "));
        Assert.Throws<ArgumentOutOfRangeException>(() => _query.Neighbors("Attends", (TraversalDirection)99));
    }

    [Fact]
    public void SkipsQueriesWithoutTraversal()
    {
        var query = _query.Where(element => element.Type == "Student").Select(element => element.Id);

        Assert.Null(MetagraphTraversalExtensions.ReadTraversal(query.Expression));
    }

    private sealed class ExpressionQuery<T> : IQueryable<T>
    {
        public ExpressionQuery() => Expression = Expression.Constant(this);

        public ExpressionQuery(Expression expression) => Expression = expression;

        public Type ElementType => typeof(T);
        public Expression Expression { get; }
        public IQueryProvider Provider { get; } = new ExpressionProvider();

        public IEnumerator<T> GetEnumerator() => throw new InvalidOperationException("The query was evaluated.");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ExpressionProvider : IQueryProvider
    {
        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new ExpressionQuery<TElement>(expression);

        public IQueryable CreateQuery(Expression expression) => throw new NotSupportedException();
        public TResult Execute<TResult>(Expression expression) => throw new InvalidOperationException("The query was evaluated.");
        public object? Execute(Expression expression) => throw new InvalidOperationException("The query was evaluated.");
    }
}
