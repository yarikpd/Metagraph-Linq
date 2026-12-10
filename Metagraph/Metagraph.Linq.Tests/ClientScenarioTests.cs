using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class ClientScenarioTests
{
    private readonly RecordingQuerySource source = new(new InMemoryMetagraphQuerySource());

    private IQueryable<MetagraphElement> SecondCourseStudents()
    {
        var course = 2L;
        return new MetagraphClient(source).Elements.Where(x => x.Type == "Student")
            .Where(x => x.GetAttribute<long>("Course") == course);
    }

    private static void AssertStudentFilter(StructuredQueryRequest request)
    {
        Assert.Equal("Student", request.ElementType);
        Assert.Equal(new FilterClauseDto("Course", "eq", TypedLiteralDto.From(2L)), Assert.Single(request.Filters));
    }

    [Fact]
    public async Task ProjectedPageMatchesLinqToObjectsAndScalarsRespectPagination()
    {
        var dataset = new InMemoryMetagraphQuerySource().Execute(new StructuredQueryRequest()).Elements;
        var expected = dataset.Where(x => x.Type == "Student" && Equals(x.Attributes["Course"].Value, 2L))
            .Select(x => (x.Id, Name: (string)x.Attributes["Name"].Value))
            .OrderBy(x => x.Name, StringComparer.Ordinal).Skip(1).Take(2).ToArray();

        var sorted = SecondCourseStudents().OrderBy(x => x.Name);
        var page = sorted.Skip(1).Take(2);
        var rows = await page.Select(x => new { x.Id, x.Name }).ToListAsync();
        var actual = rows.Select(x => (x.Id, x.Name)).ToArray();
        Assert.Equal(expected, actual);
        Assert.Equal([("student-boris", "Anna"), ("student-dima", "Dima")], actual);

        var request = Assert.Single(source.Calls).Request;
        AssertStudentFilter(request);
        Assert.Equal(new SortClauseDto("Name") { KeyDataType = "string" }, Assert.Single(request.OrderBy));
        Assert.Equal(1, request.Skip);
        Assert.Equal(2, request.Take);
        Assert.Equal(["$id", "Name"], request.SelectFields);
        Assert.Equal(5, source.LastResponse?.TotalCount);
        Assert.Equal(2, page.Count());
        Assert.Equal(5, source.LastResponse?.TotalCount);
        Assert.False(sorted.Skip(5).Any());
    }

    [Theory]
    [InlineData(0, null, 1, true)]
    [InlineData(1, 3, 1, true)]
    [InlineData(0, 1, 1, true)]
    [InlineData(5, null, 1, false)]
    [InlineData(2, 0, 0, false)]
    public async Task AnyLimitsThePageWithoutChangingPaginationOrProjection(
        int skip, int? take, int expectedTake, bool expectedResult)
    {
        var query = SecondCourseStudents().OrderBy(x => x.Name).Skip(skip);
        if (take is { } limit)
        {
            query = query.Take(limit);
        }

        Assert.Equal(expectedResult, query.Any());
        Assert.Equal(expectedResult, await query.Select(x => x.Id).AnyAsync());

        Assert.Collection(source.Calls,
            call => Assert.Empty(call.Request.SelectFields),
            call => Assert.Equal(["$id"], call.Request.SelectFields));
        Assert.All(source.Calls, call =>
        {
            AssertStudentFilter(call.Request);
            Assert.Equal(skip, call.Request.Skip);
            Assert.Equal(expectedTake, call.Request.Take);
            Assert.Equal("Name", Assert.Single(call.Request.OrderBy).Field);
        });
    }

    [Fact]
    public async Task OutboundAttendsProjectsTheSharedCourseOnce()
    {
        var ids = await SecondCourseStudents().Traverse("Attends", "Course").Select(x => x.Id).ToListAsync();
        Assert.Equal("course-dotnet", Assert.Single(ids));
        var request = Assert.Single(source.Calls).Request;
        AssertStudentFilter(request);
        Assert.Equal(new TraversalStepDto("outbound", "Attends", "Course", 1), Assert.Single(request.Traversals));
        Assert.Equal(["$id"], request.SelectFields);
        Assert.Equal(1, source.LastResponse?.TotalCount);
    }

    [Fact]
    public async Task WhereAfterTakeFailsOnExecutionBeforeCallingSource()
    {
        var dataset = new InMemoryMetagraphQuerySource().Execute(new StructuredQueryRequest()).Elements;
        Assert.Equal("course-dotnet", dataset.First().Id);
        var localStudents = dataset.Take(1).Where(x => x.Type == "Student").ToArray();
        Assert.Empty(localStudents);

        var query = new MetagraphClient(source).Elements.Take(1).Where(x => x.Type == "Student");
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => query.ToListAsync());
        Assert.Contains("Where cannot follow Take", error.Message);
        Assert.Empty(source.Calls);

        var students = await new MetagraphClient(source).Elements
            .Where(x => x.Type == "Student").Take(1).ToListAsync();
        Assert.Equal("student-anna", Assert.Single(students).Id);
    }

    [Fact]
    public async Task PreCanceledQueryDoesNotCallTheSource()
    {
        var elements = new MetagraphClient(source).Elements;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => elements.ToListAsync(cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Empty(source.Calls);
    }
}
