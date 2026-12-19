// -----------------------------------------------------------------------
//  作者：Mud Studio  版权所有 (c) Mud Studio 2026
//  Mud.Feishu 项目的版权、商标、专利和其他相关权利均受相应法律法规的保护。使用本项目应遵守相关法律法规和许可证的要求。
//  本项目主要遵循 MIT 许可证进行分发和使用。许可证位于源代码树根目录中的 LICENSE-MIT 文件。
//  不得利用本项目从事危害国家安全、扰乱社会秩序、侵犯他人合法权益等法律法规禁止的活动！任何基于本项目开发而产生的一切法律纠纷和责任，我们不承担任何责任！
// -----------------------------------------------------------------------

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Mud.Feishu.Abstractions.Authentication;
using System.Diagnostics.CodeAnalysis;
using Mud.Feishu.Abstractions.Authentication.MultiApp;
using Mud.HttpUtils;
using Mud.HttpUtils.Observability;
using Mud.HttpUtils.Resilience;

namespace Mud.Feishu.Abstractions;

/// <summary>
/// 飞书服务集合扩展方法
/// </summary>
public static class FeishuServiceCollectionExtensions
{
    /// <summary>
    /// 从配置文件读取配置
    /// </summary>
    /// <param name="configuration">配置对象</param>
    /// <param name="sectionName">配置节名称，默认为"Feishu"</param>
    /// <param name="services">服务集合</param>
    /// <returns>服务集合实例。支持链式调用</returns>
#if NET6_0_OR_GREATER
    [RequiresUnreferencedCode("反射式配置绑定（ConfigurationBinder.Bind）在裁剪下无法静态分析配置类型成员")]
#endif
#if NET7_0_OR_GREATER
    [RequiresDynamicCode("反射式配置绑定（ConfigurationBinder.Bind）在 AOT/动态代码生成环境下不可用")]
#endif
    public static IServiceCollection ConfigureFrom(this IServiceCollection services, IConfiguration configuration, string sectionName = "FeishuApps")
    {
        if (configuration == null)
            throw new ArgumentNullException(nameof(configuration));

        var section = sectionName ?? "FeishuApps";
        services.Configure<List<FeishuAppConfig>>(options =>
        {
            var cfgSection = configuration.GetSection(section);
            cfgSection.Bind(options);
            // 扁平旧键（TimeOut/Retry*/CircuitBreaker*）回填嵌套属性，兼容历史配置
            var children = cfgSection.GetChildren().ToList();
            for (var i = 0; i < children.Count && i < options.Count; i++)
                options[i].ApplyLegacyFlatKeys(children[i]);
        });

        services.AddSingleton<IValidateOptions<FeishuAppConfig>, FeishuAppConfigValidator>();
        services.AddSingleton<IValidateOptions<List<FeishuAppConfig>>, FeishuAppConfigValidator>();

        return services;
    }

    /// <summary>
    /// 使用代码配置
    /// </summary>
    /// <param name="configureOptions">配置选项的委托</param>
    /// <param name="services">服务集合</param>
    /// <returns>服务集合实例。支持链式调用</returns>
    public static IServiceCollection ConfigureOptions(this IServiceCollection services, Action<List<FeishuAppConfig>> configureOptions)
    {
        if (configureOptions == null)
            throw new ArgumentNullException(nameof(configureOptions));

        services.Configure(configureOptions);
        services.AddSingleton<IValidateOptions<FeishuAppConfig>, FeishuAppConfigValidator>();
        services.AddSingleton<IValidateOptions<List<FeishuAppConfig>>, FeishuAppConfigValidator>();
        return services;
    }


    /// <summary>
    /// 飞书域名单。
    /// </summary>
    /// <remarks>
    /// 只能增量注入：整体替换会静默丢弃宿主在 <c>AddFeishuApp</c> 之前注册的自定义域名。
    /// </remarks>
    private static readonly string[] FeishuAllowedDomains =
    [
        "open.feishu.cn",
        "open.larksuite.com",
        "larksuite.com",
        "feishu.cn",
    ];

