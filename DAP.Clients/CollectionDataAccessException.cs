namespace DAP.Clients;

public sealed class CollectionDataAccessException(bool sessionExpired = false) : InvalidOperationException(
    sessionExpired ? "会话已失效，请重新登录。" : "当前账号无权查看此范围的采集数据，请联系管理员核对授权。");
