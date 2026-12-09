namespace DAP.Core.Domain.Services;

/// <summary>
/// 表示采样未通过入库规则，提示可直接提供给调用方。
/// </summary>
public sealed class CollectionDataRejectedException(string userMessage) : InvalidOperationException(userMessage)
{
    public string UserMessage { get; } = userMessage;
}
