using Metagraph.Linq.Mock;

namespace Metagraph.Linq.Tests;

public sealed class InMemoryMetagraphQuerySourceTests
{
    private readonly IMetagraphQuerySource _source = new InMemoryMetagraphQuerySource();

    [Fact]
    public void MinimalSnapshotMatchesTheFirstMilestoneAndKeepsOnlyInternalLinks()
    {
        var source = InMemoryMetagraphQuerySource.CreateMinimal();
        var snapshot = source.Execute(new StructuredQueryRequest());
        Assert.Equal(new[] { "course-dotnet", "student-anna" }, snapshot.Elements.Select(element => element.Id));

        var firstQuery = new StructuredQueryRequest { ElementType = "Student", Take = 10 };
        var result = source.Execute(firstQuery);
        Assert.Equal(1, result.TotalCount);
        Assert.Equal("student-anna", Assert.Single(result.Elements).Id);

        var targets = source.Execute(firstQuery with { Traversals = [new("outbound", "Attends", "Course")] });
        var course = Assert.Single(targets.Elements);
        Assert.Equal("course-dotnet", course.Id);
        Assert.Empty(course.Children);
        Assert.Equal("student-anna", Assert.Single(course.Links).FromId);

        var parents = source.Execute(firstQuery with { Traversals = [new("inbound", "Attends", "Course")] });
        Assert.Empty(parents.Elements);
    }

