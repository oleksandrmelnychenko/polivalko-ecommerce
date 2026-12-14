namespace PoliValko.Ordering.Contracts;

public interface IWaybillRegistry
{
    Task<string[]?> FindAsync(string number, CancellationToken ct);
}
