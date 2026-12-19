// -----------------------------------------------------------------------
//  作者：Mud Studio  版权所有 (c) Mud Studio 2026
//  Mud.Feishu 项目的版权、商标、专利和其他相关权利均受相应法律法规的保护。使用本项目应遵守相关法律法规和许可证的要求。
//  本项目主要遵循 MIT 许可证进行分发和使用。许可证位于源代码树根目录中的 LICENSE-MIT 文件。
//  不得利用本项目从事危害国家安全、扰乱社会秩序、侵犯他人合法权益等法律法规禁止的活动！任何基于本项目开发而产生的一切法律纠纷和责任，我们不承担任何责任！
// -----------------------------------------------------------------------

namespace Mud.Feishu.Abstractions.Services;

/// <summary>
/// 连接级应用键提供者：为没有请求边界的通道（如 WebSocket 长连接）提供
/// <see cref="IAppKeyAccessor.CurrentAppKey"/> 的回退值。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IAppKeyAccessor"/> 的默认实现是「<see cref="AsyncLocal{T}"/> 优先 + 本提供者兜底」：
/// Webhook 每个请求经 <see cref="IAppKeyAccessor.SetAppKey"/> 写入 AsyncLocal（请求级精确值），
/// WebSocket 通道没有请求边界、AppKey 是连接级常量，故经本接口以只读方式提供。
/// </para>
/// <para>
/// 两种通道共存于同一容器时，只需各自注册自己的提供者/写入方，不需要争抢
/// <see cref="IAppKeyAccessor"/> 的注册（此前两侧都用 <c>TryAddSingleton</c> 注册该接口，
/// 先注册者胜出会让另一通道的 <see cref="IAppKeyAccessor.CurrentAppKey"/> 恒为空）。
/// </para>
/// </remarks>
public interface IAppKeyFallbackProvider
{
    /// <summary>
    /// 当前连接绑定的应用键；无连接级绑定时返回 <see langword="null"/>。
    /// </summary>
    string? CurrentAppKey { get; }
}
