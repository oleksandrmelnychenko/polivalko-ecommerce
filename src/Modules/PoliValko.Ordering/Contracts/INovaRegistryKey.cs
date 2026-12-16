namespace PoliValko.Ordering.Contracts;

public interface INovaRegistryKey
{
    Task<string?> RegistryKeyAsync(CancellationToken ct);
}
