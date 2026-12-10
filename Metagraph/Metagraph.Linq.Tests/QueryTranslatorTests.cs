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

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\r\n")]
    public void RejectsBlankAttributeNamesBeforeInvokingAnyHandler(string name)
    {
        Expression<Func<TestElement, long>> accessor = x => x.GetAttribute<long>("Course");
        var call = ((MethodCallExpression)accessor.Body).Update(accessor.Parameters[0], [Expression.Constant(name)]);
        var predicate = Expression.Lambda<Func<TestElement, bool>>(
            Expression.Equal(call, Expression.Constant(2L)), accessor.Parameters);
        var query = Root.Where(predicate).Take(1);
        var handlerCalls = 0;
        var translator = WithHandlers((query.Expression, (_, request) =>
        {
            handlerCalls++;
            return request;
        }));

        var error = Assert.Throws<NotSupportedException>(() => translator.Translate(query.Expression));

        Assert.Contains("attribute name cannot be empty or whitespace", error.Message);
        Assert.Equal(0, handlerCalls);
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
        var limited = students.Take(10);
        var translator = WithHandlers(
            (limited.Expression, (call, request) => request with { Take = ReadIntArgument(call) }));

        var request = translator.Translate(limited.Expression).Request;

        Assert.Equal("Student", request.ElementType);
        Assert.Equal(10, request.Take);
        Assert.Empty(request.Filters);
        var firstRequest = translator.Translate(students.Take(1).Expression).Request;
        var student = Assert.Single(new InMemoryMetagraphQuerySource().Execute(firstRequest).Elements);
        Assert.Equal("student-anna", student.Id);
    }

    [Fact]
    public void KeepsScenarioAFiltersBeforePagingAndProjection()
    {
        var course = 2L;
        var students = Root.Where(x => x.Type == "Student").Where(x => x.GetAttribute<long>("Course") == course);
        var ordered = students.OrderBy(x => x.Name);
        var skipped = ordered.Skip(1);
        var page = skipped.Take(2);
        var projected = page.Select(x => new { x.Id, x.Name });
        var translator = WithHandlers(
            (ordered.Expression, (_, request) =>
            {
                Assert.Equal("Student", request.ElementType);
                AssertFilter(Assert.Single(request.Filters), "Course", "eq", "int64", 2L);
                return request with { OrderBy = [new("Name")] };
            }),
            (skipped.Expression, (call, request) =>
            {
                Assert.Equal(new SortClauseDto("Name"), Assert.Single(request.OrderBy));
                return request with { Skip = ReadIntArgument(call) };
            }),
            (page.Expression, (call, request) =>
            {
                Assert.Equal(1, request.Skip);
                return request with { Take = ReadIntArgument(call) };
            }),
            (projected.Expression, (_, request) =>
            {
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
    }

    [Fact]
    public void ReportsUnsupportedOverloadsAndMissingHandlers()
    {
        Assert.Contains("Where: this query operator or overload", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.Where((x, index) => index == 0).Expression)).Message);
        Assert.Contains("Take: this query operator or overload", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.Take(0..1).Expression)).Message);
        Assert.Contains("Take: no translation handler", Assert.Throws<NotSupportedException>(() =>
            Translator.Translate(Root.Where(x => x.Type == "Student").Take(1).Expression)).Message);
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

    private static int ReadIntArgument(MethodCallExpression call) => (int)((ConstantExpression)call.Arguments[1]).Value!;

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
