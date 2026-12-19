// -----------------------------------------------------------------------
//  作者：Mud Studio  版权所有 (c) Mud Studio 2026
//  Mud.Feishu 项目的版权、商标、专利和其他相关权利均受相应法律法规的保护。使用本项目应遵守相关法律法规和许可证的要求。
//  本项目主要遵循 MIT 许可证进行分发和使用。许可证位于源代码树根目录中的 LICENSE-MIT 文件。
//  不得利用本项目从事危害国家安全、扰乱社会秩序、侵犯他人合法权益等法律法规禁止的活动！任何基于本项目开发而产生的一切法律纠纷和责任，我们不承担任何责任！
// -----------------------------------------------------------------------

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Mud.Feishu.Abstractions;
using Mud.Feishu.Abstractions.Authentication.MultiApp;
using Mud.HttpUtils;
using System.Diagnostics.CodeAnalysis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// 飞书多应用服务注册扩展
/// </summary>
/// <remarks>
/// 提供多飞书应用支持的服务注册扩展方法。
/// 支持从配置文件加载或通过代码配置两种方式。
/// </remarks>
public static class FeishuMultiAppExtensions
{
    /// <summary>
    /// 注册飞书多应用支持（从配置文件加载）
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="configuration">配置对象</param>
    /// <param name="sectionName">配置节名称，默认为"FeishuApps"</param>
    /// <returns>服务集合实例，支持链式调用</returns>
    /// <exception cref="ArgumentNullException">当参数为null时抛出</exception>
    /// <exception cref="InvalidOperationException">当配置无效时抛出</exception>
    /// <remarks>
    /// 热更新：经 <c>IOptionsMonitor&lt;List&lt;FeishuAppConfig&gt;&gt;</c> 绑定，<see cref="IFeishuAppManager"/> 订阅 <c>OnChange</c>
    /// （默认开启，由 <see cref="FeishuAppOptions.EnableConfigReload"/> 控制）：新增/更新/删除应用与默认应用切换同步生效。
    /// <para>生效边界：<c>AppId</c>/<c>AppSecret</c>/<c>IsDefault</c> 重建上下文即生效；<c>BaseUrl</c>/<c>TimeOut</c>
    /// 固化在命名客户端注册中，需重建客户端才完全生效。</para>
    /// </remarks>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    public static IServiceCollection AddFeishuApp(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = "FeishuApps")
    {
        return services.AddFeishuApp(
             validateConfig: null,
             configuration: configuration,
             sectionName: sectionName);
    }

    /// <summary>
    /// 注册飞书多应用支持（从配置文件加载）
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="configuration">配置对象</param>
    /// <param name="sectionName">配置节名称，默认为"FeishuApps"</param>
    /// <param name="validateConfig">配置验证委托</param>
    /// <returns>服务集合实例，支持链式调用</returns>
    /// <exception cref="ArgumentNullException">当参数为null时抛出</exception>
    /// <exception cref="InvalidOperationException">当配置无效时抛出</exception>
    /// <remarks>
    /// 热更新与生效边界的语义与配置节绑定重载一致；本重载额外接受 <paramref name="validateConfig"/> 委托，
    /// 在绑定后逐应用校验配置，校验不通过时抛 <see cref="InvalidOperationException"/>。
    /// </remarks>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    public static IServiceCollection AddFeishuApp(
        this IServiceCollection services,
        Action<List<FeishuAppConfig>>? validateConfig,
        IConfiguration configuration,

