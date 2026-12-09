namespace Metagraph.Linq;

public interface IMetagraphQuerySource
{
    StructuredQueryResponse Execute(
        StructuredQueryRequest request,
        CancellationToken cancellationToken = default);
}
