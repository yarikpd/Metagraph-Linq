namespace Metagraph.Linq.Tests;

internal sealed class RecordingQuerySource(IMetagraphQuerySource inner) : IMetagraphQuerySource
{
    internal sealed record Call(StructuredQueryRequest Request, CancellationToken Token);

    private readonly List<Call> calls = [];
    public IReadOnlyList<Call> Calls => calls;
    public StructuredQueryResponse? LastResponse { get; private set; }

    public StructuredQueryResponse Execute(
        StructuredQueryRequest request, CancellationToken cancellationToken = default)
    {
        calls.Add(new Call(request, cancellationToken));
        LastResponse = null;
        return LastResponse = inner.Execute(request, cancellationToken);
    }
}
