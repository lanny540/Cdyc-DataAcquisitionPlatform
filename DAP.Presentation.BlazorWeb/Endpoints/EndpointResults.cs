using DAP.Core.Shared.Contracts;

namespace DAP.Presentation.BlazorWeb.Endpoints;

/// <summary>
/// 端点层共享的「服务结果 → HTTP 响应」转换。
///
/// 服务层统一用 <see cref="AuthOperationResultDto"/> 表达写操作结果，
/// 端点只负责协议转换：成功 204 无正文；失败 400 附中文消息（服务层已保证消息可读）。
/// 各端点文件此前各自内联展开这套三元表达式，改一处就要跟十七处，收敛到此处。
/// </summary>
public static class EndpointResults
{
    /// <summary>
    /// 把写操作结果转换为响应：成功 204；失败 400 附消息。
    /// </summary>
    /// <param name="result">服务操作结果。</param>
    /// <returns>HTTP 响应。</returns>
    public static IResult FromOperation(AuthOperationResultDto result)
    {
        return result.Succeeded
            ? Results.NoContent()
            : Results.BadRequest(new { message = result.ErrorMessage });
    }

    /// <summary>
    /// 包裹「校验失败抛 <see cref="ArgumentException"/>（中文消息）、成功返回值」的写操作：
    /// 成功 200 带结果；校验异常转 400 附消息；其余异常上抛交给全局处理。
    /// </summary>
    /// <typeparam name="T">成功时的返回值类型。</typeparam>
    /// <param name="action">写操作委托。</param>
    /// <returns>HTTP 响应。</returns>
    public static async Task<IResult> FromWriteAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return Results.Ok(await action());
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { message = ex.Message });
        }
    }
}
