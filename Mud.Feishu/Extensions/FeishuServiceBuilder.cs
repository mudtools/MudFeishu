// -----------------------------------------------------------------------
//  作者：Mud Studio  版权所有 (c) Mud Studio 2026   
//  Mud.Feishu 项目的版权、商标、专利和其他相关权利均受相应法律法规的保护。使用本项目应遵守相关法律法规和许可证的要求。
//  本项目主要遵循 MIT 许可证进行分发和使用。许可证位于源代码树根目录中的 LICENSE-MIT 文件。
//  不得利用本项目从事危害国家安全、扰乱社会秩序、侵犯他人合法权益等法律法规禁止的活动！任何基于本项目开发而产生的一切法律纠纷和责任，我们不承担任何责任！
// -----------------------------------------------------------------------

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// 飞书服务建造者，用于按需注册飞书相关服务
/// </summary>
public class FeishuServiceBuilder
{
    private readonly IServiceCollection _services;
    private readonly FeishuServiceConfiguration _configuration = new();
    private readonly Dictionary<FeishuModule, IFeishuModuleRegistrar> _registrars;

    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="services">服务集合</param>
    internal FeishuServiceBuilder(IServiceCollection services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _registrars = InitializeRegistrars();
    }

    /// <summary>
    /// 初始化模块注册器
    /// </summary>
    /// <returns>模块注册器字典</returns>
    private static Dictionary<FeishuModule, IFeishuModuleRegistrar> InitializeRegistrars()
    {
        return new Dictionary<FeishuModule, IFeishuModuleRegistrar>
        {
            [FeishuModule.Organization] = new FeishuModuleRegistrar(FeishuModule.Organization, s => s.AddOrganizationWebApiHttpClient()),
            [FeishuModule.Message] = new FeishuModuleRegistrar(FeishuModule.Message, s => s.AddMessageWebApiHttpClient()),
            [FeishuModule.ChatGroup] = new FeishuModuleRegistrar(FeishuModule.ChatGroup, s => s.AddChatGroupWebApiHttpClient()),
            [FeishuModule.Bot] = new FeishuModuleRegistrar(FeishuModule.Bot, s => s.AddBotWebApiHttpClient()),
            [FeishuModule.Application] = new FeishuModuleRegistrar(FeishuModule.Application, s => s.AddApplicationWebApiHttpClient()),
            [FeishuModule.Approval] = new FeishuModuleRegistrar(FeishuModule.Approval, s => s.AddApprovalWebApiHttpClient()),
            [FeishuModule.Task] = new FeishuModuleRegistrar(FeishuModule.Task, s => s.AddTaskWebApiHttpClient()),
            [FeishuModule.Card] = new FeishuModuleRegistrar(FeishuModule.Card, s => s.AddCardsWebApiHttpClient()),
            [FeishuModule.Attendance] = new FeishuModuleRegistrar(FeishuModule.Attendance, s => s.AddAttendanceWebApiHttpClient()),
            [FeishuModule.Drive] = new FeishuModuleRegistrar(FeishuModule.Drive, s => s.AddDriveWebApiHttpClient()),
            [FeishuModule.Wiki] = new FeishuModuleRegistrar(FeishuModule.Wiki, s => s.AddWikiWebApiHttpClient()),
            [FeishuModule.Docx] = new FeishuModuleRegistrar(FeishuModule.Docx, s => s.AddDocxWebApiHttpClient()),
            [FeishuModule.Spreadsheets] = new FeishuModuleRegistrar(FeishuModule.Spreadsheets, s => s.AddSpreadsheetsWebApiHttpClient()),
            [FeishuModule.Bitable] = new FeishuModuleRegistrar(FeishuModule.Bitable, s => s.AddBitableWebApiHttpClient()),
            [FeishuModule.Calendar] = new FeishuModuleRegistrar(FeishuModule.Calendar, s => s.AddCalendarWebApiHttpClient()),
            [FeishuModule.VideoConferencing] = new FeishuModuleRegistrar(FeishuModule.VideoConferencing, s => s.AddVideoConferencingWebApiHttpClient()),
            [FeishuModule.Mail] = new FeishuModuleRegistrar(FeishuModule.Mail, s => s.AddMailWebApiHttpClient()),
            [FeishuModule.Authentication] = new FeishuModuleRegistrar(FeishuModule.Authentication, s => s.AddAuthenticationWebApiHttpClient()),
            [FeishuModule.AI] = new FeishuModuleRegistrar(FeishuModule.AI, s => s.AddAIWebApiHttpClient()),
            [FeishuModule.Search] = new FeishuModuleRegistrar(FeishuModule.Search, s => s.AddSearchWebApiHttpClient()),
            [FeishuModule.HelpDesk] = new FeishuModuleRegistrar(FeishuModule.HelpDesk, s => s.AddHelpDeskWebApiHttpClient()),
            [FeishuModule.Aily] = new FeishuModuleRegistrar(FeishuModule.Aily, s => s.AddAilyWebApiHttpClient()),
            [FeishuModule.Spark] = new FeishuModuleRegistrar(FeishuModule.Spark, s => s.AddSparkWebApiHttpClient()),
            [FeishuModule.Minutes] = new FeishuModuleRegistrar(FeishuModule.Minutes, s => s.AddMinutesWebApiHttpClient()),
            [FeishuModule.Hire] = new FeishuModuleRegistrar(FeishuModule.Hire, s => s.AddHireWebApiHttpClient()),
            [FeishuModule.TrustParty] = new FeishuModuleRegistrar(FeishuModule.TrustParty, s => s.AddTrustPartyWebApiHttpClient()),
            [FeishuModule.Acs] = new FeishuModuleRegistrar(FeishuModule.Acs, s => s.AddAcsWebApiHttpClient()),
            [FeishuModule.Lingo] = new FeishuModuleRegistrar(FeishuModule.Lingo, s => s.AddLingoWebApiHttpClient()),
            [FeishuModule.Performance] = new FeishuModuleRegistrar(FeishuModule.Performance, s => s.AddPerformanceWebApiHttpClient()),
            [FeishuModule.Security] = new FeishuModuleRegistrar(FeishuModule.Security, s => s.AddSecurityWebApiHttpClient()),
            [FeishuModule.MDM] = new FeishuModuleRegistrar(FeishuModule.MDM, s => s.AddMDMWebApiHttpClient()),
            [FeishuModule.Payroll] = new FeishuModuleRegistrar(FeishuModule.Payroll, s => s.AddPayrollWebApiHttpClient()),
            [FeishuModule.PersonalSettings] = new FeishuModuleRegistrar(FeishuModule.PersonalSettings, s => s.AddPersonalSettingsWebApiHttpClient()),
            [FeishuModule.Okr] = new FeishuModuleRegistrar(FeishuModule.Okr, s => s.AddOkrWebApiHttpClient()),
            [FeishuModule.Slides] = new FeishuModuleRegistrar(FeishuModule.Slides, s => s.AddSlidesWebApiHttpClient())
        };
    }

