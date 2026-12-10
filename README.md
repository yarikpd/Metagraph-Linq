# Metagraph-Linq

LINQ-провайдер для запросов к метаграфу на .NET. `MetagraphClient.Elements` возвращает `IQueryable<MetagraphElement>`. При выполнении провайдер переводит цепочку LINQ в структурированный запрос и передаёт его в `IMetagraphQuerySource`. Демо и сквозные тесты используют общий источник `InMemoryMetagraphQuerySource`.

[Итоговый отчёт о работе](report.md) включает устройство провайдера, разбор двух запросов, результаты проверки и вклад участников.

## Сборка и запуск

Нужен стабильный .NET SDK 10 версии 10.0.100 или новее в пределах .NET 10. При запуске из каталога решения global.json выбирает самый новый подходящий установленный SDK. Команды ниже проверены с SDK 10.0.400.

При первом восстановлении тестовых пакетов нужен доступ к источнику NuGet или подготовленный локальный кэш. Запустите команды в PowerShell из корня репозитория. Подставьте в `$output` свой каталог вне репозитория.

```powershell
$output = 'C:\work\Metagraph-Linq-output'
$artifacts = Join-Path $output 'artifacts'
$results = Join-Path $output 'TestResults'

Set-Location Metagraph
dotnet --version
dotnet sln Metagraph.slnx list
dotnet build Metagraph.slnx --artifacts-path $artifacts
dotnet test Metagraph.slnx --no-build --artifacts-path $artifacts --results-directory $results --logger 'trx;LogFileName=metagraph.trx'
dotnet run --project Metagraph.Linq.Demo --no-build --artifacts-path $artifacts
```

| Проект | Назначение |
| --- | --- |
| `Metagraph.Linq` | Публичный клиент, LINQ-провайдер и контракт источника |
| `Metagraph.Linq.Mock` | Общий набор данных и выполнение запросов в памяти |
| `Metagraph.Linq.Tests` | Модульные и сквозные тесты |
| `Metagraph.Linq.Demo` | Консольные примеры с выводом запроса и результата |

## Поддерживаемые формы LINQ

Порядок этапов из [плана проекта](plan.md) — `Where → обход → OrderBy → Skip → Take → Select → выполнение`. Этапы можно пропускать. В фильтрах, сортировке и проекциях доступны `Id`, `Type`, `ParentId`, `Name` и `GetAttribute<T>("имя")` с константным именем атрибута.

| Операция | Форма запроса |
| --- | --- |
| `Where` | Равенство поля константе либо простой захваченной переменной со значением `string`, `long` или `bool` того же типа. Условия сочетаются через `&&` или последовательные `Where`. Для атрибутов `long` доступны `>`, `>=`, `<`, `<=`. |
| Обход | `Neighbors` для соседей, `Children` для вложенных элементов или `Traverse` для перехода по типизированной связи. Один шаг глубины 1. Фильтры до обхода относятся к исходным элементам. |
| `OrderBy`, `OrderByDescending` | Одна сортировка по одному полю. Источник сверяет ожидаемый тип ключа с фактическим значением. Строки сравниваются через `StringComparer.Ordinal`. При равных ключах сохраняется исходный порядок. |
| `Skip`, `Take` | По одному вызову каждого оператора, `Skip` перед `Take`. Отрицательные значения приводятся к нулю. |
| `Select` | В конце цепочки одно поле или анонимный объект из полей. После обхода проекция применяется к целевым элементам. |
| `Any()`, `Count()` | Скалярные операции без предиката над итоговой последовательностью с учётом пагинации и проекции. `Any()` запрашивает максимум одну запись с учётом заданного лимита, включая нулевой. |
| `ToListAsync(CancellationToken)` | Материализация списка с передачей токена отмены источнику. |

Сквозные тесты проверяют отложенное выполнение первого запроса из плана: `Where(x => x.Type == "Student").Take(10)`. Тесты также проверяют, что `Skip(5).Any()` после фильтра по второму курсу возвращает `false`, а `Take(1).Where(...)` вызывает ошибку трансляции до обращения к источнику.

## Демо

Демо использует клиент `MetagraphClient` с `InMemoryMetagraphQuerySource` и печатает фактический `StructuredQueryRequest` в JSON, `TotalCount` из ответа источника и результат LINQ.

### Первый запрос из плана

`Where(x => x.Type == "Student").Take(10).ToListAsync(ct)` в демо использует общий мок в минимальном режиме (`InMemoryMetagraphQuerySource.CreateMinimal()`) и возвращает `student-anna`. Сценарии A и B используют полный набор.

### Сценарий A. Страница студентов второго курса

```csharp
var course = 2L;
var page = metagraph.Elements
    .Where(x => x.Type == "Student")
    .Where(x => x.GetAttribute<long>("Course") == course)
    .OrderBy(x => x.Name).Skip(1).Take(2);

var rows = await page.Select(x => new { x.Id, x.Name }).ToListAsync();
var count = page.Count();
```

Запрос проекции передаёт `elementType = "Student"`, фильтр `Course eq int64(2)`, сортировку по `Name` по возрастанию, `skip = 1`, `take = 2` и `selectFields = ["$id", "Name"]`. Отдельный запрос `Count()` сохраняет фильтры, сортировку и границы страницы.

```text
TotalCount = 5
student-boris / Anna
student-dima / Dima
```

```text
TotalCount = 5
Count() = 2
```

`TotalCount` показывает общее число совпадений до пагинации. `Count()` возвращает размер страницы.

### Сценарий B. Исходящий переход Attends к Course

```csharp
var course = 2L;
var ids = await metagraph.Elements
    .Where(x => x.Type == "Student")
    .Where(x => x.GetAttribute<long>("Course") == course)
    .Traverse("Attends", "Course")
    .Select(x => x.Id).ToListAsync();
```

Запрос сохраняет фильтры по исходным студентам и добавляет шаг `direction = "outbound"`, `linkKind = "Attends"`, `targetType = "Course"`, `maxDepth = 1`. Проекция запрашивает `selectFields = ["$id"]`. Два подходящих ребра ведут к одной цели, поэтому она появляется один раз.

```text
TotalCount = 1
course-dotnet
```
