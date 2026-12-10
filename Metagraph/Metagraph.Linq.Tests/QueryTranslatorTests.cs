using System.Linq.Expressions;
using System.Reflection;
using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class QueryTranslatorTests
{
    private static IQueryable<TestElement> Root => Array.Empty<TestElement>().AsQueryable();
    private static readonly QueryTranslator<TestElement> Translator = new();

    [Fact]
    public void TranslatesSystemProperties()
    {
        var query = Root.Where(x => x.Type == "Student" && x.Id == "student-anna")
            .Where(x => x.ParentId == "course-dotnet");

        var request = Translator.Translate(query.Expression).Request;

        Assert.Equal("Student", request.ElementType);
        Assert.Collection(request.Filters,
            filter => AssertFilter(filter, "$id", "eq", "string", "student-anna"),
            filter => AssertFilter(filter, "$parentId", "eq", "string", "course-dotnet"));
    }

    [Fact]
    public void CombinesConjunctionsAndSuccessiveWhereCalls()
    {
        var query = Root.Where(x => x.Type == "Student")
            .Where(x => x.GetAttribute<string>("Name") == "Anna" && x.GetAttribute<bool>("IsActive") == true)
            .Where(x => x.GetAttribute<long>("Course") == 2L);

        var request = Translator.Translate(query.Expression).Request;

        Assert.Equal("Student", request.ElementType);
        Assert.Collection(request.Filters,
            filter => AssertFilter(filter, "Name", "eq", "string", "Anna"),
            filter => AssertFilter(filter, "IsActive", "eq", "bool", true),
            filter => AssertFilter(filter, "Course", "eq", "int64", 2L));
        var student = Assert.Single(new InMemoryMetagraphQuerySource().Execute(request).Elements);
        Assert.Equal("student-anna", student.Id);
    }

    [Fact]
    public void RecognizesInheritedStringAccessor()
    {
        var root = Array.Empty<DerivedAccessor>().AsQueryable();
        var query = root.Where(x => x.GetAttribute<long>("Course") == 2L);

        var request = new QueryTranslator<DerivedAccessor>().Translate(query.Expression).Request;

        AssertFilter(Assert.Single(request.Filters), "Course", "eq", "int64", 2L);
    }

    [Fact]
    public void RejectsAccessorWithObjectParameter()
    {
        var root = Array.Empty<ObjectAccessor>().AsQueryable();
        var query = root.Where(x => x.GetAttribute<long>("Course") == 2L);

        var error = Assert.Throws<NotSupportedException>(() =>
            new QueryTranslator<ObjectAccessor>().Translate(query.Expression));

        Assert.Contains("Where", error.Message);
        Assert.Contains("GetAttribute", error.Message);
    }

    [Fact]
    public void AcceptsNonreservedDollarPrefixAndRejectsSystemFieldCollisions()
    {
        var query = Root.Where(x => x.GetAttribute<long>("$score") == 2L);

        var request = Translator.Translate(query.Expression).Request;
        var reserved = Root.Where(x => x.GetAttribute<string>("$type") == "Student");
        var error = Assert.Throws<NotSupportedException>(() => Translator.Translate(reserved.Expression));

        AssertFilter(Assert.Single(request.Filters), "$score", "eq", "int64", 2L);
        Assert.Contains("$type", error.Message);
        Assert.Contains("reserved", error.Message);
    }

    [Theory]
    [InlineData("gt")]
    [InlineData("gte")]
    [InlineData("lt")]
    [InlineData("lte")]
    public void TranslatesLongComparisons(string operation)
    {
        Expression<Func<TestElement, bool>> predicate = operation switch
        {
            "gt" => x => x.GetAttribute<long>("Course") > 2L,
            "gte" => x => x.GetAttribute<long>("Course") >= 2L,
            "lt" => x => x.GetAttribute<long>("Course") < 2L,
            "lte" => x => x.GetAttribute<long>("Course") <= 2L,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        var request = Translator.Translate(Root.Where(predicate).Expression).Request;

        AssertFilter(Assert.Single(request.Filters), "Course", operation, "int64", 2L);
    }

    [Fact]
    public void ReversesComparisonAndWidensCapturedInteger()
    {
        var threshold = 2;
        var query = Root.Where(x => threshold < x.GetAttribute<long>("Course"));

        var request = Translator.Translate(query.Expression).Request;

        AssertFilter(Assert.Single(request.Filters), "Course", "gt", "int64", 2L);
    }

    [Fact]
    public void PreservesConflictingTypeConditions()
    {
        var query = Root.Where(x => x.Type == "Student").Where(x => x.Type == "Course");

        var request = Translator.Translate(query.Expression).Request;

        Assert.Equal("Student", request.ElementType);
        AssertFilter(Assert.Single(request.Filters), "$type", "eq", "string", "Course");
        Assert.Empty(new InMemoryMetagraphQuerySource().Execute(request).Elements);
    }

    [Fact]
    public void ReadsCapturedLocalsOnEveryTranslation()
    {
        var root = Root;
        var course = 2L;
        var type = "Student";
        var query = root.Where(x => x.Type == type && x.GetAttribute<long>("Course") == course);
        var first = Translator.Translate(query.Expression).Request;

        course = 3L;
        type = "Course";
        var second = Translator.Translate(query.Expression).Request;
        var independent = Translator.Translate(root.Where(x => x.Id == "student-anna").Expression).Request;

        Assert.Equal("Student", first.ElementType);
        AssertFilter(Assert.Single(first.Filters), "Course", "eq", "int64", 2L);
        Assert.Equal("Course", second.ElementType);
        AssertFilter(Assert.Single(second.Filters), "Course", "eq", "int64", 3L);
        Assert.Null(independent.ElementType);
        AssertFilter(Assert.Single(independent.Filters), "$id", "eq", "string", "student-anna");
    }

    [Fact]
    public void TranslatesTypeAndLimitForTheFirstWorkingScenario()
    {
        var students = Root.Where(x => x.Type == "Student");
        var request = Translator.Translate(students.Take(10).Expression).Request;

        Assert.Equal("Student", request.ElementType);
        Assert.Equal(10, request.Take);
        Assert.Empty(request.Filters);
        var firstRequest = Translator.Translate(students.Take(1).Expression).Request;
        var student = Assert.Single(new InMemoryMetagraphQuerySource().Execute(firstRequest).Elements);
        Assert.Equal("student-anna", student.Id);
    }

    [Fact]
    public void KeepsScenarioAFiltersBeforePagingAndProjection()
    {
        var course = 2L;
        var students = Root.Where(x => x.Type == "Student").Where(x => x.GetAttribute<long>("Course") == course);
        var page = students.OrderBy(x => x.Name).Skip(1).Take(2);
        var projected = page.Select(x => new { x.Id, x.Name });
        var translator = WithHandlers(
            (projected.Expression, (_, request) =>
            {
                Assert.Equal(new SortClauseDto("Name"), Assert.Single(request.OrderBy));
                Assert.Equal(1, request.Skip);
                Assert.Equal(2, request.Take);
                return request with { SelectFields = ["$id", "Name"] };
            }));

        var translation = translator.Translate(projected.Expression);
        var response = new InMemoryMetagraphQuerySource().Execute(translation.Request);

        Assert.Equal("Student", translation.Request.ElementType);
        AssertFilter(Assert.Single(translation.Request.Filters), "Course", "eq", "int64", 2L);
        var selectCall = (MethodCallExpression)projected.Expression;
        Assert.Same(((UnaryExpression)selectCall.Arguments[1]).Operand, translation.Projection);
        Assert.Equal(5, response.TotalCount);
        Assert.Collection(response.Rows,
            row =>
            {
                Assert.Equal("student-boris", row["$id"]);
                Assert.Equal("Anna", row["Name"]);
            },
            row =>
            {
                Assert.Equal("student-dima", row["$id"]);
                Assert.Equal("Dima", row["Name"]);
            });
    }

    [Theory]
    [InlineData(-5, -1, 0, 0)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(1, 2, 1, 2)]
    public void NormalizesPagingCounts(int skip, int take, int expectedSkip, int expectedTake)
    {
        var request = Translator.Translate(Root.Skip(skip).Take(take).Expression).Request;

        Assert.Equal(expectedSkip, request.Skip);
        Assert.Equal(expectedTake, request.Take);
        Assert.Equal(expectedTake, new InMemoryMetagraphQuerySource().Execute(request).Elements.Count);
    }

    [Fact]
    public void SkipWithoutTakeLeavesTheLimitUnset()
    {
        var query = Root.Where(x => x.Type == "Student" && x.GetAttribute<long>("Course") == 2L).Skip(5);
        var request = Translator.Translate(query.Expression).Request;
        var response = new InMemoryMetagraphQuerySource().Execute(request);

        Assert.Equal(5, request.Skip);
        Assert.Null(request.Take);
        Assert.Equal(5, response.TotalCount);
        Assert.Empty(response.Elements);
    }

    [Fact]
    public void DescendingSortKeepsEqualKeysInSourceOrderBeforePaging()
    {
        var query = Root.Where(x => x.Type == "Student" && x.GetAttribute<long>("Course") == 2L)
            .OrderByDescending(x => x.Name).Skip(3).Take(2);
        var request = Translator.Translate(query.Expression).Request;
        var response = new InMemoryMetagraphQuerySource().Execute(request);

        Assert.Equal(new SortClauseDto("Name", Descending: true), Assert.Single(request.OrderBy));
        Assert.Equal(new[] { "student-anna", "student-boris" }, response.Elements.Select(element => element.Id));
    }

    [Fact]
    public void SortUsesTheSameFieldNamesAsFilters()
    {
        var byId = Translator.Translate(Root.OrderBy(x => x.Id).Expression).Request;
        var byCourse = Translator.Translate(Root.OrderByDescending(x => x.GetAttribute<long>("Course")).Expression).Request;
        var byActive = Translator.Translate(Root.OrderBy(x => x.GetAttribute<bool>("IsActive")).Expression).Request;

        Assert.Equal(new SortClauseDto("$id"), Assert.Single(byId.OrderBy));
        Assert.Equal(new SortClauseDto("Course", Descending: true), Assert.Single(byCourse.OrderBy));
        Assert.Equal(new SortClauseDto("IsActive"), Assert.Single(byActive.OrderBy));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsUnsupportedSortKeyTypeBeforeExecutingQuery(bool descending)
    {
        var students = Root.Where(x => x.Type == "Student");
        var query = descending
            ? students.OrderByDescending(x => x.GetAttribute<int>("Course"))
            : students.OrderBy(x => x.GetAttribute<int>("Course"));
        var source = new InMemoryMetagraphQuerySource();
        var reachedSource = false;

        var error = Assert.Throws<NotSupportedException>(() =>
        {
            var request = Translator.Translate(query.Expression).Request;
            reachedSource = true;
            source.Execute(request);
        });

        Assert.StartsWith(descending ? "OrderByDescending:" : "OrderBy:", error.Message);
        Assert.Contains("sort field 'Course' has unsupported CLR type 'Int32'", error.Message);
        Assert.False(reachedSource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsBlankAttributeNamesInFiltersAndSorting(bool whitespace)
    {
        var filtered = whitespace
            ? Root.Where(x => x.GetAttribute<string>(" \t") == "Anna")
            : Root.Where(x => x.GetAttribute<string>("") == "Anna");
        var sorted = whitespace
            ? Root.OrderBy(x => x.GetAttribute<string>(" \t"))
            : Root.OrderBy(x => x.GetAttribute<string>(""));

        var filterError = Assert.Throws<NotSupportedException>(() => Translator.Translate(filtered.Expression));
        var sortError = Assert.Throws<NotSupportedException>(() => Translator.Translate(sorted.Expression));

        Assert.Contains("Where: GetAttribute<T> requires a non-blank attribute name", filterError.Message);
        Assert.Contains("OrderBy: GetAttribute<T> requires a non-blank attribute name", sortError.Message);
    }

    [Fact]
    public void RejectsComputedSortKeys()
    {
        var query = Root.OrderBy(x => x.Name.Length);

        Assert.Contains("OrderBy: expected a direct element property", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(query.Expression)).Message);
    }

    [Fact]
    public void KeepsScenarioBFiltersOnOriginsAndRejectsWhereAfterTraversal()
    {
        var students = Root.Where(x => x.Type == "Student" && x.GetAttribute<long>("Course") == 2L);
        var courses = TraverseAttends(students);
        var projected = courses.Select(x => x.Id);
        var translator = WithHandlers(
            (courses.Expression, (_, request) => request with { Traversals = [new("outbound", "Attends", "Course")] }),
            (projected.Expression, (_, request) => request with { SelectFields = ["$id"] }));

        var translation = translator.Translate(projected.Expression);
        var response = new InMemoryMetagraphQuerySource().Execute(translation.Request);

        Assert.Equal("Student", translation.Request.ElementType);
        AssertFilter(Assert.Single(translation.Request.Filters), "Course", "eq", "int64", 2L);
        Assert.Equal(new TraversalStepDto("outbound", "Attends", "Course"), Assert.Single(translation.Request.Traversals));
        Assert.Equal("course-dotnet", Assert.Single(response.Rows)["$id"]);
        Assert.Contains("Where cannot follow TraverseAttends", Assert.Throws<NotSupportedException>(() =>
            translator.Translate(courses.Where(x => x.Type == "Course").Expression)).Message);
    }

    [Fact]
    public void RejectsWrongOrderBeforeInvokingAnyHandler()
    {
        var page = Root.Take(1);
        var handlerCalls = 0;
        var translator = WithHandlers((page.Expression, (_, request) =>
        {
            handlerCalls++;
            return request;
        }));

        var error = Assert.Throws<NotSupportedException>(() =>
            translator.Translate(page.Where(x => x.Type == "Student").Expression));

        Assert.Contains("Where cannot follow Take", error.Message);
        Assert.Equal(0, handlerCalls);
        Assert.Contains("Take cannot follow Take", Assert.Throws<NotSupportedException>(() =>
            translator.Translate(page.Take(1).Expression)).Message);
        Assert.Contains("Skip cannot follow Take", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(page.Skip(1).Expression)).Message);
        Assert.Contains("Skip cannot follow Skip", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.Skip(1).Skip(1).Expression)).Message);
        Assert.Contains("OrderByDescending cannot follow OrderBy", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.OrderBy(x => x.Name).OrderByDescending(x => x.Id).Expression)).Message);
    }

    [Fact]
    public void ReportsUnsupportedOverloadsAndMissingHandlers()
    {
        Assert.Contains("Where: this query operator or overload", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.Where((x, index) => index == 0).Expression)).Message);
        Assert.Contains("Take: this query operator or overload", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.Take(0..1).Expression)).Message);
        Assert.Contains("OrderBy: this query operator or overload", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Expression)).Message);
        Assert.Contains("ThenBy: this query operator or overload", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.OrderBy(x => x.Name).ThenBy(x => x.Id).Expression)).Message);
        Assert.Contains("Select: no translation handler", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.Select(x => x.Id).Expression)).Message);
    }

    [Fact]
    public void RejectsMissingLaterHandlerBeforeInvokingEarlierHandler()
    {
        var page = Root.Take(1);
        var handlerCalls = 0;
        var translator = WithHandlers((page.Expression, (_, request) =>
        {
            handlerCalls++;
            return request;
        }));

        var error = Assert.Throws<NotSupportedException>(() =>
            translator.Translate(page.Select(x => x.Id).Expression));

        Assert.Contains("Select: no translation handler", error.Message);
        Assert.Equal(0, handlerCalls);
    }

    [Fact]
    public void RejectsDisjunction()
    {
        var query = Root.Where(x => x.Type == "Student" || x.Id == "student-anna");

        var error = Assert.Throws<NotSupportedException>(() => Translator.Translate(query.Expression));

        Assert.Contains("Where", error.Message);
        Assert.Contains("OrElse", error.Message);
    }

    [Fact]
    public void RejectsUserMethodsAndGettersWithoutInvokingThem()
    {
        var value = new UserCode();
        var method = Root.Where(x => x.GetAttribute<long>("Course") == value.GetCourse());
        var getter = Root.Where(x => x.GetAttribute<long>("Course") == value.Course);

        Assert.Contains("Call", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(method.Expression)).Message);
        Assert.Contains("MemberAccess", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(getter.Expression)).Message);
        Assert.Equal(0, value.Calls);
    }

    [Fact]
    public void RejectsReferenceEqualityAndNonWideningConversions()
    {
        var element = Expression.Parameter(typeof(TestElement));
        var referenceEquality = Expression.Lambda<Func<TestElement, bool>>(
            Expression.ReferenceEqual(Expression.Property(element, nameof(TestElement.Type)),
                Expression.Constant("Student")), element);
        object boxed = 2;
        var query = Root.Where(x => x.GetAttribute<long>("Course") == (long)boxed);

        Assert.Contains("Reference equality", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.Where(referenceEquality).Expression)).Message);
        Assert.Contains("lossless integral conversions", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(query.Expression)).Message);
    }

    private static QueryTranslator<TestElement> WithHandlers(
        params (Expression Call, Func<MethodCallExpression, StructuredQueryRequest, StructuredQueryRequest> Handler)[]
            handlers) =>
        new(handlers.ToDictionary(item => ((MethodCallExpression)item.Call).Method, item => item.Handler));

    private static IQueryable<TestElement> TraverseAttends(IQueryable<TestElement> source)
    {
        var method = ((Func<IQueryable<TestElement>, IQueryable<TestElement>>)TraverseAttends).Method;
        return source.Provider.CreateQuery<TestElement>(Expression.Call(method, source.Expression));
    }

    private static void AssertFilter<T>(FilterClauseDto filter, string field, string operation, string dataType, T value)
    {
        Assert.Equal(field, filter.Field);
        Assert.Equal(operation, filter.Operator);
        Assert.Equal(dataType, filter.Value.DataType);
        Assert.Equal(value, Assert.IsType<T>(filter.Value.Value));
    }

    private sealed record TestElement(string Id, string Type, string Name, string? ParentId)
    {
        public T GetAttribute<T>(string name) => throw new InvalidOperationException("Test query should only be translated.");
    }

    private class StringAccessor
    {
        public T GetAttribute<T>(string name) => throw new InvalidOperationException("Test query should only be translated.");
    }

    private sealed class DerivedAccessor : StringAccessor;

    private sealed class ObjectAccessor
    {
        public T GetAttribute<T>(object name) => throw new InvalidOperationException("Test query should only be translated.");
    }

    private sealed class UserCode
    {
        public int Calls { get; private set; }
        public long Course => GetCourse();

        public long GetCourse()
        {
            Calls++;
            return 2L;
        }
    }
}