    /// <summary>
    /// 添加组织管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddOrganizationApi() => AddModule(FeishuModule.Organization);

    /// <summary>
    /// 添加消息管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddMessageApi() => AddModule(FeishuModule.Message);

    /// <summary>
    /// 添加群聊管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddChatGroupApi() => AddModule(FeishuModule.ChatGroup);

    /// <summary>
    /// 添加机器人管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddBotApi() => AddModule(FeishuModule.Bot);

    /// <summary>
    /// 添加应用信息管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddApplicationApi() => AddModule(FeishuModule.Application);

    /// <summary>
    /// 添加流程审批管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddApprovalApi() => AddModule(FeishuModule.Approval);

    /// <summary>
    /// 添加任务管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddTaskApi() => AddModule(FeishuModule.Task);

    /// <summary>
    /// 添加卡片管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddCardApi() => AddModule(FeishuModule.Card);

    /// <summary>
    /// 添加考勤管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddAttendanceApi() => AddModule(FeishuModule.Attendance);

    /// <summary>
    /// 添加知识库 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddWikiApi() => AddModule(FeishuModule.Wiki);

    /// <summary>
    /// 添加文档管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddDocxApi() => AddModule(FeishuModule.Docx);

    /// <summary>
    /// 添加电子表格管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddSpreadsheetsApi() => AddModule(FeishuModule.Spreadsheets);

    /// <summary>
    /// 添加多维表格管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddBiTableApi() => AddModule(FeishuModule.Bitable);

    /// <summary>
    /// 添加飞书云盘管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddDriveApi() => AddModule(FeishuModule.Drive);


    /// <summary>
    /// 添加飞书日历管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddCalendarApi() => AddModule(FeishuModule.Calendar);

