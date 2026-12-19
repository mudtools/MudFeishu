// -----------------------------------------------------------------------
//  作者：Mud Studio  版权所有 (c) Mud Studio 2026
//  Mud.Feishu 项目的版权、商标、专利和其他相关权利均受相应法律法规的保护。使用本项目应遵守相关法律法规和许可证的要求。
//  本项目主要遵循 MIT 许可证进行分发和使用。许可证位于源代码树根目录中的 LICENSE-MIT 文件。
//  不得利用本项目从事危害国家安全、扰乱社会秩序、侵犯他人合法权益等法律法规禁止的活动！任何基于本项目开发而产生的一切法律纠纷和责任，我们不承担任何责任！
// -----------------------------------------------------------------------

using Mud.Feishu.Abstractions;
using Mud.Feishu.Abstractions.Configuration;
using Mud.Feishu.Abstractions.EventHandlers;
using Mud.Feishu.Abstractions.Extensions;
using Mud.Feishu.Abstractions.Services;
using Mud.Feishu.Webhook;
using Mud.Feishu.Webhook.Configuration;
using Mud.Feishu.Webhook.Services;
using Mud.Feishu.Webhook.Utils;
using Mud.HttpUtils;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// 飞书Webhook服务建造者，用于简化服务注册配置
/// </summary>
public class FeishuWebhookServiceBuilder
{
    private const string DefaultConfigurationSection = "FeishuWebhook";
    private readonly IServiceCollection _services;
    private readonly List<Type> _handlerTypes = new();
    /// <summary>
    /// 仅“全局注册”（<c>AddHandler&lt;T&gt;()</c> 无 appKey 重载）的处理器类型（R3-P1-4）。
    /// 与 <see cref="_handlerTypes"/> 的区别：后者混装全局与应用专属，不可用于选取默认处理器。
    /// </summary>
    private readonly List<Type> _globalHandlerTypes = new();
    private readonly List<Type> _interceptorTypes = new();
    /// <summary>
    /// 仅“全局注册”（<c>AddInterceptor&lt;T&gt;()</c> 无 appKey 重载）的拦截器类型。
    /// 与 <see cref="_interceptorTypes"/> 的区别：后者混装全局与应用专属。
    /// 用于 <see cref="InterceptorFallbackMode.AppOnly"/> 下列出被屏蔽的全局拦截器。
    /// </summary>
    private readonly List<Type> _globalInterceptorTypes = new();
    private readonly List<(string AppKey, Type HandlerType)> _pendingHandlerRegistrations = new();
    private readonly List<(string AppKey, Type InterceptorType)> _pendingInterceptorRegistrations = new();
    private bool _enableHealthChecks = true;
    private bool _autoRegisterEndpoint = true;
    private bool _autoRegisterEndpointExplicitlySet = false;
    private bool _configured = false;
    private Action<FeishuWebhookOptions>? _configureOptions;

    /// <summary>
    /// 已删除的请求日志开关的迁移提示「每进程一次」标记。
    /// </summary>
    private static int _removedRequestLoggingSwitchWarned;

    /// <summary>
    /// 已删除的配置键名，仅用于一次性迁移提示。
    /// </summary>
    /// <remarks>
    /// 单独提为常量是为了让本文件对已删除键名只保留**一处**字面量，便于配置审计脚本以单行
    /// <c>audit-allow</c> 标记精确放行，而不是整文件豁免。
    /// </remarks>
    private const string RemovedRequestLoggingKey = "EnableRequestLogging"; // audit-allow: removed key literal used only for the one-time migration warning

    /// <summary>
    /// 已失效的端点注册开关「每进程一次」告警标记。
    /// </summary>
    private static int _removedAutoEndpointSwitchWarned;

