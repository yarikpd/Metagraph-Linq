namespace Metagraph.Linq;

public sealed class MetagraphClient
{
    public MetagraphClient(IMetagraphQuerySource source)
    {
        Elements = MetagraphQueryRoot.Create(source);
    }

    public IQueryable<MetagraphElement> Elements { get; }
}