    [Fact]
    public void ExecuteReturnsFullElementsWhenNoFieldsAreSelected()
    {
        var result = _source.Execute(new StructuredQueryRequest { ElementType = "Student", Take = 1 });

        var student = Assert.Single(result.Elements);
        Assert.Equal("student-anna", student.Id);
        Assert.Equal("Student", student.Type);
        Assert.Equal(TypedLiteralDto.From(2L), student.Attributes["Course"]);
        Assert.Equal(result.Revision, student.Revision);
        Assert.Equal(6, result.TotalCount);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void ExecuteFiltersAndSortsBeforePagingAndProjecting()
    {
        var result = _source.Execute(new StructuredQueryRequest
        {
            ElementType = "Student",
            Filters = [new("Course", "eq", TypedLiteralDto.From(2L))],
            OrderBy = [new("Name")],
            Skip = 1,
            Take = 2,
            SelectFields = ["$id", "Name"]
        });

        Assert.Equal(5, result.TotalCount);
        Assert.Empty(result.Elements);
        Assert.Collection(result.Rows,
            row =>
            {
                Assert.Equal("student-boris", row["$id"]);
                Assert.Equal("Anna", row["Name"]);
                Assert.Equal(2, row.Count);
            },
            row =>
            {
                Assert.Equal("student-dima", row["$id"]);
                Assert.Equal("Dima", row["Name"]);
            });
    }

    [Fact]
    public void ExecuteReturnsAllSecondCourseStudentsInAscendingNameOrder()
    {
        var result = _source.Execute(new StructuredQueryRequest
        {
            ElementType = "Student",
            Filters = [new("Course", "eq", TypedLiteralDto.From(2L))],
            OrderBy = [new("Name")]
        });

        Assert.Equal(
            ["student-anna", "student-boris", "student-dima", "student-elena", "student-vera"],
            result.Elements.Select(element => element.Id));
    }

    [Fact]
    public void ExecuteKeepsEqualKeysInSourceOrderWhenSortingDescending()
    {
        var result = _source.Execute(new StructuredQueryRequest
        {
            ElementType = "Student",
            Filters = [new("Course", "eq", TypedLiteralDto.From(2L))],
            OrderBy = [new("Name", Descending: true)]
        });

        Assert.Equal(
            ["student-vera", "student-elena", "student-dima", "student-anna", "student-boris"],
            result.Elements.Select(element => element.Id));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(5, null, 0)]
    [InlineData(2, null, 3)]
    [InlineData(-1, null, 5)]
    [InlineData(0, -1, 0)]
    public void ExecuteKeepsTotalCountWhenPaging(int skip, int? take, int pageSize)
    {
        var result = _source.Execute(new StructuredQueryRequest
        {
            ElementType = "Student",
            Filters = [new("Course", "eq", TypedLiteralDto.From(2L))],
            Skip = skip,
            Take = take
        });

        Assert.Equal(5, result.TotalCount);
        Assert.Equal(pageSize, result.Elements.Count);
    }

    [Theory]
    [InlineData("gt", 1, 3)]
    [InlineData("gte", 2, 3)]
    [InlineData("lt", 2, 1)]
    [InlineData("lte", 1, 1)]
    public void ExecuteCombinesNumericAndBooleanFilters(string comparison, long course, int expectedCount)
    {
        var result = _source.Execute(new StructuredQueryRequest
        {
            Filters =
            [
                new("Course", comparison, TypedLiteralDto.From(course)),
                new("IsActive", "eq", TypedLiteralDto.From(true))
            ]
        });

        Assert.Equal(expectedCount, result.TotalCount);
        Assert.All(result.Elements, element => Assert.Equal("Student", element.Type));
    }

    [Fact]
    public void ExecuteTraversesMatchingOutboundLinksAndProjectsEachTargetOnce()
    {
        var request = new StructuredQueryRequest
        {
            ElementType = "Student",
            Filters = [new("Course", "eq", TypedLiteralDto.From(2L))],
            Traversals = [new("outbound", "Attends", "Course")],
            SelectFields = ["$id", "$type"]
        };

        var result = _source.Execute(request);

        var row = Assert.Single(result.Rows);
        Assert.Equal("course-dotnet", row["$id"]);
        Assert.Equal("Course", row["$type"]);
        Assert.Equal(1, result.TotalCount);
        Assert.Empty(result.Elements);

        var otherTargetType = _source.Execute(request with { Traversals = [new("outbound", "Attends", "Topic")] });
        Assert.Empty(otherTargetType.Rows);
        Assert.Equal(0, otherTargetType.TotalCount);
    }

    [Theory]
    [InlineData("student-anna", "inbound", "Attends", "course-graphs")]
    [InlineData("course-dotnet", "children", "Contains", "topic-linq")]
    [InlineData("student-oleg", "outbound", "Attends", null)]
    public void ExecuteRespectsTraversalDirectionAndKind(
        string sourceId, string direction, string linkKind, string? targetId)
    {
        var result = _source.Execute(new StructuredQueryRequest
        {
            Filters = [new("$id", "eq", TypedLiteralDto.From(sourceId))],
            Traversals = [new(direction, linkKind)]
        });

        if (targetId is null)
        {
            Assert.Empty(result.Elements);
            Assert.Equal(0, result.TotalCount);
        }
        else
        {
            Assert.Equal(targetId, Assert.Single(result.Elements).Id);
            Assert.Equal(1, result.TotalCount);
        }
    }

    [Fact]
    public void ExecuteProjectsParentIdAndRepresentsMissingAttributesAsNull()
    {
        var result = _source.Execute(new StructuredQueryRequest
        {
            Filters = [new("$parentId", "eq", TypedLiteralDto.From("course-dotnet"))],
            SelectFields = ["$id", "$parentId", "Course"]
        });

        var row = Assert.Single(result.Rows);
        Assert.Equal("topic-linq", row["$id"]);
        Assert.Equal("course-dotnet", row["$parentId"]);
        Assert.Null(row["Course"]);
    }

    [Fact]
    public void ExecutePreservesTheClrTypeOfProjectedAttributes()
    {
        var result = _source.Execute(new StructuredQueryRequest
        {
            Filters = [new("$id", "eq", TypedLiteralDto.From("student-anna"))],
            SelectFields = ["Course", "IsActive"]
        });

        var row = Assert.Single(result.Rows);
        Assert.Equal(2L, Assert.IsType<long>(row["Course"]));
        Assert.True(Assert.IsType<bool>(row["IsActive"]));
    }

    [Fact]
    public void ExecuteRejectsUnsupportedOperationsEvenWhenNoElementsMatch()
    {
        var empty = new StructuredQueryRequest { ElementType = "Unknown" };

        var filterError = Assert.Throws<NotSupportedException>(() => _source.Execute(empty with
        {
            Filters = [new("Name", "contains", TypedLiteralDto.From("Anna"))]
        }));
        Assert.Contains("contains", filterError.Message);

        var traversalError = Assert.Throws<NotSupportedException>(() => _source.Execute(empty with
        {
            Traversals = [new("outbound", "Attends", MaxDepth: 2)]
        }));
        Assert.Contains("depth", traversalError.Message);
    }

    [Fact]
    public void ExecuteHonorsARequestedRevisionAndCancellation()
    {
        var request = new StructuredQueryRequest { Take = 1 };
        var revision = _source.Execute(request).Revision;

        Assert.Equal(revision, _source.Execute(request with { Revision = revision }).Revision);
        Assert.Throws<ArgumentOutOfRangeException>(() => _source.Execute(request with { Revision = revision + 1 }));
        Assert.Throws<OperationCanceledException>(() => _source.Execute(request, new CancellationToken(true)));
    }
}