    /// <summary>
    /// 添加飞书视频会议管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddVideoConferencingApi() => AddModule(FeishuModule.VideoConferencing);

    /// <summary>
    /// 添加飞书邮箱管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddMailApi() => AddModule(FeishuModule.Mail);


    /// <summary>
    /// 添加飞书 AI 能力 API 服务
    /// </summary>
    /// <returns></returns>
    public FeishuServiceBuilder AddAIApi() => AddModule(FeishuModule.AI);


    /// <summary>
    /// 添加飞书搜索 API 服务
    /// </summary>
    /// <returns></returns>
    public FeishuServiceBuilder AddSearchApi() => AddModule(FeishuModule.Search);

    /// <summary>
    /// 添加飞书服务台 API 服务
    /// </summary>
    /// <returns></returns>
    public FeishuServiceBuilder AddHelpDeskApi() => AddModule(FeishuModule.HelpDesk);


    /// <summary>
    /// 添加认证授权 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddAuthenticationApi() => AddModule(FeishuModule.Authentication);


    /// <summary>
    /// 添加 Aily API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddAilyApi() => AddModule(FeishuModule.Aily);

    /// <summary>
    /// 添加飞书妙搭 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddSparkApi() => AddModule(FeishuModule.Spark);

    /// <summary>
    /// 添加飞书妙记 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddMinutesApi() => AddModule(FeishuModule.Minutes);

    /// <summary>
    /// 添加飞书招聘 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddHireApi() => AddModule(FeishuModule.Hire);

    /// <summary>
    /// 添加飞书关联组织（信任方）API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddTrustPartyApi() => AddModule(FeishuModule.TrustParty);

    /// <summary>
    /// 添加飞书智能门禁 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddAcsApi() => AddModule(FeishuModule.Acs);

    /// <summary>
    /// 添加飞书词典 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddLingoApi() => AddModule(FeishuModule.Lingo);

    /// <summary>
    /// 添加飞书绩效 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddPerformanceApi() => AddModule(FeishuModule.Performance);

    /// <summary>
    /// 添加安全与合规 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddSecurityApi() => AddModule(FeishuModule.Security);

    /// <summary>
    /// 添加主数据管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddMDMApi() => AddModule(FeishuModule.MDM);

    /// <summary>
    /// 添加薪酬发放 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddPayrollApi() => AddModule(FeishuModule.Payroll);

    /// <summary>
    /// 添加个人设置 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddPersonalSettingsApi() => AddModule(FeishuModule.PersonalSettings);

    /// <summary>
    /// 添加 OKR 管理 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddOkrApi() => AddModule(FeishuModule.Okr);

    /// <summary>
    /// 添加飞书幻灯片 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddSlidesApi() => AddModule(FeishuModule.Slides);

    /// <summary>
    /// 添加所有 API 服务
    /// </summary>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddAllApis()
    {
        foreach (var module in _registrars.Keys)
        {
            AddModule(module);
        }
        return this;
    }

    /// <summary>
    /// 根据功能模块添加服务
    /// </summary>
    /// <param name="modules">功能模块</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder AddModules(params FeishuModule[] modules)
    {
        if (modules == null || modules.Length == 0)
            return this;

        foreach (var module in modules)
        {
            if (module == FeishuModule.All)
            {
                AddAllApis();
            }
            else
            {
                AddModule(module);
            }
        }
        return this;
    }

    /// <summary>
    /// 添加单个模块（核心方法）
    /// </summary>
    /// <param name="module">模块类型</param>
    /// <returns>建造者实例，支持链式调用</returns>
    /// <remarks>
    /// 顺序约束：必须**先**确认 <c>_registrars</c> 中存在 registrar，**再**调用
    /// <c>_configuration.TryAdd(module)</c> 标记并执行注册。若反过来先标记，用户先
    /// <c>AddModule(Custom)</c> 再 <c>RegisterModule(customRegistrar)</c> 时，Custom 会被标记为
    /// 已添加却不执行 registrar.Register，后续 RegisterModule 因 TryAdd 返回 false 再次跳过。
    /// 自定义模块（不在 <c>_registrars</c> 中）不在此处标记 added，由 <see cref="RegisterModule"/> 显式注册时标记。
    /// </remarks>
    private FeishuServiceBuilder AddModule(FeishuModule module)
    {
        if (_registrars.TryGetValue(module, out var registrar))
        {
            if (_configuration.TryAdd(module) && TryMarkModuleRegistered(module))
            {
                registrar.Register(_services);
            }
        }
        // 自定义模块（不在 _registrars 中）不在此处标记 added，
        // 由 RegisterModule 显式注册时标记，避免静默跳过。
        return this;
    }

