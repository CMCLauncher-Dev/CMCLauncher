using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace CMCLauncher.Avalonia.ViewModels;

/// <summary>
/// Avalonia 前端的主会话（Session）：作为整个启动器 UI 的核心 ViewModel，
/// 持有并协调所有服务实例（下载、认证、实例管理、网络代理等），
/// 管理任务执行（前台/后台）、日志记录、游戏启动/退出生命周期，
/// 并通过 <see cref="ObservableState"/> 的变更通知机制驱动 UI 刷新。
/// </summary>
/// <remarks>
/// 线程模型：所有 UI 状态变更通过 <c>dispatch</c> 回调调度到 UI 线程。
/// 后台任务（如游戏启动）通过 <c>backgroundWork</c> 字典管理，
/// 与前台任务（<c>task</c>）互不阻塞。
/// </remarks>
public sealed class LauncherSession : ObservableState, IDisposable
{
    /// <summary>UI 线程调度器：将操作调度到 Avalonia UI 线程执行。</summary>
    readonly Action<Action> dispatch;

    /// <summary>日志文件写入的互斥锁，防止并发写入导致文件损坏。</summary>
    readonly object logGate = new();

    /// <summary>当前前台任务的取消源（null 表示无前台任务运行）。</summary>
    CancellationTokenSource? task;

    /// <summary>当前选中的游戏实例。</summary>
    Instance? selected;

    /// <summary>当前选中的玩家账号。</summary>
    Account? account;

    /// <summary>当前状态栏文本（如"正在下载…"）。</summary>
    string status = "",
        /// <summary>当前 Toast 通知文本（如"下载完成"）。</summary>
        toast = "";

    /// <summary>当前下载进度（0~100），null 表示无进度。</summary>
    double? progress;

    /// <summary>正在运行的游戏列表（支持多实例同时运行）。</summary>
    public RunningGames RunningGames { get; } = new();

    /// <summary>持久化存储（实例、账号、配置等）。</summary>
    public Store Store { get; }

    /// <summary>核心启动引擎（负责游戏进程启动、下载、认证等底层操作）。</summary>
    public LauncherCore Core { get; }

    /// <summary>Modrinth 模组平台服务（下载、搜索、模组包更新）。</summary>
    public ModrinthService Modrinth { get; }

    /// <summary>CurseForge 社区服务（模组包下载、社区内容）。</summary>
    public CurseForgeCommunityService CurseForge { get; }

    /// <summary>聚合社区服务（统一 Modrinth + CurseForge 的搜索/浏览）。</summary>
    public CommunityService Community { get; }

    /// <summary>CMS 蓝图缓存服务（Minecraft 官方 CMS 蓝图下载缓存）。</summary>
    public CmsBlueprints Cms { get; private set; }

    /// <summary>蓝图下载服务（通过 HTTP 下载蓝图文件）。</summary>
    public BlueprintService Blueprints { get; private set; }

    /// <summary>frp 内网穿透管理器（远程访问游戏服务器）。</summary>
    public FrpcManager Frpc { get; }

    /// <summary>Terracotta 服务器管理器（本地 Minecraft 服务器管理）。</summary>
    public TerracottaManager Terracotta { get; }

    /// <summary>frp 配置文件集合。</summary>
    public FrpcConfigurations FrpcProfiles { get; }

    /// <summary>本地化语言目录（加载 locales 目录下的翻译文件）。</summary>
    public LocalizationCatalog Locales { get; }

    /// <summary>主题目录（加载 themes 目录下的主题文件）。</summary>
    public ThemeCatalog Themes { get; }

    /// <summary>操作历史列表（最近 30 条任务记录，UI 绑定用）。</summary>
    public ObservableCollection<OperationState> Operations { get; } = [];

    /// <summary>日志行集合（最近 1500 条，UI 绑定用）。</summary>
    public ObservableCollection<string> Logs { get; } = [];

    /// <summary>用户数据目录（通常为程序所在目录）。</summary>
    public string UserDirectory { get; }

