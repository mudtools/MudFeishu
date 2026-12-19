// -----------------------------------------------------------------------
//  作者：Mud Studio  版权所有 (c) Mud Studio 2026   
//  Mud.Feishu 项目的版权、商标、专利和其他相关权利均受相应法律法规的保护。使用本项目应遵守相关法律法规和许可证的要求。
//  本项目主要遵循 MIT 许可证进行分发和使用。许可证位于源代码树根目录中的 LICENSE-MIT 文件。
//  不得利用本项目从事危害国家安全、扰乱社会秩序、侵犯他人合法权益等法律法规禁止的活动！任何基于本项目开发而产生的一切法律纠纷和责任，我们不承担任何责任！
// -----------------------------------------------------------------------

using Mud.Feishu.Abstractions.Services;

namespace Mud.Feishu.Webhook.Services;

/// <summary>
/// Webhook 应用键上下文访问器实现
/// 基于 AsyncLocal 实现线程安全的 AppKey 上下文传播
/// </summary>
/// <remarks>
/// <para>
/// 优先委托容器统一的 <see cref="IAppKeyAccessor"/>（基础层默认实现：AsyncLocal + 连接级兜底），
/// 使 Webhook 与 WebSocket 通道共享同一份上下文状态；容器未注册统一访问器时（只用 Webhook 模块、
/// 未接 <c>AddFeishuApp</c>）退回本类的私有 AsyncLocal，保持独立可用。
/// </para>
/// <para>
/// 曾直接持有 static AsyncLocal：与 WebSocket 模块各自的 <c>IAppKeyAccessor</c> 注册在
/// <c>TryAddSingleton</c> 下互相排斥（先注册者胜出），导致另一通道的 <c>CurrentAppKey</c> 恒空。
/// </para>
/// </remarks>
internal sealed class WebhookAppKeyAccessor : IWebhookAppKeyAccessor
{
    // 容器未提供统一访问器时的私有回退存储（仅 Webhook 单模块场景使用）。
    private static readonly AsyncLocal<string?> FallbackAppKey = new();

    private readonly IAppKeyAccessor? _inner;

    public WebhookAppKeyAccessor(IAppKeyAccessor? inner = null) => _inner = inner;

    /// <inheritdoc />
    public string? CurrentAppKey => _inner is null ? FallbackAppKey.Value : _inner.CurrentAppKey;

    /// <inheritdoc />
    public void SetAppKey(string appKey)
    {
        if (_inner is null)
            FallbackAppKey.Value = appKey;
        else
            _inner.SetAppKey(appKey);
    }

    /// <inheritdoc />
    public void Clear()
    {
        if (_inner is null)
            FallbackAppKey.Value = null;
        else
            _inner.Clear();
    }
}