        string sectionName = "FeishuApps")
    {
        if (services == null)
            throw new ArgumentNullException(nameof(services));
        if (configuration == null)
            throw new ArgumentNullException(nameof(configuration));

        DetectAndWarnSingleAppRegistration(services);

        var configs = new List<FeishuAppConfig>();
        var section = configuration.GetSection(sectionName);
        section.Bind(configs);
        // 扁平旧键（TimeOut/Retry*/CircuitBreaker*）回填嵌套属性，兼容历史配置
        var children = section.GetChildren().ToList();
        for (var i = 0; i < children.Count && i < configs.Count; i++)
            configs[i].ApplyLegacyFlatKeys(children[i]);

        ValidateAndSetDefaultApp(configs);
        validateConfig?.Invoke(configs);

        // 顺序即契约：基础服务（命名 HttpClient / 认证 API）必须先于核心服务注册（TryAdd 先注册者胜出）。
        services.AddFeishuAppBaseServices(configs, configuration);

        // 仅 AddOptions<FeishuAppOptions>() 不绑定配置节：6 个行为开关必须经该节下发。
        RegisterFeishuAppOptionsBinding(services, configuration);

        RegisterCoreServices(services, configs, configuration, sectionName);
        return services;
    }

    /// <summary>
    /// 把 <c>FeishuAppOptions</c> 绑定到 <c>FeishuAppOptions</c> 配置节，并注册启动期校验器。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configuration">宿主配置。</param>
    /// <remarks>
    /// 必须用委托式 <c>Configure</c>：<c>Configure&lt;T&gt;(IConfiguration)</c> 重载的反射绑定调用点
    /// 无法被配置绑定源生成器拦截，会破坏严格 AOT 冒烟（IL2026/IL3050），故本方法及其调用方必须
    /// 带 <c>RequiresUnreferencedCode</c> / <c>RequiresDynamicCode</c> 标注。
    /// 不注册 <c>IOptionsChangeTokenSource</c>：本类型全部属性都是启动快照，没有 <c>IOptionsMonitor</c> 消费方。
    /// </remarks>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    private static void RegisterFeishuAppOptionsBinding(IServiceCollection services, IConfiguration configuration)
    {
        var appOptionsSection = configuration.GetSection(FeishuAppOptions.SectionName);
        services.Configure<FeishuAppOptions>(options => appOptionsSection.Bind(options));

        services.TryAddSingleton<IValidateOptions<FeishuAppOptions>, FeishuAppOptionsValidator>();

#if NET6_0_OR_GREATER
        // net6+ 在宿主启动期即校验（fail-fast）；netstandard2.0 无 ValidateOnStart，退化为首次解析时校验。
        services.AddOptions<FeishuAppOptions>().ValidateOnStart();
#endif
    }

    /// <summary>
    /// 检测并警告单应用模式注册
    /// </summary>
    /// <remarks>
    /// 桥接注册使用 <c>TryAddSingleton</c>，因此单应用模式的注册实际会优先生效而非被忽略，
    /// 结果是多应用模式的默认应用令牌管理器桥接可能被跳过。
    /// </remarks>
    private static void DetectAndWarnSingleAppRegistration(IServiceCollection services)
    {
        var hasTenantTokenManager = services.Any(s =>
            s.ServiceType == typeof(ITenantTokenManager) ||
            s.ServiceType == typeof(IAppTokenManager) ||
            s.ServiceType == typeof(IUserTokenManager));

        if (hasTenantTokenManager)
        {
            // ConfigureServices 阶段容器尚未构建，Console.Error 是唯一可靠通道
            // （Debug.WriteLine 在 Release 下会被裁掉）。
            Console.Error.WriteLine(
                "[MudFeishu] 检测到已注册单应用模式的TokenManager。多应用模式已启用，由于使用 TryAddSingleton 语义，" +
                "单应用模式的TokenManager将优先生效（而非被忽略），可能导致多应用模式下默认应用令牌管理器桥接注册被跳过。" +
                "建议移除 AddTokenManagers() 等单应用API的调用，统一使用多应用模式。" +
                "如需按应用键获取令牌管理器，请使用 IFeishuTokenManagerResolver。" +
                "请参考文档: https://github.com/mudtools/MudFeishu/wiki/Multi-App-Migration");
        }
    }

    /// <summary>
    /// 注册飞书多应用支持（使用代码配置）
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="configure">配置委托</param>
    /// <returns>服务集合实例，支持链式调用</returns>
    /// <exception cref="ArgumentNullException">当参数为null时抛出</exception>
    /// <exception cref="InvalidOperationException">当配置无效时抛出</exception>
    /// <remarks>
    /// 声明式配置入口，用法见 <see cref="FeishuAppConfigBuilder"/>。
    /// </remarks>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    public static IServiceCollection AddFeishuApp(
        this IServiceCollection services,
        Action<FeishuAppConfigBuilder> configure)
    {
        if (services == null)
            throw new ArgumentNullException(nameof(services));
        if (configure == null)
            throw new ArgumentNullException(nameof(configure));

        var builder = new FeishuAppConfigBuilder();
        configure(builder);
        var configs = builder.Build();

        // 统一走 List 重载，避免两条注册链漂移。
        return services.AddFeishuApp(configs);
    }

    /// <summary>
    /// 注册飞书多应用支持（使用预构建的配置列表）
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="configs">应用配置列表</param>
    /// <returns>服务集合实例，支持链式调用</returns>
    /// <exception cref="ArgumentNullException">当参数为null时抛出</exception>
    /// <exception cref="InvalidOperationException">当配置无效时抛出</exception>
    /// <remarks>
    /// 用于以代码构建配置的场景，字段语义见 <see cref="FeishuAppConfig"/>。
    /// </remarks>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    public static IServiceCollection AddFeishuApp(
        this IServiceCollection services,
        List<FeishuAppConfig> configs)
    {
        if (services == null)
            throw new ArgumentNullException(nameof(services));
        if (configs == null)
            throw new ArgumentNullException(nameof(configs));

        // 必须先于 AddFeishuAppBaseServices：后者按 IsDefault 决定 setAsDefault，
        // 未确定时全部 HttpClient 会以 setAsDefault:false 注册，默认 IEnhancedHttpClient 不会被绑定。
        ValidateAndSetDefaultApp(configs);

        // 顺序即契约：基础服务（命名 HttpClient / 认证 API）必须先于核心服务注册（TryAdd 先注册者胜出）。
        services.AddFeishuAppBaseServices(configs);

        RegisterCoreServices(services, configs);

        return services;
    }

    /// <summary>
    /// 注册飞书多应用支持，使用自定义的 <see cref="FeishuAppManager"/> 实现类型。
    /// </summary>
    /// <typeparam name="TAppManager">自定义应用管理器类型，必须继承 <see cref="FeishuAppManager"/>。</typeparam>
    /// <param name="services">服务集合。</param>
    /// <param name="configs">应用配置列表。</param>
    /// <returns>服务集合实例，支持链式调用。</returns>
    /// <exception cref="ArgumentNullException">当参数为 null 时抛出。</exception>
    /// <remarks>
    /// 允许继承 <see cref="FeishuAppManager"/> 并覆盖 <c>CreateAppContext</c>，
    /// 以提供自定义 <see cref="IFeishuAppContext"/> 实现（审计日志、动态配置等）。
    /// </remarks>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    public static IServiceCollection AddFeishuApp<
