using Metagraph.Linq;

namespace Metagraph.Linq.Tests;

public sealed class MetagraphQueryProviderTests
{
    [Fact]
    public void QueryIsDeferredAndEachEnumerationExecutesItAgain()
    {
        var source = new CountingSource([CreateElement("student-anna", "Student")]);
        var query = MetagraphQueryRoot.Create(source)
            .Where(element => element.Type == "Student");

        Assert.Equal(0, source.CallCount);

        var first = query.ToArray();

        Assert.Equal(1, source.CallCount);
        Assert.Equal("student-anna", Assert.Single(first).Id);
        Assert.Equal("Student", source.Requests[0].ElementType);

        _ = query.ToArray();

        Assert.Equal(2, source.CallCount);
    }

    [Fact]
    public void CountUsesReturnedElementsRatherThanTotalCount()
    {
        var source = new CountingSource(
            [CreateElement("student-anna", "Student"), CreateElement("student-boris", "Student")],
            totalCount: 5);
        var query = MetagraphQueryRoot.Create(source)
            .Where(element => element.Type == "Student");

        var count = query.Count();

        Assert.Equal(2, count);
        Assert.Equal(1, source.CallCount);
        Assert.Equal(5, source.LastResponse!.TotalCount);
    }

    [Fact]
    public void AnyReturnsFalseForAnEmptyResult()
    {
        var source = new CountingSource([]);
        var query = MetagraphQueryRoot.Create(source)
            .Where(element => element.Type == "Student");

        Assert.False(query.Any());
        Assert.Equal(1, source.CallCount);
    }

    [Fact]
    public void IndependentQueriesKeepTheirOwnExpressions()
    {
        var source = new CountingSource([]);
        var root = MetagraphQueryRoot.Create(source);

        var students = root.Where(element => element.Type == "Student");
        var courses = root.Where(element => element.Type == "Course");

        _ = students.ToArray();
        _ = courses.ToArray();

        Assert.Equal(2, source.Requests.Count);
        Assert.Equal("Student", source.Requests[0].ElementType);
        Assert.Equal("Course", source.Requests[1].ElementType);
    }

    [Fact]
    public async Task CompatibleObjectQueriesMaterializeSynchronouslyAndAsynchronously()
    {
        var elementSource = new CountingSource([CreateElement("student-anna", "Student")]);
        IQueryable<object> elements = MetagraphQueryRoot.Create(elementSource).Take(1);

        var syncElements = elements.ToList();
        Assert.IsType<MetagraphElement>(Assert.Single(syncElements));
        Assert.Equal(1, elementSource.CallCount);

        var asyncElements = await elements.ToListAsync();
        Assert.IsType<MetagraphElement>(Assert.Single(asyncElements));
        Assert.Equal(2, elementSource.CallCount);

        // Select responses contain rows, unlike the full-element response above.
        var projectionSource = new CountingSource([], totalCount: 1,
            rows: [new Dictionary<string, object?> { ["$id"] = "student-anna" }]);
        IQueryable<object> ids = MetagraphQueryRoot.Create(projectionSource).Take(1).Select(element => element.Id);

        Assert.Equal("student-anna", Assert.Single(ids.ToList()));
        Assert.Equal(1, projectionSource.CallCount);

        Assert.Equal("student-anna", Assert.Single(await ids.ToListAsync()));
        Assert.Equal(2, projectionSource.CallCount);
    }

    private static MetagraphElementDto CreateElement(string id, string type) =>
        new(
            id,
            "Atom",
            type,
            Revision: 42,
            Attributes: new Dictionary<string, TypedLiteralDto>(),
            Children: [],
            Links: []);

    private sealed class CountingSource(
        IReadOnlyList<MetagraphElementDto> elements,
        int totalCount = 0,
        IReadOnlyList<IReadOnlyDictionary<string, object?>>? rows = null) : IMetagraphQuerySource
    {
        public int CallCount { get; private set; }

        public List<StructuredQueryRequest> Requests { get; } = [];

        public StructuredQueryResponse? LastResponse { get; private set; }

        public StructuredQueryResponse Execute(
            StructuredQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            CallCount++;
            Requests.Add(request);

            LastResponse = new StructuredQueryResponse
            {
                Revision = 42,
                TotalCount = totalCount == 0 ? elements.Count : totalCount,
                Elements = elements,
                Rows = rows ?? []
            };

            return LastResponse;
        }
    }

    [Fact]
    public async Task ToListAsyncReturnsTheProjectedElements()
    {
        var source = new CountingSource(
            [CreateElement("student-anna", "Student")]);

        var result = await MetagraphQueryRoot.Create(source)
            .Where(element => element.Type == "Student")
            .ToListAsync();

        Assert.Equal("student-anna", Assert.Single(result).Id);
        Assert.Equal(1, source.CallCount);
    }

    [Fact]
    public async Task CountAsyncAndAnyAsyncUseTheResponse()
    {
        var source = new CountingSource(
            [CreateElement("student-anna", "Student"),
         CreateElement("student-boris", "Student")],
            totalCount: 5);

        var query = MetagraphQueryRoot.Create(source)
            .Where(element => element.Type == "Student");

        Assert.Equal(2, await query.CountAsync());
        Assert.True(await query.AnyAsync());
        Assert.Equal(2, source.CallCount);
    }

    [Fact]
    public async Task ToListAsyncHonorsCancellation()
    {
        var source = new CountingSource([]);
        var cancelled = new CancellationToken(true);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => MetagraphQueryRoot.Create(source)
                .Where(element => element.Type == "Student")
                .ToListAsync(cancelled));

        Assert.Equal(0, source.CallCount);
    }
}