    /// <summary>
    /// 宿主可执行文件路径。
    /// AppImage 环境下返回 APPIMAGE 环境变量指向的文件，
    /// 否则返回当前进程路径（用于启动看门狗子进程）。
    /// </summary>
    public static string HostExecutable =>
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image
        && File.Exists(image)
            ? image
            : Environment.ProcessPath!;

    /// <summary>蓝图/图片下载专用的 HttpClient（配置了代理和 45 秒超时）。</summary>
    HttpClient blueprintHttp;

    /// <summary>图片下载 HttpClient（与蓝图共用同一实例）。</summary>
    public HttpClient ImageHttp => blueprintHttp;

    /// <summary>
    /// 后台任务字典：key 为任务标识（如 "game-launch:{instanceId}"），
    /// value 为 (操作状态, 取消源) 元组。
    /// 后台任务不阻塞 UI 前台操作（如游戏启动不阻止用户浏览其他页面）。
    /// </summary>
    readonly Dictionary<string, (OperationState Item, CancellationTokenSource Cancellation)> backgroundWork = new();

    /// <summary>当前前台操作（null 表示无前台任务）。</summary>
    public OperationState? Active { get; private set; }

    /// <summary>是否有前台任务正在运行（UI 应禁用大部分操作）。</summary>
    public bool Busy => task != null;

    /// <summary>是否有游戏正在运行。</summary>
    public bool GameRunning => RunningGames.Any;

    /// <summary>生成游戏启动任务的唯一 key（基于实例 ID）。</summary>
    static string LaunchKey(Instance instance) => "game-launch:" + instance.Id;

    /// <summary>是否正在启动游戏（防止重复启动）。</summary>
    public bool Launching { get; private set; }

    /// <summary>获取指定实例的游戏启动操作状态（用于 UI 显示启动进度），无则返回 null。</summary>
    public OperationState? LaunchOperation(Instance? instance) =>
        instance == null ? null : backgroundWork.GetValueOrDefault(LaunchKey(instance)).Item;

    /// <summary>
    /// 当前选中的游戏实例。
    /// 设置时同步到持久化配置；游戏启动期间禁止切换（防止文件冲突）。
    /// </summary>
    public Instance? Selected
    {
        get => selected;
        set
        {
            // 游戏启动期间锁定实例选择，防止修改正在使用的文件
            if (Launching)
                return;
            Set(ref selected, value);
            Store.Config.SelectedInstanceId = value?.Id;
        }
    }

    /// <summary>
    /// 当前选中的玩家账号。
    /// 设置时同步到持久化配置。
    /// </summary>
    public Account? Account
    {
        get => account;
        set
        {
            Set(ref account, value);
            Store.Config.SelectedAccount = value?.Key;
        }
    }

    /// <summary>当前状态栏文本（只读，内部通过 <see cref="Stage"/> 更新）。</summary>
    public string Status
    {
        get => status;
        private set => Set(ref status, value);
    }

    /// <summary>当前 Toast 通知文本（只读，任务完成/失败时更新）。</summary>
    public string Toast
    {
        get => toast;
        private set => Set(ref toast, value);
    }

    /// <summary>当前下载进度 0~100（只读，null 表示无进度）。</summary>
    public double? Progress
    {
        get => progress;
        private set => Set(ref progress, value);
    }

    /// <summary>游戏启动完成事件（UI 可订阅以刷新界面）。</summary>
    public event Action? GameStarted;

    /// <summary>所有游戏退出事件（最后一个游戏退出时触发）。</summary>
    public event Action? GameExited;

