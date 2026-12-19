// -----------------------------------------------------------------------
//  作者：Mud Studio  版权所有 (c) Mud Studio 2026   
//  Mud.Feishu 项目的版权、商标、专利和其他相关权利均受相应法律法规的保护。使用本项目应遵守相关法律法规和许可证的要求。
//  本项目主要遵循 MIT 许可证进行分发和使用。许可证位于源代码树根目录中的 LICENSE-MIT 文件。
//  不得利用本项目从事危害国家安全、扰乱社会秩序、侵犯他人合法权益等法律法规禁止的活动！任何基于本项目开发而产生的一切法律纠纷和责任，我们不承担任何责任！
// -----------------------------------------------------------------------

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mud.Feishu.Abstractions.EventHandlers;
using Mud.Feishu.Abstractions.Extensions;
using Mud.Feishu.Abstractions.Services;
using Mud.Feishu.WebSocket;
using System.Diagnostics.CodeAnalysis;
using Mud.Feishu.WebSocket.Handlers;
using Mud.Feishu.WebSocket.Services;
using System.Diagnostics.Metrics;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// 飞书WebSocket服务建造者，用于简化服务注册配置
/// </summary>
/// <remarks>
/// <b>调用约定</b>：必须调用 <see cref="Build"/> 才会注册<b>核心服务</b>
/// （<c>IFeishuWebSocketClient</c> / <c>IFeishuWebSocketManager</c> / 后台服务 / 健康检查 / 并发闸门）。
/// <para>
/// <b>半装配风险</b>：<see cref="ConfigureFrom"/> / <see cref="ConfigureOptions"/> /
/// <see cref="AddHandler{THandler}()"/> / <see cref="AddInterceptor{TInterceptor}()"/> 等方法会
/// <b>立即</b>向 <c>IServiceCollection</c> 写入描述符（Options 配置、处理器/拦截器注册），
/// 而核心服务只在 <see cref="Build"/> 中注册。因此"配好了但忘了 <c>Build()</c>"的结果**不是**"什么都没注册"，
/// 而是"处理器与拦截器已在容器内、但没有任何组件消费它们"——从宿主视角看是"WebSocket 静默不工作"。
/// </para>
/// <para>
/// 链式配置完成后请务必以 <c>.Build()</c> 收尾；<see cref="ConfigureFrom"/> 会记录一条 Debug
/// 级提示（本类型无法感知 <c>Build()</c> 是否被调用，仅做可观测性提示）。
/// </para>
/// </remarks>
public class FeishuWebSocketServiceBuilder
{
    private readonly IServiceCollection _services;
    private readonly List<Type> _handlerTypes = new();
    private readonly List<Type> _interceptorTypes = new();
    // 区分「类型注册」与「实例注册」两个集合。
    // 实例注册的处理器由 ScopedFeishuEventHandlerFactory 直接复用，不经过 DI 作用域解析，
    // 避免用户提供的实例被 DI 容器 Dispose。
    private readonly List<IFeishuEventHandler> _handlerInstances = new();
    private bool _configured = false;

    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="services">服务集合</param>
    internal FeishuWebSocketServiceBuilder(IServiceCollection services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        // 注册配置验证器
        _services.AddSingleton<IValidateOptions<FeishuWebSocketOptions>, FeishuWebSocketOptionsValidator>();
    }

