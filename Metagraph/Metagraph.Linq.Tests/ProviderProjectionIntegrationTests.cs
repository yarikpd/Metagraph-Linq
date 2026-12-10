using System.Linq.Expressions;
using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class ProviderProjectionIntegrationTests
{
    [Fact]
    public async Task ScenarioARunsThroughThePublicRootAndAsyncProvider()
    {
        var source = new ObservedSource();
        var course = 2L;
        var selection = MetagraphQueryRoot.Create(source).Where(x => x.Type == "Student")
            .Where(x => x.GetAttribute<long>("Course") == course).OrderBy(x => x.Name);
        var page = selection.Skip(1).Take(2);
        var query = page.Select(x => new { x.Id, x.Name });
        Assert.Empty(source.Requests);
        var result = await query.ToListAsync();
        var request = Assert.Single(source.Requests);
        Assert.Equal("Student", request.ElementType);
        Assert.Equal(new[] { "$id", "Name" }, request.SelectFields);
        Assert.Equal(1, request.Skip);
        Assert.Equal(2, request.Take);
        Assert.Equal(new SortClauseDto("Name") { KeyDataType = "string" }, Assert.Single(request.OrderBy));
        Assert.Collection(result,
            x => { Assert.Equal("student-boris", x.Id); Assert.Equal("Anna", x.Name); },
            x => { Assert.Equal("student-dima", x.Id); Assert.Equal("Dima", x.Name); });
        Assert.Equal(5, source.LastResponse!.TotalCount);
        Assert.Equal(2, page.Count());
        Assert.Equal(2, query.Count());
        Assert.Equal(2, await query.CountAsync());
        Assert.True(query.Any());
        Assert.True(await query.AnyAsync());
        Assert.False(selection.Skip(5).Select(x => x.Id).Any());
        Assert.False(await selection.Take(0).Select(x => x.Id).AnyAsync());
    }

    [Fact]
    public async Task ScenarioBRunsThroughThePublicRootAndAsyncProvider()
    {
        var source = new ObservedSource();
        var query = MetagraphQueryRoot.Create(source)
            .Where(x => x.Type == "Student" && x.GetAttribute<long>("Course") == 2L)
            .Traverse("Attends", "Course").Select(x => x.Id);
        Assert.Empty(source.Requests);
        Assert.Equal("course-dotnet", Assert.Single(await query.ToListAsync()));
        var request = Assert.Single(source.Requests);
        Assert.Equal(new TraversalStepDto("outbound", "Attends", "Course", 1), Assert.Single(request.Traversals));
        Assert.Equal(new[] { "$id" }, request.SelectFields);
        Assert.Equal(1, query.Count());
    }

    [Fact]
    public async Task ScalarsRejectResponsesWithTheWrongShape()
    {
        var source = new InMemoryMetagraphQuerySource();
        var elements = source.Execute(new StructuredQueryRequest { Take = 1 });
        var rows = source.Execute(new StructuredQueryRequest { Take = 1, SelectFields = ["$id"] });

        var projected = MetagraphQueryRoot.Create(new FixedSource(elements)).Select(x => x.Id);
        Assert.Throws<InvalidOperationException>(() => projected.Count());
        await Assert.ThrowsAsync<InvalidOperationException>(() => projected.AnyAsync());

        var full = MetagraphQueryRoot.Create(new FixedSource(rows));
        Assert.Throws<NotSupportedException>(() => full.Any());
        await Assert.ThrowsAsync<NotSupportedException>(() => full.CountAsync());
    }

    [Theory]
    [InlineData("student-anna", "inbound", "course-graphs")]
    [InlineData("course-dotnet", "children", "topic-linq")]
    [InlineData("student-oleg", "outbound", null)]
    public void OtherTraversalFormsComposeWithProjection(string id, string direction, string? expected)
    {
        var start = MetagraphQueryRoot.Create(new ObservedSource()).Where(x => x.Id == id);
        var targets = direction switch
        {
            "children" => start.Children("Topic"),
            "inbound" => start.Neighbors("Attends", TraversalDirection.Inbound),
            _ => start.Neighbors("Attends")
        };
        var result = targets.Select(x => x.Id).ToArray();
        if (expected is null) Assert.Empty(result);
        else Assert.Equal(expected, Assert.Single(result));
    }

    [Fact]
    public void GenericAndNongenericCreateQuerySupportAnonymousTypes()
    {
        var root = MetagraphQueryRoot.Create(new ObservedSource());
        var projected = root.Take(1).Select(x => new { Label = x.Name });
        var rebuilt = root.Provider.CreateQuery(projected.Expression);
        Assert.Equal(projected.ElementType, rebuilt.ElementType);
        var value = Assert.Single(System.Linq.Enumerable.Cast<object>(rebuilt));
        Assert.Equal(".NET", value.GetType().GetProperty("Label")!.GetValue(value));
    }

    [Fact]
    public void EnumerationRepeatsExecutionAndCapturedValuesAreReadAgain()
    {
        var source = new ObservedSource();
        var id = "student-anna";
        var query = MetagraphQueryRoot.Create(source).Where(x => x.Id == id).Select(x => x.Name);
        Assert.Equal("Anna", Assert.Single(query));
        id = "student-dima";
        Assert.Equal("Dima", Assert.Single(query));
        Assert.Equal(2, source.Requests.Count);
    }

    [Fact]
    public void WrongOrderAndUnsupportedSelectorFailWithoutSourceCalls()
    {
        var source = new ObservedSource();
        var root = MetagraphQueryRoot.Create(source);
        Assert.Throws<NotSupportedException>(() => root.Take(1).Where(x => x.Type == "Student").ToArray());
        Assert.Throws<NotSupportedException>(() => root.Traverse("Attends").Where(x => x.Type == "Course").ToArray());
        Assert.Throws<NotSupportedException>(() => root.Where(x => x.Type == "Unknown").Select(x => x.Name.ToUpper()).ToArray());
        Assert.Throws<NotSupportedException>(() => root.Count(x => x.Type == "Student"));
        Assert.Empty(source.Requests);
    }

    [Fact]
    public async Task PreCancelledProjectionDoesNotCallSource()
    {
        var source = new ObservedSource();
        var query = MetagraphQueryRoot.Create(source).Select(x => x.Id);
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => query.ToListAsync(cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(() => query.CountAsync(cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(() => query.AnyAsync(cancelled));
        Assert.Empty(source.Requests);
    }

    [Fact]
    public async Task CancellationRaisedDuringSourceExecutionIsObserved()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new CancellingSource(cancellation);
        var query = MetagraphQueryRoot.Create(source).Select(x => x.Id);
        await Assert.ThrowsAsync<OperationCanceledException>(() => query.ToListAsync(cancellation.Token));
    }

    [Fact]
    public void FullRootReturnsMaterializedElementsWithTypedAttributes()
    {
        var source = new ObservedSource();
        var student = Assert.Single(MetagraphQueryRoot.Create(source).Where(x => x.Id == "student-anna"));
        Assert.IsType<MetagraphElement>(student);
        Assert.Equal("Anna", student.Name);
        Assert.Equal(2L, student.GetAttribute<long>("Course"));
        Assert.True(student.GetAttribute<bool>("IsActive"));
    }

    private sealed class ObservedSource : IMetagraphQuerySource
    {
        private readonly InMemoryMetagraphQuerySource _inner = new();
        public List<StructuredQueryRequest> Requests { get; } = [];
        public StructuredQueryResponse? LastResponse { get; private set; }
        public StructuredQueryResponse Execute(StructuredQueryRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return LastResponse = _inner.Execute(request, cancellationToken);
        }
    }

    private sealed class CancellingSource(CancellationTokenSource cancellation) : IMetagraphQuerySource
    {
        public StructuredQueryResponse Execute(StructuredQueryRequest request, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            return new StructuredQueryResponse { Revision = 42, TotalCount = 0 };
        }
    }

    private sealed class FixedSource(StructuredQueryResponse response) : IMetagraphQuerySource
    {
        public StructuredQueryResponse Execute(StructuredQueryRequest request, CancellationToken cancellationToken = default) =>
            response;
    }
}
