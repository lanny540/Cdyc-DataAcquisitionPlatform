namespace DAP.Core.Domain.Services;

public sealed class CollectionPointConflictException(string reason) : InvalidOperationException(reason)
{
    public string Reason { get; } = reason;
}