    /// <summary>
    /// 初始化 Avalonia 前端会话。
    /// 创建并连接所有服务实例，恢复上次选中的实例和账号，
    /// 订阅核心服务的状态/日志/进度事件以驱动 UI 更新。
    /// </summary>
    /// <param name="dispatch">UI 线程调度器（将操作调度到 Avalonia UI 线程）。</param>
    /// <param name="root">数据根目录（null 时使用默认位置）。</param>
    /// <param name="handler">可选的 HTTP 消息处理器（用于测试或自定义网络栈）。</param>
    public LauncherSession(
        Action<Action> dispatch,
        string? root = null,
        HttpMessageHandler? handler = null
    )
    {
        this.dispatch = dispatch;
        UserDirectory = AppContext.BaseDirectory;
        Store = new Store(root);
        Locales = new LocalizationCatalog(Path.Combine(UserDirectory, "locales"));
        Themes = new ThemeCatalog(Path.Combine(UserDirectory, "themes"));
        // 加载可选的外部模组名称翻译映射表（mod_names.json），未提供时仅用内置映射。
        RemoteModNameTranslator.LoadExternal(Path.Combine(UserDirectory, "mod_names.json"));
        // 恢复上次选中的实例（优先按 ID 匹配，否则取第一个）
        selected =
            Store.Config.Instances.FirstOrDefault(i => i.Id == Store.Config.SelectedInstanceId)
            ?? Store.Config.Instances.FirstOrDefault();
        // 恢复上次选中的账号
        account = Store.Config.Accounts.FirstOrDefault(a => a.Key == Store.Config.SelectedAccount);
        // 创建核心启动引擎和各平台服务
        Core = new LauncherCore(Store, handler);
        Modrinth = new ModrinthService(Core, Store);
        CurseForge = new CurseForgeCommunityService(Core, Store, Modrinth);
        Community = new CommunityService(Modrinth, CurseForge);
        Cms = new CmsBlueprints(Path.Combine(Store.Root, "cache", "cms"), Store.Config.Settings);
        // 创建蓝图/图片下载专用的 HttpClient（禁用自动重定向，配置代理）
        var imageHandler = new HttpClientHandler { AllowAutoRedirect = false };
        imageHandler.Proxy = NetworkProxy.Create(Store.Config.Settings);
        imageHandler.UseProxy = imageHandler.Proxy != null;
        blueprintHttp = new HttpClient(imageHandler) { Timeout = TimeSpan.FromSeconds(45) };
        Blueprints = new BlueprintService(blueprintHttp);
        Frpc = new FrpcManager(Store, Core);
        Terracotta = new TerracottaManager(Store, Core);
        // 订阅 Terracotta 服务器输出到日志
        Terracotta.Output += message => Log("TERRACOTTA", message);
        FrpcProfiles = new FrpcConfigurations(Path.Combine(Store.Root, "frpc", "configs"));
        // 订阅核心服务的状态变更 → 更新 UI 状态栏
        Core.Status += Stage;
        // 订阅核心服务的游戏日志 → 写入日志面板
        Core.Log += message => Log("GAME", message);
        // 订阅核心服务的调试日志（仅在开启调试日志时显示）
        Core.DebugLog += message =>
        {
            if (Store.Config.Settings.DebugLogging)
                Log("DEBUG", message);
        };
        // 订阅下载进度 → 更新 UI 进度条（调度到 UI 线程）
        Core.DownloadProgress += value =>
            dispatch(() =>
            {
                if (Active != null)
                {
                    Active.Progress = value;
                    Progress = value;
                }
            });
        // 订阅下载字节数 → 累加到当前操作的已接收量
        Core.DownloadBytes += value =>
        {
            var current = Active;
            if (current != null)
                dispatch(() => current.AddReceived(value));
        };
        // 订阅 Modrinth/CurseForge 的状态变更 → 更新 UI 状态栏
        Modrinth.Status += Stage;
        CurseForge.Status += Stage;
        // 订阅 frpc 输出到日志
        Frpc.Output += message => Log("FRPC", message);
        Log("INFO", $"Avalonia frontend started (PID {Environment.ProcessId})");
    }

    /// <summary>根据当前语言设置翻译 UI 字符串 key 为本地化文本。</summary>
    /// <param name="key">本地化字符串 key。</param>
    /// <returns>翻译后的文本（未找到时返回 key 本身）。</returns>
    public string Ui(string key) => Locales.Translate(Store.Config.Settings.LauncherLanguage, key);