    /// <summary>
    /// 注册多应用所需的基础服务（内部使用）
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="configs">飞书配置列表</param>
    /// <param name="configuration">宿主配置（可选）。用于绑定组件的 <c>MudHttpTokenRecovery</c> 配置节；
    /// 为 <c>null</c>（无 IConfiguration 的代码式注册路径）时该节不参与绑定。</param>
    /// <returns>服务集合实例。支持链式调用</returns>
    /// <remarks>
    /// 此方法用于多应用系统，注册了基础依赖项但不注册全局TokenManager。
    /// </remarks>
    internal static IServiceCollection AddFeishuAppBaseServices(this IServiceCollection services, List<FeishuAppConfig> configs, IConfiguration? configuration = null)
    {
        // 调用顺序即契约：各步骤之间依赖 TryAdd 的"先注册者胜出"与 IHostedService 的启动顺序，
        // 调整顺序前先看对应方法内的顺序约束注释。
        ConfigureDomainsAndAuthorization(services);
        AddAppHttpClients(services, configs);
        AddResiliencePolicies(services, configs);
        AddAuthenticationAndSerialization(services);
        AddTokenInfrastructure(services, configuration);
        AddBackgroundServicesAndHealthChecks(services);

        // 必须放在本方法末尾：装饰器要捕获"最后生效"的 IFeishuTokenStoreFactory 描述符，
        // 才能覆盖 Redis 等扩展先行完成的预注册。
        DecorateTokenStoreFactoryForEncryption(services);

        return services;
    }

    /// <summary>
    /// 注入飞书域名白名单，并注册带 appKey 切换入口的默认授权器。
    /// </summary>
    private static void ConfigureDomainsAndAuthorization(IServiceCollection services)
    {
        foreach (var domain in FeishuAllowedDomains)
        {
            UrlValidator.AddAllowedDomain(domain);
        }

        // 未注册 IAppAccessAuthorizer 时，带 appKey 的切换入口一律拒绝（抛 InvalidOperationException）。
        // 默认实现是白名单谓词（HasApp 动态判定，AddApp 新增应用即时获授权），但它不感知调用主体：
        // appKey 来源于外部请求参数时，宿主必须在 AddFeishuApp 之前注册绑定主体的授权器（TryAdd：先注册者胜出）。
        services.TryAddSingleton<IAppAccessAuthorizer>(sp =>
            AppKeyAllowListAuthorizer.FromPredicate(appKey => sp.GetRequiredService<IFeishuAppManager>().HasApp(appKey)));
    }

    /// <summary>
    /// 为每个应用注册命名 HttpClient（含 BaseUrl / Timeout 热更新）。
    /// </summary>
    private static void AddAppHttpClients(IServiceCollection services, List<FeishuAppConfig> configs)
    {
        // 重复 AppKey 必须在注册期失败：命名 HttpClient 的同名键会覆盖
        // EnhancedHttpClientFactoryOptions.ClientFactories，行为不可预测。
        var duplicateAppKey = configs.GroupBy(c => c.AppKey, StringComparer.Ordinal)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateAppKey != null)
        {
            throw new InvalidOperationException(
                $"检测到重复的 AppKey '{duplicateAppKey.Key}'。每个应用的 AppKey 必须唯一，" +
                $"以避免命名 HttpClient 与令牌管理器注册冲突。");
        }