    /// <summary>
    /// 从配置文件配置选项
    /// </summary>
    /// <param name="configuration">配置对象</param>
    /// <param name="sectionName">配置节名称，默认为"WebSocket"</param>
    /// <param name="appKey">应用键，默认为 "default"</param>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>
    /// 注意：使用此方法前需要先注册多应用支持（AddFeishuApp）。
    /// </remarks>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（Configure<TOptions>）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（Configure<TOptions>）在 AOT/动态代码生成环境下不可用")]
#endif
    public FeishuWebSocketServiceBuilder ConfigureFrom(
        IConfiguration configuration,
        string sectionName = "FeishuWebSocket",
        string appKey = "default")
    {
        if (configuration == null)
            throw new ArgumentNullException(nameof(configuration));
        if (string.IsNullOrWhiteSpace(appKey))
            throw new ArgumentException("应用键不能为空", nameof(appKey));

        var section = sectionName ?? "WebSocket";
        // 使用 IConfigurationSection 重载绑定，确保 IOptionsMonitor<T> 能正确接收配置变更通知
        _services.Configure<FeishuWebSocketOptions>(configuration.GetSection(section));
        // R4：配置 JSON 兼容——扁平重连/证书键回填到 Reconnect/Certificate。
        // R5.4/F7：改用 PostConfigure<IServiceProvider> 以便解析 ILogger（一次性告警），
        // 并保持「嵌套 Bind（上方 Configure）先执行、flat 回填后执行」的顺序。
        var legacySection = configuration.GetSection(section);
        _services.AddOptions<FeishuWebSocketOptions>().PostConfigure<IServiceProvider>((o, sp) =>
        {
            o.ApplyLegacyFlatKeys(legacySection, sp.GetService<ILogger<FeishuWebSocketOptions>>());
        });
        // 设置 AppKey 用于指标维度区分
        _services.Configure<FeishuWebSocketOptions>(o => o.AppKey = appKey);
        return this;
    }

    /// <summary>
    /// 使用委托配置选项
    /// </summary>
    /// <param name="configureOptions">配置选项的委托</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebSocketServiceBuilder ConfigureOptions(Action<FeishuWebSocketOptions> configureOptions)
    {
        if (configureOptions == null)
            throw new ArgumentNullException(nameof(configureOptions));

        _services.Configure(configureOptions);

        return this;
    }

    /// <summary>
    /// 添加事件处理器
    /// </summary>
    /// <typeparam name="THandler">处理器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebSocketServiceBuilder AddHandler<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        THandler>()
        where THandler : class, IFeishuEventHandler
    {
        _handlerTypes.Add(typeof(THandler));
        // 处理器注册为 Scoped：由 ScopedFeishuEventHandlerFactory 在每次事件分发时
        // 创建独立 IServiceScope 解析并释放，保证处理器及其 Scoped 依赖（如 DbContext）
        // 的生命周期与单个事件对齐（P0-7）。
        _services.AddScoped<IFeishuEventHandler, THandler>();
        _services.AddScoped<THandler>();
        return this;
    }

    /// <summary>
    /// 添加事件处理器实例
    /// </summary>
    /// <typeparam name="THandler">处理器类型</typeparam>
    /// <param name="handlerInstance">处理器实例</param>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>
    /// 用户提供的处理器实例不经过 DI 容器解析，
    /// 由 <see cref="ScopedFeishuEventHandlerFactory"/> 直接复用：
    /// 将实例注册为 Scoped 后，首个事件处理完成时 IServiceScope.Dispose
    /// 会连带释放用户实例（Captive Dependency 的反面：实例被容器意外回收）。
    /// </remarks>
    public FeishuWebSocketServiceBuilder AddHandler<THandler>(THandler handlerInstance)
        where THandler : class, IFeishuEventHandler
    {
        if (handlerInstance == null)
            throw new ArgumentNullException(nameof(handlerInstance));

        _handlerTypes.Add(typeof(THandler));
        _handlerInstances.Add(handlerInstance);
        // 不再将用户实例注册到 DI 容器，避免容器 Dispose 回收用户实例
        return this;
    }

    /// <summary>
    /// 添加事件处理器工厂
    /// </summary>
    /// <typeparam name="THandler">处理器类型</typeparam>
    /// <param name="handlerFactory">处理器工厂</param>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>
    /// 工厂委托注册为 Scoped，每次事件分发时由 DI 在独立作用域内调用，
    /// 与 Webhook 模块保持一致。
    /// </remarks>
    public FeishuWebSocketServiceBuilder AddHandler<THandler>(Func<IServiceProvider, THandler> handlerFactory)
        where THandler : class, IFeishuEventHandler
    {
        if (handlerFactory == null)
            throw new ArgumentNullException(nameof(handlerFactory));

        _handlerTypes.Add(typeof(THandler));
        _services.AddScoped<IFeishuEventHandler>(handlerFactory);
        _services.AddScoped<THandler>(handlerFactory);
        return this;
    }