    /// <summary>
    /// 重新配置网络代理设置。
    /// 用户修改代理配置后调用，重建 HttpClient 和 CMS 缓存服务以应用新设置。
    /// 有前台任务运行时禁止调用（防止下载中途切换网络栈）。
    /// </summary>
    public void ConfigureNetwork()
    {
        if (Busy)
            throw new InvalidOperationException(Ui("A task is already running."));
        // 通知核心引擎更新其内部的网络配置
        Core.ConfigureNetwork();
        // 创建新的 HttpClient（应用新的代理设置）
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            Proxy = NetworkProxy.Create(Store.Config.Settings),
            UseProxy = NetworkProxy.Mode(Store.Config.Settings) != "direct",
        };
        var replacement = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
        // 重建 CMS 缓存服务（使用新的网络设置）
        var cms = new CmsBlueprints(
            Path.Combine(Store.Root, "cache", "cms"),
            Store.Config.Settings
        );
        // 释放旧的 HttpClient 和 CMS 服务，替换为新实例
        Cms.Dispose();
        blueprintHttp.Dispose();
        blueprintHttp = replacement;
        Blueprints = new BlueprintService(blueprintHttp);
        Cms = cms;
    }

    /// <summary>
    /// 更新 UI 状态栏文本（调度到 UI 线程执行）。
    /// 同时更新当前前台操作的阶段描述。
    /// </summary>
    /// <param name="value">状态文本的本地化 key。</param>
    void Stage(string value) =>
        dispatch(() =>
        {
            Status = Ui(value);
            if (Active != null)
                Active.Stage = Status;
        });

    /// <summary>
    /// 记录一条日志（同时写入日志文件和 UI 日志面板）。
    /// 日志行格式：[时间] [级别] 消息（敏感信息经 LogRedactor 脱敏）。
    /// 文件写入失败时静默忽略（不影响 UI 日志显示）。
    /// UI 日志面板最多保留 1500 条，超出时移除最旧的。
    /// </summary>
    /// <param name="level">日志级别（如 INFO、WARN、ERROR、GAME、DEBUG 等）。</param>
    /// <param name="message">日志消息内容。</param>
    public void Log(string level, string message)
    {
        // 格式化日志行：时间戳 + 级别 + 脱敏后的消息
        var line = $"[{DateTime.Now:HH:mm:ss}] [{level}] " + LogRedactor.Redact(message);
        try
        {
            // 文件写入需要加锁（多线程可能同时写日志）
            lock (logGate)
            {
                var folder = Path.Combine(Store.Root, "logs");
                Directory.CreateDirectory(folder);
                // 按日期分文件：avalonia-yyyyMMdd.log
                File.AppendAllText(
                    Path.Combine(folder, $"avalonia-{DateTime.Now:yyyyMMdd}.log"),
                    line + Environment.NewLine
                );
            }
        }
        catch { }
        // 更新 UI 日志面板（调度到 UI 线程）
        dispatch(() =>
        {
            Logs.Add(line);
            // 限制日志面板最多 1500 条，防止内存无限增长
            while (Logs.Count > 1500)
                Logs.RemoveAt(0);
        });
    }

    /// <summary>
    /// 执行一个命名任务（前台或后台）。
    /// 前台任务（backgroundKey 为 null）会阻塞 UI（Busy=true），
    /// 后台任务（backgroundKey 非 null）不阻塞 UI，可与其他后台任务并行。
    /// 任务状态（运行中/成功/失败/已取消）会反映到操作历史列表和 Toast 通知。
    /// </summary>
    /// <param name="name">任务名称（本地化 key，显示在操作历史和 Toast 中）。</param>
    /// <param name="operation">要执行的异步操作，接收取消令牌。</param>
    /// <param name="showSuccessToast">成功时是否显示 Toast 通知。</param>
    /// <param name="backgroundKey">
    /// 后台任务标识（非 null 时作为后台任务运行，不阻塞 UI）。
    /// 同一 key 的后台任务不能重复启动。
    /// </param>
    /// <returns>true 表示成功，false 表示被取消。</returns>
    /// <exception cref="InvalidOperationException">已有同类型任务运行时抛出。</exception>
    public async Task<bool> Run(
        string name,
        Func<CancellationToken, Task> operation,
        bool showSuccessToast = true,
        string? backgroundKey = null
    )
    {
        // 前台任务：已有前台任务则拒绝；后台任务：同 key 已存在则拒绝
        if (backgroundKey == null ? Busy : backgroundWork.ContainsKey(backgroundKey))
            throw new InvalidOperationException(Ui("A task is already running."));
        using var cancellation = new CancellationTokenSource();
        // 创建操作状态条目（初始为"运行中"）
        var item = new OperationState(Ui(name)) { Stage = Ui("Processing…"), State = Ui("Running") };
        if (backgroundKey == null)
        {
            // 前台任务：设置全局状态（Busy、Active、Status）
            task = cancellation;
            Active = item;
            Status = item.Title;
            Progress = null;
            Changed(nameof(Busy));
        }
        else
            // 后台任务：仅记录到后台任务字典
            backgroundWork.Add(backgroundKey, (item, cancellation));
        // 插入操作历史列表头部（最新在前）
        Operations.Insert(0, item);
        // 限制操作历史最多 30 条，超出时移除最旧的已完成条目
        while (Operations.Count > 30)
        {
            var oldestCompleted = Operations.LastOrDefault(work => !work.IsRunning);
            if (oldestCompleted == null)
                break;
            Operations.Remove(oldestCompleted);
        }
        try
        {
            // 执行实际操作
            await operation(cancellation.Token);
            // 成功：更新状态为"成功"，进度 100%
            item.State = Ui("Success");
            item.Stage = item.State;
            item.Progress = 100;
            if (showSuccessToast)
                Toast = item.Title + " · " + item.State;
            return true;
        }
        catch (OperationCanceledException ex) when (cancellation.IsCancellationRequested || ex is MemoryOptimizationDeclinedException)
        {
            // 被取消（用户主动取消或内存优化拒绝）：更新状态为"已取消"
            item.State = Ui("Cancelled");
            item.Stage = item.State;
            item.Progress = 0;
            Toast = item.Title + " · " + item.State;
            return false;
        }
        catch (Exception ex)
        {
            // 失败：更新状态为"失败"，记录错误日志，重新抛出
            item.State = Ui("Failed");
            item.Stage = ex.Message;
            item.Progress = 0;
            Log("ERROR", ex.ToString());
            Toast = item.Title + " · " + item.State;
            throw;
        }
        finally
        {
            // 标记操作完成（停止计时）
            item.Finish();
            if (backgroundKey == null)
            {
                // 前台任务：清理全局状态
                task = null;
                Active = null;
                Progress = null;
                Status = item.Stage;
                Changed(nameof(Busy));
            }
            else
                // 后台任务：从字典中移除
                backgroundWork.Remove(backgroundKey);
        }
    }

    /// <summary>取消当前前台任务。</summary>
    public void Cancel() => task?.Cancel();

    /// <summary>指定操作是否可取消（存在且尚未请求取消）。</summary>
    public bool CanCancel(OperationState item) => CancellationFor(item) is { IsCancellationRequested: false };

    /// <summary>取消指定操作（前台或后台）。</summary>
    public void Cancel(OperationState item) => CancellationFor(item)?.Cancel();

    /// <summary>查找指定操作对应的取消源（前台任务或后台任务）。</summary>
    CancellationTokenSource? CancellationFor(OperationState item) =>
        Active == item ? task : backgroundWork.Values.FirstOrDefault(entry => entry.Item == item).Cancellation;

    /// <summary>
    /// 确保实例文件未被游戏占用。
    /// 游戏运行中或正在启动时修改实例文件会导致数据损坏，此时抛出异常。
    /// </summary>
    public void EnsureFilesIdle()
    {
        if (GameRunning || Launching)
            throw new IOException(Ui("Close the game before changing instance files."));
    }

    /// <summary>报告状态消息到 UI 状态栏（供外部服务调用）。</summary>
    public void ReportStatus(string message) => Stage(message);

    /// <summary>
    /// 移除一个玩家账号。
    /// 若移除的是当前选中的账号，则自动切换到下一个可用账号。
    /// </summary>
    /// <param name="identity">要移除的账号。</param>
    public async Task RemoveAccount(Account identity)
    {
        Store.Config.Accounts.RemoveAll(account => account.Key == identity.Key);
        // 若当前选中的账号已被移除或不可用，切换到下一个可用账号
        if (
            Account == null
            || !Store.Config.Accounts.Contains(Account)
            || !MicrosoftAuth.CanUseAccount(Store.Config.Accounts, Account)
        )
            Account = Store.Config.Accounts.FirstOrDefault(account =>
                MicrosoftAuth.CanUseAccount(Store.Config.Accounts, account)
            );
        await Save();
    }

    /// <summary>保存所有配置和实例数据到磁盘。</summary>
    public async Task Save() => await Store.Save();

    /// <summary>添加一个新实例并设为当前选中，然后保存。</summary>
    /// <param name="instance">要添加的实例。</param>
    public async Task AddInstance(Instance instance)
    {
        Store.Config.Instances.Add(instance);
        Selected = instance;
        await Save();
    }

    /// <summary>
    /// 启动一个游戏实例（作为后台任务运行，不阻塞 UI）。
    /// 启动期间 Launching 为 true，防止重复启动和实例切换。
    /// 启动完成后 Launching 恢复为 false，游戏进程在后台继续运行。
    /// </summary>
    /// <param name="instance">要启动的游戏实例。</param>
    /// <exception cref="IOException">模组包更新中、未选择账号或正在启动其他游戏时抛出。</exception>
    public async Task LaunchInstance(Instance instance)
    {
        // 模组包更新期间禁止启动（防止文件冲突）
        if (updatingModpack)
            throw new IOException(Ui("Wait for the modpack update to finish."));
        // 必须已选择账号
        var identity = Account ?? throw new IOException(Ui("Select an instance and account."));
        // 防止重复启动
        if (Launching)
            throw new IOException(Ui("Wait for the current game to finish starting."));
        string key = LaunchKey(instance);
        Launching = true;
        Changed(nameof(Launching));
        try
        {
            // 作为后台任务运行（不阻塞 UI，用户可继续浏览其他页面）
            await Run("Launch game" + " · " + instance.Name, ct =>
            {
                var item = backgroundWork[key].Item;
                Changed(nameof(Launching));
                // 创建进度回调：将核心引擎的进度更新转发到操作状态条目
                var progress = new Progress<(double Value, string Stage)>(update =>
                {
                    if (!item.IsRunning)
                        return;
                    // 进度只增不减（防止回退）
                    item.Progress = Math.Max(item.Progress ?? 0, update.Value);
                    item.Stage = Ui(update.Stage);
                    Changed(nameof(Launching));
                });
                return LaunchInstanceCore(instance, identity, progress, ct);
            }, backgroundKey: key);
        }
        finally
        {
            // 无论成功失败，启动阶段结束后都解锁
            Launching = false;
            Changed(nameof(Launching));
        }
    }

    /// <summary>是否有模组包增量更新正在进行（防止并发更新）。</summary>
    bool updatingModpack;

    /// <summary>
    /// 对实例执行 Modrinth 模组包增量更新。
    /// 对比模组包清单与实例当前模组，下载新增/更新的模组，移除已删除的模组。
    /// 游戏运行中或正在启动时禁止执行（防止文件冲突）。
    /// </summary>
    /// <param name="instance">要更新的实例。</param>
    /// <param name="path">模组包文件路径（.mrpack）。</param>
    /// <returns>true 表示更新成功，false 表示被取消。</returns>
    public async Task<bool> UpdateInstanceModpack(Instance instance, string path)
    {
        // 确保游戏未运行（文件未被占用）
        EnsureFilesIdle();
        // 防止并发更新
        if (updatingModpack)
            throw new IOException(Ui("Wait for the modpack update to finish."));
        ModpackUpdateResult? result = null;
        updatingModpack = true;
        try
        {
            // 作为前台任务运行（阻塞 UI，防止用户操作冲突）
            var succeeded = await Run("Incremental modpack update", async ct =>
            {
                // 在后台线程执行更新（避免阻塞 UI 线程）
                result = await Task.Run(() => Modrinth.UpdatePack(instance, path, ct), ct);
            }, showSuccessToast: false);
            // 成功时显示详细的更新统计（新增/替换/移除/未变）
            if (succeeded && result != null)
                Toast = string.Format(Ui("Modpack updated. Added {0}, replaced {1}, removed {2}, unchanged {3}."),
                    result.Added, result.Replaced, result.Removed, result.Unchanged);
            return succeeded;
        }
        finally { updatingModpack = false; }
    }

    /// <summary>
    /// 游戏启动核心逻辑：刷新账号令牌 → 启动游戏进程 → 启动退出看门狗 → 后台监视游戏退出。
    /// 游戏进程启动后立即返回（不等待游戏退出），退出处理在后台任务中完成。
    /// </summary>
    /// <param name="instance">要启动的游戏实例。</param>
    /// <param name="identity">玩家账号（启动前会刷新令牌）。</param>
    /// <param name="progress">进度回调（转发启动各阶段的进度到 UI）。</param>
    /// <param name="ct">取消令牌。</param>
    async Task LaunchInstanceCore(Instance instance, Account identity,
        IProgress<(double Value, string Stage)> progress, CancellationToken ct)
    {
        // 从配置中查找最新的账号信息（可能已被其他操作更新）
        identity = Store.Config.Accounts.FirstOrDefault(account => account.Key == identity.Key)
            ?? throw new IOException(Ui("Select an instance and account."));
        // 验证账号是否允许使用（如 Microsoft 账号数量限制）
        MicrosoftAuth.EnsureAccountAllowed(Store.Config.Accounts, identity);
        var auth = new MicrosoftAuth(Core);
        // 根据账号类型刷新访问令牌
        if (identity.Type == "microsoft")
        {
            // Microsoft 账号：通过 OAuth 刷新令牌
            var refreshed = await auth.Refresh(identity, MicrosoftAuth.ConfiguredClientId, ct);
            // 更新配置中的账号为刷新后的版本
            Store.Config.Accounts[Store.Config.Accounts.IndexOf(identity)] = refreshed;
            // 若刷新的是当前选中的账号，同步更新 UI 选中状态
            if (Account?.Key == identity.Key)
                Account = refreshed;
            identity = refreshed;
        }
        else if (identity.Type == "yggdrasil")
        {
            // Yggdrasil 账号（第三方服务器）：通过外部认证服务刷新
            using var external = new ExternalAuth(Store.Config.Settings);
            var refreshed = await external.Refresh(Store.Config.Accounts, identity, ct);
            Store.Config.Accounts[Store.Config.Accounts.IndexOf(identity)] = refreshed;
            if (Account?.Key == identity.Key)
                Account = refreshed;
            identity = refreshed;
        }
        // 保存刷新后的账号令牌到磁盘
        await Save();
        // 记录启动时间（用于崩溃报告）
        var launchStarted = DateTimeOffset.UtcNow;
        // 启动游戏进程（核心引擎负责下载缺失文件、构建启动命令、启动 JVM）
        var launched = await Core.Launch(instance, identity, CredentialVault.Read(identity), ct, progress);
        // 将游戏进程加入运行列表
        var running = RunningGames.Add(instance, Store.GameDirectory(instance), launched);
        instance.LastPlayed = DateTime.Now;
        Log("INFO", $"Game JVM started (PID {launched.Id})");
        // 看门狗确认回调（游戏正常退出时调用，通知看门狗不要重启启动器）
        Action? acknowledgeExit = null;
        // Linux 直接跟踪 JVM 进程，不需要独立的看门狗进程
        // （Linux 上渲染器失败或窗口可见性变化不应导致 UI 重新打开）
        if (!OperatingSystem.IsLinux())
        {
            var host = HostExecutable;
            // 单文件部署时（dotnet 宿主）需要传递程序集路径
            var assembly = Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? typeof(Program).Assembly.Location : null;
            try
            {
                // 启动独立的游戏退出看门狗子进程
                acknowledgeExit = CMCLauncher.Platform.GameExitWatchdog.Start(launched, host, assembly);
            }
            catch (Exception ex)
            {
                // 看门狗启动失败不影响游戏运行，仅记录警告
                Log("WARN", "Could not start the independent game-exit monitor: " + ex.Message);
            }
        }

        // 后台任务：监视游戏进程退出（不阻塞 UI）
        _ = Task.Run(async () =>
        {
            // 独立于重定向输出管道，直接通过内核状态检测进程退出
            // （防止管道未关闭导致 WaitForExit 挂起）
            while (true)
            {
                launched.Refresh();
                if (launched.HasExited)
                    break;
                await Task.Delay(250);
            }
            // 游戏退出后完成 options 备份（将游戏运行中修改的选项保存）
            try { await Core.CompleteOptionsLaunch(launched); }
            catch (Exception ex) { Log("ERROR", "Options backup finalization: " + ex); }
            Log("INFO", "Game exited with code " + launched.ExitCode);
            // 非正常退出（退出码非零）且非用户主动停止 → 导出崩溃报告
            if (launched.ExitCode != 0 && !running.StopRequested)
            {
                try
                {
                    // 崩溃报告目录：crash-reports/{guid}/
                    var directory = Path.Combine(Store.Root, "crash-reports", Guid.NewGuid().ToString("N"));
                    var archive = Path.Combine(directory, GameCrashArchive.FileName());
                    // 导出崩溃报告（包含游戏日志、崩溃转储、启动参数等）
                    await GameCrashArchive.Export(archive, launched, Store.GameDirectory(instance),
                        Path.Combine(Store.Root, "logs", $"avalonia-{DateTime.Now:yyyyMMdd}.log"),
                        $"Minecraft {instance.GameVersion}{Environment.NewLine}Exit code: {launched.ExitCode}", launchStarted);
                    Log("INFO", "Game error report: " + archive);
                    // 通过 Toast 通知用户崩溃报告位置
                    dispatch(() => Toast = "Game error report: " + archive);
                }
                catch (Exception ex)
                {
                    // 崩溃报告导出失败不影响主流程
                    Log("WARN", "Could not export the game error report: " + ex.Message);
                }
            }
            // 清理运行状态（调度到 UI 线程）
            dispatch(() =>
            {
                // 从运行列表中移除该游戏
                RunningGames.Remove(running);
                launched.Dispose();
                Changed(nameof(GameRunning));
                // 通知看门狗这是正常退出（防止看门狗重启启动器）
                try
                {
                    acknowledgeExit?.Invoke();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log("WARN", "Game-exit acknowledgment failed: " + ex.Message);
                }
                // 所有游戏都退出时触发 GameExited 事件
                if (!GameRunning)
                    GameExited?.Invoke();
            });
        });
        // 通知 UI 游戏运行状态已变更
        Changed(nameof(GameRunning));
        // 触发游戏启动完成事件
        GameStarted?.Invoke();
        // 保存实例的最后游玩时间
        await Save();
    }

    /// <summary>
    /// 释放会话资源：取消所有运行中的任务，释放所有服务实例。
    /// 在应用关闭时调用。
    /// </summary>
    public void Dispose()
    {
        // 取消前台任务
        task?.Cancel();
        // 取消所有后台任务
        foreach (var entry in backgroundWork.Values.ToArray())
            entry.Cancellation.Cancel();
        // 释放各服务实例（顺序：先释放依赖方，再释放被依赖方）
        Terracotta.Dispose();
        Frpc.Dispose();
        Cms.Dispose();
        CurseForge.Dispose();
        blueprintHttp.Dispose();
        Core.Dispose();
    }
}