        foreach (var config in configs)
        {
            var appKey = config.AppKey;
            var clientName = $"feishu-{appKey}";
            var baseAddress = config.BaseUrl ?? Consts.DefaultFeishuBaseUrl;
            bool allowCustomBaseUrl = config?.AllowCustomBaseUrl ?? false;
            var timeOut = config?.TimeoutSeconds ?? 30;
            // 必须显式传 setAsDefault：省略时默认 IEnhancedHttpClient 隐式绑定 configs[0]，
            // 而不是 IsDefault=true 的应用。
            bool isDefault = config!.IsDefault;

            // 令牌恢复由 TokenRecoveryEnhancedClient 承担；在 Handler 管道注册恢复器会造成
            // IFeishuAppManager 构造期循环依赖。
            var httpClientBuilder = services.AddMudHttpClient(
                clientName,
                client =>
                {
                    UrlValidator.ValidateBaseUrl(baseAddress, allowCustomBaseUrl);
                    client.BaseAddress = new Uri(baseAddress);
                    client.DefaultRequestHeaders.Add("User-Agent", "MudFeishuClient/1.0");
                    client.Timeout = TimeSpan.FromSeconds(timeOut);
                },
                setAsDefault: isDefault);
            // 禁止重复注册 TracingDelegatingHandler（AddMudHttpClient 内部已挂）：
            // 同一 named client 出现两个工厂委托时会抛 "The 'InnerHandler' property must be null"。

            // BaseUrl / Timeout 热更新。
            // 每次 CreateClient 都重读 IOptionsMonitor 并在值变化时覆盖：注册期委托捕获的是快照，
            // 不重读会让 BaseUrl/Timeout 的配置变更对新建客户端失效。
            // 本路径只覆盖新建客户端；命名客户端的 handler 管道仍由注册期配置决定。
            httpClientBuilder.ConfigureHttpClient((sp, client) =>
            {
                var latest = ResolveLatestAppConfig(sp, appKey);
                if (latest == null)
                {
                    // 可选依赖缺失（如仅注册了 HttpClient 而未接配置管线）时保持注册期快照。
                    return;
                }

                var latestBaseUrl = string.IsNullOrWhiteSpace(latest.BaseUrl)
                    ? Consts.DefaultFeishuBaseUrl
                    : latest.BaseUrl;
                if (!string.Equals(latestBaseUrl, baseAddress, StringComparison.Ordinal))
                {
                    UrlValidator.ValidateBaseUrl(latestBaseUrl, latest.AllowCustomBaseUrl);
                    client.BaseAddress = new Uri(latestBaseUrl);
                }

                if (latest.TimeoutSeconds > 0 && latest.TimeoutSeconds != timeOut)
                {
                    client.Timeout = TimeSpan.FromSeconds(latest.TimeoutSeconds);
                }
            });
        }
    }

    /// <summary>
    /// 注册全局弹性策略与 per-app 弹性策略解析器。
    /// </summary>
    private static void AddResiliencePolicies(IServiceCollection services, List<FeishuAppConfig> configs)
    {
        var defaultConfig = configs.FirstOrDefault(c => c.IsDefault) ?? configs.FirstOrDefault();
        if (defaultConfig != null)
        {
            services.AddMudHttpResilienceDecorator(resilienceOptions =>
            {
                resilienceOptions.Retry.Enabled = true;
                resilienceOptions.Retry.MaxRetryAttempts = defaultConfig.HttpRetry.MaxAttempts;
                resilienceOptions.Retry.DelayMilliseconds = defaultConfig.HttpRetry.DelayMs;
                resilienceOptions.Retry.UseExponentialBackoff = true;
                resilienceOptions.Timeout.Enabled = true;
                resilienceOptions.Timeout.TimeoutSeconds = defaultConfig.TimeoutSeconds;
                resilienceOptions.CircuitBreaker.Enabled = defaultConfig.CircuitBreaker.Enabled;
                resilienceOptions.CircuitBreaker.FailureThreshold = defaultConfig.CircuitBreaker.FailureThreshold;
                resilienceOptions.CircuitBreaker.SamplingDurationSeconds = defaultConfig.CircuitBreaker.SamplingDurationSeconds;
                resilienceOptions.CircuitBreaker.BreakDurationSeconds = defaultConfig.CircuitBreaker.BreakDurationSeconds;
                resilienceOptions.CircuitBreaker.MinimumThroughput = defaultConfig.CircuitBreaker.MinimumThroughput;
            });
        }

        // per-app 弹性策略解析器：DefaultHttpRequestExecutor 优先命中本解析器，未命中回退全局策略。
        // 工厂必须读 IOptionsMonitor 而非注册期快照，否则热更新新增的应用只能落到全局回退。
        services.TryAddSingleton<IAppResiliencePolicyResolver>(sp =>
        {
            var logger = sp.GetService<ILogger<AppResiliencePolicyResolver>>();
            return new AppResiliencePolicyResolver(
                appKey => CreateResilienceOptionsFromConfig(ResolveLatestAppConfigs(sp) ?? configs, appKey),
                logger);
        });
    }

    /// <summary>
    /// 注册认证 API、客户端工厂、行为选项、JSON 序列化上下文与内存缓存。
    /// </summary>
    private static void AddAuthenticationAndSerialization(IServiceCollection services)
    {
        // 必须放在 AddMudHttpClient 循环之后：本扩展用 TryAdd 注册
        // IHttpRequestExecutor / IBaseHttpClient，AddMudHttpClient 的装配必须优先。
        // FeishuAppManager.CreateAppContext 依赖 IFeishuAuthentication，缺失时应用上下文创建直接失败。
        services.AddAuthenticationWebApiHttpClient();

        // 统一的飞书 HTTP 客户端工厂（FeishuAppManager 创建应用上下文时使用）。
        services.TryAddSingleton<IFeishuHttpClientFactory, FeishuHttpClientFactory>();

        // per-app 认证 API 工厂：取令牌请求走本应用的命名 HttpClient，而非默认应用端点。
        // AOT 场景不允许 ActivatorUtilities 时，置 FeishuAppOptions.EnablePerAppAuthenticationClient=false 降级。
        services.TryAddSingleton<IFeishuAuthenticationFactory, PerAppFeishuAuthenticationFactory>();

        // 注册多应用管理器行为选项（EnableConfigReload 默认 true，支持配置节覆盖）。
        services.AddOptions<FeishuAppOptions>();

        services.TryAddSingleton(_ => HttpClientExtensions.GetDefaultJsonSerializerOptions());
        // 同时注册 IOptions<JsonSerializerOptions>，与生成器构造函数契约对齐
        services.TryAddSingleton<IOptions<System.Text.Json.JsonSerializerOptions>>(sp => Microsoft.Extensions.Options.Options.Create(sp.GetRequiredService<System.Text.Json.JsonSerializerOptions>()));

        // 接入 SDK 的两个源生成上下文：FeishuJsonContext（事件/Webhook）与
        // FeishuApiResultJsonContext（响应包装 + 认证 DTO）。
        // AddMudHttpClientJsonContexts 仅 net8+ 提供，低 TFM 必须跳过，否则编译失败。
        // 顺序语义：后传入者优先；两上下文类型互不重叠，故先事件类型、后结果包装类型。
#if NET8_0_OR_GREATER
        services.AddMudHttpClientJsonContexts(
            FeishuJsonContext.Default,
            FeishuApiResultJsonContext.Default);
#endif

        // 用 Any 检测而非 AddMemoryCache()：后者会无条件注册 IMemoryCache 选项委托，
        // 覆盖宿主的容量配置（TryAddMemoryCache 是 .NET 9+ API，低 TFM 不可用）。
        if (!services.Any(s => s.ServiceType == typeof(IMemoryCache)))
        {
            services.AddMemoryCache();
        }
    }

    /// <summary>
    /// 注册用户上下文、应用上下文持有器、应用键访问器、令牌存储与令牌工厂、令牌恢复策略。
    /// </summary>
    private static void AddTokenInfrastructure(IServiceCollection services, IConfiguration? configuration)
    {
        // 必须先于 AddTokenProvider()：它内部 TryAddSingleton<ICurrentUserContext>，
        // 先注册会让飞书桥接失效，两个上下文实例状态不再共享。
        services.TryAddSingleton<IFeishuCurrentUserContext, DefaultFeishuCurrentUserContext>();
        services.TryAddSingleton<ICurrentUserContext>(sp => sp.GetRequiredService<IFeishuCurrentUserContext>());
        services.AddTokenProvider();

        // 生成的 TokenManager 模式实现类构造函数必需 IAppContextHolder（无默认值），
        // 缺失时解析任何飞书 API 接口都会抛 InvalidOperationException；AddTokenProvider() 不注册它。
        // 宿主自定义时：须为单例，且必须在首次访问应用上下文之前完成注册（适配器会固化当时的实例）。
        services.TryAddSingleton<IAppContextHolder, AsyncLocalAppContextSwitcher>();

        // 基础层统一注册 IAppKeyAccessor（AsyncLocal 优先 + 连接级兜底）：若交给两个通道各自
        // TryAdd，先注册者胜出会让另一通道的 CurrentAppKey 恒空。宿主自定义实现优先（TryAdd）。
        services.TryAddSingleton<Mud.Feishu.Abstractions.Services.IAppKeyAccessor>(sp =>
            new Mud.Feishu.Abstractions.Services.AppKeyAccessor(
                sp.GetService<Mud.Feishu.Abstractions.Services.IAppKeyFallbackProvider>()));

        // 用 Any 检测而非 TryAdd：支持宿主在 AddFeishuApp 之前预注册 ITokenStore（如 Redis）。
        // 多应用下 CreateAppContext 会为每个应用创建独立 FeishuTokenStore，此处单例仅作单应用回退。
        if (!services.Any(s => s.ServiceType == typeof(ITokenStore)))
        {
            services.AddSingleton<FeishuTokenStore>();
            services.AddSingleton<ITokenStore>(sp => sp.GetRequiredService<FeishuTokenStore>());
        }

        if (!services.Any(s => s.ServiceType == typeof(IUserTokenStore)))
        {
            services.AddSingleton<FeishuUserTokenStore>();
            services.AddSingleton<IUserTokenStore>(sp => sp.GetRequiredService<FeishuUserTokenStore>());
        }

        // 两个工厂均为 TryAdd：宿主可预注册（如 PerAppRedisTokenStoreFactory）覆盖默认实现。
        services.TryAddSingleton<IFeishuTokenStoreFactory, PerAppFeishuTokenStoreFactory>();

        services.TryAddSingleton<IFeishuTokenManagerFactory, DefaultFeishuTokenManagerFactory>();

        // 令牌恢复策略（MudHttpTokenRecovery 节）。仅 AddOptions<T>() 不绑定配置节，
        // 必须走组件入口：它完成绑定 + 配置变更令牌源 + 校验器注册，反射绑定收敛在组件内
        // （本编译单元因此不产出 SYSLIB1100/SYSLIB1101）。
        if (configuration != null)
        {
            services.AddMudHttpTokenRecoveryFromConfiguration(configuration);
        }
        else
        {
            // 无 IConfiguration 的代码式注册路径：保留选项管线与可解析实例，恢复策略取默认值，
            // 宿主可经 Configure<TokenRecoveryOptions> 编程式覆盖。
            services.AddOptions<TokenRecoveryOptions>();
            services.TryAddSingleton<IValidateOptions<TokenRecoveryOptions>, TokenRecoveryOptionsValidator>();
            services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<TokenRecoveryOptions>>().Value);
        }
    }

    /// <summary>
    /// 注册令牌注册托管服务、主动刷新后台服务与健康检查。
    /// </summary>
    private static void AddBackgroundServicesAndHealthChecks(IServiceCollection services)
    {
#if NET6_0_OR_GREATER
        // 必须先于 TokenRefreshBackgroundService 注册：IHostedService 按注册顺序启动，
        // 顺序反了后台服务会误报"未注册任何令牌管理器"（DI 解析发生在全部注册完成之后，不受影响）。
        services.AddHostedService<FeishuTokenRegistrationService>();
#endif

        // 主动刷新后台服务（Mud.HttpUtils 提供）：在基础层统一注册，使纯 SDK 场景也具备
        // 过期前主动刷新；Webhook 模块只需覆盖配置。
        services.AddTokenRefreshBackgroundService();

        // 组件默认 Enabled=false，仅在存在已配置应用时启用。
        // 本检查只在选项首次解析时执行一次：运行时移除全部应用不会自动停服，
        // 需要立即停止时调用 ITokenRefreshBackgroundService.StopAsync()。
        services.AddOptions<TokenRefreshBackgroundOptions>()
            .PostConfigure<IOptions<List<FeishuAppConfig>>>((tokenOptions, appOptions) =>
            {
                // 仅当存在至少一个已配置应用时启用后台刷新
                if (appOptions.Value.Count > 0)
                {
                    tokenOptions.Enabled = true;
                }
            });

        // 注册 Mud.HttpUtils 健康检查（Token 刷新 + 熔断器）
        // Token 刷新健康检查：5 分钟窗口，失败率 ≥30% Degraded，≥50% Unhealthy
        // 熔断器健康检查：任何 Open → Unhealthy
        services.AddMudHttpHealthChecks(options =>
        {
            options.TokenRefresh.WindowSeconds = 300;
            options.TokenRefresh.DegradedThreshold = 0.3;
            options.TokenRefresh.CriticalThreshold = 0.5;
            options.TokenRefresh.MinSampleSize = 3;

            options.CircuitBreaker.MaxOpenCount = 0;
            options.CircuitBreaker.MaxHalfOpenCount = 2;
        });
    }

    /// <summary>
    /// 把 <see cref="IFeishuTokenStoreFactory"/> 的既有注册包上加密装饰器。
    /// </summary>
    /// <remarks>
    /// 捕获并替换最后一个注册描述符，而不是改具体类型：具体实现可能是本包默认的
    /// <c>PerAppFeishuTokenStoreFactory</c>，也可能是 Redis 扩展预注册的工厂。
    /// 是否启用加密在解析时判断，故注册顺序与配置绑定时机都不影响结果。
    /// </remarks>
    private static void DecorateTokenStoreFactoryForEncryption(IServiceCollection services)
    {
        // 幂等守卫：重复装配会叠两层装饰器（写路径双重加密、读路径单次解密 ⇒ 令牌不可用）。
        // 判据不能用 ImplementationType（装饰后的注册是工厂形式，其值恒为 null），故用集合级标记。
        if (services.Any(d => d.ServiceType == typeof(TokenStoreFactoryEncryptionMarker)))
        {
            return;
        }

        var descriptor = services.LastOrDefault(d => d.ServiceType == typeof(IFeishuTokenStoreFactory));
        if (descriptor == null)
        {
            return;
        }

        services.AddSingleton<TokenStoreFactoryEncryptionMarker>();

        services.Remove(descriptor);
        services.AddSingleton<IFeishuTokenStoreFactory>(sp =>
        {
            var inner = CreateTokenStoreFactoryFromDescriptor(sp, descriptor);

            var options = sp.GetService<IOptions<FeishuAppOptions>>()?.Value;
            if (options == null || !options.EnableTokenEncryption)
            {
                // 非内存存储（非 PerAppFeishuTokenStoreFactory 即视为持久化）且未加密时告警。
                if (inner is not PerAppFeishuTokenStoreFactory)
                {
                    sp.GetService<ILogger<EncryptedFeishuTokenStoreFactory>>()?.LogWarning(
                        "令牌将以明文写入持久化存储（Redis 等），建议开启加密（FeishuAppOptions.EnableTokenEncryption = true）。");
                }
                return inner;
            }

            var encryption = sp.GetService<IEncryptionProvider>();
            if (encryption == null)
            {
                sp.GetService<ILogger<EncryptedFeishuTokenStoreFactory>>()?.LogWarning(
                    "FeishuAppOptions.EnableTokenEncryption = true，但未注册 IEncryptionProvider，" +
                    "令牌将以明文存储。请调用 AddMudHttpAesEncryption() 注册 AES 加密提供程序，或注册自定义 IEncryptionProvider。");
                return inner;
            }

            // EnableTokenEncryption 在工厂首次解析时固化，运行期修改不生效，故显式告警一次。
            sp.GetService<ILogger<EncryptedFeishuTokenStoreFactory>>()?.LogWarning(
                "FeishuAppOptions.EnableTokenEncryption = true（启动一次性读取，工厂首次解析时固化）。" +
                "运行期修改该配置不会生效，如需变更请重启进程。");

            return new EncryptedFeishuTokenStoreFactory(
                inner,
                encryption,
                sp.GetService<ILogger<EncryptedFeishuTokenStoreFactory>>());
        });
    }

    /// <summary>
    /// 依据原始 <see cref="ServiceDescriptor"/> 的具体注册形式重建实例。
    /// </summary>
    private static IFeishuTokenStoreFactory CreateTokenStoreFactoryFromDescriptor(IServiceProvider sp, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IFeishuTokenStoreFactory instance)
        {
            return instance;
        }

        if (descriptor.ImplementationFactory != null)
        {
            return (IFeishuTokenStoreFactory)descriptor.ImplementationFactory(sp);
        }

        if (descriptor.ImplementationType != null)
        {
            return (IFeishuTokenStoreFactory)ActivatorUtilities.GetServiceOrCreateInstance(sp, descriptor.ImplementationType);
        }

        throw new InvalidOperationException(
            $"无法从 IFeishuTokenStoreFactory 的注册描述符（{descriptor.Lifetime}）构建实例。");
    }

    /// <summary>
    /// 加密装饰器已安装的集合级标记（<see cref="DecorateTokenStoreFactoryForEncryption"/> 的幂等判据）。
    /// </summary>
    private sealed class TokenStoreFactoryEncryptionMarker
    {
    }

    /// <summary>
    /// 从 <see cref="IOptionsMonitor{T}"/> 读取指定应用在**当前时刻**的配置。
    /// </summary>
    /// <param name="serviceProvider">服务提供者（来自 <c>ConfigureHttpClient(IServiceProvider, HttpClient)</c>）。</param>
    /// <param name="appKey">应用唯一标识（严格序数比较）。</param>
    /// <returns>匹配到的配置；未接入配置管线或应用已下线时返回 <c>null</c>。</returns>
    /// <remarks>
    /// 只在创建客户端时调用，因此能拿到配置重载后的值；不能改用 DI 中的
    /// <c>List&lt;FeishuAppConfig&gt;</c>，那是注册期快照，热更新不会更新它。
    /// </remarks>
    internal static FeishuAppConfig? ResolveLatestAppConfig(IServiceProvider serviceProvider, string appKey)
    {
        var current = ResolveLatestAppConfigs(serviceProvider);
        if (current == null)
        {
            return null;
        }

        for (var i = 0; i < current.Count; i++)
        {
            var candidate = current[i];
            if (candidate != null && string.Equals(candidate.AppKey, appKey, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// 读取当前生效的应用配置快照；未接入配置管线时返回 <c>null</c>。
    /// </summary>
    /// <param name="serviceProvider">服务提供者。</param>
    /// <returns>当前配置列表；不可用时返回 <c>null</c>（调用方回退到注册期快照）。</returns>
    internal static List<FeishuAppConfig>? ResolveLatestAppConfigs(IServiceProvider serviceProvider)
    {
        var monitor = serviceProvider.GetService<IOptionsMonitor<List<FeishuAppConfig>>>();
        var current = monitor?.CurrentValue;
        return current is { Count: > 0 } ? current : null;
    }

    private static ResilienceOptions? CreateResilienceOptionsFromConfig(List<FeishuAppConfig> configs, string appKey)
    {
        // AppKey 严格大小写敏感，统一使用 StringComparison.Ordinal
        var config = configs.FirstOrDefault(c =>
            string.Equals(c.AppKey, appKey, StringComparison.Ordinal));
        if (config == null)
            return null;

        return new ResilienceOptions
        {
            Retry =
            {
                Enabled = true,
                MaxRetryAttempts = config.HttpRetry.MaxAttempts,
                DelayMilliseconds = config.HttpRetry.DelayMs,
                UseExponentialBackoff = true
            },
            Timeout =
            {
                Enabled = true,
                TimeoutSeconds = config.TimeoutSeconds
            },
            CircuitBreaker =
            {
                Enabled = config.CircuitBreaker.Enabled,
                FailureThreshold = config.CircuitBreaker.FailureThreshold,
                SamplingDurationSeconds = config.CircuitBreaker.SamplingDurationSeconds,
                BreakDurationSeconds = config.CircuitBreaker.BreakDurationSeconds,
                MinimumThroughput = config.CircuitBreaker.MinimumThroughput
            }
        };
    }

}