    /// <summary>
    /// 应用处理器/拦截器注册与注册表冻结的一次性执行标记。
    /// </summary>
    /// <remarks>
    /// PostConfigure 随 <c>IOptionsMonitor</c> 的<b>每次</b> Options 缓存重建重放（任何配置热更都会触发）；
    /// 若不加以守卫，热更时 <see cref="FeishuWebhookTypeRegistry{T}.Register"/> 会对已冻结注册表抛
    /// <see cref="InvalidOperationException"/>，导致该次 Options 创建失败——此后中间件与服务读取
    /// <c>CurrentValue</c> 的每个 Webhook 请求都会 500，直至进程重启。
    /// </remarks>
    private int _registryInitialized;

    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="services">服务集合</param>
    internal FeishuWebhookServiceBuilder(IServiceCollection services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>
    /// 从配置文件配置选项
    /// </summary>
    /// <param name="configuration">配置对象</param>
    /// <param name="sectionName">配置节名称，默认为"FeishuWebhook"</param>
    /// <returns>建造者实例，支持链式调用</returns>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    public FeishuWebhookServiceBuilder ConfigureFrom(IConfiguration configuration, string? sectionName = null)
    {
        if (configuration == null)
            throw new ArgumentNullException(nameof(configuration));

        var section = sectionName ?? DefaultConfigurationSection;
        var optionsSection = configuration.GetSection(section);
        _services.Configure<FeishuWebhookOptions>(options => optionsSection.Bind(options));
        // 显式注册变更令牌，使 IOptionsMonitor.OnChange 订阅者
        // （FeishuMultiAppMiddleware / FeishuWebhookConcurrencyService）真正生效：
        // 用 Configure<T>(Action) 手工 Bind 不会注册 IConfigurationChangeTokenSource，
        // 会导致限流窗口/并发数/白名单「改了不生效」。
        // 不得改用 Configure<T>(IConfiguration) 重载（反射绑定调用点无法被配置绑定源生成器拦截）。
        _services.AddSingleton<IOptionsChangeTokenSource<FeishuWebhookOptions>>(
            new ConfigurationChangeTokenSource<FeishuWebhookOptions>(Microsoft.Extensions.Options.Options.DefaultName, optionsSection));

        // 已删除的请求日志开关（该开关从未被运行时读取）。
        // 此处做一次性兼容探测：用户若仍配置该键，给出明确迁移指引，避免「配了但无声无息」。
        // 不能在 ConfigureFrom 就地 LogWarning——本方法在服务注册期执行，此时没有 ILogger；
        // 故委托给 PostConfigure<IServiceProvider>（与下方 RegisterOptions 的既有模式同形）。
        var migrationSection = configuration.GetSection(section);
        _services.AddOptions<FeishuWebhookOptions>().PostConfigure<IServiceProvider>((_, serviceProvider) =>
        {
            if (System.Threading.Interlocked.Exchange(ref _removedRequestLoggingSwitchWarned, 1) != 0)
                return;

            if (migrationSection.GetSection(RemovedRequestLoggingKey).Exists())
            {
                serviceProvider.GetService<ILogger<FeishuWebhookOptions>>()?.LogWarning(
                    "FeishuWebhook:{RemovedKey} 已移除（该开关从未被运行时读取）。" +
                    "请改用 Logging:LogLevel:Mud.Feishu.Webhook 控制 Webhook 模块日志级别。",
                    RemovedRequestLoggingKey);
            }
        });

        return this;
    }

    /// <summary>
    /// 使用委托配置选项
    /// </summary>
    /// <param name="configureOptions">配置选项的委托</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder ConfigureOptions(Action<FeishuWebhookOptions> configureOptions)
    {
        if (configureOptions == null)
            throw new ArgumentNullException(nameof(configureOptions));

        _configureOptions = configureOptions;
        return this;
    }

    /// <summary>
    /// 启用健康检查
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder EnableHealthChecks()
    {
        _enableHealthChecks = true;
        return this;
    }

    /// <summary>
    /// 禁用健康检查
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder DisableHealthChecks()
    {
        _enableHealthChecks = false;
        return this;
    }

    /// <summary>
    /// 启用自动端点注册
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder EnableAutoEndpoint()
    {
        _autoRegisterEndpoint = true;
        _autoRegisterEndpointExplicitlySet = true;
        return this;
    }

    /// <summary>
    /// 禁用自动端点注册
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder DisableAutoEndpoint()
    {
        _autoRegisterEndpoint = false;
        _autoRegisterEndpointExplicitlySet = true;
        return this;
    }

    /// <summary>
    /// 添加事件处理器
    /// </summary>
    /// <typeparam name="THandler">处理器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder AddHandler<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        THandler>()
        where THandler : class, IFeishuEventHandler
    {
        _handlerTypes.Add(typeof(THandler));
        _globalHandlerTypes.Add(typeof(THandler));   // R3-P1-4：仅“全局注册”可充当默认处理器
        _services.AddScoped<IFeishuEventHandler, THandler>();
        _services.AddScoped<THandler>();
        return this;
    }

    /// <summary>
    /// 添加事件处理器实例
    /// </summary>
    /// <typeparam name="THandler">处理器类型</typeparam>
    /// <param name="handlerInstance">处理器实例（<b>所有权移交容器</b>，见 remarks）</param>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>
    /// <b>W-05：按 Singleton 注册</b>——实例注册的语义只能是"进程级共享"。此前以
    /// <c>AddScoped&lt;T&gt;(_ =&gt; instance)</c> 注册时，DI 会对该实例执行 <c>CaptureDisposable</c>，
    /// 于是<b>首个请求的 scope 结束即释放</b>共享实例，后续请求拿到已释放对象。
    /// <para>
    /// 由此产生两条使用约束：① 实例会被容器持有至进程结束，必须<b>线程安全</b>；
    /// ② 需要按请求隔离状态的场景请改用 <see cref="AddHandler{THandler}()"/>（类型注册）。
    /// </para>
    /// </remarks>
    public FeishuWebhookServiceBuilder AddHandler<THandler>(THandler handlerInstance)
        where THandler : class, IFeishuEventHandler
    {
        if (handlerInstance == null)
            throw new ArgumentNullException(nameof(handlerInstance));

        _handlerTypes.Add(typeof(THandler));
        _globalHandlerTypes.Add(typeof(THandler));   // R3-P1-4：实例注册同样是“全局注册”
        _services.AddSingleton<IFeishuEventHandler>(handlerInstance);
        _services.AddSingleton<THandler>(handlerInstance);
        return this;
    }

    /// <summary>
    /// 添加事件处理器工厂
    /// </summary>
    /// <typeparam name="THandler">处理器类型</typeparam>
    /// <param name="handlerFactory">处理器工厂</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder AddHandler<THandler>(Func<IServiceProvider, THandler> handlerFactory)
        where THandler : class, IFeishuEventHandler
    {
        if (handlerFactory == null)
            throw new ArgumentNullException(nameof(handlerFactory));

        _handlerTypes.Add(typeof(THandler));
        _globalHandlerTypes.Add(typeof(THandler));   // R3-P1-4：工厂注册同样是“全局注册”
        _services.AddScoped<IFeishuEventHandler>(handlerFactory);
        _services.AddScoped<THandler>(handlerFactory);
        return this;
    }

    /// <summary>
    /// 添加事件拦截器
    /// </summary>
    /// <typeparam name="TInterceptor">拦截器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder AddInterceptor<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TInterceptor>()
        where TInterceptor : class, IFeishuEventInterceptor
    {
        _interceptorTypes.Add(typeof(TInterceptor));
        _globalInterceptorTypes.Add(typeof(TInterceptor));   // R3-P2-3：全局注册
        _services.AddScoped<IFeishuEventInterceptor, TInterceptor>();
        _services.AddScoped<TInterceptor>();
        return this;
    }

    /// <summary>
    /// 添加事件拦截器实例
    /// </summary>
    /// <typeparam name="TInterceptor">拦截器类型</typeparam>
    /// <param name="interceptorInstance">拦截器实例（<b>所有权移交容器</b>，必须线程安全）</param>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>与 <see cref="AddHandler{THandler}(THandler)"/> 同口径（W-05）：按 Singleton 注册，容器关停时释放。</remarks>
    public FeishuWebhookServiceBuilder AddInterceptor<TInterceptor>(TInterceptor interceptorInstance)
        where TInterceptor : class, IFeishuEventInterceptor
    {
        if (interceptorInstance == null)
            throw new ArgumentNullException(nameof(interceptorInstance));

        _interceptorTypes.Add(typeof(TInterceptor));
        _globalInterceptorTypes.Add(typeof(TInterceptor));   // R3-P2-3：实例注册同样是“全局注册”
        _services.AddSingleton<IFeishuEventInterceptor>(interceptorInstance);
        _services.AddSingleton<TInterceptor>(interceptorInstance);
        return this;
    }

    /// <summary>
    /// 添加事件拦截器工厂
    /// </summary>
    /// <typeparam name="TInterceptor">拦截器类型</typeparam>
    /// <param name="interceptorFactory">拦截器工厂</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder AddInterceptor<TInterceptor>(Func<IServiceProvider, TInterceptor> interceptorFactory)
        where TInterceptor : class, IFeishuEventInterceptor
    {
        if (interceptorFactory == null)
            throw new ArgumentNullException(nameof(interceptorFactory));

        _interceptorTypes.Add(typeof(TInterceptor));
        _globalInterceptorTypes.Add(typeof(TInterceptor));   // R3-P2-3：工厂注册同样是“全局注册”
        _services.AddScoped<IFeishuEventInterceptor>(interceptorFactory);
        _services.AddScoped<TInterceptor>(interceptorFactory);
        return this;
    }

    /// <summary>
    /// 为指定应用添加事件处理器（多应用模式）
    /// 处理器仅注册到指定应用的 HandlerRegistry，不会注册到全局 IFeishuEventHandler 集合
    /// </summary>
    /// <typeparam name="THandler">处理器类型</typeparam>
    /// <param name="appKey">应用键</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder AddHandler<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        THandler>(string appKey)
        where THandler : class, IFeishuEventHandler
    {
        if (string.IsNullOrEmpty(appKey))
            throw new ArgumentException("应用键不能为空", nameof(appKey));

        _handlerTypes.Add(typeof(THandler));
        _pendingHandlerRegistrations.Add((appKey, typeof(THandler)));
        _services.AddScoped<THandler>();
        // 注意：不再全局注册到 IFeishuEventHandler，防止跨应用处理器泄漏
        return this;
    }

    /// <summary>
    /// 为指定应用添加事件拦截器（多应用模式）
    /// 拦截器仅注册到指定应用的 InterceptorRegistry，不会注册到全局 IFeishuEventInterceptor 集合
    /// </summary>
    /// <typeparam name="TInterceptor">拦截器类型</typeparam>
    /// <param name="appKey">应用键</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder AddInterceptor<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TInterceptor>(string appKey)
        where TInterceptor : class, IFeishuEventInterceptor
    {
        if (string.IsNullOrEmpty(appKey))
            throw new ArgumentException("应用键不能为空", nameof(appKey));

        _interceptorTypes.Add(typeof(TInterceptor));
        _pendingInterceptorRegistrations.Add((appKey, typeof(TInterceptor)));
        _services.AddScoped<TInterceptor>();
        // 注意：不再全局注册到 IFeishuEventInterceptor，防止跨应用拦截器泄漏
        return this;
    }

    /// <summary>
    /// 使用自定义签名验证器
    /// </summary>
    /// <typeparam name="TSignatureValidator">自定义签名验证器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder UseSignatureValidator<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TSignatureValidator>()
        where TSignatureValidator : class, ISignatureValidator
    {
        _services.AddScoped<ISignatureValidator, TSignatureValidator>();
        return this;
    }

    /// <summary>
    /// 使用自定义时间戳验证器
    /// </summary>
    /// <typeparam name="TTimestampValidator">自定义时间戳验证器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder UseTimestampValidator<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TTimestampValidator>()
        where TTimestampValidator : class, ITimestampValidator
    {
        _services.AddScoped<ITimestampValidator, TTimestampValidator>();
        return this;
    }

    /// <summary>
    /// 使用自定义 Nonce 验证器
    /// </summary>
    /// <typeparam name="TNonceValidator">自定义 Nonce 验证器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder UseNonceValidator<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TNonceValidator>()
        where TNonceValidator : class, INonceValidator
    {
        _services.AddScoped<INonceValidator, TNonceValidator>();
        return this;
    }

    /// <summary>
    /// 使用自定义订阅验证器
    /// </summary>
    /// <typeparam name="TSubscriptionValidator">自定义订阅验证器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder UseSubscriptionValidator<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TSubscriptionValidator>()
        where TSubscriptionValidator : class, ISubscriptionValidator
    {
        _services.AddScoped<ISubscriptionValidator, TSubscriptionValidator>();
        return this;
    }

    /// <summary>
    /// 使用自定义加密密钥提供程序
    /// </summary>
    /// <typeparam name="TEncryptKeyProvider">自定义加密密钥提供程序类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>
    /// 使用场景：
    /// 1. 从 Azure KeyVault 获取密钥
    /// 2. 从 AWS Secrets Manager 获取密钥
    /// 3. 从环境变量获取密钥
    /// 4. 从自定义密钥管理服务获取密钥
    /// </remarks>
    public FeishuWebhookServiceBuilder UseEncryptKeyProvider<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TEncryptKeyProvider>()
        where TEncryptKeyProvider : class, IEncryptKeyProvider
    {
        _services.AddScoped<IEncryptKeyProvider, TEncryptKeyProvider>();
        return this;
    }

    /// <summary>
    /// 使用自定义组合验证器（完全替换默认实现）
    /// </summary>
    /// <typeparam name="TCompositeValidator">自定义组合验证器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder UseCompositeValidator<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TCompositeValidator>()
        where TCompositeValidator : class, IFeishuEventValidator
    {
        _services.AddScoped<IFeishuEventValidator, TCompositeValidator>();
        return this;
    }

    /// <summary>
    /// 应用自定义配置操作
    /// </summary>
    /// <param name="configureAction">配置操作</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebhookServiceBuilder Apply(Action<FeishuWebhookServiceBuilder> configureAction)
    {
        if (configureAction == null)
            throw new ArgumentNullException(nameof(configureAction));

        configureAction(this);
        return this;
    }

    /// <summary>
    /// 构建并注册服务
    /// </summary>
    /// <returns>服务集合，支持链式调用</returns>
    public IServiceCollection Build()
    {
        if (_configured)
            throw new InvalidOperationException("Build() 方法只能调用一次");

        ValidateConfiguration();
        RegisterServices();

        _configured = true;

        return _services;
    }

    /// <summary>
    /// 验证配置
    /// </summary>
    private void ValidateConfiguration()
    {
        if (!_handlerTypes.Any())
        {
            throw new InvalidOperationException(
                "至少需要注册一个事件处理器。请使用 AddHandler<T>() 方法添加处理器。");
        }

        // 重复注册检测：同 (appKey, type) 重复 → 抛异常
        var duplicateHandler = _pendingHandlerRegistrations
            .GroupBy(x => (x.AppKey, x.HandlerType))
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateHandler != null)
        {
            throw new InvalidOperationException(
                $"检测到重复注册的处理器: AppKey={duplicateHandler.Key.AppKey}, Type={duplicateHandler.Key.HandlerType.Name}");
        }

        var duplicateInterceptor = _pendingInterceptorRegistrations
            .GroupBy(x => (x.AppKey, x.InterceptorType))
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateInterceptor != null)
        {
            throw new InvalidOperationException(
                $"检测到重复注册的拦截器: AppKey={duplicateInterceptor.Key.AppKey}, Type={duplicateInterceptor.Key.InterceptorType.Name}");
        }
    }

    /// <summary>
    /// 注册服务
    /// </summary>
    private void RegisterServices()
    {
        // AOT: 将 Webhook 专用 JsonSerializerContext 注入 FeishuJsonDefaults 的 resolver 链。
        // 必须在任何 JSON 序列化/反序列化发生前执行。ConfigureUserResolver 是幂等的累加模式。
#if NET8_0_OR_GREATER
        global::Mud.Feishu.Webhook.Extensions.FeishuWebhookJsonResolverExtensions.ConfigureWebhookResolver();
#endif

        // 配置选项
        RegisterOptions();

        // 注册核心服务
        RegisterCoreServices();

        // 注册事件处理器工厂
        RegisterEventHandlerFactory();

        // 注册失败事件重试服务
        RegisterRetryServices();

        // 注册健康检查支持
        if (_enableHealthChecks)
        {
            RegisterHealthCheckServices();
        }
    }

    /// <summary>
    /// 注册选项配置
    /// </summary>
    private void RegisterOptions()
    {
        _services.AddSingleton<IValidateOptions<FeishuWebhookOptions>, FeishuWebhookOptionsValidator>();

        // R3-P0-5：把“启动期阻断”从隐式副作用变成显式机制。
        // 此前全仓无启动期校验——FeishuWebhookOptions 经 IOptionsMonitor 惰性构建，
        // 唯一让它在启动期被构建的，是 FeishuWebhookConcurrencyService（Singleton + HostedService）
        // 构造函数里读了一次 CurrentValue。任何对该行的改动都会让 D1（内存 Nonce 生产阻断）与
        // D6（多应用 ExpectedAppId 强制）静默退化为“首个请求 500”——服务已起来、已开始收流量才炸，
        // 比不阻断更糟。此处显式声明：所有配置校验一律在宿主启动期完成，失败即启动失败。
        //
        // 注：不用 AddOptions<T>().ValidateOnStart()——该扩展方法在 net6.0 目标下同时存在于
        // Microsoft.Extensions.Hosting 引用程序集与 Microsoft.Extensions.Options 包中，
        // 会产生 CS0121 二义性错误。托管服务方式在全部 TFM（含 netstandard2.0）上行为一致。
        _services.AddHostedService(sp => new WebhookOptionsStartupValidator(
            sp,
            sp.GetService<ILogger<WebhookOptionsStartupValidator>>()));
        // 注意：FeishuAppWebhookOptions 不作为 IOptions<T> 独立注册，IValidateOptions 永远不会被框架自动调用。
        // 应用级配置的验证已在 FeishuWebhookOptions.Validate() 中通过遍历 Apps 字典完成。
        _services.AddSingleton<IValidateOptions<RateLimitOptions>, RateLimitOptionsValidator>();

        // 应用自定义配置
        if (_configureOptions != null)
        {
            _services.Configure(_configureOptions);
        }

        // 确保基本配置存在，并注册多应用的处理器和拦截器
        _services.PostConfigure<FeishuWebhookOptions>(options =>
        {
            // W-04：路由前缀归一化（`"/feishu"` / `"feishu/"` / `" feishu "` → `"feishu"`）。
            // 与下方 `config.AppKey = 字典键` 同属"派生生效字段"，故放在 PostConfigure：
            // ① 所有消费方（含第三方读 GlobalRoutePrefix）看到的都是生效值，不必各自 Trim；
            // ② 幂等，配置热更重放安全（每次重建都归一化到同一形态）；
            // ③ 必须在 options.Validate() 之前——校验读的是归一化后的最终值。
            options.GlobalRoutePrefix = Mud.Feishu.Webhook.Utils.WebhookPathHelper.NormalizePrefix(options.GlobalRoutePrefix);

            // 仅在用户显式调用 EnableAutoEndpoint()/DisableAutoEndpoint() 时覆盖配置值
            // 否则尊重 appsettings.json 中的配置
#pragma warning disable CS0618 // 该开关无运行时效果，仅为源码级兼容而保留
            if (_autoRegisterEndpointExplicitlySet)
                options.AutoRegisterEndpoint = _autoRegisterEndpoint; // audit-allow: [Obsolete] switch kept for source-level compat, no runtime effect
#pragma warning restore CS0618

            // 如果用户没有配置，使用默认配置
            if (options.AllowedHttpMethods == null || !options.AllowedHttpMethods.Any())
                options.AllowedHttpMethods = new HashSet<string> { "POST" };

            // 验证配置
            options.Validate();
        });

        // 使用 AddOptions 注册配置后处理
        _services.AddOptions<FeishuWebhookOptions>()
            .PostConfigure<IServiceProvider>((options, serviceProvider) =>
            {
                // AutoRegisterEndpoint 无运行时效果——对配置了 false 的部署给出显式告警，
                // 避免长期误解为「已关闭端点、不再收事件」。每进程仅告警一次。
#pragma warning disable CS0618 // 该开关无运行时效果，此处仅做迁移提示
                if (!options.AutoRegisterEndpoint
                    && System.Threading.Interlocked.Exchange(ref _removedAutoEndpointSwitchWarned, 1) == 0)
                {
                    serviceProvider.GetService<ILogger<FeishuWebhookOptions>>()?.LogWarning(
                        "FeishuWebhook:AutoRegisterEndpoint=false 不产生任何运行时效果：路由由 app.UseFeishuWebhook() " +
                        "显式注册，事件仍会被接收处理。若不需要 Webhook 处理，请移除该中间件调用；" +
                        "该属性将在下个 major 删除。");
                }
#pragma warning restore CS0618

                // P1-1（R2）：注册+冻结只在首次 Options 构建时执行（Interlocked 一次性守卫）。
                // PostConfigure 随 IOptionsMonitor 每次缓存重建重放，若不守卫，配置热更时
                // Register 会对已冻结注册表抛 InvalidOperationException → 所有后续请求 500。
                // options.Validate() 与上方告警逻辑留在守卫之外：验证与告警语义应随每次重建生效。
                if (System.Threading.Interlocked.Exchange(ref _registryInitialized, 1) == 0)
                {
                    // 注册多应用的处理器和拦截器到共享注册表
                    var handlerRegistry = serviceProvider.GetRequiredService<FeishuWebhookHandlerRegistry>();
                    foreach (var (appKey, handlerType) in _pendingHandlerRegistrations)
                    {
                        handlerRegistry.Register(appKey, handlerType);
                    }

                    var interceptorRegistry = serviceProvider.GetRequiredService<FeishuWebhookInterceptorRegistry>();
                    foreach (var (appKey, interceptorType) in _pendingInterceptorRegistrations)
                    {
                        interceptorRegistry.Register(appKey, interceptorType);
                    }

                    // 冻结注册表，杜绝运行时热注册竞态
                    handlerRegistry.Freeze();
                    interceptorRegistry.Freeze();

                    // InterceptorFallbackMode=AppOnly 时，凡注册了专属拦截器的应用都会
                    // **静默丢弃全局拦截器**（安全/审计横切失效）。启动期一次性列出被屏蔽的类型。
                    if (options.InterceptorFallbackMode == InterceptorFallbackMode.AppOnly
                        && _globalInterceptorTypes.Count > 0
                        && interceptorRegistry.GetAllAppKeys().Count > 0)
                    {
                        serviceProvider.GetService<ILogger<FeishuWebhookOptions>>()?.LogWarning(
                            "InterceptorFallbackMode=AppOnly：已注册专属拦截器的应用将**完全丢弃**全局拦截器，" +
                            "安全/审计横切在这些应用上静默失效。被屏蔽的全局拦截器: {Interceptors}。" +
                            "如非刻意如此，请改用 Merge（默认，全局先行）或 AppThenGlobal。",
                            string.Join(", ", _globalInterceptorTypes.Select(t => t.Name)));
                    }
                }
            });
    }

    /// <summary>
    /// 注册核心服务
    /// </summary>
    private void RegisterCoreServices()
    {
        // 单实例服务（包含 IHostedService）
        _services.AddSingleton<FeishuWebhookConcurrencyService>();
        _services.AddHostedService(sp => sp.GetRequiredService<FeishuWebhookConcurrencyService>());
        // 内存去重工厂——统一节优先，其次 DeduplicationOptions，否则 Consts
        // Redis 分布式实现若已先注册则 TryAdd 不会覆盖。
        _services.AddFeishuDeduplicationOptions();
        _services.TryAddSingleton<IFeishuEventDeduplicator>(sp =>
        {
            var logger = sp.GetService<ILogger<FeishuEventDeduplicator>>();
            var unified = sp.GetService<IOptions<FeishuDeduplicationOptions>>()?.Value;

            if (unified is { IsConfiguredFromConfiguration: true })
            {
                var mode = unified.Mode ?? FeishuDeduplicationOptions.DefaultMode;
                if (string.Equals(mode, FeishuDeduplicationOptions.ModeNone, StringComparison.OrdinalIgnoreCase))
                    // NoopFeishuEventDeduplicator 的构造对 null 直接抛（ArgumentNullException）；
                    // 无日志宿主（未注册 ILogger 泛型）时必须以 NullLogger 兜底，否则启动即失败。
                    return new NoopFeishuEventDeduplicator(
                        (ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

                // 此处**不得**解析 IFeishuEventDeduplicator——本工厂正在构造该服务，
                // 自解析会无限递归并导致 StackOverflowException（不可捕获，进程终止）。
                // 若写作 `sp.GetService<IFeishuEventDeduplicator>() is null`：`is null` 判据
                // 强制先求值 GetService，而 TryAddSingleton 仅在本服务无其它注册时才注册本工厂，
                // 于是「走到该分支」的前提（未注册 Redis）正是使其解析回本工厂的充分条件 → 递归。
                // “Mode=Distributed 但实现仍为内存”的检测下沉到 RegisterCoreServices 的
                // PostConfigure<IServiceProvider>（与 Nonce 形态检查同处一个委托）。

                var ttl = unified.ResolveEventTtl();
                if (ttl <= TimeSpan.Zero)
                    ttl = TimeSpan.FromMilliseconds(Consts.DefaultCacheExpirationMs);
                var processing = unified.ResolveEventProcessingTimeout();
                if (processing <= TimeSpan.Zero)
                    processing = TimeSpan.FromMilliseconds(Consts.DefaultProcessingTimeoutMs);
                var cleanup = unified.Event?.CleanupInterval is { } cl && cl > TimeSpan.Zero
                    ? cl
                    : TimeSpan.FromMilliseconds(Consts.DefaultCleanupIntervalMs);
                var maxSize = unified.Event?.MaxCacheSize ?? Consts.DefaultMaxCacheSize;

                return new FeishuEventDeduplicator(logger, ttl, cleanup, processing, maxSize);
            }

#pragma warning disable CS0618
            var dedup = sp.GetService<IOptions<DeduplicationOptions>>()?.Value;
#pragma warning restore CS0618
            if (dedup is not null)
                return new FeishuEventDeduplicator(dedup, logger);

            return new FeishuEventDeduplicator(
                logger,
                cacheExpiration: TimeSpan.FromMilliseconds(Consts.DefaultCacheExpirationMs),
                cleanupInterval: TimeSpan.FromMilliseconds(Consts.DefaultCleanupIntervalMs),
                processingTimeout: TimeSpan.FromMilliseconds(Consts.DefaultProcessingTimeoutMs),
                maxCacheSize: Consts.DefaultMaxCacheSize);
        });
        // Nonce TTL 单一来源化：无参构造硬编码值会与 Redis 默认值不同源。
        // 从统一节 Nonce.Ttl 解析；未激活时回退同源常量 Consts.DefaultNonceTtlSeconds（600s）。
        _services.TryAddSingleton<IFeishuNonceDistributedDeduplicator>(sp =>
        {
            var logger = sp.GetService<ILogger<FeishuNonceDistributedDeduplicator>>();
            var unified = sp.GetService<IOptions<FeishuDeduplicationOptions>>()?.Value;
            var ttl = unified is { IsConfiguredFromConfiguration: true }
                      && unified.Nonce?.Ttl is { } t && t > TimeSpan.Zero
                ? t
                : TimeSpan.FromSeconds(Consts.DefaultNonceTtlSeconds);
            return new FeishuNonceDistributedDeduplicator(logger, ttl);
        });

        // 令牌自动刷新后台服务已在 AddFeishuAppBaseServices 中注册（由 Mud.HttpUtils 提供）。
        // 仅 EnableTokenBackgroundRefresh 控制 TokenRefreshBackgroundOptions.Enabled。
        // null = 沿用宿主既有默认（不覆盖）；true/false = 显式覆盖。
        _services.AddOptions<TokenRefreshBackgroundOptions>()
            .PostConfigure<IOptions<FeishuWebhookOptions>>((tokenOptions, webhookOptions) =>
            {
                var explicitRefresh = webhookOptions.Value.EnableTokenBackgroundRefresh;
                if (explicitRefresh.HasValue)
                    tokenOptions.Enabled = explicitRefresh.Value;
            });

        // 注册 HttpContext 访问器（用于在 SignatureValidator 中获取客户端 IP）
        _services.AddHttpContextAccessor();

        // 注册多应用注册表（单例，所有应用共享）
        _services.TryAddSingleton<FeishuWebhookHandlerRegistry>();
        _services.TryAddSingleton<FeishuWebhookInterceptorRegistry>();

        // 注册 AppKey 上下文访问器（单例，基于 AsyncLocal 的线程安全实现）
        // 统一委托容器里的 IAppKeyAccessor（基础层默认 = AsyncLocal + 连接级兜底），
        // 不再自行注册 IAppKeyAccessor：WebSocket 与 Webhook 共享同一注册时，两个 TryAdd
        // 只能存活一个，另一通道的 CurrentAppKey 会恒为空。
        _services.TryAddSingleton<WebhookAppKeyAccessor>(sp =>
            new WebhookAppKeyAccessor(sp.GetService<IAppKeyAccessor>()));
        _services.TryAddSingleton<IWebhookAppKeyAccessor>(sp => sp.GetRequiredService<WebhookAppKeyAccessor>());

        // 注册工具服务（单例）
        _services.TryAddSingleton<IEnvironmentService, EnvironmentService>();

        // 注册加密密钥提供程序（默认从配置文件读取）
        _services.TryAddScoped<IEncryptKeyProvider, DefaultEncryptKeyProvider>();

        // 注册专门的验证器（作用域服务）
        _services.TryAddScoped<ISignatureValidator, SignatureValidator>();
        _services.TryAddScoped<ITimestampValidator, TimestampValidator>();
        _services.TryAddScoped<INonceValidator, NonceValidator>();
        _services.TryAddScoped<ISubscriptionValidator, SubscriptionValidator>();

        // 注册组合验证器作为原接口的实现（向后兼容）
        _services.TryAddScoped<IFeishuEventValidator, CompositeFeishuEventValidator>();

        // 其他作用域服务
        _services.TryAddScoped<IFeishuEventDecryptor, FeishuEventDecryptor>();
        // 显式工厂：处理器工厂与拦截器集合都取**本模块**的那一份（具体类型 / 本模块登记表过滤）。
        // 直接以类型注册会让 FeishuWebhookService 注入共享接口 IFeishuEventHandlerFactory 与
        // IFeishuEventInterceptor[]（WebSocket 模块也注册这两个服务），最终取到谁取决于注册顺序——
        // 取到 WebSocket 的处理器表会让 Webhook 事件静默不落处理器。
        _services.TryAddScoped<IFeishuWebhookService>(serviceProvider => new FeishuWebhookService(
            serviceProvider.GetRequiredService<IOptionsMonitor<FeishuWebhookOptions>>(),
            serviceProvider.GetRequiredService<IFeishuEventValidator>(),
            serviceProvider.GetRequiredService<IFeishuEventDecryptor>(),
            serviceProvider.GetRequiredService<DefaultFeishuEventHandlerFactory>(),
            serviceProvider.GetRequiredService<ILogger<FeishuWebhookService>>(),
            serviceProvider.GetServices<IFeishuEventInterceptor>()
                .Where(i => _interceptorTypes.Contains(i.GetType()))
                .OrderBy(i => _interceptorTypes.IndexOf(i.GetType()))
                .ToArray(),
            serviceProvider.GetRequiredService<FeishuWebhookConcurrencyService>(),
            serviceProvider.GetRequiredService<IFeishuEventDeduplicator>(),
            serviceProvider.GetRequiredService<IEncryptKeyProvider>(),
            serviceProvider.GetRequiredService<FeishuWebhookHandlerRegistry>(),
            serviceProvider.GetRequiredService<FeishuWebhookInterceptorRegistry>(),
            serviceProvider,
            serviceProvider.GetRequiredService<IWebhookAppKeyAccessor>(),
            serviceProvider.GetService<IFailedEventStore>()));
        _services.TryAddScoped<ISecurityAuditService, SecurityAuditService>();

        // W-09：此处**不得**注册中间件（历史遗留的两处 TryAddSingleton 已删除）。
        // UseMiddleware<T> 恒以 ActivatorUtilities.CreateInstance 构造**管道实例**，
        // 与容器注册不是同一对象；此前的注册于是制造了"幻影实例"，带来三个真实后果：
        //   ① 幻影实例同样订阅 IOptionsMonitor.OnChange ⇒ 每次配置变更执行两份回调（双份日志）；
        //   ② 限流中间件被构造两次 ⇒ 多一个常驻但无用的 System.Threading.Timer；
        //   ③ 注释宣称的"关停时 Dispose 可达"只释放幻影，管道实例的订阅/定时器仍不被释放。
        // 中间件自身也不再依赖 IDisposable 资源（限流窗口改为请求路径上的机会式清扫）。

        // 去重「实现形态」与「部署形态」绑定检查（**单一** PostConfigure）。
        //
        // 安全能力必须与部署形态显式绑定：守卫若只在「显式配置了
        // FeishuDeduplication:Mode=Distributed 且该节来自配置」时才触发，默认路径
        // （不写该节 → IsConfiguredFromConfiguration=false，Mode 默认 InMemory）既无阻断也无告警，
        // 生产多实例下跨实例重放不可检测却完全静默。故按「实现形态」三态处理。
        //
        // 同时承载事件去重的「Mode=Distributed 但实现仍为内存」告警——
        // 该检测若位于 IFeishuEventDeduplicator 工厂内部并自解析该服务会递归 → StackOverflow，
        // 故下沉至此。两个检测合并为一个委托，避免 Options 每次重建跑两遍、告警次序不确定。
        //
        // 启动期保证：本 PostConfigure 在 Options 构建时执行；由 ValidateOnStart()
        // 保证其发生在宿主启动期，而非首个请求。
        _services.AddOptions<FeishuWebhookOptions>()
            .PostConfigure<IServiceProvider>((options, sp) =>
            {
                // 跨包 Nonce TTL 一致性校验（Webhook 不可引用 RedisOptions）。
                // Redis 包在 AddFeishuRedisDeduplicators 注册期把实际 Nonce TTL 写入 FeishuNonceTtlFact。
                // 此处读取并强制严格 > TimestampToleranceSeconds。
                // 纯 Webhook 宿主（未引用 Redis 包）→ fact 为 null → 跳过。
                var nonceTtlFact = sp.GetService<FeishuNonceTtlFact>();
                if (nonceTtlFact?.NonceTtl is { } redisNonceTtl
                    && options.TimestampToleranceSeconds > 0
                    && redisNonceTtl <= TimeSpan.FromSeconds(options.TimestampToleranceSeconds))
                {
                    throw new InvalidOperationException(
                        $"重放窗口不变量不满足：Redis NonceTtl({redisNonceTtl}) 必须严格大于 " +
                        $"TimestampToleranceSeconds({options.TimestampToleranceSeconds}s) 以保留余量。" +
                        "请调大 FeishuDeduplication:Nonce:Ttl 或调小 TimestampToleranceSeconds。");
                }

                // R5.4/F4：NonceTtlSeconds 已 [Obsolete]（不控制真实 TTL），若显式配置则告警。
#pragma warning disable CS0618
                if (options.NonceTtlSeconds is not null)
                {
                    sp.GetService<ILogger<FeishuWebhookOptions>>()?.LogWarning(
                        "FeishuWebhook:NonceTtlSeconds 已配置但该键不控制真实 Nonce TTL。" +
                        "真实 TTL 来自 FeishuDeduplication:Nonce:Ttl（内存路径由 SDK 以同源常量构造）。" +
                        "本属性将在下个 major 删除，请迁移到统一节。");
                }
#pragma warning restore CS0618

                var unified = sp.GetService<IOptions<FeishuDeduplicationOptions>>()?.Value;
                var isDistributedIntent = unified is { IsConfiguredFromConfiguration: true }
                    && string.Equals(unified.Mode, FeishuDeduplicationOptions.ModeDistributed, StringComparison.OrdinalIgnoreCase);
                var nonceImpl = sp.GetService<IFeishuNonceDistributedDeduplicator>();
                // R5.4/F2：Noop（FeishuDeduplication:Mode=None）同样必须落入「非分布式」判据，
                // 否则会被误判为「已接入分布式实现」而绕过生产环境非分布式 Nonce 去重阻断。
                var isMemoryNonce = nonceImpl is null
                    or FeishuNonceDistributedDeduplicator
                    or NoopFeishuNonceDeduplicator;

                var logger = sp.GetService<ILogger<FeishuWebhookOptions>>();

                // IEnvironmentService 是生产内存 Nonce 阻断的**唯一判据来源**。
                // 它是可选依赖（?.IsProduction），一旦未被注册（或被宿主覆盖为恒 false 的实现），
                // 生产锁会**静默失效**而不报错——这正是本条要防的失败模式。
                // 故此处要求其必然可解析：缺失即启动失败，把"静默失去生产锁"变成显式错误。
                var environment = sp.GetService<IEnvironmentService>()
                    ?? throw new InvalidOperationException(
                        "未注册 IEnvironmentService，无法判定部署环境。" +
                        "D1（生产环境内存 Nonce 去重阻断）依赖该服务，缺失会导致生产锁静默失效。" +
                        "请勿移除 FeishuWebhookServiceBuilder 注册的 IEnvironmentService，或自行注册一个实现。");
                var isProduction = environment.IsProduction;

                // 事件去重形态告警（自工厂内下沉至此）
                if (isDistributedIntent && sp.GetService<IFeishuEventDeduplicator>() is FeishuEventDeduplicator)
                {
                    logger?.LogWarning(
                        "FeishuDeduplication:Mode=Distributed 但事件去重仍为进程内内存实现，多实例下事件幂等性不成立。" +
                        "请先 AddFeishuRedisDeduplicators() 再构建 Webhook 服务。");
                }

                if (!isMemoryNonce)
                    return;   // 已接入分布式 Nonce 实现：无需干预

                const string risk = "进程内内存 Nonce 去重仅对单实例有效；多实例/负载均衡下跨实例重放攻击不可检测。";

                if (isProduction && !options.AllowInMemoryNonceDedupInProduction)
                {
                    // D1：安全能力的部署形态必须显式绑定——默认路径也必须阻断，
                    // 而非只在显式 Distributed 意图时阻断。
                    throw new InvalidOperationException(
                        $"生产环境检测到 Nonce 去重为{risk}" +
                        "请调用 AddFeishuRedisDeduplicators() 注册 Redis 实现；" +
                        "若确为单实例部署，请显式设置 FeishuWebhook:AllowInMemoryNonceDedupInProduction=true 以承担风险。");
                }

                if (isProduction)
                {
                    logger?.LogWarning(
                        "生产环境已显式允许内存 Nonce 去重（FeishuWebhook:AllowInMemoryNonceDedupInProduction=true）。" +
                        risk + "请确保本部署为单实例且无水平扩容计划。");
                }
                else
                {
                    logger?.LogWarning(
                        (isDistributedIntent ? "FeishuDeduplication:Mode=Distributed 但 Nonce 去重仍为" : "Nonce 去重使用") +
                        "进程内内存实现。" + risk + "生产环境请接入 Redis。");
                }
            });
    }


    /// <summary>
    /// 注册事件处理器工厂
    /// </summary>
    private void RegisterEventHandlerFactory()
    {
        // R3-P1-4：默认处理器只能取自“全局注册”的处理器。
        // 此前用 _handlerTypes.First()——而 AddHandler<T>(appKey) 同样写入该列表，
        // 于是 AddHandler<AppAHandler>("appA").AddHandler<GlobalHandler>() 会让 AppAHandler 成为
        // 全局默认处理器，其它应用（appB）的事件在回退路径被 A 的处理器处理 → 跨应用语义错误，
        // 且因应用版重载也注册了 AddScoped<THandler>()，GetRequiredService 不会抛，故障静默。
        var defaultHandlerType = _globalHandlerTypes.Count > 0
            ? _globalHandlerTypes[0]
            : throw new InvalidOperationException(
                "至少需要一个全局注册的事件处理器（AddHandler<T>()）作为默认处理器。" +
                "应用专属处理器（AddHandler<T>(appKey)）不得充当全局默认处理器——否则会产生跨应用事件串扰。");

        // 以具体类型注册本模块的工厂，再让共享接口转发到它：
        // WebSocket 模块也会注册 IFeishuEventHandlerFactory（单例的 ScopedFeishuEventHandlerFactory），
        // 共享接口最终归属随注册顺序漂移；具体类型注册保证本模块内部（FeishuWebhookService）
        // 始终拿到自己的处理器表。
        _services.TryAddScoped<DefaultFeishuEventHandlerFactory>(serviceProvider =>
        {
            var logger = serviceProvider.GetRequiredService<ILogger<DefaultFeishuEventHandlerFactory>>();
            var handlers = serviceProvider.GetRequiredService<IEnumerable<IFeishuEventHandler>>()
                .Where(h => _handlerTypes.Contains(h.GetType()))
                .ToList();
            var defaultHandler = serviceProvider.GetRequiredService(defaultHandlerType) as IFeishuEventHandler
                ?? throw new InvalidOperationException($"无法获取默认处理器: {defaultHandlerType.Name}");
            return new DefaultFeishuEventHandlerFactory(logger, handlers, defaultHandler);
        });
        _services.TryAddScoped<IFeishuEventHandlerFactory>(serviceProvider =>
            serviceProvider.GetRequiredService<DefaultFeishuEventHandlerFactory>());

        // 注册事件拦截器集合（作用域，按注册顺序排序）
        _services.TryAddScoped<IFeishuEventInterceptor[]>(serviceProvider =>
        {
            return serviceProvider.GetRequiredService<IEnumerable<IFeishuEventInterceptor>>()
                .Where(i => _interceptorTypes.Contains(i.GetType()))
                .OrderBy(i => _interceptorTypes.IndexOf(i.GetType()))
                .ToArray();
        });
    }

    /// <summary>
    /// 注册健康检查服务
    /// </summary>
    private void RegisterHealthCheckServices()
    {
        try
        {
            _services.AddHealthChecks()
                .AddCheck<FeishuWebhookHealthCheck>("feishu-webhook");
        }
        catch (Exception ex)
        {
            // 健康检查注册失败不应该影响主要功能
            // 注意：此处无法使用 ILogger，因为服务尚未构建完成
            // 使用 Debug 输出作为最后的日志手段
            System.Diagnostics.Debug.WriteLine($"健康检查注册失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 注册失败事件重试服务
    /// </summary>
    private void RegisterRetryServices()
    {
        _services.TryAddSingleton<IFailedEventStore, InMemoryFailedEventStore>();
        // 无条件注册 HostedService，由其内部读取 IOptionsMonitor 决定是否启动：
        // PostConfigure 回调中注册无效——ServiceProvider 构建后 IServiceCollection 修改不生效
        _services.AddHostedService<FailedEventRetryService>();
    }
}