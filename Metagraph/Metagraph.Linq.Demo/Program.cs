using System.Text;
using System.Text.Json;
using Metagraph.Linq;
using Metagraph.Linq.Mock;

Console.OutputEncoding = Encoding.UTF8;
var minimal = new MetagraphClient(new PrintingQuerySource(InMemoryMetagraphQuerySource.CreateMinimal()));

Console.WriteLine("Первый запрос — студенты на минимальном наборе");
Console.WriteLine("""
    await minimal.Elements
        .Where(x => x.Type == "Student").Take(10).ToListAsync(ct);
    """);
var ct = CancellationToken.None;
var firstStudents = await minimal.Elements
    .Where(x => x.Type == "Student")
    .Take(10)
    .ToListAsync(ct);
foreach (var student in firstStudents)
{
    Console.WriteLine(student.Id);
}

Console.WriteLine();
var metagraph = new MetagraphClient(new PrintingQuerySource(new InMemoryMetagraphQuerySource()));
var course = 2L;
var students = metagraph.Elements
    .Where(x => x.Type == "Student")
    .Where(x => x.GetAttribute<long>("Course") == course);

Console.WriteLine("A — страница студентов второго курса");
Console.WriteLine("""
    var course = 2L;
    var page = metagraph.Elements
        .Where(x => x.Type == "Student")
        .Where(x => x.GetAttribute<long>("Course") == course)
        .OrderBy(x => x.Name).Skip(1).Take(2);
    await page.Select(x => new { x.Id, x.Name }).ToListAsync();
    """);
var page = students.OrderBy(x => x.Name).Skip(1).Take(2);
var rows = await page.Select(x => new { x.Id, x.Name }).ToListAsync();
foreach (var row in rows)
{
    Console.WriteLine($"{row.Id} / {row.Name}");
}

Console.WriteLine("page.Count()");
var count = page.Count();
Console.WriteLine($"Count() = {count}");

Console.WriteLine();
Console.WriteLine("B — исходящий переход Attends к Course");
Console.WriteLine("""
    var course = 2L;
    await metagraph.Elements
        .Where(x => x.Type == "Student")
        .Where(x => x.GetAttribute<long>("Course") == course)
        .Traverse("Attends", "Course")
        .Select(x => x.Id).ToListAsync();
    """);
var ids = await students.Traverse("Attends", "Course").Select(x => x.Id).ToListAsync();
foreach (var id in ids)
{
    Console.WriteLine(id);
}

internal sealed class PrintingQuerySource(IMetagraphQuerySource inner) : IMetagraphQuerySource
{
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web);

    public StructuredQueryResponse Execute(
        StructuredQueryRequest request, CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"StructuredQueryRequest = {JsonSerializer.Serialize(request, RequestJson)}");
        var response = inner.Execute(request, cancellationToken);
        Console.WriteLine($"TotalCount = {response.TotalCount}");
        return response;
    }
}
