// Simplified Chinese and Japanese. English is the static HTML fallback.
const messages = {
  "appearance": ["外观", "外観"],
  "system": ["跟随系统", "システム設定に従う"],
  "light": ["浅色", "ライト"],
  "dark": ["深色", "ダーク"],
  "language": ["语言", "言語"],
  "nav": ["主导航", "メインナビゲーション"],
  "skip": ["跳到正文", "本文へ移動"],
  "menu": ["菜单", "メニュー"],
  "home": ["首页", "ホーム"],
  "features": ["功能", "機能"],
  "downloads": ["下载", "ダウンロード"],
  "support": ["帮助", "サポート"],
  "plugins": ["插件", "プラグイン"],
  "footer": ["本项目并非 Minecraft 官方产品，与 Mojang 或 Microsoft 无关。", "Minecraft の公式製品ではありません。Mojang および Microsoft とは関係ありません。"],
  "indexTitle": ["CMCLauncher · Minecraft Java 版启动器", "CMCLauncher · Minecraft Java 版ランチャー"],
  "indexMeta": ["CMCLauncher 是一款开源、跨平台的 Minecraft Java 版启动器，支持管理实例、查找模组和整合包以及启动游戏。", "CMCLauncher は複数の OS に対応するオープンソースの Minecraft Java 版ランチャーです。インスタンスの管理、Mod や Mod パックの検索、ゲームの起動ができます。"],
  "featuresMeta": ["了解 CMCLauncher 的实例导入、整合包导出、模组翻译和插件等功能。", "インスタンスのインポート、Mod パックのエクスポート、Mod の翻訳、プラグインなどの機能を紹介します。"],
  "downloadsMeta": ["下载适用于 Windows、Linux、macOS 和 Android 的 CMCLauncher。", "Windows、Linux、macOS、Android 向けの CMCLauncher をダウンロードできます。"],
  "supportMeta": ["查看 CMCLauncher 使用指南、平台说明和问题反馈方式。", "CMCLauncher の初期設定、対応環境、不具合の報告方法をご案内します。"],
  "intro": ["开源的 Minecraft Java 版启动器", "Minecraft Java 版のオープンソースランチャー"],
  "exe": ["下载单文件 EXE", "EXE をダウンロード"],
  "zip": ["完整 ZIP", "完全版 ZIP"],
  "tryBeta": ["下载测试版", "ベータ版を入手"],
  "other": ["其他平台 →", "その他の環境 →"],
  "windows": ["Windows 10（2004 及以上版本）或 Windows 11 · x64", "Windows 10（2004 以降）または Windows 11 · x64"],
  "stable": ["稳定版", "安定版"],
  "stableNote": ["单文件 EXE 可直接运行，ZIP 请先完整解压。", "EXE はそのまま実行できます。ZIP はすべて展開してから起動してください。"],
  "beta": ["测试版", "ベータ版"],
  "betaNote": ["抢先体验新功能。请先备份游戏存档。", "新機能を先行体験できます。事前にセーブデータをバックアップしてください。"],
  "beta-exe": ["测试版 EXE", "ベータ版 EXE"],
  "beta-zip": ["测试版 ZIP", "ベータ版 ZIP"],
  "platforms": ["其他平台", "その他の環境"],
  "linux": ["实验版 · x64 · AppImage、DEB、RPM 和 Arch", "実験版 · x64 · AppImage、DEB、RPM、Arch"],
  "mac": ["预览版 · Apple 芯片和 Intel · 未签名", "プレビュー版 · Apple シリコンと Intel に対応 · 未署名"],
  "legacy": ["实验版 · x64 · Avalonia ZIP，内含已停止支持的 .NET 6", "実験版 · x64 · Avalonia ZIP（サポート終了済みの .NET 6 を同梱）"],
  "featuresIntro": ["管理游戏实例，发现新模组，分享你的整合包。", "インスタンスを管理し、Mod を探して、自分の構成を共有できます。"],
  "importTitle": ["导入实例", "インスタンスのインポート"],
  "importText": ["导入 Minecraft 文件夹或其他启动器的兼容实例。原版和模组版可以使用独立的游戏目录。", "Minecraft フォルダーや他のランチャーの対応インスタンスを取り込めます。バニラと Mod 導入済みの環境は別々のゲームディレクトリで管理できます。"],
  "exportTitle": ["导出整合包", "Mod パックのエクスポート"],
  "exportText": ["选择需要分享的模组、配置、资源包和其他实例文件，打包导出。", "Mod、設定、リソースパックなど、共有したいファイルを選んでアーカイブにまとめられます。"],
  "translateTitle": ["翻译模组", "Mod の翻訳"],
  "translateText": ["将模组译文生成为资源包，在游戏内启用即可，无需修改原始 JAR 文件。", "翻訳したテキストをリソースパックとして生成し、ゲーム内で有効にします。元の JAR ファイルは変更しません。"],
  "browseTitle": ["浏览模组", "Mod の検索"],
  "browseText": ["在 Modrinth 和 CurseForge 查找模组、资源包、光影和整合包，按游戏版本和加载器筛选。", "Modrinth と CurseForge で Mod、リソースパック、シェーダー、Mod パックを探し、ゲームのバージョンやローダーで絞り込めます。"],
  "loaderTitle": ["切换加载器", "ローダーの切り替え"],
  "loaderText": ["为现有实例更换受支持的 Fabric、Forge 或 NeoForge 版本，保留游戏数据。", "ゲームデータを残したまま、既存のインスタンスで Fabric、Forge、NeoForge の対応バージョンに切り替えられます。"],
  "crashTitle": ["崩溃分析", "クラッシュの分析"],
  "crashText": ["查看内置崩溃报告和分析结果，定位故障并收集排查所需的信息。", "内蔵のクラッシュレポートと分析画面で、原因の調査に必要な情報を確認できます。"],
  "pluginTitle": ["安装插件", "プラグインの追加"],
  "pluginText": ["通过插件为启动器添加新页面。你可以浏览插件市场，或安装来源可信的兼容 DLL 文件。", "プラグインでランチャーにページを追加できます。マーケットで探すか、信頼できる配布元の対応 DLL をインストールしてください。"],
  "aiTitle": ["连接 AI 工具", "AI ツールとの連携"],
  "aiText": ["启用内置 MCP 服务器，让兼容客户端与启动器交互。关闭智能体控制即可阻止后续调用。", "MCP サーバーを有効にすると、対応クライアントからランチャーを操作できます。エージェント制御を無効にすると、以降の呼び出しを停止できます。"],
  "availability": ["功能因版本和前端而异，详见[平台支持]和[更新日志]。", "利用できる機能はバージョンやフロントエンドによって異なります。[対応環境]と[リリースノート]をご覧ください。"],
  "supportIntro": ["了解如何开始游戏，或排查游戏崩溃问题。", "ゲームの始め方とクラッシュ時の対処方法をご案内します。"],
  "first": ["首次启动", "初回起動"],
  "stepDownload": ["为你的系统[下载 CMCLauncher]。", "お使いの環境に合わせて [CMCLauncher をダウンロード]します。"],
  "stepJava": ["登录账号，选择已有的 Java 或下载新版本。", "ログインし、インストール済みの Java を選ぶか、新しくダウンロードします。"],
  "stepPlay": ["导入或创建实例，然后启动游戏。", "インスタンスを取り込むか新規作成して、ゲームを起動します。"],
  "faq": ["常见问题", "よくある質問"],
  "which": ["该下载哪个版本？", "どのビルドを選べばよいですか？"],
  "whichAnswer": ["在[下载页]查看版本、系统架构和测试状态。WinUI 3 与 Avalonia 的安装包不能混用。", "[ダウンロードページ]でバージョン、アーキテクチャ、テスト状況をご確認ください。WinUI 3 版と Avalonia 版のパッケージは併用できません。"],
  "java": ["需要安装 .NET 或 Java 吗？", ".NET や Java は必要ですか？"],
  "javaAnswer": ["标准 Windows ZIP 已包含 .NET 和 Windows App SDK，其他版本请查看对应说明。Minecraft 需要 Java，可在启动器内下载或选择已有安装。", "Windows の標準 ZIP には .NET と Windows App SDK が含まれます。他のパッケージは各説明をご確認ください。Minecraft に必要な Java はランチャー内で選択またはダウンロードできます。"],
  "existing": ["能使用已有的 Minecraft 实例吗？", "既存の Minecraft 環境は使えますか？"],
  "existingAnswer": ["可以。你可以导入已有实例或支持的整合包。迁移实例或尝试实验版前，请先备份重要存档。", "はい。既存の環境や対応する Mod パックを取り込めます。移行や実験版の利用前に、大切なセーブデータをバックアップしてください。"],
  "report": ["如何反馈问题？", "不具合はどこで報告できますか？"],
  "reportAnswer": ["请在 [GitHub Issues] 提交问题，注明操作系统、启动器版本、前端和复现步骤。上传日志前请移除密钥和个人信息。", "[GitHub Issues] に OS、ランチャーのバージョン、フロントエンド、再現手順を記載してください。ログを添付する前に機密情報や個人情報を削除してください。"],
  "crash": ["游戏崩溃了怎么办？", "ゲームがクラッシュしたら？"],
  "crashAnswer": ["打开启动器的崩溃分析页面，检查报告中是否有不兼容的模组，并确认实例使用的 Java 版本是否正确。", "ランチャーのクラッシュ分析画面で、互換性のない Mod が報告されていないか確認し、インスタンスの Java バージョンも確認してください。"],
  "issue": ["反馈问题 ↗", "不具合を報告 ↗"],
  "downloadsTitle": ["下载 · CMCLauncher", "ダウンロード · CMCLauncher"],
  "featuresTitle": ["功能 · CMCLauncher", "機能 · CMCLauncher"],
  "supportTitle": ["帮助 · CMCLauncher", "サポート · CMCLauncher"],
};

