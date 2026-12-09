namespace DAP.Core.Domain.Services;

public sealed class InvalidCollectionPointDomainException()
    : InvalidOperationException(Reason)
{
    public const string Reason = "所选职能域不存在、已停用或不是业务域，请刷新后重新选择。";
}