    /// <summary>
    /// 添加事件拦截器
    /// </summary>
    /// <typeparam name="TInterceptor">拦截器类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebSocketServiceBuilder AddInterceptor<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TInterceptor>()
        where TInterceptor : class, IFeishuEventInterceptor
    {
        _interceptorTypes.Add(typeof(TInterceptor));
        // 注册为 Singleton：拦截器是横切关注点组件（日志/指标/审计），按约定无请求级状态。
        // 若注册为 Scoped，会被同样为 Singleton 的 IFeishuEventInterceptor[] 消费者
        // 从根容器解析，构成 Captive Dependency（Development 环境下启动即抛异常）。
        _services.AddSingleton<IFeishuEventInterceptor, TInterceptor>();
        _services.AddSingleton<TInterceptor>();
        return this;
    }

    /// <summary>
    /// 添加事件拦截器实例
    /// </summary>
    /// <typeparam name="TInterceptor">拦截器类型</typeparam>
    /// <param name="interceptorInstance">拦截器实例</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebSocketServiceBuilder AddInterceptor<TInterceptor>(TInterceptor interceptorInstance)
        where TInterceptor : class, IFeishuEventInterceptor
    {
        if (interceptorInstance == null)
            throw new ArgumentNullException(nameof(interceptorInstance));

        _interceptorTypes.Add(typeof(TInterceptor));
        _services.AddSingleton<IFeishuEventInterceptor>(_ => interceptorInstance);
        _services.AddSingleton<TInterceptor>(_ => interceptorInstance);
        return this;
    }

    /// <summary>
    /// 添加事件拦截器工厂
    /// </summary>
    /// <typeparam name="TInterceptor">拦截器类型</typeparam>
    /// <param name="interceptorFactory">拦截器工厂</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebSocketServiceBuilder AddInterceptor<TInterceptor>(Func<IServiceProvider, TInterceptor> interceptorFactory)
        where TInterceptor : class, IFeishuEventInterceptor
    {
        if (interceptorFactory == null)
            throw new ArgumentNullException(nameof(interceptorFactory));

        _interceptorTypes.Add(typeof(TInterceptor));
        _services.AddSingleton<IFeishuEventInterceptor>(interceptorFactory);
        _services.AddSingleton<TInterceptor>(interceptorFactory);
        return this;
    }

    /// <summary>
    /// 应用自定义配置操作
    /// </summary>
    /// <param name="configureAction">配置操作</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuWebSocketServiceBuilder Apply(Action<FeishuWebSocketServiceBuilder> configureAction)
    {
        if (configureAction == null)
            throw new ArgumentNullException(nameof(configureAction));

        configureAction(this);
        return this;
    }

    /// <summary>
    /// 注册失败事件存储：WS 事件处理业务失败时落盘（可审计、可对账）。
    /// </summary>
    /// <typeparam name="TStore">存储实现类型</typeparam>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>
    /// TryAdd 语义：宿主已自行注册 <see cref="IFailedEventStore"/> 时，本方法不覆盖。
    /// <b>未注册时为 no-op</b>（零破坏）——与 Webhook 不同，WS 不会默认注册
    /// 内存实现（落盘纯增益，默认开启会静默改变行为）；
    /// 重试主路径仍是服务端重发（ACK 500），宿主可自行消费 <see cref="IFailedEventStore"/> 实现重放。
    /// </remarks>
    public FeishuWebSocketServiceBuilder AddFailedEventStore<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TStore>()
        where TStore : class, IFailedEventStore
    {
        _services.TryAddSingleton<IFailedEventStore, TStore>();
        return this;
    }

    /// <summary>
    /// 注册失败事件存储实例。
    /// </summary>
    /// <param name="store">存储实例</param>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>TryAdd 语义见 <see cref="AddFailedEventStore{TStore}"/>。</remarks>
    public FeishuWebSocketServiceBuilder AddFailedEventStore(IFailedEventStore store)
    {
        if (store == null)
            throw new ArgumentNullException(nameof(store));

        _services.TryAddSingleton(store);
        return this;
    }