#if NET6_0_OR_GREATER
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TAppManager>(
        this IServiceCollection services,
        List<FeishuAppConfig> configs)
        where TAppManager : FeishuAppManager
    {
        if (services == null)
            throw new ArgumentNullException(nameof(services));
        if (configs == null)
            throw new ArgumentNullException(nameof(configs));

        ValidateAndSetDefaultApp(configs);
        services.AddFeishuAppBaseServices(configs);

        // 自定义 AppManager 覆盖默认注册，构造参数与 FeishuAppManager 一致。
        services.AddSingleton<IFeishuAppManager>(sp =>
            (TAppManager)ActivatorUtilities.CreateInstance(sp, typeof(TAppManager), configs, sp.GetRequiredService<ILogger<TAppManager>>()));

        RegisterCoreServicesWithoutAppManager(services, configs);

        return services;
    }

    /// <summary>
    /// 注册核心服务（应用管理器、令牌管理器解析器、默认应用上下文、配置、桥接注册）
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="configs">应用配置列表</param>
    /// <param name="configuration">可选的 IConfiguration 实例，用于绑定 IOptionsMonitor 支持</param>
    /// <param name="sectionName">配置节名称，当提供 configuration 时使用</param>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    private static void RegisterCoreServices(IServiceCollection services, List<FeishuAppConfig> configs, IConfiguration? configuration = null, string? sectionName = null)
    {
#if NET6_0_OR_GREATER
        // net6+：由 FeishuTokenRegistrationService（IHostedService）在启动时注册令牌管理器。
        services.AddSingleton<FeishuAppManager>(sp => new FeishuAppManager(
            sp,
            configs,
            sp.GetRequiredService<ILogger<FeishuAppManager>>()));
#else
        // netstandard2.0 无 IHostedService 生命周期：在工厂内注册令牌，且只注册默认应用
        // （GetAllApps() 会强制实例化全部应用，破坏懒加载）；其余应用在运行时按需注册。
        services.AddSingleton<FeishuAppManager>(sp =>
        {
            var appManager = new FeishuAppManager(
                sp,
                configs,
                sp.GetRequiredService<ILogger<FeishuAppManager>>());

            var refreshService = sp.GetService<ITokenRefreshBackgroundService>();
            if (refreshService != null)
            {
                try
                {
                    var defaultApp = appManager.GetDefaultApp();
                    refreshService.RegisterTokenManager(defaultApp.TenantTokenManager, $"tenant:{defaultApp.Config.AppKey}");
                    refreshService.RegisterTokenManager(defaultApp.AppTokenManager, $"app:{defaultApp.Config.AppKey}");
                }
                catch (InvalidOperationException)
                {
                    // 默认应用尚未配置或创建失败时忽略，令牌退化为懒加载刷新。
                }
            }
            else
            {
                Console.Error.WriteLine(
                    "[MudFeishu] 警告：ITokenRefreshBackgroundService 未注册，令牌将不会进行后台主动刷新。" +
                    "请在 AddFeishuApp 之前调用 AddTokenRefreshBackgroundService() 注册后台刷新服务，" +
                    "或确保 AddFeishuAppBaseServices 中的 AddTokenRefreshBackgroundService() 调用未被跳过。");
            }

            return appManager;
        });
#endif
        // 具体类型与接口必须解析到同一单例（测试与 FeishuAppManager 特有方法依赖具体类型）。
        services.AddSingleton<IFeishuAppManager>(sp => sp.GetRequiredService<FeishuAppManager>());

        RegisterCoreServicesWithoutAppManager(services, configs, configuration, sectionName);
    }

    /// <summary>
    /// 注册核心服务中除 IFeishuAppManager 之外的依赖项。
    /// 供 <see cref="RegisterCoreServices"/> 和 <see cref="AddFeishuApp{TAppManager}"/> 共用。
    /// </summary>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    private static void RegisterCoreServicesWithoutAppManager(IServiceCollection services, List<FeishuAppConfig> configs, IConfiguration? configuration = null, string? sectionName = null)
    {
        RegisterAppContextAndOptionsPipeline(services, configs, configuration, sectionName);
        RegisterTokenBridges(services);
    }

    /// <summary>
    /// 注册默认应用上下文桥接，以及 <c>List&lt;FeishuAppConfig&gt;</c> 的配置绑定与默认应用推断链。
    /// </summary>
    /// <remarks>
    /// 配置快照只经 <c>IOptions&lt;List&lt;FeishuAppConfig&gt;&gt;</c> 提供：注册可变 <c>List</c> 实例
    /// 会绕过热更新，与 IOptions 形成第二个真相源。
    /// </remarks>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    private static void RegisterAppContextAndOptionsPipeline(IServiceCollection services, List<FeishuAppConfig> configs, IConfiguration? configuration = null, string? sectionName = null)
    {
        // 必须是转发代理而不是实例快照：工厂结果会被容器永久缓存，SetDefaultApp 后注入方会继续
        // 使用旧应用的凭据（跨应用误用），热更新后还会持有已 Dispose 的上下文。
        // 仅当宿主需要把 IFeishuAppContext 强转为具体 FeishuAppContext 时才置 ForwardDefaultAppContext=false。
        services.AddSingleton<IFeishuAppContext>(sp =>
        {
            var appManager = sp.GetRequiredService<IFeishuAppManager>();
            var forward = sp.GetService<IOptions<FeishuAppOptions>>()?.Value.ForwardDefaultAppContext ?? true;
            return forward
                ? new ForwardingFeishuAppContext(() => appManager.GetDefaultApp())
                : (IFeishuAppContext)appManager.GetDefaultApp();
        });

        // 有 IConfiguration 走配置节绑定（支持热更新），否则回退闭包绑定。
        if (configuration != null && sectionName != null)
        {
            services.Configure<List<FeishuAppConfig>>(configuration.GetSection(sectionName));
        }
        else
        {
            services.Configure<List<FeishuAppConfig>>(options =>
            {
                options.Clear();
                options.AddRange(configs);
            });
        }

        // IsDefault 推断必须在每次选项重建时重跑：IConfiguration 绑定路径不经过
        // ValidateAndSetDefaultApp，而所有消费方（含 FeishuAppManager 的 OnChange 回调）
        // 都必须看到已完成推断的配置。直接传 List 的路径此处是幂等重复。
        services.PostConfigure<List<FeishuAppConfig>>(options =>
        {
            // 热更链必须重放扁平旧键回填（Configure<T>(IConfiguration) 只做绑定）。
            // 不能改写成手写委托：那会丢掉 OptionsBuilder.Bind 注册的 IConfigurationChangeTokenSource，
            // 使热更新整体失效。ApplyLegacyFlatKeys 仅在嵌套值为默认时覆盖，与下方推断可共存。
            if (configuration != null && sectionName != null)
            {
                var legacySection = configuration.GetSection(sectionName);
                var children = legacySection.GetChildren().ToList();
                for (var i = 0; i < children.Count && i < options.Count; i++)
                {
                    options[i].ApplyLegacyFlatKeys(children[i]);
                }
            }

            foreach (var config in options)
            {
                if (config.AppKey.Equals("default", StringComparison.OrdinalIgnoreCase))
                {
                    config.IsDefault = true;
                }
            }

            if (options.Count > 0 && !options.Any(c => c.IsDefault))
            {
                options[0].IsDefault = true;
            }
        });
    }

    /// <summary>
    /// 注册令牌管理器解析器与默认应用的令牌管理器转发桥接。
    /// </summary>
    private static void RegisterTokenBridges(IServiceCollection services)
    {
        // 多应用模式下获取令牌管理器的推荐入口。
        services.TryAddSingleton<IFeishuTokenManagerResolver, FeishuTokenManagerResolver>();

        // 桥接注册（向后兼容）：把默认应用的令牌管理器暴露到 DI，非默认应用走 IFeishuTokenManagerResolver。
        // 必须同样是转发代理：实例快照会被永久缓存，SetDefaultApp 后注入方会继续拿到旧应用的令牌，
        // 热更新后还会持有已释放的管理器。TryAdd 保证不覆盖宿主自定义注册。
        services.TryAddSingleton<ITenantTokenManager>(sp =>
            new ForwardingTenantTokenManager(
                () => sp.GetRequiredService<IFeishuTokenManagerResolver>().GetTenantTokenManager()));
        services.TryAddSingleton<IAppTokenManager>(sp =>
            new ForwardingAppTokenManager(
                () => sp.GetRequiredService<IFeishuTokenManagerResolver>().GetAppTokenManager()));
        services.TryAddSingleton<IFeishuUserTokenManager>(sp =>
            new ForwardingUserTokenManager(
                () => sp.GetRequiredService<IFeishuTokenManagerResolver>().GetUserTokenManager()));
        services.TryAddSingleton<IUserTokenManager>(sp =>
            sp.GetRequiredService<IFeishuUserTokenManager>());
    }

    /// <summary>
    /// 验证并设置默认应用
    /// </summary>
    /// <param name="configs">应用配置列表</param>
    /// <exception cref="InvalidOperationException">当配置无效时抛出</exception>
    private static void ValidateAndSetDefaultApp(List<FeishuAppConfig> configs)
    {
        if (configs.Count == 0)
            throw new InvalidOperationException("至少需要配置一个飞书应用");

        // 跨配置的重复 AppKey 不在此校验：由 FeishuAppManager 记录警告并按"后注册覆盖先注册"处理。
        foreach (var config in configs)
        {
            config.Validate();
        }

        foreach (var config in configs)
        {
            if (config.AppKey.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                config.IsDefault = true;
            }
        }

        // 先按 AppKey 去重（保留最后一个）再数默认应用：重复项在运行时会被覆盖，
        // 不应因此触发"多个 IsDefault=true"。
        var dedupedConfigs = configs
            .GroupBy(c => c.AppKey, StringComparer.Ordinal)
            .Select(g => g.Last())
            .ToList();

        var defaultAppCount = dedupedConfigs.Count(c => c.IsDefault);
        if (defaultAppCount == 0)
        {
            configs[0].IsDefault = true;
        }
        else if (defaultAppCount > 1)
        {
            var defaultAppKeys = dedupedConfigs.Where(c => c.IsDefault).Select(c => c.AppKey);
            throw new InvalidOperationException(
                $"检测到多个 IsDefault=true 的应用（{string.Join(", ", defaultAppKeys)}），仅允许一个默认应用。请确保只有一个应用标记为 IsDefault=true。");
        }

        // 弹性策略不一致的告警由 FeishuAppManager.WarnResilienceConfigMismatch 在运行时统一发出。
    }
}