const picker = document.querySelector('#language');
const preferenceKey = 'cmclauncher.language';
const locales = ['zh', 'ja', 'en'];
const originals = Array.from(document.querySelectorAll('[data-i18n]'), node => ({
  node,
  english: node.cloneNode(true),
}));

function preferredLanguage() {
  try {
    const saved = localStorage.getItem(preferenceKey);
    if (locales.includes(saved)) return saved;
  } catch {
    // Storage may be disabled.
  }
  return (navigator.languages || [navigator.language])
    .map(tag => tag.split('-')[0])
    .find(code => locales.includes(code)) || 'en';
}

function applyLanguage(code) {
  const index = locales.indexOf(code);
  document.documentElement.lang = code === 'zh' ? 'zh-Hans' : code;
  picker.value = code;
  const theme = document.querySelector('#theme');
  theme.title = messages.appearance[index] ?? 'Appearance';
  theme.setAttribute('aria-label', theme.title);
  picker.setAttribute('aria-label', messages.language[index] ?? 'Language');
  document.querySelector('#main-nav').setAttribute('aria-label', messages.nav[index] ?? 'Main navigation');

  for (const { node, english } of originals) {
    const text = messages[node.dataset.i18n]?.[index];
    if (node.matches('meta')) {
      node.content = text ?? english.content;
    } else if (!text) {
      node.replaceChildren(...english.cloneNode(true).childNodes);
    } else {
      // Brackets translate link labels while keeping the original destinations.
      const links = english.querySelectorAll('a');
      const parts = text.split(/\[([^\]]+)\]/).map((part, i) => {
        if (i % 2 === 0) return part;
        const link = links[(i - 1) / 2].cloneNode(false);
        link.textContent = part;
        return link;
      });
      node.replaceChildren(...parts);
    }
  }
}

applyLanguage(preferredLanguage());
picker.hidden = false;
picker.addEventListener('change', () => {
  applyLanguage(picker.value);
  try {
    localStorage.setItem(preferenceKey, picker.value);
  } catch {
    // The current page still works without storage.
  }
});
window.addEventListener('pageshow', event => {
  if (event.persisted) applyLanguage(preferredLanguage());
});