    /// <summary>
    /// 构建并注册服务
    /// </summary>
    /// <returns>服务集合，支持链式调用</returns>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式System.Text.Json序列化在裁剪下无法静态分析目标类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式System.Text.Json序列化在 AOT/动态代码生成环境下不可用")]
#endif
    public IServiceCollection Build()
    {
        if (_configured)
            throw new InvalidOperationException("Build() 方法只能调用一次");

        // R5.4/F8：核心服务已注册（典型为第二次 CreateFeishuWebSocketServiceBuilder(...).Build()）。
        // 此前会静默重复注册 IFeishuWebSocketClient/后台服务并覆盖同一未命名 Options → 此处改为显式失败。
        if (_services.Any(s => s.ServiceType == typeof(IFeishuWebSocketClient)))
        {
            throw new InvalidOperationException(
                "WebSocket 核心服务已注册（IFeishuWebSocketClient 已存在）。" +
                "禁止重复调用 CreateFeishuWebSocketServiceBuilder(...).Build()——" +
                "多次构建会覆盖同一未命名 FeishuWebSocketOptions 并重复注册核心服务/后台服务。");
        }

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
    }

    /// <summary>
    /// 注册服务
    /// </summary>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式System.Text.Json序列化在裁剪下无法静态分析目标类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式System.Text.Json序列化在 AOT/动态代码生成环境下不可用")]
#endif
    private void RegisterServices()
    {
        // 注册事件处理器工厂
        RegisterEventHandlerFactory();

        // 注册核心服务
        RegisterCoreServices();
    }

    /// <summary>
    /// 注册事件处理器工厂
    /// </summary>
    /// <remarks>
    /// P0-7 修复：此前这里在 Singleton 工厂委托中直接通过根容器解析 Scoped 的
    /// <see cref="IFeishuEventHandler"/>，构成 Captive Dependency：
    /// Development 环境（默认开启 <c>ValidateScopes</c>）下应用启动即抛异常；
    /// 其它环境下处理器被单例永久持有，Scoped 依赖（如 DbContext）生命周期与实例均被破坏。
    /// 现改为注册 <see cref="ScopedFeishuEventHandlerFactory"/>，
    /// 由其在每次事件分发时创建并释放 <see cref="IServiceScope"/>。
    /// </remarks>
    private void RegisterEventHandlerFactory()
    {
        var defaultHandlerType = _handlerTypes.FirstOrDefault();
        var handlerTypes = _handlerTypes.ToArray();
        var handlerInstances = _handlerInstances.ToArray();

        // 先以具体类型注册（供本模块连接装配精确解析），接口注册转发到同一实例：
        // 否则 IFeishuEventHandlerFactory 的最终归属由「谁最后注册」决定——Webhook 模块注册的是
        // Scoped 的 DefaultFeishuEventHandlerFactory，两个模块共存时 WebSocket 侧可能拿到它，
        // 事件类型不在其处理器表里 → 静默丢事件。
        _services.AddSingleton(serviceProvider =>
        {
            var logger = serviceProvider.GetRequiredService<ILogger<ScopedFeishuEventHandlerFactory>>();
            var scopeFactory = serviceProvider.GetRequiredService<IServiceScopeFactory>();
            // P1-3（R2）：Monitor 一并传入工厂——门控实时读取 CurrentValue，配置热更即时生效；
            // 初始值仍读 CurrentValue 作为快照回退（Monitor 不可用的直构/测试场景）。
            var optionsMonitor = serviceProvider.GetService<IOptionsMonitor<FeishuWebSocketOptions>>();
            var ignoreUnknown = optionsMonitor?.CurrentValue.IgnoreUnknownEventTypes ?? false;
            return new ScopedFeishuEventHandlerFactory(
                logger, scopeFactory, handlerTypes, defaultHandlerType, handlerInstances, ignoreUnknown, optionsMonitor);
        });
        _services.AddSingleton<IFeishuEventHandlerFactory>(serviceProvider =>
            serviceProvider.GetRequiredService<ScopedFeishuEventHandlerFactory>());

        // 注册事件拦截器集合（单例，按建造者登记顺序排序）
        // 说明：拦截器是横切关注点组件（日志、指标、审计），按约定无请求级状态，
        // 因此注册为 Singleton；若注册为 Scoped 会与 Singleton 消费者构成 Captive Dependency。
        //
        // 拦截器排序"只用于排序，不做过滤"：
        // 若实现为 .Where(Contains).OrderBy(IndexOf)，即**只保留**经 AddInterceptor<T>()
        // 显式登记的类型。宿主若直接用
        // `services.AddSingleton<IFeishuEventInterceptor, MyInterceptor>()` 注册（完全合法的 DI 用法，
        // 文档也常这么示例），其拦截器会被**静默丢弃**——不报错、不告警，只是审计/日志拦截器不生效。
        //
        // 未登记的类型排在已登记类型之后（保持已登记类型的相对顺序稳定），
        // 所有容器内可见的 IFeishuEventInterceptor 都会被装配。
        //
        // ⚠️ 只枚举**非 Scoped** 描述符：本集合是 Singleton，从根容器解析 Scoped 拦截器
        // （Webhook 模块的 AddInterceptor 注册为 Scoped）会在 ValidateScopes 下启动即抛异常，
        // 非校验模式下则形成 captive dependency。Scoped 拦截器归其所属通道的作用域集合消费。
        _services.AddSingleton<IFeishuEventInterceptor[]>(serviceProvider =>
        {
            return _services
                .Where(static d => d.ServiceType == typeof(IFeishuEventInterceptor)
                    && d.Lifetime != ServiceLifetime.Scoped)
                .Select(d => ResolveInterceptor(serviceProvider, d))
                .Where(static i => i is not null)
                .Cast<IFeishuEventInterceptor>()
                .OrderBy(i =>
                {
                    var index = _interceptorTypes.IndexOf(i.GetType());
                    return index < 0 ? int.MaxValue : index;   // 未登记项排到末尾（OrderBy 稳定排序保持原有相对顺序）
                })
                .ToArray();
        });
    }

