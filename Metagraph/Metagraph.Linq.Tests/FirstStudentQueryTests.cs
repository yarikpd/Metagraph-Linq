using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class FirstStudentQueryTests
{
    [Fact]
    public async Task WhereStudentTakeTenReadsTheSharedDatasetOnce()
    {
        var source = new RecordingQuerySource(new InMemoryMetagraphQuerySource());
        using var cancellation = new CancellationTokenSource();
        IQueryable<MetagraphElement> elements = new MetagraphClient(source).Elements;
        var query = elements.Where(x => x.Type == "Student").Take(10);

        Assert.Empty(source.Calls);
        var students = await query.ToListAsync(cancellation.Token);

        var call = Assert.Single(source.Calls);
        Assert.Equal("Student", call.Request.ElementType);
        Assert.Equal(10, call.Request.Take);
        Assert.Equal(cancellation.Token, call.Token);
        Assert.Equal(["student-anna", "student-boris", "student-vera", "student-dima",
            "student-elena", "student-oleg"], students.Select(x => x.Id));
        Assert.All(students, x => Assert.Equal("Student", x.Type));

        var anna = students[0];
        Assert.Equal("Anna", anna.GetAttribute<string>("Name"));
        Assert.Equal(2L, anna.GetAttribute<long>("Course"));
        Assert.True(anna.GetAttribute<bool>("IsActive"));
    }

    [Fact]
    public async Task WhereStudentTakeTenReadsOnlyAnnaFromMinimalDataset()
    {
        var seed = new InMemoryMetagraphQuerySource().Execute(new StructuredQueryRequest { Take = 2 });
        Assert.Equal(["course-dotnet", "student-anna"], seed.Elements.Select(x => x.Id));
        var source = new RecordingQuerySource(new MinimalDatasetSource(seed));
        using var cancellation = new CancellationTokenSource();

        var query = new MetagraphClient(source).Elements.Where(x => x.Type == "Student").Take(10);
        Assert.Empty(source.Calls);
        var student = Assert.Single(await query.ToListAsync(cancellation.Token));

        var call = Assert.Single(source.Calls);
        Assert.Equal("Student", call.Request.ElementType);
        Assert.Equal(10, call.Request.Take);
        Assert.Equal(cancellation.Token, call.Token);
        Assert.Equal("student-anna", student.Id);
        Assert.Equal("Student", student.Type);
    }

    private sealed class MinimalDatasetSource(StructuredQueryResponse seed) : IMetagraphQuerySource
    {
        public StructuredQueryResponse Execute(StructuredQueryRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = seed.Elements.Where(x => x.Type == request.ElementType).ToArray();
            return seed with
            {
                TotalCount = matches.Length,
                Elements = matches.Take(request.Take ?? matches.Length).ToArray()
            };
        }
    }
}
