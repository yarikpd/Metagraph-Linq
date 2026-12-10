using System.Collections.Frozen;

namespace Metagraph.Linq.Mock;

internal static class SampleMetagraph
{
    internal const ulong Revision = 42;
    internal const string Contains = "Contains";

    private static readonly LinkDto[] Links =
    [
        new("Attends", "student-anna", "course-dotnet", true, Revision),
        new("Attends", "student-boris", "course-dotnet", true, Revision),
        new("Attends", "course-graphs", "student-anna", true, Revision),
        new("InterestedIn", "student-anna", "course-graphs", true, Revision),
        new(Contains, "course-dotnet", "topic-linq", true, Revision)
    ];

    internal static IReadOnlyList<MetagraphElementDto> Elements { get; } =
    [
        CreateElement("course-dotnet", "Course", ".NET"),
        CreateStudent("student-anna", "Anna", 2, isActive: true),
        CreateStudent("student-boris", "Anna", 2, isActive: false),
        CreateStudent("student-vera", "Vera", 2, isActive: true),
        CreateStudent("student-dima", "Dima", 2, isActive: true),
        CreateStudent("student-elena", "Elena", 2, isActive: false),
        CreateStudent("student-oleg", "Oleg", 1, isActive: true),
        CreateElement("course-graphs", "Course", "Graphs"),
        CreateElement("topic-linq", "Topic", "LINQ")
    ];

    internal static IReadOnlyList<MetagraphElementDto> MinimalElements { get; } = CreateMinimalElements();

    private static IReadOnlyList<MetagraphElementDto> CreateMinimalElements()
    {
        var elements = Elements.Take(2).ToArray();
        var ids = elements.Select(element => element.Id).ToHashSet(StringComparer.Ordinal);
        return elements.Select(element => element with
        {
            Children = Array.AsReadOnly(element.Children.Where(ids.Contains).ToArray()),
            Links = Array.AsReadOnly(element.Links.Where(link =>
                ids.Contains(link.FromId) && ids.Contains(link.ToId)).ToArray())
        }).ToArray();
    }

    private static MetagraphElementDto CreateStudent(string id, string name, long course, bool isActive) =>
        CreateElement(id, "Student", name, course, isActive);

    private static MetagraphElementDto CreateElement(
        string id,
        string type,
        string name,
        long? course = null,
        bool isActive = false)
    {
        var attributes = new Dictionary<string, TypedLiteralDto>(StringComparer.Ordinal)
        {
            ["Name"] = TypedLiteralDto.From(name)
        };
        if (course is { } courseNumber)
        {
            attributes["Course"] = TypedLiteralDto.From(courseNumber);
            attributes["IsActive"] = TypedLiteralDto.From(isActive);
        }

        var incidentLinks = Links.Where(link => link.FromId == id || link.ToId == id).ToArray();
        var children = incidentLinks
            .Where(link => link.Kind == Contains && link.FromId == id)
            .Select(link => link.ToId)
            .ToArray();

        return new MetagraphElementDto(
            id, "Atom", type, Revision, attributes.ToFrozenDictionary(StringComparer.Ordinal),
            Array.AsReadOnly(children), Array.AsReadOnly(incidentLinks));
    }
}
