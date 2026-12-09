# Part 5: elements, Select and result materialization

Implemented in the local `feature/select-materialization` branch. Dependencies:
`mock-data` at a8549874401e8914c032cf1d00d9d314da383d4d and
`feature/sort-pagination` at c138fef42330d06cd6206e63db4911d1072cce2f.
Existing translator, sorting, mock and traversal source code is unchanged.
The dependency merge resolved an equivalent XML whitespace change in the project file.

## Provider integration

The translator already accepts operator handlers. Register the supplied Select
handler using its existing constructor; combine this dictionary with traversal
handlers if the provider registers those too:

```csharp
var translator = new QueryTranslator<MetagraphElement>(
    SelectTranslator<MetagraphElement>.CreateHandlers());
var translation = translator.Translate(expression);
var response = source.Execute(translation.Request, cancellationToken);
IReadOnlyList<TResult> result = ResultMaterializer.Materialize<TResult>(
    response, translation.Projection);
```

This is integration guidance for the provider owner, not a second provider.
`QueryTranslator` is internal to the library; the public materializer is callable
from outside the library. Existing handlers should be combined, not replaced.
No automatic edit to another participant's provider was made.

Full-element helpers remain compatible:

```csharp
MetagraphElement element = ResultMaterializer.FromDto(dto);
IReadOnlyList<MetagraphElement> page = ResultMaterializer.MaterializeElements(response);
```

A strongly typed overload is useful for standalone tests and infers anonymous types:

```csharp
var projected = ResultMaterializer.Materialize(response,
    (MetagraphElement x) => new { x.Id, x.Name });
```

## Supported projection forms

- One direct field: Id, Type, ParentId, Name.
- GetAttribute<T>(constantName) for string, long, bool and nullable long/bool.
- An anonymous object constructed only from those fields; aliases are supported.
- Repeated source fields are requested once and can populate multiple members.
- The selector is validated before reading rows, including an empty response.
- Computations, arbitrary methods, constants, named DTO constructors and indexed
  selectors are rejected explicitly. The user's selector is never compiled or executed.

`Id` maps to `$id`, `Type` to `$type`, `ParentId` to `$parentId`.
Name and other attributes keep their case-sensitive names. The implementation uses
`QueryFieldReader<TElement>` from the sorting/translator branch rather than a new map.

The materializer reads rows in source order. It does not filter, sort or page
again, invoke the source, or use TotalCount as a returned page size.

## Missing values and types

Full elements preserve metadata, typed attributes, children and links in read-only
collection snapshots. Name reads the Name attribute. ParentId follows the mock's
first active incoming Contains link.

For full-element GetAttribute<T>, the implemented string/int64/bool literals must
have a matching CLR payload. Missing attributes raise KeyNotFoundException;
null or incompatible values raise InvalidCastException. Unsupported literal tags
raise NotSupportedException.

For projected rows, an absent key always raises KeyNotFoundException. A present
null is allowed for reference/nullable value types and rejected for long/bool.
Values are not parsed or numerically coerced. Errors include the field and the
expected CLR type. Reference nullability annotations are erased at runtime, so
this stage does not distinguish string from string?. This is an explicit initial
policy to confirm with the provider/mock owners.

## Verified scenarios

Scenario A uses the actual translator, filters, sorting, paging, mock and
materializer. SelectFields is ["$id", "Name"]. Result order:
(student-boris, Anna), (student-dima, Dima). TotalCount is 5, result size is 2.

Scenario B uses the actual Traverse operator, traversal reader and mock. The test
registers a traversal adapter through the existing translator handler interface.
SelectFields is ["$id"]. Result is one course-dotnet after deduplicating targets.

These are component integration tests, not a claim that the public client/provider
has been completed by its owner. Any/Count/ToListAsync remain provider responsibilities.

## Validation

.NET SDK 10.0.405. All 90 tests in the combined local branch passed, including
17 first-block materialization cases and 14 new projection cases. The remaining
59 cases are the team's mock, traversal and translator tests.

```sh
dotnet test Metagraph/Metagraph.Linq.Tests/Metagraph.Linq.Tests.csproj -m:1 -nr:false -p:UseSharedCompilation=false -p:BuildInParallel=false
dotnet build Metagraph/Metagraph.slnx -m:1 -nr:false -p:UseSharedCompilation=false -p:BuildInParallel=false
```

Next checkpoint: connect these entry points to participant 2's actual provider,
run the two scenarios through MetagraphClient.Elements, confirm the missing-value
policy and publish the dedicated branch/PR after GitHub access is connected.
