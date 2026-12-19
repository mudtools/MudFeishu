// -----------------------------------------------------------------------
//  作者：Mud Studio  版权所有 (c) Mud Studio 2026
//  Mud.Feishu 项目的版权、商标、专利和其他相关权利均受相应法律法规的保护。使用本项目应遵守相关法律法规和许可证的要求。
//  本项目主要遵循 MIT 许可证进行分发和使用。许可证位于源代码树根目录中的 LICENSE-MIT 文件。
//  不得利用本项目从事危害国家安全、扰乱社会秩序、侵犯他人合法权益等法律法规禁止的活动！任何基于本项目开发而产生的一切法律纠纷和责任，我们不承担任何责任！
// -----------------------------------------------------------------------

namespace Mud.Feishu.Abstractions.Services;

/// <summary>
/// <see cref="IAppKeyAccessor"/> 的默认实现：<see cref="AsyncLocal{T}"/> 请求级上下文优先，
/// 缺失时回退到可选的连接级提供者（<see cref="IAppKeyFallbackProvider"/>）。
/// </summary>
/// <remarks>
/// 单例实现；<see cref="AsyncLocal{T}"/> 状态为实例字段（同一容器内的写入方与读取方共享同一实例）。
/// 写入只影响当前异步流，不会污染其它请求/连接。
/// </remarks>
internal sealed class AppKeyAccessor : IAppKeyAccessor
{
    private readonly AsyncLocal<string?> _currentAppKey = new();
    private readonly IAppKeyFallbackProvider? _fallback;

    /// <summary>初始化访问器。</summary>
    /// <param name="fallback">连接级回退提供者（可选；未注册时为 <see langword="null"/>）。</param>
    public AppKeyAccessor(IAppKeyFallbackProvider? fallback = null) => _fallback = fallback;

    /// <inheritdoc />
    public string? CurrentAppKey
    {
        get
        {
            var current = _currentAppKey.Value;
            if (!string.IsNullOrEmpty(current))
                return current;

            var fallback = _fallback?.CurrentAppKey;
            return string.IsNullOrEmpty(fallback) ? null : fallback;
        }
    }

    /// <inheritdoc />
    public void SetAppKey(string appKey) => _currentAppKey.Value = appKey;

    /// <inheritdoc />
    public void Clear() => _currentAppKey.Value = null;
}
