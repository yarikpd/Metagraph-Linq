# Part 5: elements, Select and result materialization

Implemented in the local `feature/select-materialization` branch. Dependencies:
`mock-data` at a8549874401e8914c032cf1d00d9d314da383d4d and
`feature/sort-pagination` at c138fef42330d06cd6206e63db4911d1072cce2f.
Existing translator, sorting, mock and traversal source code is unchanged.
The dependency merge resolved an equivalent XML whitespace change in the project file.

## Provider integration

The provider is now connected in this branch. Start queries with
`MetagraphQueryRoot.Create(source)`, returning IQueryable<MetagraphElement>.
It registers Select and traversal handlers, materializes sequences through
ResultMaterializer.Materialize<T>(response, projection), and counts returned
rows for scalars after projection. Its query object implements IOrderedQueryable<T>
so standard OrderBy works. The provider owner's original branch is unchanged;
integration changes are proposed in participant 5's review branch.

MetagraphClient remains participant 1's public facade responsibility. It can
use MetagraphQueryRoot.Create(source) as its Elements entry point. End-to-end
public-root examples and presentation material are in participant5-handoff.md.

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

The same scenarios are also verified through the public query root and the integrated
provider, including ToListAsync, Count/Any and CountAsync/AnyAsync after projection.

## Validation

.NET SDK 10.0.405. All 131 tests in the current branch pass. This includes
the original 108 cases, the provider owner's compatible-type regression and
22 additional review regressions. All 137 tests also pass in an isolated
combination with PR #7 and the current main. See review-fixes.md for exact refs
and the scope of that extra verification. Both solutions build without warnings.

```sh
dotnet test Metagraph/Metagraph.Linq.Tests/Metagraph.Linq.Tests.csproj -m:1 -nr:false -p:UseSharedCompilation=false -p:BuildInParallel=false
dotnet build Metagraph/Metagraph.slnx -m:1 -nr:false -p:UseSharedCompilation=false -p:BuildInParallel=false
```

Next checkpoint: team review, especially the provider integration and the
MetagraphElement public root type; participant 1 connects the client facade/demo.
The mock owner confirmed the data contract per the user's message.


## Review fixes (10 December 2026)

The compatible-result materializer fix from 1d6e1ca is retained. Result types are
checked for assignability, so string/anonymous projections can be materialized as
object or a compatible interface; a full query can be widened to object before Take.
The new provider test fixture now supplies Rows for its projection response rather
than incorrectly supplying full Elements. Production response validation is retained.

QueryFieldReader rejects empty/whitespace attribute names for Where, OrderBy and
Select. ApplyOrdering rejects unsupported key CLR types such as int, decimal and
object before source execution. Supported keys remain string, long and bool, with
nullable value types allowed. Nonblank attribute names are preserved without trimming.
