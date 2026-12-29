# CMCLauncher Plugin API 0.1

插件在启动器进程内运行，拥有启动器进程的权限。加载上下文隔离程序集依赖。SHA256 校验下载完整性。市场默认使用官方 HTTPS Registry。启动器安全模式可通过 `--disable-plugins` 或环境变量 `CMCLAUNCHER_DISABLE_PLUGINS=1` 启用。

## 工具箱插件

启动器默认只提供陶瓦联机。其余九种工具的源码、元数据和 DLL 由 [CMCLauncher-Plugins](https://github.com/CMCLauncher-Dev/CMCLauncher-Plugins/tree/main/tools) 单独发布。首次启动和升级不会自动安装工具。请从插件市场选择当前桌面端对应的版本，在“已安装”页启用、停用或卸载。开发者工具需要同时打开开发者模式，内存优化只在支持的平台显示。

桌面工具使用 API 0.2 的 `ILauncherToolFactory`，通过 `CreateTool` 创建窗口级实例。ID 采用 `tool-<工具名>-winui` 或 `tool-<工具名>-avalonia`。工具使用对应宿主的内部控件接口，需要与宿主一起验证兼容性。普通页面插件继续使用 API 0.1。两种插件共用安装记录、下载校验、回滚与安全模式。

便携版优先使用程序目录下的 `plugins`，Windows 单文件版使用已有的 `cmcl/plugins`，与 `cmcl/locales` 和 `cmcl/themes` 同级。外层 EXE 所在目录不可写时，使用 `%LOCALAPPDATA%/CMCLauncher/cmcl/plugins`。Linux 系统安装版（DEB、RPM、Arch）和 AppImage 直接使用启动器用户数据目录下的 `plugins`。其他版本无法创建或写入程序旁的插件目录时，也使用用户数据目录。无需以管理员身份运行启动器。旧版用户数据目录中有安装记录的插件仍可使用。

Portable builds prefer `plugins` beside the executable. Windows single-file builds use `cmcl/plugins` alongside `cmcl/locales` and `cmcl/themes`, falling back to `%LOCALAPPDATA%/CMCLauncher/cmcl/plugins` when the outer EXE directory is read-only. Linux packages (DEB, RPM, Arch) and AppImages use `plugins` in the launcher's per-user data directory. Other builds fall back to that location if they cannot create or write to the program's plugin directory. Previously indexed plugins in the user profile remain available.

工具的核心回归测试可通过 `-p:ToolSources=<插件仓库绝对路径>/tools/Shared` 启用。

## 构建插件

单独构建 `CMCLauncher.Plugin.Abstractions/CMCLauncher.Plugin.Abstractions.csproj`，插件项目引用生成的 API 程序集。入口类须公开、可无参构造，并实现 `IPluginPageFactory<TControl>`。Avalonia 入口使用 `Avalonia.Controls.Control`，WinUI 入口使用 `Microsoft.UI.Xaml.Controls.Control`。各平台入口独立构建，公共接口程序集可供两个项目共同引用。

入口依次收到 `InitializeAsync`、`EnableAsync` 和 `CreatePage`。页面可实现 `IPluginPage` 接收进入、离开和释放回调。宿主在验证安装或更新时也会临时创建页面并执行完整生命周期。初始化和回调应能重复执行，处理取消，并释放事件订阅、线程和原生资源。等控件的框架 Loaded 事件再访问挂载后的视觉树。导航、通知、对话框和外观事件在 UI 线程上使用。

`IPluginHost` 提供插件标识、版本、专属数据目录、宿主版本、语言、主题、外观变化事件、日志和导航。插件自身管理其目录下的文件。日志存放在 `PluginData/<id>/logs/plugin.log`。

宿主还提供可选的 `IPluginPlatform`、`IPluginStorage`、`IPluginLogger` 与 `IPluginUiDispatcher`。插件可用 `host is IPluginStorage storage` 等类型检查判断宿主是否提供对应能力。旧宿主可继续使用原有接口。

Hosts also expose the optional `IPluginPlatform`, `IPluginStorage`, `IPluginLogger` and `IPluginUiDispatcher` capabilities. Plugins can detect support with type checks such as `host is IPluginStorage storage`. Older hosts continue to support the original interfaces.

插件可通过可选接口 `IPluginConfiguration.ConfigurationFilePath` 获取 DLL 同目录的 `config.json` 路径。安装新插件时，宿主会创建空 JSON 对象，或保留安装包自带的配置。此前安装的插件会在下次打开时补齐。更新时会复制旧版配置，实际启用新版前再同步一次，以保留等待重启期间的编辑。回滚会恢复旧版及其配置。原有 `IPluginStorage.ConfigurationDirectory` 继续可用。

The optional `IPluginConfiguration.ConfigurationFilePath` points to `config.json` next to the entry DLL. The host creates it at install time, or on the first subsequent open for existing plugins. Updates carry over configuration from the running version, including changes made while a restart is pending. Rollback restores the previous version and its configuration. Existing `IPluginStorage.ConfigurationDirectory` paths remain available.

`IPluginClipboard` 复制文本，`IPluginFilePicker` 返回用户选中的本地路径，`IPluginInstances` 返回实例摘要快照。文件选择器在用户关闭系统对话框后处理调用取消。

`IPluginClipboard` copies text, `IPluginFilePicker` returns the local path selected by the user, and `IPluginInstances` returns a snapshot of instance summaries. The file picker observes cancellation after the native dialog closes.

API 0.1 采用精确版本匹配。未来 API 变更应在宿主中显式声明兼容支持后，再放宽匹配范围。清单内的启动器版本范围包含上下界，发布版本按 SemVer 排序。

## Registry 和 DLL 直发

市场读取官方仓库的 `plugins/index.json`，按 `metadata` 找到插件目录中的 `info.json`，再按 `download.path` 获取单个 DLL。官方目录读取固定在同一个 Git 提交。宿主核对入口、版本约束、DLL 大小和 SHA256。直发产物直接引用公共宿主合同，Alpha 和 Beta 版本需要切换到对应渠道。

市场支持直发元数据的 `localizations` 和 `logo`。本地化名称和描述按当前语言分别匹配，缺少的字段回退到默认文案。标志支持字体字形与 32×32 PNG，PNG 从同一 Git 提交读取。

在上述选定的插件目录中，直发插件保存到 `plugins/<仓库插件目录>/`，目录包含 `info.json` 和入口 DLL。安装状态保存于 `plugins/index.json`。市场缓存、下载暂存和回滚副本分别使用 `registry-cache`、`.staging` 和 `.rollback` 子目录。用户数据继续保存于 `PluginData/<id>/`。

## 旧版 Registry 和 ZIP

沿用插件仓库的 `registry.schema.json`、`registry-plugin.schema.json`、`release.schema.json` 和 `plugin.schema.json`。索引的 `metadata` 路径相对于索引 URL。版本记录给出渠道、封锁标记、依赖约束以及各平台包的 HTTPS URL、SHA256 和字节数。Stable 默认排除预发行版本。其他渠道由用户切换。

将 `plugin.json` 和所选平台的入口 DLL 放在 ZIP 根目录。托管私有 DLL 可随入口放置，也可放在 `dependencies/`。保留标准 .NET `.deps.json` 和 RID 布局，以便 `AssemblyDependencyResolver` 解析托管及原生依赖。宿主共享 API 和 UI 框架程序集，插件包可省略这些程序集。插件间版本依赖用于检查是否已安装并启用，程序集绑定仍走各自的加载上下文。

宿主继续识别旧版 `Plugins/installed.json` 和已有 ZIP 插件。新写入的安装索引使用原子替换。首次运行新进程时验证已启用的待更新版本。如果新版本加载失败且旧版本仍可用，恢复旧记录。当前进程加载过的插件会保守地要求重启完成更新或卸载。卸载保留 `PluginData`。插件运行异常记录在独立日志中。原生崩溃和进程级异常可能影响启动器。

Windows 单文件发行版先解包启动器运行时，再以常规桌面程序启动。市场安装的 DLL 一直位于应用数据目录。常规桌面发布保持现有裁剪设定，WinUI 可选裁剪配置保留公共 API 程序集。

## 插件仓库对接状态

官方仓库提供 WinUI 和 Avalonia 的 DLL 直发示例。开发时可传入 `-p:PluginApiAssembly=<绝对路径>` 使用公共合同编译入口。仓库的旧版 ZIP 脚本生成的预览适配器仅用于仓库本地测试。

Registry 展示描述和分类可以独立编辑。宿主匹配 ID、名称、作者、许可证、版本、兼容性和依赖。已安装插件从索引下架后，宿主仍会检查 `plugins/<id>.json` 中的版本封锁状态。

Core 测试使用独立的测试 DLL、私有依赖和内存 HTTP 传输。两个桌面前端的 `--verify-ui` 流程包含市场入口、抽屉开关、标签页和查询状态测试。