    /// <summary>
    /// 跨 builder 的模块级幂等标记（同一 <see cref="IServiceCollection"/> 上多次调用
    /// <c>AddFeishuServices</c> 时阻止同一模块重复注册）。
    /// </summary>
    /// <param name="module">模块。</param>
    /// <returns>首次登记返回 <see langword="true"/>；该集合已登记过此模块返回 <see langword="false"/>。</returns>
    /// <remarks>
    /// <see cref="FeishuServiceConfiguration"/> 只在**单个** builder 实例内去重，而每次
    /// <c>AddFeishuServices</c>/<c>AddFeishu</c> 都新建 builder。模块 registrar 会向 HttpClient
    /// 管道追加 handler 与命名客户端配置委托，重复注册会在解析时叠加 handler（同一
    /// <c>DelegatingHandler</c> 被复用即抛 "The 'InnerHandler' property must be null"）。
    /// 标记以私有嵌套类型的实例描述符形式落在集合里，不参与解析。
    /// </remarks>
    private bool TryMarkModuleRegistered(FeishuModule module)
    {
        if (_services.Any(d =>
            d.ServiceType == typeof(FeishuModuleRegistrationMarker)
            && d.ImplementationInstance is FeishuModuleRegistrationMarker marker
            && marker.Module == module))
        {
            return false;
        }

        _services.AddSingleton(new FeishuModuleRegistrationMarker(module));
        return true;
    }

    /// <summary>
    /// 注册自定义模块
    /// </summary>
    /// <param name="registrar">模块注册器</param>
    /// <returns>建造者实例，支持链式调用</returns>
    public FeishuServiceBuilder RegisterModule(IFeishuModuleRegistrar registrar)
    {
        if (registrar == null)
            throw new ArgumentNullException(nameof(registrar));

        if (_configuration.TryAdd(registrar.Module) && TryMarkModuleRegistered(registrar.Module))
        {
            registrar.Register(_services);
            _registrars[registrar.Module] = registrar;
        }
        return this;
    }

    /// <summary>
    /// 模块已在集合上登记的标记（私有嵌套类型，仅作集合级幂等判据，不参与解析）。
    /// </summary>
    private sealed class FeishuModuleRegistrationMarker
    {
        public FeishuModuleRegistrationMarker(FeishuModule module) => Module = module;

        public FeishuModule Module { get; }
    }

    /// <summary>
    /// 构建服务注册
    /// </summary>
    /// <returns>服务集合，支持链式调用</returns>
    /// <exception cref="InvalidOperationException">当未添加任何服务或未注册 <see cref="IFeishuAppManager"/> 时抛出</exception>
    public IServiceCollection Build()
    {
        // 验证至少添加了一个服务
        if (!_configuration.HasAnyService())
        {
            throw new InvalidOperationException("至少需要添加一个服务，请使用相应的 Add 方法。");
        }

        // 启动期校验基础服务依赖，避免配置错误延迟到运行时暴露：
        // 仅校验"至少添加一个服务"不足以发现 AddFeishuApp / IFeishuAppManager 缺失——
        // 用户可能写出 services.AddFeishu(builder => builder.AddMessageApi()) 而未调用 AddFeishuApp，
        // Build() 通过但运行时解析 IFeishuV1Message 会因 IFeishuAppManager 未注册而抛异常。
        if (!_services.Any(s => s.ServiceType == typeof(IFeishuAppManager)))
        {
            throw new InvalidOperationException(
                "未注册 IFeishuAppManager。请在 AddFeishu 之前调用 AddFeishuApp 注册飞书应用配置。" +
                "示例：services.AddFeishuApp(configuration, \"FeishuApps\").AddFeishu(builder => builder.AddMessageApi());");
        }

        // AOT: 将 DataModels 的 20 个 JsonSerializerContext 注入 FeishuJsonDefaults 的 resolver 链。
        // 必须在任何 JSON 序列化/反序列化发生前执行。ConfigureUserResolver 是幂等的累加模式。
#if NET8_0_OR_GREATER
        global::Mud.Feishu.Extensions.FeishuJsonResolverExtensions.ConfigureDataModelsResolver();
#endif

        return _services;
    }
}