    /// <summary>
    /// 按描述符解析拦截器实例（不经「服务类型二次查找」——那会命中其它模块注册的同类型描述符）。
    /// </summary>
    /// <param name="serviceProvider">根服务提供者。</param>
    /// <param name="descriptor">非 Scoped 的拦截器描述符。</param>
    /// <returns>拦截器实例；描述符形态不含实现类型时返回 <see langword="null"/>。</returns>
    private static IFeishuEventInterceptor? ResolveInterceptor(IServiceProvider serviceProvider, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IFeishuEventInterceptor instance)
            return instance;

        if (descriptor.ImplementationFactory is not null)
            return descriptor.ImplementationFactory(serviceProvider) as IFeishuEventInterceptor;

        return descriptor.ImplementationType is null
            ? null
            : ActivatorUtilities.GetServiceOrCreateInstance(serviceProvider, descriptor.ImplementationType) as IFeishuEventInterceptor;
    }

    /// <summary>
    /// 解析并校验 WebSocket 连接绑定的应用键。
    /// </summary>
    /// <remarks>
    /// 一条 WebSocket 连接只能绑定一个应用：单应用模式自动解析默认应用键，
    /// 多应用模式必须显式配置 <see cref="FeishuWebSocketOptions.AppKey"/>，否则启动期即失败。
    /// 未注册 <see cref="IFeishuAppManager"/> 的旧单上下文场景保持原样（不解析）。
    /// </remarks>
    private static FeishuWebSocketOptions ResolveAppKeyAndValidate(
        IServiceProvider serviceProvider,
        FeishuWebSocketOptions options)
    {
        var appManager = serviceProvider.GetService<IFeishuAppManager>();
        if (appManager == null)
            return options;

        var configured = appManager.ConfiguredAppKeys;

        if (!string.IsNullOrWhiteSpace(options.AppKey))
        {
            if (!configured.Contains(options.AppKey!, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    $"FeishuWebSocket:AppKey '{options.AppKey}' 未在已配置的应用中注册。");
            }

            return options;
        }

        if (configured.Count > 1)
        {
            throw new InvalidOperationException(
                "多应用模式下必须显式配置 FeishuWebSocket:AppKey（一条 WebSocket 连接只能绑定一个应用）。");
        }

        options.AppKey = appManager.DefaultAppKey ?? configured.FirstOrDefault();
        return options;
    }

    /// <summary>
    /// 注册核心服务
    /// </summary>
    private void RegisterCoreServices()
    {
#if NET8_0_OR_GREATER
        // P1-9 修复：必须在任何 JSON 序列化/反序列化发生之前，
        // 将 WebSocketJsonContext 合并到 FeishuJsonDefaults 的 resolver 链。
        // 此前该调用在本模块内缺失（Webhook 模块已在 Builder 内调用），
        // 导致 AuthResponseMessage / PingMessage / PongMessage 等协议类型在
        // net8+ 上只能落到反射兜底，Native AOT/Trimming 下存在失败风险。
        Mud.Feishu.WebSocket.Extensions.FeishuWebSocketJsonResolverExtensions.ConfigureWebSocketResolver();
#endif

        // 注册事件去重服务（单例，根据 EventDeduplication.Mode 选择实现）
        // C1：FeishuDeduplication 新节存在时 Mode/Ttl 字段级优先
        if (!_services.Any(s => s.ServiceType == typeof(IFeishuEventDeduplicator)))
        {
            _services.AddFeishuDeduplicationOptions();
            _services.AddSingleton<IFeishuEventDeduplicator>(serviceProvider =>
            {
                var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();
                var options = serviceProvider.GetRequiredService<IOptionsMonitor<FeishuWebSocketOptions>>().CurrentValue;
                var unified = serviceProvider.GetService<IOptions<Mud.Feishu.Abstractions.Configuration.FeishuDeduplicationOptions>>()?.Value;
                var unifiedActive = unified is { IsConfiguredFromConfiguration: true };

                var mode = unifiedActive
                    ? (unified!.Mode ?? Mud.Feishu.Abstractions.Configuration.FeishuDeduplicationOptions.ModeInMemory)
                    : options.EventDeduplication.Mode.ToString();

                // R5.4/F6：Profile 在 WS 侧此前完全失效（回落只读 EventDeduplication.*）。
                // 统一节激活时改用 ResolveEventTtl()/ResolveEventProcessingTimeout()——
                // 其内部已实现「字段级覆盖 > Profile 预设」。
                var cacheExpiration = unifiedActive
                    ? unified!.ResolveEventTtl()
                    : options.EventDeduplication.CacheExpiration;
                var cleanupInterval = unifiedActive && unified!.Event?.CleanupInterval is { } uCl && uCl > TimeSpan.Zero
                    ? uCl
                    : options.EventDeduplication.CleanupInterval;
                var processingTimeout = unifiedActive
                    ? unified!.ResolveEventProcessingTimeout()
                    : options.EventDeduplication.ProcessingTimeout;
                var maxCacheSize = unifiedActive && unified!.Event?.MaxCacheSize is { } uMs
                    ? uMs
                    : options.EventDeduplication.MaxCacheSize;

                // None 模式：注册空实现，不进行去重
                if (string.Equals(mode, "None", StringComparison.OrdinalIgnoreCase)
                    || (!unifiedActive && mode == EventDeduplicationMode.None.ToString()))
                {
                    var noopLogger = loggerFactory.CreateLogger<NoopFeishuEventDeduplicator>();
                    return new NoopFeishuEventDeduplicator(noopLogger);
                }

                var logger = loggerFactory.CreateLogger<FeishuEventDeduplicator>();

                // Distributed 模式：检测是否已注册分布式实现，未注册时记录警告并降级为内存实现
                if (string.Equals(mode, "Distributed", StringComparison.OrdinalIgnoreCase)
                    || (!unifiedActive && mode == EventDeduplicationMode.Distributed.ToString()))
                {
                    logger.LogWarning(
                        "EventDeduplication.Mode=Distributed 但未注册 IFeishuEventDeduplicator 的分布式实现，降级为内存去重。" +
                        "请通过 services.AddSingleton<IFeishuEventDeduplicator, RedisFeishuEventDistributedDeduplicator>() 注册 Redis 实现");
                }

                return new FeishuEventDeduplicator(
                    logger,
                    cacheExpiration,
                    cleanupInterval,
                    processingTimeout,
                    maxCacheSize);
            });
        }

        // 注册SeqID去重服务（单例，如果未手动注册则使用内存实现）
        if (!_services.Any(s => s.ServiceType == typeof(IFeishuSeqIDDeduplicator)))
        {
            _services.AddSingleton<IFeishuSeqIDDeduplicator, FeishuSeqIDDeduplicator>();
        }

        // E（2026-10-28）：WebSocket 侧补齐应用键来源（连接级常量语义）——
        // 此前仅 Webhook 通道注册，会话式事件处理器在 WS 宿主拿不到 CurrentAppKey，
        // 多应用装配下会话请求全部落入 fail-fast。
        // 现在以 IAppKeyFallbackProvider 形式接入基础层的统一 IAppKeyAccessor（AsyncLocal 优先），
        // 不再与 Webhook 争抢 IAppKeyAccessor 的注册（TryAdd 下先注册者胜出会让另一通道恒空）。
        // 未接 AddFeishuApp（无统一访问器）时回退为本类直连 IAppKeyAccessor。
        _services.TryAddSingleton<WebSocketAppKeyAccessor>(sp =>
            new WebSocketAppKeyAccessor(sp.GetRequiredService<IOptionsMonitor<FeishuWebSocketOptions>>()));
        _services.TryAddSingleton<IAppKeyFallbackProvider>(sp => sp.GetRequiredService<WebSocketAppKeyAccessor>());
        _services.TryAddSingleton<IAppKeyAccessor>(sp => sp.GetRequiredService<WebSocketAppKeyAccessor>());

        // 注册重连策略（单例，如果未手动注册则使用指数退避策略）
        if (!_services.Any(s => s.ServiceType == typeof(IReconnectStrategy)))
        {
            _services.AddSingleton<IReconnectStrategy>(serviceProvider =>
            {
                var options = serviceProvider.GetRequiredService<IOptionsMonitor<FeishuWebSocketOptions>>().CurrentValue;
                var logger = serviceProvider.GetService<ILogger<ExponentialBackoffReconnectStrategy>>();
                return new ExponentialBackoffReconnectStrategy(options, logger);
            });
        }

        // 注册重连协调器（单例）
        _services.AddSingleton<IReconnectionOrchestrator>(serviceProvider =>
        {
            var logger = serviceProvider.GetRequiredService<ILogger<ReconnectionOrchestrator>>();
            var strategy = serviceProvider.GetRequiredService<IReconnectStrategy>();
            var manager = serviceProvider.GetRequiredService<IFeishuWebSocketManager>();
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<FeishuWebSocketOptions>>().CurrentValue;
            return new ReconnectionOrchestrator(logger, strategy, manager, options);
        });

        // 注册SessionManager（单例）
        if (!_services.Any(s => s.ServiceType == typeof(SessionManager)))
        {
            _services.AddSingleton<SessionManager>(serviceProvider =>
            {
                var logger = serviceProvider.GetRequiredService<ILogger<SessionManager>>();
                var options = serviceProvider.GetRequiredService<IOptionsMonitor<FeishuWebSocketOptions>>().CurrentValue;
                return new SessionManager(logger, options);
            });
        }

        // 注册MessageSequenceValidator（单例）
        if (!_services.Any(s => s.ServiceType == typeof(MessageSequenceValidator)))
        {
            _services.AddSingleton<MessageSequenceValidator>(serviceProvider =>
            {
                var logger = serviceProvider.GetRequiredService<ILogger<MessageSequenceValidator>>();
                var options = serviceProvider.GetRequiredService<IOptionsMonitor<FeishuWebSocketOptions>>().CurrentValue;
                return new MessageSequenceValidator(logger, options);
            });
        }

        // 注册并发控制服务（背压闸门），与 Webhook 模块对齐
        _services.AddSingleton<FeishuWebSocketConcurrencyService>();
        _services.AddHostedService<FeishuWebSocketConcurrencyService>(
            serviceProvider => serviceProvider.GetRequiredService<FeishuWebSocketConcurrencyService>());

        // 注册WebSocket客户端
        // 注入 IOptionsMonitor<FeishuWebSocketOptions>，保证配置热更新一致性：
        // 一次性捕获 CurrentValue 会使 FeishuWebSocketManager 每次读取到陈旧值。
        // 说明：该 AddSingleton 工厂 lambda 无法直接添加 Requires 标注，此处用 pragma 屏蔽
        // FeishuWebSocketClient 构造函数（带标注）反射式序列化的 IL 警告。
#pragma warning disable IL2026, IL3050
        _services.AddSingleton<IFeishuWebSocketClient>(serviceProvider =>
        {
            var logger = serviceProvider.GetRequiredService<ILogger<FeishuWebSocketClient>>();
            var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();
            // 解析本模块自己的工厂（具体类型），不取共享接口——Webhook 模块也会注册该接口，
            // 最终归属随注册顺序漂移，取到 Webhook 的处理器表会静默丢事件。
            var eventHandlerFactory = serviceProvider.GetRequiredService<ScopedFeishuEventHandlerFactory>();
            var interceptors = serviceProvider.GetRequiredService<IFeishuEventInterceptor[]>();
            // 传入 IOptionsMonitor 而非 CurrentValue 快照
            var optionsMonitor = serviceProvider.GetRequiredService<IOptionsMonitor<FeishuWebSocketOptions>>();
            // 连接级应用绑定：单应用自动解析，多应用必须显式配置（未配置即 fail-fast）。
            var options = ResolveAppKeyAndValidate(serviceProvider, optionsMonitor.CurrentValue);
            var seqIdDeduplicator = serviceProvider.GetService<IFeishuSeqIDDeduplicator>();
            var sessionManager = serviceProvider.GetService<SessionManager>();
            var sequenceValidator = serviceProvider.GetService<MessageSequenceValidator>();
            // 注入事件级去重器：FeishuWebSocketClient 不接受该依赖时，
            // EventDeduplication 配置（默认 InMemory）在 WebSocket 路径上完全失效。
            var eventDeduplicator = serviceProvider.GetService<IFeishuEventDeduplicator>();
            // 注入并发控制服务
            var concurrencyService = serviceProvider.GetRequiredService<FeishuWebSocketConcurrencyService>();
            // 注入统一去重中间件（可选）
            var unifiedDedupMiddleware = serviceProvider.GetService<IUnifiedDeduplicationMiddleware>();
            // 失败事件存储（可选；未注册时 GetService 返回 null，为 no-op）
            var failedEventStore = serviceProvider.GetService<IFailedEventStore>();
            return new FeishuWebSocketClient(
                logger, eventHandlerFactory, loggerFactory,
                eventDeduplicator, interceptors, options: options,
                seqIdDeduplicator, sessionManager, sequenceValidator,
                concurrencyService, optionsMonitor, unifiedDedupMiddleware,
                failedEventStore: failedEventStore);
        });
#pragma warning restore IL2026, IL3050

        // 注册WebSocket管理器
        _services.AddSingleton<IFeishuWebSocketManager, FeishuWebSocketManager>();

        // P1-5/P1-6 修复：WebSocket 指标观察器在 FeishuWebSocketHostedService 中初始化，
        // 以便从 IOptionsMonitor<FeishuWebSocketOptions> 解析实际 AppKey，
        // 避免此处硬编码 "websocket" 字面量导致多应用指标无法区分。
        // 此处仅注册服务，观察器赋值延迟到 hosted service 构造时执行（DI 已就绪）。

        // P1-8 修复：AddHostedService<T>() 只会注册 IHostedService→T 的描述符，
        // MS.DI 不会按具体类型 T 解析。FeishuWebSocketHealthCheck 的构造函数依赖
        // 具体类型 FeishuWebSocketHostedService，若不显式注册该实现类型，
        // 解析健康检查时必然抛 "Unable to resolve service for type ..."。
        // 这里先注册实现类型，再让 AddHostedService 复用同一实例，保证单例唯一。
        _services.AddSingleton<FeishuWebSocketHostedService>(serviceProvider =>
        {
            var logger = serviceProvider.GetRequiredService<ILogger<FeishuWebSocketHostedService>>();
            var manager = serviceProvider.GetRequiredService<IFeishuWebSocketManager>();
            var orchestrator = serviceProvider.GetRequiredService<IReconnectionOrchestrator>();
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<FeishuWebSocketOptions>>();
            var concurrency = serviceProvider.GetRequiredService<FeishuWebSocketConcurrencyService>();
            return new FeishuWebSocketHostedService(logger, manager, orchestrator, options, concurrency);
        });
        _services.AddHostedService<FeishuWebSocketHostedService>(
            serviceProvider => serviceProvider.GetRequiredService<FeishuWebSocketHostedService>());

        // 注册健康检查（全目标框架可用）
        // F2/F3：健康检查依赖 IReconnectionOrchestrator 获取熔断状态
        _services.AddSingleton<FeishuWebSocketHealthCheck>(serviceProvider =>
        {
            var hostedService = serviceProvider.GetRequiredService<FeishuWebSocketHostedService>();
            var orchestrator = serviceProvider.GetRequiredService<IReconnectionOrchestrator>();
            var logger = serviceProvider.GetService<ILogger<FeishuWebSocketHealthCheck>>();
            return new FeishuWebSocketHealthCheck(hostedService, orchestrator, logger);
        });
    }
}