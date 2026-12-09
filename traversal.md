# Обход связей

| Оператор | Шаг обхода |
| --- | --- |
| `Neighbors("Attends", TraversalDirection.Inbound)` | Входящие связи `Attends`. По умолчанию направление исходящее. |
| `Children("Topic")` | Вложенные элементы по связи `Contains`, с необязательным ограничением по типу. |
| `Traverse("Attends", "Course")` | Исходящие связи `Attends` к элементам типа `Course`. Можно задать входящее направление. |

Все операторы сохраняют отложенное выполнение и формируют один шаг глубины 1. `Where` до обхода отбирает исходные элементы, `Select` после обхода использует целевые элементы. Мок возвращает каждую цель один раз по идентификатору.

## Сценарий B

```mermaid
flowchart LR
    anna["student-anna"] -->|Attends| dotnet["course-dotnet"]
    boris["student-boris"] -->|Attends| dotnet
    graphs["course-graphs"] -->|Attends| anna
    anna -->|InterestedIn| graphs
    dotnet -->|Contains| linq["topic-linq"]
    oleg["student-oleg"]
```

Пример цепочки для демо после подключения общего провайдера.

```csharp
var courseIds = metagraph.Elements
    .Where(element => element.Type == "Student")
    .Where(element => element.GetAttribute<long>("Course") == 2L)
    .Traverse("Attends", targetType: "Course")
    .Select(element => element.Id);
```

В структурированном запросе ожидаются `ElementType = "Student"`, фильтр `Course eq int64(2)`, один шаг `new TraversalStepDto("outbound", "Attends", "Course", 1)` и `SelectFields = ["$id"]`.

| Проверка | Ожидаемые идентификаторы |
| --- | --- |
| Исходящие `Attends` от студентов второго курса к целям типа `Course` | `course-dotnet` один раз |
| Входящие `Attends` для `student-anna` | `course-graphs` |
| Вложенные элементы `course-dotnet` | `topic-linq` |
| Исходящие `Attends` от `student-oleg` | Пусто |
| Исходящие `Attends` от студентов второго курса к целям типа `Topic` | Пусто |

## Подключение к транслятору

В начале трансляции вызовите `MetagraphTraversalExtensions.ReadTraversal(expression)` для всего дерева. При наличии шага установите `StructuredQueryRequest.Traversals = [step]`. При разборе цепочки `MetagraphTraversalExtensions.IsTraversal(call)` распознаёт узел обхода, чтобы его пропустить после сохранения шага. Фильтры и проекции разбираются их обычными обработчиками.

Например, `metagraph.Elements.Traverse("Attends").Where(element => element.Type == "Course")` вызывает `NotSupportedException` до запроса к хранилищу. Для ограничения типа цели используйте `Traverse("Attends", "Course")`.

`MetagraphTraversalTests` проверяет выражения всех трёх операторов и выполняет полученные шаги на общем моке. В комбинированном тесте фильтры и проекция передаются по контракту сценария B.
