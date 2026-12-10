using System.Linq.Expressions;
using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class ReviewRegressionTests
{
    [Theory]
    [InlineData("", "Where")]
    [InlineData(" ", "Where")]
    [InlineData("\t\r\n", "Where")]
    [InlineData(null, "Where")]
    [InlineData("", "OrderBy")]
    [InlineData(" ", "OrderBy")]
    [InlineData("\t\r\n", "OrderBy")]
    [InlineData(null, "OrderBy")]
    [InlineData("", "Select")]
    [InlineData(" ", "Select")]
    [InlineData("\t\r\n", "Select")]
    [InlineData(null, "Select")]
    public void InvalidAttributeNamesAreRejectedBeforeCallingTheSource(string? name, string operation)
    {
        var source = new ObservedSource();
        var root = MetagraphQueryRoot.Create(source);
        var accessor = Attribute<long>(name);
        IQueryable query = operation switch
        {
            "Where" => root.Where(Expression.Lambda<Func<MetagraphElement, bool>>(
                Expression.Equal(accessor.Body, Expression.Constant(2L)), accessor.Parameters)),
            "OrderBy" => root.OrderBy(accessor),
            _ => root.Select(accessor)
        };

        var error = Assert.Throws<NotSupportedException>(() => System.Linq.Enumerable.Cast<object>(query).ToArray());

        Assert.Contains(operation, error.Message);
        Assert.Contains("attribute name", error.Message);
        Assert.Empty(source.Requests);
    }

    [Theory]
    [InlineData(typeof(int), "OrderBy")]
    [InlineData(typeof(decimal), "OrderBy")]
    [InlineData(typeof(object), "OrderBy")]
    [InlineData(typeof(int), "OrderByDescending")]
    [InlineData(typeof(decimal), "OrderByDescending")]
    [InlineData(typeof(object), "OrderByDescending")]
    public void UnsupportedOrderingTypesAreRejectedBeforeCallingTheSource(Type keyType, string operation)
    {
        var source = new ObservedSource();
        var root = MetagraphQueryRoot.Create(source);
        var parameter = Expression.Parameter(typeof(MetagraphElement), "element");
        var accessor = Expression.Lambda(Expression.Call(parameter,
            typeof(MetagraphElement).GetMethod(nameof(MetagraphElement.GetAttribute))!.MakeGenericMethod(keyType),
            Expression.Constant("Course")), parameter);
        var call = Expression.Call(typeof(Queryable), operation,
            [typeof(MetagraphElement), keyType], root.Expression, Expression.Quote(accessor));
        var query = root.Provider.CreateQuery(call);

        var error = Assert.Throws<NotSupportedException>(() => System.Linq.Enumerable.Cast<object>(query).ToArray());

        Assert.Contains(operation, error.Message);
        Assert.Contains("Course", error.Message);
        Assert.Contains(keyType.FullName!, error.Message);
        Assert.Empty(source.Requests);
    }

    [Fact]
    public async Task WideningTheRootBeforeTakeWorksWithSyncAndAsyncMaterialization()
    {
        var source = new ObservedSource();
        IQueryable<object> elements = MetagraphQueryRoot.Create(source);
        var page = elements.Take(1);
        Assert.Empty(source.Requests);

        var sync = Assert.IsType<MetagraphElement>(Assert.Single(page.ToList()));
        var asyncResult = Assert.IsType<MetagraphElement>(Assert.Single(await page.ToListAsync()));

        Assert.Equal("course-dotnet", sync.Id);
        Assert.Equal(sync.Id, asyncResult.Id);
        Assert.Equal(2, source.Requests.Count);
        Assert.All(source.Requests, request => Assert.Equal(1, request.Take));
    }

    [Fact]
    public async Task WidenedAnonymousAndInterfaceProjectionResultsRetainTheirActualTypes()
    {
        var source = new ObservedSource();
        var root = MetagraphQueryRoot.Create(source);
        var anonymous = root.Take(1).Select(x => new { x.Id, x.Name });
        IQueryable<object> widened = anonymous;
        var sync = Assert.Single(widened.ToList());
        var asyncResult = Assert.Single(await widened.ToListAsync());
        Assert.Equal(anonymous.ElementType, asyncResult.GetType());
        Assert.Equal(sync.GetType().GetProperty("Id")!.GetValue(sync), asyncResult.GetType().GetProperty("Id")!.GetValue(asyncResult));
        IQueryable<IComparable> ids = root.Take(1).Select(x => x.Id);
        Assert.Equal("course-dotnet", Assert.IsType<string>(Assert.Single(await ids.ToListAsync())));
    }

    [Fact]
    public void ValidationPreservesNonblankAttributeNamesWithoutTrimming()
    {
        var source = new ObservedSource();
        var selector = Attribute<long>(" Course ");
        var predicate = Expression.Lambda<Func<MetagraphElement, bool>>(
            Expression.Equal(selector.Body, Expression.Constant(2L)), selector.Parameters);

        Assert.Empty(MetagraphQueryRoot.Create(source).Where(predicate).ToArray());

        Assert.Equal(" Course ", Assert.Single(Assert.Single(source.Requests).Filters).Field);
    }

    [Fact]
    public void SupportedBooleanAndNullableLongOrderingStillWork()
    {
        var root = MetagraphQueryRoot.Create(new ObservedSource()).Where(x => x.Type == "Student");
        Assert.Equal(6, root.OrderBy(x => x.GetAttribute<bool>("IsActive")).Select(x => x.Id).ToArray().Length);
        Assert.Equal(6, root.OrderByDescending(x => x.GetAttribute<long?>("Course")).Select(x => x.Id).ToArray().Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrderingRejectsASupportedClrTypeWhenItDoesNotMatchTheStoredKey(bool descending)
    {
        var source = new ObservedSource();
        var students = MetagraphQueryRoot.Create(source).Where(x => x.Type == "Student");
        var sorted = descending
            ? students.OrderByDescending(x => x.GetAttribute<string>("Course"))
            : students.OrderBy(x => x.GetAttribute<string>("Course"));

        var error = Assert.Throws<InvalidCastException>(() => sorted.ToArray());
        Assert.Contains("Course", error.Message);
        Assert.Contains("string", error.Message);
        Assert.Contains("System.Int64", error.Message);

        await Assert.ThrowsAsync<InvalidCastException>(() => sorted.AnyAsync());
        Assert.Collection(source.Requests,
            request => Assert.Equal("string", Assert.Single(request.OrderBy).KeyDataType),
            request => Assert.Equal(1, request.Take));
    }

    private static Expression<Func<MetagraphElement, T>> Attribute<T>(string? name)
    {
        var parameter = Expression.Parameter(typeof(MetagraphElement), "element");
        return Expression.Lambda<Func<MetagraphElement, T>>(Expression.Call(parameter,
            typeof(MetagraphElement).GetMethod(nameof(MetagraphElement.GetAttribute))!.MakeGenericMethod(typeof(T)),
            Expression.Constant(name, typeof(string))), parameter);
    }

    private sealed class ObservedSource : IMetagraphQuerySource
    {
        private readonly InMemoryMetagraphQuerySource _inner = new();
        public List<StructuredQueryRequest> Requests { get; } = [];
        public StructuredQueryResponse Execute(StructuredQueryRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return _inner.Execute(request, cancellationToken);
        }
    }
}
