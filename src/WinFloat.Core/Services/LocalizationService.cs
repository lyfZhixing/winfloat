using System.Globalization;

namespace WinFloat.Core.Services;

/// <summary>Supported UI language descriptor.</summary>
public sealed record LanguageOption(string Code, string NativeName);

/// <summary>
/// Lightweight runtime localization service supporting Simplified Chinese, Traditional Chinese,
/// English, Japanese, and Korean across Core, Interop, and WinUI 3 views with instant live switching.
/// </summary>
public static class LocalizationService
{
    public const string ZhCn = "zh-CN";
    public const string ZhTw = "zh-TW";
    public const string EnUs = "en-US";
    public const string JaJp = "ja-JP";
    public const string KoKr = "ko-KR";

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new(ZhCn, "简体中文"),
        new(ZhTw, "繁體中文"),
        new(EnUs, "English"),
        new(JaJp, "日本語"),
        new(KoKr, "한국어")
    ];

    private static string _currentLanguage = ZhCn;

    public static string CurrentLanguage => Volatile.Read(ref _currentLanguage);

    public static event Action<string>? LanguageChanged;

    /// <summary>Detects the best matching supported language from the current OS UI culture.</summary>
    public static string DetectSystemLanguage()
    {
        string name = CultureInfo.CurrentUICulture.Name;
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("HK", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("MO", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Hant", StringComparison.OrdinalIgnoreCase))
            {
                return ZhTw;
            }

            return ZhCn;
        }

        if (name.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return JaJp;
        if (name.StartsWith("ko", StringComparison.OrdinalIgnoreCase)) return KoKr;
        if (name.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return EnUs;

        return EnUs;
    }

    public static string NormalizeLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return DetectSystemLanguage();
        }

        foreach (var opt in SupportedLanguages)
        {
            if (string.Equals(opt.Code, code.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return opt.Code;
            }
        }

        return DetectSystemLanguage();
    }

    public static void SetLanguage(string? code)
    {
        string normalized = NormalizeLanguage(code);
        string previous = Interlocked.Exchange(ref _currentLanguage, normalized);
        if (!string.Equals(previous, normalized, StringComparison.Ordinal))
        {
            LanguageChanged?.Invoke(normalized);
        }
    }

    public static string Get(string key, string? overrideLanguage = null)
    {
        string lang = overrideLanguage is not null ? NormalizeLanguage(overrideLanguage) : CurrentLanguage;
        if (Tables.TryGetValue(lang, out var table) && table.TryGetValue(key, out var value))
        {
            return value;
        }

        if (Tables[EnUs].TryGetValue(key, out var fallbackEn))
        {
            return fallbackEn;
        }

        return key;
    }

    public static string Format(string key, params object[] args)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), args);
    }

    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new(StringComparer.OrdinalIgnoreCase)
    {
        [ZhCn] = new(StringComparer.Ordinal)
        {
            // Language Picker
            ["LangPicker.WindowTitle"] = "欢迎使用 WinFloat · 选择语言",
            ["LangPicker.Heading"] = "选择界面语言",
            ["LangPicker.Subtitle"] = "可随时在托盘「偏好设置」中重新切换语言。",
            ["LangPicker.Confirm"] = "开始使用",

            // Tray Menu
            ["Tray.NewSelection"] = "新建悬浮视图... ({0})",
            ["Tray.ShowAll"] = "显示全部悬浮窗 ({0})",
            ["Tray.HideAll"] = "隐藏全部悬浮窗 ({0})",
            ["Tray.ActiveViews"] = "当前悬浮视图",
            ["Tray.NoActiveViews"] = "暂无活跃视图",
            ["Tray.UntitledWindow"] = "未命名窗口",
            ["Tray.Badge.Minimized"] = " [最小化]",
            ["Tray.Badge.Closed"] = " [已关闭]",
            ["Tray.Badge.AccessDenied"] = " [权限不足]",
            ["Tray.Badge.Paused"] = " [已暂停]",
            ["Tray.Badge.Hidden"] = " [已隐藏]",
            ["Tray.Hide"] = "隐藏",
            ["Tray.Show"] = "显示",
            ["Tray.JumpToSource"] = "跳回源窗口",
            ["Tray.Close"] = "关闭",
            ["Tray.Settings"] = "偏好设置...",
            ["Tray.CheckUpdate"] = "检查更新...",
            ["Tray.Startup"] = "开机自启",
            ["Tray.RestartAsAdmin"] = "以管理员身份重启",
            ["Tray.AlreadyAdmin"] = "已以管理员身份运行",
            ["Tray.Exit"] = "退出 WinFloat",
            ["Tray.Started.Title"] = "WinFloat 已在系统托盘运行",
            ["Tray.Started.Message"] = "请点击右下角系统托盘图标打开菜单，或按 {0} 开始框选悬浮。",

            // Region Picker Overlay
            ["Picker.Reselect"] = "重选",
            ["Picker.Cancel"] = "取消",
            ["Picker.Confirm"] = "✓ 确认",
            ["Picker.Locked"] = "已锁定",

            // FloatingView Context Menu & Toolbar
            ["Float.Menu.JumpToSource"] = "跳转到源窗口",
            ["Float.Menu.KeepAlive"] = "后台保活（收纳源窗口）",
            ["Float.Menu.Interact"] = "交互模式（实验性 · 转发键鼠输入）",
            ["Float.Menu.Collapse"] = "收起为贴边条 / 悬浮球",
            ["Float.Menu.Expand"] = "展开悬浮窗",
            ["Float.Menu.ResetSize"] = "重置为 1:1 尺寸",
            ["Float.Menu.CornerRadius"] = "圆角大小",
            ["Float.Corner.None"] = "无 (0px)",
            ["Float.Corner.Small"] = "小 (6px)",
            ["Float.Corner.Medium"] = "中 (10px)",
            ["Float.Corner.Large"] = "大 (16px)",
            ["Float.Menu.CloseCurrent"] = "关闭当前悬浮窗",
            ["Float.Menu.CloseAll"] = "关闭全部悬浮窗",

            ["Float.Tip.TitleDoubleTap"] = "双击跳转到源窗口",
            ["Float.Tip.Pause"] = "暂停 / 恢复画面",
            ["Float.Tip.Fps"] = "切换帧率 / 帧同步（支持滚轮快切与自定义）",
            ["Float.Tip.Opacity"] = "调节纯内容透明度（Ctrl + 滚轮）",
            ["Float.Tip.TopMost"] = "置顶显示",
            ["Float.Tip.AllDesktops"] = "跨虚拟桌面显示",
            ["Float.Tip.KeepAlive"] = "后台保活（收纳源窗口防遮挡/最小化/切桌面静帧）",
            ["Float.Tip.Interact"] = "交互模式（实验性：转发鼠标、滚轮与键盘输入，部分程序可能不兼容）",
            ["Float.Tip.Collapse"] = "收起悬浮窗（贴边细条 / 拖出变悬浮球）",
            ["Float.Tip.EdgeStrip"] = "单击展开 · 拖离边缘变为悬浮球",
            ["Float.Tip.FloatingBall"] = "单击展开 · 拖至屏幕边缘贴边",
            ["Float.Tip.Close"] = "关闭悬浮窗",

            ["Float.Fps.Title"] = "渲染帧率",
            ["Float.Fps.SyncButton"] = "同步源窗口帧率（跟随源）",
            ["Float.Fps.SyncShort"] = "同步",
            ["Float.Fps.CustomPlaceholder"] = "自定义 (1-240)",
            ["Float.Fps.Apply"] = "应用",
            ["Float.Opacity.Label"] = "内容透明度: {0}%",

            ["Float.Badge.Paused"] = "PAUSED",
            ["Float.Badge.Minimized"] = "源已最小化 · 点击恢复",
            ["Float.Badge.Closed"] = "源窗口已关闭",
            ["Float.Badge.OccludedFreeze"] = "⚡ 源窗口被遮挡已静帧 · 点击保活",
            ["Float.AccessDenied"] = "目标窗口以管理员权限运行，请以管理员身份重启 WinFloat 以捕获",

            ["Float.Hint.InteractKeepAlive"] = "🖱 交互中 · 拖顶栏移动 / 双击顶栏唤醒",
            ["Float.Hint.InteractWoken"] = "🖱 交互中 · 双击顶栏收回",
            ["Float.Hint.InteractOnly"] = "🖱 交互模式 · 拖顶栏移动",
            ["Float.Hint.KeepAlive"] = "⚡ 双击唤醒",
            ["Float.Hint.Woken"] = "↩ 双击收回",

            ["Float.Toast.TempWoken"] = "已临时唤醒 · 再次双击收回后台",
            ["Float.Toast.Restashed"] = "已收回后台保活",
            ["Float.Toast.InteractOn"] = "交互模式已开启 · 可点击/滚轮/输入",
            ["Float.Toast.InteractOff"] = "已返回观察模式",
            ["Float.Toast.KeepAliveDenied"] = "源窗口权限更高，无法后台保活",
            ["Float.Toast.KeepAliveOnSaved"] = "已开启后台保活（已记住此应用）",
            ["Float.Toast.KeepAliveOn"] = "已开启后台保活 · 双击画面可唤醒",
            ["Float.Toast.KeepAliveInScreen"] = "已开启屏内沉底保活（兼容传统窗口）",
            ["Float.Toast.KeepAliveFallback"] = "检测到边缘静帧 · 已自动切换为屏内沉底保活",
            ["Float.Toast.KeepAliveOffSaved"] = "已关闭后台保活（已记住此应用）",
            ["Float.Toast.KeepAliveOff"] = "已恢复源窗口",
            ["Float.Toast.FpsSync"] = "已切换为源窗口帧同步",
            ["Float.Toast.FpsSet"] = "帧率已设为 {0} fps",
            ["Float.Toast.FpsInvalid"] = "请输入 1 ~ 240 之间的整数帧率",

            // Settings Window
            ["Settings.WindowTitle"] = "WinFloat 偏好设置",
            ["Settings.Heading"] = "偏好设置",
            ["Settings.Section.General"] = "常规",
            ["Settings.Tab.General"] = "常规",
            ["Settings.Tab.Defaults"] = "悬浮窗",
            ["Settings.Tab.Hotkeys"] = "快捷键",
            ["Settings.Tab.Updates"] = "更新",
            ["Settings.Language"] = "界面语言",
            ["Settings.Theme"] = "主题",
            ["Settings.Theme.System"] = "跟随系统",
            ["Settings.Theme.Light"] = "浅色",
            ["Settings.Theme.Dark"] = "深色",
            ["Settings.Startup"] = "开机自动启动 WinFloat",
            ["Settings.On"] = "开启",
            ["Settings.Off"] = "关闭",
            ["Settings.Section.Defaults"] = "默认悬浮窗参数",
            ["Settings.DefaultFps"] = "默认帧率",
            ["Settings.Fps.Sync"] = "同步源窗口（帧同步）",
            ["Settings.Fps.Custom"] = "自定义...",
            ["Settings.Fps.CustomLabel"] = "自定义帧率 (1-240 fps)",
            ["Settings.Fps.CustomPlaceholder"] = "例如 24 / 90 / 144",
            ["Settings.DefaultOpacity"] = "默认内容透明度: {0}%",
            ["Settings.DefaultCorner"] = "默认圆角大小",
            ["Settings.DefaultTopMost"] = "默认置顶显示",
            ["Settings.DefaultAllDesktops"] = "默认跨虚拟桌面显示",
            ["Settings.Section.Hotkeys"] = "全局快捷键",
            ["Settings.Hotkey.Selection"] = "呼出选区遮罩（选窗 / 拉框）",
            ["Settings.Hotkey.SelectionPlaceholder"] = "例如 Ctrl+Shift+F",
            ["Settings.Hotkey.Toggle"] = "一键隐藏 / 显示全部悬浮窗",
            ["Settings.Hotkey.TogglePlaceholder"] = "例如 Ctrl+Shift+H",
            ["Settings.Section.Updates"] = "应用更新",
            ["Settings.UpdateSource"] = "更新源",
            ["Settings.UpdateSource.Auto"] = "自动（优先 Gitee）",
            ["Settings.UpdateSource.Gitee"] = "仅 Gitee（国内加速）",
            ["Settings.UpdateSource.GitHub"] = "仅 GitHub（官方源）",
            ["Settings.CurrentVersion"] = "当前版本: v{0}",
            ["Settings.CheckUpdate"] = "检查更新",
            ["Settings.InstallUpdate"] = "下载并安装更新",
            ["Settings.Cancel"] = "取消",
            ["Settings.Save"] = "保存并应用",
            ["Settings.Error.InvalidHotkey"] = "快捷键格式无效，请使用类似 Ctrl+Shift+F 的组合。",
            ["Settings.Error.InvalidFps"] = "自定义帧率必须是 1 ~ 240 之间的整数。",

            // Update Service & Status
            ["Update.Checking"] = "正在从 Gitee / GitHub 检查最新版本...",
            ["Update.CheckFailed"] = "检查更新失败，请稍后重试。",
            ["Update.Found"] = "发现新版本 v{0}{1}，点击右侧按钮下载并替换安装。",
            ["Update.UpToDate"] = "当前已是最新版本 (v{0} · 已通过 {1} 验证)。",
            ["Update.DownloadingAsset"] = "正在下载 {0}...",
            ["Update.DownloadingPercent"] = "正在下载更新包... {0}%",
            ["Update.Extracting"] = "正在解压并准备替换重启...",
            ["Update.InstallFailed"] = "下载或安装失败：{0}",
            ["Update.Source.Gitee"] = "Gitee 加速源",
            ["Update.Error.NoConnection"] = "无法连接更新服务器（Gitee: {0}；GitHub: {1}）。",
            ["Update.Error.SingleSourceFailed"] = "无法连接 {0} 更新服务器：{1}。",
            ["Update.Error.NoPackage"] = "无可用包",
            ["Update.Error.InvalidResponse"] = "响应格式无效",
            ["Update.Error.NoZip"] = "未找到压缩包",
            ["Update.Error.Timeout"] = "请求超时",
            ["Update.Error.MissingExe"] = "更新包中未找到 WinFloat.App.exe。"
        },

        [ZhTw] = new(StringComparer.Ordinal)
        {
            ["LangPicker.WindowTitle"] = "歡迎使用 WinFloat · 選擇語言",
            ["LangPicker.Heading"] = "選擇介面語言",
            ["LangPicker.Subtitle"] = "可隨時在系統匣「偏好設定」中重新切換語言。",
            ["LangPicker.Confirm"] = "開始使用",

            ["Tray.NewSelection"] = "新增懸浮視圖... ({0})",
            ["Tray.ShowAll"] = "顯示全部懸浮窗 ({0})",
            ["Tray.HideAll"] = "隱藏全部懸浮窗 ({0})",
            ["Tray.ActiveViews"] = "目前懸浮視圖",
            ["Tray.NoActiveViews"] = "暫無活躍視圖",
            ["Tray.UntitledWindow"] = "未命名視窗",
            ["Tray.Badge.Minimized"] = " [已最小化]",
            ["Tray.Badge.Closed"] = " [已關閉]",
            ["Tray.Badge.AccessDenied"] = " [權限不足]",
            ["Tray.Badge.Paused"] = " [已暫停]",
            ["Tray.Badge.Hidden"] = " [已隱藏]",
            ["Tray.Hide"] = "隱藏",
            ["Tray.Show"] = "顯示",
            ["Tray.JumpToSource"] = "跳回來源視窗",
            ["Tray.Close"] = "關閉",
            ["Tray.Settings"] = "偏好設定...",
            ["Tray.CheckUpdate"] = "檢查更新...",
            ["Tray.Startup"] = "開機自動啟動",
            ["Tray.RestartAsAdmin"] = "以系統管理員身分重新啟動",
            ["Tray.AlreadyAdmin"] = "已以系統管理員身分執行",
            ["Tray.Exit"] = "結束 WinFloat",
            ["Tray.Started.Title"] = "WinFloat 已在系統匣執行",
            ["Tray.Started.Message"] = "請點擊右下角系統匣圖示開啟選單，或按 {0} 開始框選懸浮。",

            ["Picker.Reselect"] = "重選",
            ["Picker.Cancel"] = "取消",
            ["Picker.Confirm"] = "✓ 確認",
            ["Picker.Locked"] = "已鎖定",

            ["Float.Menu.JumpToSource"] = "跳轉至來源視窗",
            ["Float.Menu.KeepAlive"] = "背景保活（收納來源視窗）",
            ["Float.Menu.Interact"] = "互動模式（實驗性 · 轉發鍵鼠輸入）",
            ["Float.Menu.Collapse"] = "收起為貼邊條 / 懸浮球",
            ["Float.Menu.Expand"] = "展開懸浮窗",
            ["Float.Menu.ResetSize"] = "重設為 1:1 尺寸",
            ["Float.Menu.CornerRadius"] = "圓角大小",
            ["Float.Corner.None"] = "無 (0px)",
            ["Float.Corner.Small"] = "小 (6px)",
            ["Float.Corner.Medium"] = "中 (10px)",
            ["Float.Corner.Large"] = "大 (16px)",
            ["Float.Menu.CloseCurrent"] = "關閉目前懸浮窗",
            ["Float.Menu.CloseAll"] = "關閉全部懸浮窗",

            ["Float.Tip.TitleDoubleTap"] = "雙擊跳轉至來源視窗",
            ["Float.Tip.Pause"] = "暫停 / 恢復畫面",
            ["Float.Tip.Fps"] = "切換幀率 / 幀同步（支援滾輪快切與自訂）",
            ["Float.Tip.Opacity"] = "調整純內容透明度（Ctrl + 滾輪）",
            ["Float.Tip.TopMost"] = "置頂顯示",
            ["Float.Tip.AllDesktops"] = "跨虛擬桌面顯示",
            ["Float.Tip.KeepAlive"] = "背景保活（收納來源視窗防遮擋/最小化/切桌面靜幀）",
            ["Float.Tip.Interact"] = "互動模式（實驗性：轉發滑鼠、滾輪與鍵盤輸入，部分程式可能不相容）",
            ["Float.Tip.Collapse"] = "收起懸浮窗（貼邊細條 / 拖出變懸浮球）",
            ["Float.Tip.EdgeStrip"] = "單擊展開 · 拖離邊緣變為懸浮球",
            ["Float.Tip.FloatingBall"] = "單擊展開 · 拖至螢幕邊緣貼邊",
            ["Float.Tip.Close"] = "關閉懸浮窗",

            ["Float.Fps.Title"] = "渲染幀率",
            ["Float.Fps.SyncButton"] = "同步來源視窗幀率（跟隨來源）",
            ["Float.Fps.SyncShort"] = "同步",
            ["Float.Fps.CustomPlaceholder"] = "自訂 (1-240)",
            ["Float.Fps.Apply"] = "套用",
            ["Float.Opacity.Label"] = "內容透明度: {0}%",

            ["Float.Badge.Paused"] = "PAUSED",
            ["Float.Badge.Minimized"] = "來源已最小化 · 點擊恢復",
            ["Float.Badge.Closed"] = "來源視窗已關閉",
            ["Float.Badge.OccludedFreeze"] = "⚡ 來源視窗被遮擋已靜幀 · 點擊保活",
            ["Float.AccessDenied"] = "目標視窗以系統管理員權限執行，請以系統管理員身分重新啟動 WinFloat 以擷取",

            ["Float.Hint.InteractKeepAlive"] = "🖱 互動中 · 拖曳頂欄移動 / 雙擊頂欄喚醒",
            ["Float.Hint.InteractWoken"] = "🖱 互動中 · 雙擊頂欄收回",
            ["Float.Hint.InteractOnly"] = "🖱 互動模式 · 拖曳頂欄移動",
            ["Float.Hint.KeepAlive"] = "⚡ 雙擊喚醒",
            ["Float.Hint.Woken"] = "↩ 雙擊收回",

            ["Float.Toast.TempWoken"] = "已暫時喚醒 · 再次雙擊收回背景",
            ["Float.Toast.Restashed"] = "已收回背景保活",
            ["Float.Toast.InteractOn"] = "互動模式已開啟 · 可點擊/滾輪/輸入",
            ["Float.Toast.InteractOff"] = "已返回觀察模式",
            ["Float.Toast.KeepAliveDenied"] = "來源視窗權限較高，無法背景保活",
            ["Float.Toast.KeepAliveOnSaved"] = "已開啟背景保活（已記住此應用）",
            ["Float.Toast.KeepAliveOn"] = "已開啟背景保活 · 雙擊畫面可喚醒",
            ["Float.Toast.KeepAliveInScreen"] = "已開啟屏內沉底保活（相容傳統視窗）",
            ["Float.Toast.KeepAliveFallback"] = "偵測到邊緣靜幀 · 已自動切換為屏內沉底保活",
            ["Float.Toast.KeepAliveOffSaved"] = "已關閉背景保活（已記住此應用）",
            ["Float.Toast.KeepAliveOff"] = "已恢復來源視窗",
            ["Float.Toast.FpsSync"] = "已切換為來源視窗幀同步",
            ["Float.Toast.FpsSet"] = "幀率已設為 {0} fps",
            ["Float.Toast.FpsInvalid"] = "請輸入 1 ~ 240 之間的整數幀率",

            ["Settings.WindowTitle"] = "WinFloat 偏好設定",
            ["Settings.Heading"] = "偏好設定",
            ["Settings.Section.General"] = "一般",
            ["Settings.Tab.General"] = "一般",
            ["Settings.Tab.Defaults"] = "懸浮窗",
            ["Settings.Tab.Hotkeys"] = "快捷鍵",
            ["Settings.Tab.Updates"] = "更新",
            ["Settings.Language"] = "介面語言",
            ["Settings.Theme"] = "佈景主題",
            ["Settings.Theme.System"] = "跟隨系統",
            ["Settings.Theme.Light"] = "淺色",
            ["Settings.Theme.Dark"] = "深色",
            ["Settings.Startup"] = "開機自動啟動 WinFloat",
            ["Settings.On"] = "開啟",
            ["Settings.Off"] = "關閉",
            ["Settings.Section.Defaults"] = "預設懸浮窗參數",
            ["Settings.DefaultFps"] = "預設幀率",
            ["Settings.Fps.Sync"] = "同步來源視窗（幀同步）",
            ["Settings.Fps.Custom"] = "自訂...",
            ["Settings.Fps.CustomLabel"] = "自訂幀率 (1-240 fps)",
            ["Settings.Fps.CustomPlaceholder"] = "例如 24 / 90 / 144",
            ["Settings.DefaultOpacity"] = "預設內容透明度: {0}%",
            ["Settings.DefaultCorner"] = "預設圓角大小",
            ["Settings.DefaultTopMost"] = "預設置頂顯示",
            ["Settings.DefaultAllDesktops"] = "預設跨虛擬桌面顯示",
            ["Settings.Section.Hotkeys"] = "全域快捷鍵",
            ["Settings.Hotkey.Selection"] = "呼叫選區遮罩（選窗 / 拉框）",
            ["Settings.Hotkey.SelectionPlaceholder"] = "例如 Ctrl+Shift+F",
            ["Settings.Hotkey.Toggle"] = "一鍵隱藏 / 顯示全部懸浮窗",
            ["Settings.Hotkey.TogglePlaceholder"] = "例如 Ctrl+Shift+H",
            ["Settings.Section.Updates"] = "應用程式更新",
            ["Settings.UpdateSource"] = "更新來源",
            ["Settings.UpdateSource.Auto"] = "自動（優先 Gitee）",
            ["Settings.UpdateSource.Gitee"] = "僅 Gitee（加速鏡像）",
            ["Settings.UpdateSource.GitHub"] = "僅 GitHub（官方來源）",
            ["Settings.CurrentVersion"] = "目前版本: v{0}",
            ["Settings.CheckUpdate"] = "檢查更新",
            ["Settings.InstallUpdate"] = "下載並安裝更新",
            ["Settings.Cancel"] = "取消",
            ["Settings.Save"] = "儲存並套用",
            ["Settings.Error.InvalidHotkey"] = "快捷鍵格式無效，請使用類似 Ctrl+Shift+F 的組合。",
            ["Settings.Error.InvalidFps"] = "自訂幀率必須是 1 ~ 240 之間的整數。",

            ["Update.Checking"] = "正在從 Gitee / GitHub 檢查最新版本...",
            ["Update.CheckFailed"] = "檢查更新失敗，請稍後重試。",
            ["Update.Found"] = "發現新版本 v{0}{1}，點擊右側按鈕下載並替換安裝。",
            ["Update.UpToDate"] = "目前已是最新版本 (v{0} · 已透過 {1} 驗證)。",
            ["Update.DownloadingAsset"] = "正在下載 {0}...",
            ["Update.DownloadingPercent"] = "正在下載更新套件... {0}%",
            ["Update.Extracting"] = "正在解壓縮並準備替換重啟...",
            ["Update.InstallFailed"] = "下載或安裝失敗：{0}",
            ["Update.Source.Gitee"] = "Gitee 加速源",
            ["Update.Error.NoConnection"] = "無法連線更新伺服器（Gitee: {0}；GitHub: {1}）。",
            ["Update.Error.SingleSourceFailed"] = "無法連線 {0} 更新伺服器：{1}。",
            ["Update.Error.NoPackage"] = "無可用套件",
            ["Update.Error.InvalidResponse"] = "回應格式無效",
            ["Update.Error.NoZip"] = "找不到壓縮檔",
            ["Update.Error.Timeout"] = "請求逾時",
            ["Update.Error.MissingExe"] = "更新套件中找不到 WinFloat.App.exe。"
        },

        [EnUs] = new(StringComparer.Ordinal)
        {
            ["LangPicker.WindowTitle"] = "Welcome to WinFloat · Choose Language",
            ["LangPicker.Heading"] = "Choose Display Language",
            ["LangPicker.Subtitle"] = "You can change the language anytime in Settings from the system tray.",
            ["LangPicker.Confirm"] = "Continue",

            ["Tray.NewSelection"] = "New Floating View... ({0})",
            ["Tray.ShowAll"] = "Show All Views ({0})",
            ["Tray.HideAll"] = "Hide All Views ({0})",
            ["Tray.ActiveViews"] = "Active Floating Views",
            ["Tray.NoActiveViews"] = "No active views",
            ["Tray.UntitledWindow"] = "Untitled Window",
            ["Tray.Badge.Minimized"] = " [Minimized]",
            ["Tray.Badge.Closed"] = " [Closed]",
            ["Tray.Badge.AccessDenied"] = " [Access Denied]",
            ["Tray.Badge.Paused"] = " [Paused]",
            ["Tray.Badge.Hidden"] = " [Hidden]",
            ["Tray.Hide"] = "Hide",
            ["Tray.Show"] = "Show",
            ["Tray.JumpToSource"] = "Jump to Source",
            ["Tray.Close"] = "Close",
            ["Tray.Settings"] = "Settings...",
            ["Tray.CheckUpdate"] = "Check for Updates...",
            ["Tray.Startup"] = "Launch at Startup",
            ["Tray.RestartAsAdmin"] = "Restart as Administrator",
            ["Tray.AlreadyAdmin"] = "Running as Administrator",
            ["Tray.Exit"] = "Exit WinFloat",
            ["Tray.Started.Title"] = "WinFloat is running in the system tray",
            ["Tray.Started.Message"] = "Find the WinFloat icon in the system tray, or press {0} to pick a window.",

            ["Picker.Reselect"] = "Redo",
            ["Picker.Cancel"] = "Cancel",
            ["Picker.Confirm"] = "✓ OK",
            ["Picker.Locked"] = "Locked",

            ["Float.Menu.JumpToSource"] = "Jump to Source Window",
            ["Float.Menu.KeepAlive"] = "Keep Alive (Stash Source)",
            ["Float.Menu.Interact"] = "Interactive Mode (Experimental · Forward Input)",
            ["Float.Menu.Collapse"] = "Collapse to Edge / Floating Ball",
            ["Float.Menu.Expand"] = "Expand Floating View",
            ["Float.Menu.ResetSize"] = "Reset to 1:1 Size",
            ["Float.Menu.CornerRadius"] = "Corner Radius",
            ["Float.Corner.None"] = "None (0px)",
            ["Float.Corner.Small"] = "Small (6px)",
            ["Float.Corner.Medium"] = "Medium (10px)",
            ["Float.Corner.Large"] = "Large (16px)",
            ["Float.Menu.CloseCurrent"] = "Close This View",
            ["Float.Menu.CloseAll"] = "Close All Views",

            ["Float.Tip.TitleDoubleTap"] = "Double-click to jump to source window",
            ["Float.Tip.Pause"] = "Pause / Resume capture",
            ["Float.Tip.Fps"] = "Frame rate / Sync (scroll to switch or enter custom FPS)",
            ["Float.Tip.Opacity"] = "Content opacity (Ctrl + Wheel)",
            ["Float.Tip.TopMost"] = "Always on top",
            ["Float.Tip.AllDesktops"] = "Show on all virtual desktops",
            ["Float.Tip.KeepAlive"] = "Keep source alive (stash to edge to prevent occlusion/freeze)",
            ["Float.Tip.Interact"] = "Interactive mode (Experimental: forward mouse, wheel & keyboard; may not work with all apps)",
            ["Float.Tip.Collapse"] = "Collapse view (dock to edge / drag out as floating ball)",
            ["Float.Tip.EdgeStrip"] = "Click to expand · Drag away from edge to detach as floating ball",
            ["Float.Tip.FloatingBall"] = "Click to expand · Drag to screen edge to dock",
            ["Float.Tip.Close"] = "Close floating view",

            ["Float.Fps.Title"] = "Frame Rate",
            ["Float.Fps.SyncButton"] = "Sync with Source (Follow Source)",
            ["Float.Fps.SyncShort"] = "Sync",
            ["Float.Fps.CustomPlaceholder"] = "Custom (1-240)",
            ["Float.Fps.Apply"] = "Apply",
            ["Float.Opacity.Label"] = "Content Opacity: {0}%",

            ["Float.Badge.Paused"] = "PAUSED",
            ["Float.Badge.Minimized"] = "Source minimized · Click to restore",
            ["Float.Badge.Closed"] = "Source window closed",
            ["Float.Badge.OccludedFreeze"] = "⚡ Source occluded & frozen · Click to Keep Alive",
            ["Float.AccessDenied"] = "Target window runs as Administrator. Restart WinFloat as Administrator to capture it.",

            ["Float.Hint.InteractKeepAlive"] = "🖱 Interactive · Drag bar to move / Double-click bar to wake",
            ["Float.Hint.InteractWoken"] = "🖱 Interactive · Double-click bar to re-stash",
            ["Float.Hint.InteractOnly"] = "🖱 Interactive · Drag bar to move",
            ["Float.Hint.KeepAlive"] = "⚡ Double-click to wake",
            ["Float.Hint.Woken"] = "↩ Double-click to re-stash",

            ["Float.Toast.TempWoken"] = "Temporarily woken · Double-click again to re-stash",
            ["Float.Toast.Restashed"] = "Re-stashed to background keep-alive",
            ["Float.Toast.InteractOn"] = "Interactive mode ON · Click, scroll & type",
            ["Float.Toast.InteractOff"] = "Returned to view-only mode",
            ["Float.Toast.KeepAliveDenied"] = "Target runs elevated; cannot keep alive",
            ["Float.Toast.KeepAliveOnSaved"] = "Keep-Alive ON (remembered for this app)",
            ["Float.Toast.KeepAliveOn"] = "Keep-Alive ON · Double-click view to wake",
            ["Float.Toast.KeepAliveInScreen"] = "In-screen Keep-Alive ON (classic Win32 mode)",
            ["Float.Toast.KeepAliveFallback"] = "Stalled at edge · Auto-switched to in-screen Keep-Alive",
            ["Float.Toast.KeepAliveOffSaved"] = "Keep-Alive OFF (remembered for this app)",
            ["Float.Toast.KeepAliveOff"] = "Source window restored",
            ["Float.Toast.FpsSync"] = "Switched to source frame sync",
            ["Float.Toast.FpsSet"] = "Frame rate set to {0} fps",
            ["Float.Toast.FpsInvalid"] = "Enter an integer between 1 and 240",

            ["Settings.WindowTitle"] = "WinFloat Settings",
            ["Settings.Heading"] = "Settings",
            ["Settings.Section.General"] = "General",
            ["Settings.Tab.General"] = "General",
            ["Settings.Tab.Defaults"] = "Floating View",
            ["Settings.Tab.Hotkeys"] = "Hotkeys",
            ["Settings.Tab.Updates"] = "Updates",
            ["Settings.Language"] = "Language",
            ["Settings.Theme"] = "Theme",
            ["Settings.Theme.System"] = "Follow System",
            ["Settings.Theme.Light"] = "Light",
            ["Settings.Theme.Dark"] = "Dark",
            ["Settings.Startup"] = "Launch WinFloat at Windows startup",
            ["Settings.On"] = "On",
            ["Settings.Off"] = "Off",
            ["Settings.Section.Defaults"] = "Default Floating View Options",
            ["Settings.DefaultFps"] = "Default Frame Rate",
            ["Settings.Fps.Sync"] = "Sync with Source (Frame Sync)",
            ["Settings.Fps.Custom"] = "Custom...",
            ["Settings.Fps.CustomLabel"] = "Custom FPS (1-240)",
            ["Settings.Fps.CustomPlaceholder"] = "e.g. 24 / 90 / 144",
            ["Settings.DefaultOpacity"] = "Default Content Opacity: {0}%",
            ["Settings.DefaultCorner"] = "Default Corner Radius",
            ["Settings.DefaultTopMost"] = "Always on top by default",
            ["Settings.DefaultAllDesktops"] = "Show on all virtual desktops by default",
            ["Settings.Section.Hotkeys"] = "Global Hotkeys",
            ["Settings.Hotkey.Selection"] = "Start Selection Overlay (Window / Region)",
            ["Settings.Hotkey.SelectionPlaceholder"] = "e.g. Ctrl+Shift+F",
            ["Settings.Hotkey.Toggle"] = "Toggle Hide / Show All Floating Views",
            ["Settings.Hotkey.TogglePlaceholder"] = "e.g. Ctrl+Shift+H",
            ["Settings.Section.Updates"] = "Updates",
            ["Settings.UpdateSource"] = "Update Source",
            ["Settings.UpdateSource.Auto"] = "Auto (Gitee first)",
            ["Settings.UpdateSource.Gitee"] = "Gitee Only (CN Mirror)",
            ["Settings.UpdateSource.GitHub"] = "GitHub Only (Official)",
            ["Settings.CurrentVersion"] = "Current Version: v{0}",
            ["Settings.CheckUpdate"] = "Check for Updates",
            ["Settings.InstallUpdate"] = "Download & Install Update",
            ["Settings.Cancel"] = "Cancel",
            ["Settings.Save"] = "Save & Apply",
            ["Settings.Error.InvalidHotkey"] = "Invalid hotkey format. Use combinations like Ctrl+Shift+F.",
            ["Settings.Error.InvalidFps"] = "Custom FPS must be an integer between 1 and 240.",

            ["Update.Checking"] = "Checking Gitee / GitHub for updates...",
            ["Update.CheckFailed"] = "Update check failed. Please try again later.",
            ["Update.Found"] = "New version v{0}{1} available. Click the button on the right to install.",
            ["Update.UpToDate"] = "You are up to date (v{0} · verified via {1}).",
            ["Update.DownloadingAsset"] = "Downloading {0}...",
            ["Update.DownloadingPercent"] = "Downloading update... {0}%",
            ["Update.Extracting"] = "Extracting and preparing restart...",
            ["Update.InstallFailed"] = "Download or install failed: {0}",
            ["Update.Source.Gitee"] = "Gitee Mirror",
            ["Update.Error.NoConnection"] = "Unable to reach update servers (Gitee: {0}; GitHub: {1}).",
            ["Update.Error.SingleSourceFailed"] = "Unable to reach {0} update server: {1}.",
            ["Update.Error.NoPackage"] = "No package available",
            ["Update.Error.InvalidResponse"] = "Invalid response format",
            ["Update.Error.NoZip"] = "No zip archive found",
            ["Update.Error.Timeout"] = "Request timed out",
            ["Update.Error.MissingExe"] = "WinFloat.App.exe not found in update archive."
        },

        [JaJp] = new(StringComparer.Ordinal)
        {
            ["LangPicker.WindowTitle"] = "WinFloat へようこそ · 言語を選択",
            ["LangPicker.Heading"] = "表示言語を選択",
            ["LangPicker.Subtitle"] = "タスクトレイの「設定」からいつでも言語を変更できます。",
            ["LangPicker.Confirm"] = "はじめる",

            ["Tray.NewSelection"] = "新しいフローティングビュー... ({0})",
            ["Tray.ShowAll"] = "すべてのビューを表示 ({0})",
            ["Tray.HideAll"] = "すべてのビューを隠す ({0})",
            ["Tray.ActiveViews"] = "アクティブなビュー",
            ["Tray.NoActiveViews"] = "アクティブなビューはありません",
            ["Tray.UntitledWindow"] = "無題のウィンドウ",
            ["Tray.Badge.Minimized"] = " [最小化]",
            ["Tray.Badge.Closed"] = " [閉じられました]",
            ["Tray.Badge.AccessDenied"] = " [権限不足]",
            ["Tray.Badge.Paused"] = " [一時停止]",
            ["Tray.Badge.Hidden"] = " [非表示]",
            ["Tray.Hide"] = "隠す",
            ["Tray.Show"] = "表示",
            ["Tray.JumpToSource"] = "元ウィンドウへ移動",
            ["Tray.Close"] = "閉じる",
            ["Tray.Settings"] = "設定...",
            ["Tray.CheckUpdate"] = "アップデートを確認...",
            ["Tray.Startup"] = "Windows 起動時に実行",
            ["Tray.RestartAsAdmin"] = "管理者として再起動",
            ["Tray.AlreadyAdmin"] = "管理者権限で実行中",
            ["Tray.Exit"] = "WinFloat を終了",
            ["Tray.Started.Title"] = "WinFloat はタスクトレイで実行中です",
            ["Tray.Started.Message"] = "右下のタスクトレイアイコンからメニューを開くか、{0} で選択を開始できます。",

            ["Picker.Reselect"] = "再選択",
            ["Picker.Cancel"] = "キャンセル",
            ["Picker.Confirm"] = "✓ 確定",
            ["Picker.Locked"] = "固定",

            ["Float.Menu.JumpToSource"] = "元ウィンドウへ移動",
            ["Float.Menu.KeepAlive"] = "バックグラウンド維持（端へ退避）",
            ["Float.Menu.Interact"] = "操作モード（実験的 · マウス・キーボード転送）",
            ["Float.Menu.Collapse"] = "画面端に収納 / フローティング球",
            ["Float.Menu.Expand"] = "フローティングビューを展開",
            ["Float.Menu.ResetSize"] = "1:1 サイズにリセット",
            ["Float.Menu.CornerRadius"] = "角丸サイズ",
            ["Float.Corner.None"] = "なし (0px)",
            ["Float.Corner.Small"] = "小 (6px)",
            ["Float.Corner.Medium"] = "中 (10px)",
            ["Float.Corner.Large"] = "大 (16px)",
            ["Float.Menu.CloseCurrent"] = "このビューを閉じる",
            ["Float.Menu.CloseAll"] = "すべてのビューを閉じる",

            ["Float.Tip.TitleDoubleTap"] = "ダブルクリックで元ウィンドウへ移動",
            ["Float.Tip.Pause"] = "一時停止 / 再開",
            ["Float.Tip.Fps"] = "フレームレート / 同期（ホイール切替・カスタム対応）",
            ["Float.Tip.Opacity"] = "コンテンツ透明度（Ctrl + ホイール）",
            ["Float.Tip.TopMost"] = "常に最前面に表示",
            ["Float.Tip.AllDesktops"] = "すべての仮想デスクトップに表示",
            ["Float.Tip.KeepAlive"] = "バックグラウンド維持（隠れ・最小化・仮想デスクトップ切替時の停止を防止）",
            ["Float.Tip.Interact"] = "操作モード（実験的：入力を元ウィンドウへ転送、一部アプリでは非対応の場合あり）",
            ["Float.Tip.Collapse"] = "ビューを収納（画面端バー / ドラッグでフローティング球）",
            ["Float.Tip.EdgeStrip"] = "クリックで展開 · 端からドラッグでフローティング球に変更",
            ["Float.Tip.FloatingBall"] = "クリックで展開 · 画面端へドラッグで収納バーに吸着",
            ["Float.Tip.Close"] = "ビューを閉じる",

            ["Float.Fps.Title"] = "フレームレート",
            ["Float.Fps.SyncButton"] = "元ウィンドウと同期（自動追従）",
            ["Float.Fps.SyncShort"] = "同期",
            ["Float.Fps.CustomPlaceholder"] = "カスタム (1-240)",
            ["Float.Fps.Apply"] = "適用",
            ["Float.Opacity.Label"] = "コンテンツ透明度: {0}%",

            ["Float.Badge.Paused"] = "PAUSED",
            ["Float.Badge.Minimized"] = "元ウィンドウが最小化 · クリックで復元",
            ["Float.Badge.Closed"] = "元ウィンドウが閉じられました",
            ["Float.Badge.OccludedFreeze"] = "⚡ 元ウィンドウが隠れて停止中 · クリックで維持",
            ["Float.AccessDenied"] = "対象ウィンドウは管理者権限で実行されています。キャプチャするには WinFloat を管理者として再起動してください。",

            ["Float.Hint.InteractKeepAlive"] = "🖱 操作中 · バーをドラッグで移動 / ダブルクリックで復元",
            ["Float.Hint.InteractWoken"] = "🖱 操作中 · バーをダブルクリックで再退避",
            ["Float.Hint.InteractOnly"] = "🖱 操作モード · バーをドラッグで移動",
            ["Float.Hint.KeepAlive"] = "⚡ ダブルクリックで復元",
            ["Float.Hint.Woken"] = "↩ ダブルクリックで再退避",

            ["Float.Toast.TempWoken"] = "一時的に復元しました · 再度ダブルクリックで再退避",
            ["Float.Toast.Restashed"] = "バックグラウンド維持へ戻しました",
            ["Float.Toast.InteractOn"] = "操作モード ON · クリック・スクロール・入力が可能",
            ["Float.Toast.InteractOff"] = "表示専用モードに戻りました",
            ["Float.Toast.KeepAliveDenied"] = "対象ウィンドウの権限が高いためバックグラウンド維持できません",
            ["Float.Toast.KeepAliveOnSaved"] = "バックグラウンド維持 ON（このアプリに記憶）",
            ["Float.Toast.KeepAliveOn"] = "バックグラウンド維持 ON · ダブルクリックで復元",
            ["Float.Toast.KeepAliveInScreen"] = "画面内最背面維持 ON（従来アプリ向け）",
            ["Float.Toast.KeepAliveFallback"] = "画面端での停止を検出 · 画面内最背面維持へ自動切替",
            ["Float.Toast.KeepAliveOffSaved"] = "バックグラウンド維持 OFF（このアプリに記憶）",
            ["Float.Toast.KeepAliveOff"] = "元ウィンドウを復元しました",
            ["Float.Toast.FpsSync"] = "元ウィンドウのフレーム同期に切り替えました",
            ["Float.Toast.FpsSet"] = "フレームレートを {0} fps に設定しました",
            ["Float.Toast.FpsInvalid"] = "1 ～ 240 の整数を入力してください",

            ["Settings.WindowTitle"] = "WinFloat 設定",
            ["Settings.Heading"] = "設定",
            ["Settings.Section.General"] = "一般",
            ["Settings.Tab.General"] = "一般",
            ["Settings.Tab.Defaults"] = "ビュー",
            ["Settings.Tab.Hotkeys"] = "ショートカット",
            ["Settings.Tab.Updates"] = "アップデート",
            ["Settings.Language"] = "表示言語",
            ["Settings.Theme"] = "テーマ",
            ["Settings.Theme.System"] = "システムに従う",
            ["Settings.Theme.Light"] = "ライト",
            ["Settings.Theme.Dark"] = "ダーク",
            ["Settings.Startup"] = "Windows 起動時に WinFloat を自動起動",
            ["Settings.On"] = "オン",
            ["Settings.Off"] = "オフ",
            ["Settings.Section.Defaults"] = "既定のフローティングビュー設定",
            ["Settings.DefaultFps"] = "既定のフレームレート",
            ["Settings.Fps.Sync"] = "元ウィンドウと同期（フレーム同期）",
            ["Settings.Fps.Custom"] = "カスタム...",
            ["Settings.Fps.CustomLabel"] = "カスタム FPS (1-240)",
            ["Settings.Fps.CustomPlaceholder"] = "例: 24 / 90 / 144",
            ["Settings.DefaultOpacity"] = "既定のコンテンツ透明度: {0}%",
            ["Settings.DefaultCorner"] = "既定の角丸サイズ",
            ["Settings.DefaultTopMost"] = "既定で常に最前面に表示",
            ["Settings.DefaultAllDesktops"] = "既定ですべての仮想デスクトップに表示",
            ["Settings.Section.Hotkeys"] = "グローバルショートカット",
            ["Settings.Hotkey.Selection"] = "選択オーバーレイを起動（ウィンドウ / 領域）",
            ["Settings.Hotkey.SelectionPlaceholder"] = "例: Ctrl+Shift+F",
            ["Settings.Hotkey.Toggle"] = "すべてのビューの表示 / 非表示を切替",
            ["Settings.Hotkey.TogglePlaceholder"] = "例: Ctrl+Shift+H",
            ["Settings.Section.Updates"] = "アップデート",
            ["Settings.UpdateSource"] = "更新サーバー",
            ["Settings.UpdateSource.Auto"] = "自動（Gitee 優先）",
            ["Settings.UpdateSource.Gitee"] = "Gitee のみ（ミラー）",
            ["Settings.UpdateSource.GitHub"] = "GitHub のみ（公式）",
            ["Settings.CurrentVersion"] = "現在のバージョン: v{0}",
            ["Settings.CheckUpdate"] = "アップデートを確認",
            ["Settings.InstallUpdate"] = "ダウンロードしてインストール",
            ["Settings.Cancel"] = "キャンセル",
            ["Settings.Save"] = "保存して適用",
            ["Settings.Error.InvalidHotkey"] = "ショートカット形式が無効です（例: Ctrl+Shift+F）。",
            ["Settings.Error.InvalidFps"] = "カスタム FPS は 1 ～ 240 の整数で入力してください。",

            ["Update.Checking"] = "Gitee / GitHub で最新バージョンを確認中...",
            ["Update.CheckFailed"] = "アップデートの確認に失敗しました。しばらくしてから再試行してください。",
            ["Update.Found"] = "新しいバージョン v{0}{1} があります。右のボタンからインストールできます。",
            ["Update.UpToDate"] = "最新バージョンです (v{0} · {1} で確認済み)。",
            ["Update.DownloadingAsset"] = "{0} をダウンロード中...",
            ["Update.DownloadingPercent"] = "アップデートをダウンロード中... {0}%",
            ["Update.Extracting"] = "展開して再起動を準備中...",
            ["Update.InstallFailed"] = "ダウンロードまたはインストールに失敗しました: {0}",
            ["Update.Source.Gitee"] = "Gitee ミラー",
            ["Update.Error.NoConnection"] = "更新サーバーに接続できません（Gitee: {0}、GitHub: {1}）。",
            ["Update.Error.SingleSourceFailed"] = "{0} 更新サーバーに接続できません: {1}。",
            ["Update.Error.NoPackage"] = "利用可能なパッケージなし",
            ["Update.Error.InvalidResponse"] = "無効なレスポンス形式",
            ["Update.Error.NoZip"] = "ZIP パッケージが見つかりません",
            ["Update.Error.Timeout"] = "タイムアウト",
            ["Update.Error.MissingExe"] = "更新パッケージ内に WinFloat.App.exe が見つかりません。"
        },

        [KoKr] = new(StringComparer.Ordinal)
        {
            ["LangPicker.WindowTitle"] = "WinFloat 시작 · 언어 선택",
            ["LangPicker.Heading"] = "표시 언어 선택",
            ["LangPicker.Subtitle"] = "트레이의 '설정'에서 언제든지 언어를 변경할 수 있습니다.",
            ["LangPicker.Confirm"] = "시작하기",

            ["Tray.NewSelection"] = "새 플로팅 뷰... ({0})",
            ["Tray.ShowAll"] = "모든 뷰 표시 ({0})",
            ["Tray.HideAll"] = "모든 뷰 숨기기 ({0})",
            ["Tray.ActiveViews"] = "활성 플로팅 뷰",
            ["Tray.NoActiveViews"] = "활성 뷰 없음",
            ["Tray.UntitledWindow"] = "제목 없는 창",
            ["Tray.Badge.Minimized"] = " [최소화됨]",
            ["Tray.Badge.Closed"] = " [닫힘]",
            ["Tray.Badge.AccessDenied"] = " [권한 부족]",
            ["Tray.Badge.Paused"] = " [일시 정지]",
            ["Tray.Badge.Hidden"] = " [숨김]",
            ["Tray.Hide"] = "숨기기",
            ["Tray.Show"] = "표시",
            ["Tray.JumpToSource"] = "원본 창으로 이동",
            ["Tray.Close"] = "닫기",
            ["Tray.Settings"] = "설정...",
            ["Tray.CheckUpdate"] = "업데이트 확인...",
            ["Tray.Startup"] = "Windows 시작 시 자동 실행",
            ["Tray.RestartAsAdmin"] = "관리자 권한으로 다시 시작",
            ["Tray.AlreadyAdmin"] = "관리자 권한으로 실행 중",
            ["Tray.Exit"] = "WinFloat 종료",
            ["Tray.Started.Title"] = "WinFloat가 시스템 트레이에서 실행 중입니다",
            ["Tray.Started.Message"] = "오른쪽 아래 시스템 트레이 아이콘을 클릭하거나 {0} 키로 창 선택을 시작하세요.",

            ["Picker.Reselect"] = "다시 선택",
            ["Picker.Cancel"] = "취소",
            ["Picker.Confirm"] = "✓ 확인",
            ["Picker.Locked"] = "고정됨",

            ["Float.Menu.JumpToSource"] = "원본 창으로 이동",
            ["Float.Menu.KeepAlive"] = "백그라운드 유지 (원본 창 보관)",
            ["Float.Menu.Interact"] = "상호작용 모드 (실험적 · 마우스/키보드 전달)",
            ["Float.Menu.Collapse"] = "가장자리 바 / 플로팅 볼로 접기",
            ["Float.Menu.Expand"] = "플로팅 뷰 펼치기",
            ["Float.Menu.ResetSize"] = "1:1 크기로 재설정",
            ["Float.Menu.CornerRadius"] = "모서리 둥글기",
            ["Float.Corner.None"] = "없음 (0px)",
            ["Float.Corner.Small"] = "작게 (6px)",
            ["Float.Corner.Medium"] = "보통 (10px)",
            ["Float.Corner.Large"] = "크게 (16px)",
            ["Float.Menu.CloseCurrent"] = "현재 뷰 닫기",
            ["Float.Menu.CloseAll"] = "모든 뷰 닫기",

            ["Float.Tip.TitleDoubleTap"] = "더블클릭하여 원본 창으로 이동",
            ["Float.Tip.Pause"] = "일시 정지 / 재개",
            ["Float.Tip.Fps"] = "프레임 레이트 / 동기화 (휠 전환 및 사용자 지정 지원)",
            ["Float.Tip.Opacity"] = "콘텐츠 투명도 조절 (Ctrl + 휠)",
            ["Float.Tip.TopMost"] = "항상 위에 표시",
            ["Float.Tip.AllDesktops"] = "모든 가상 데스크톱에 표시",
            ["Float.Tip.KeepAlive"] = "백그라운드 유지 (가림/최소화/가상 데스크톱 전환 시 멈춤 방지)",
            ["Float.Tip.Interact"] = "상호작용 모드 (실험적: 마우스·휠·키보드 입력 전달, 일부 프로그램과 호환되지 않을 수 있음)",
            ["Float.Tip.Collapse"] = "플로팅 뷰 접기 (가장자리 바 / 드래그하여 플로팅 볼로 전환)",
            ["Float.Tip.EdgeStrip"] = "클릭하여 펼치기 · 가장자리에서 드래그하면 플로팅 볼로 전환",
            ["Float.Tip.FloatingBall"] = "클릭하여 펼치기 · 화면 가장자리로 드래그하면 자동 부착",
            ["Float.Tip.Close"] = "플로팅 뷰 닫기",

            ["Float.Fps.Title"] = "렌더링 FPS",
            ["Float.Fps.SyncButton"] = "원본 창 프레임 동기화 (자동)",
            ["Float.Fps.SyncShort"] = "동기화",
            ["Float.Fps.CustomPlaceholder"] = "직접 입력 (1-240)",
            ["Float.Fps.Apply"] = "적용",
            ["Float.Opacity.Label"] = "콘텐츠 투명도: {0}%",

            ["Float.Badge.Paused"] = "PAUSED",
            ["Float.Badge.Minimized"] = "원본 창 최소화됨 · 클릭하여 복원",
            ["Float.Badge.Closed"] = "원본 창이 닫혔습니다",
            ["Float.Badge.OccludedFreeze"] = "⚡ 원본 창 가림으로 정지됨 · 클릭하여 유지",
            ["Float.AccessDenied"] = "대상 창이 관리자 권한으로 실행 중입니다. 캡처하려면 WinFloat를 관리자 권한으로 다시 시작하세요.",

            ["Float.Hint.InteractKeepAlive"] = "🖱 상호작용 중 · 상단 바 드래그 이동 / 더블클릭 복원",
            ["Float.Hint.InteractWoken"] = "🖱 상호작용 중 · 상단 바 더블클릭으로 다시 보관",
            ["Float.Hint.InteractOnly"] = "🖱 상호작용 모드 · 상단 바 드래그로 이동",
            ["Float.Hint.KeepAlive"] = "⚡ 더블클릭하여 복원",
            ["Float.Hint.Woken"] = "↩ 더블클릭하여 다시 보관",

            ["Float.Toast.TempWoken"] = "임시 복원됨 · 다시 더블클릭하면 백그라운드로 보관",
            ["Float.Toast.Restashed"] = "백그라운드 유지로 다시 보관됨",
            ["Float.Toast.InteractOn"] = "상호작용 모드 ON · 클릭/스크롤/입력 가능",
            ["Float.Toast.InteractOff"] = "보기 전용 모드로 복귀",
            ["Float.Toast.KeepAliveDenied"] = "대상 창 권한이 높아 백그라운드 유지를 사용할 수 없습니다",
            ["Float.Toast.KeepAliveOnSaved"] = "백그라운드 유지 ON (이 앱에 기억됨)",
            ["Float.Toast.KeepAliveOn"] = "백그라운드 유지 ON · 화면 더블클릭으로 복원",
            ["Float.Toast.KeepAliveInScreen"] = "화면 내 최하단 유지 ON (기존 Win32 모드)",
            ["Float.Toast.KeepAliveFallback"] = "가장자리 정지 감지 · 화면 내 최하단 유지로 자동 전환",
            ["Float.Toast.KeepAliveOffSaved"] = "백그라운드 유지 OFF (이 앱에 기억됨)",
            ["Float.Toast.KeepAliveOff"] = "원본 창이 복원되었습니다",
            ["Float.Toast.FpsSync"] = "원본 창 프레임 동기화로 전환되었습니다",
            ["Float.Toast.FpsSet"] = "FPS가 {0} fps로 설정되었습니다",
            ["Float.Toast.FpsInvalid"] = "1 ~ 240 사이의 정수를 입력하세요",

            ["Settings.WindowTitle"] = "WinFloat 설정",
            ["Settings.Heading"] = "설정",
            ["Settings.Section.General"] = "일반",
            ["Settings.Tab.General"] = "일반",
            ["Settings.Tab.Defaults"] = "플로팅 뷰",
            ["Settings.Tab.Hotkeys"] = "단축키",
            ["Settings.Tab.Updates"] = "업데이트",
            ["Settings.Language"] = "표시 언어",
            ["Settings.Theme"] = "테마",
            ["Settings.Theme.System"] = "시스템 설정 따름",
            ["Settings.Theme.Light"] = "라이트",
            ["Settings.Theme.Dark"] = "다크",
            ["Settings.Startup"] = "Windows 시작 시 WinFloat 자동 실행",
            ["Settings.On"] = "켜짐",
            ["Settings.Off"] = "꺼짐",
            ["Settings.Section.Defaults"] = "기본 플로팅 뷰 설정",
            ["Settings.DefaultFps"] = "기본 프레임 레이트",
            ["Settings.Fps.Sync"] = "원본 창 동기화 (프레임 동기화)",
            ["Settings.Fps.Custom"] = "사용자 지정...",
            ["Settings.Fps.CustomLabel"] = "사용자 지정 FPS (1-240)",
            ["Settings.Fps.CustomPlaceholder"] = "예: 24 / 90 / 144",
            ["Settings.DefaultOpacity"] = "기본 콘텐츠 투명도: {0}%",
            ["Settings.DefaultCorner"] = "기본 모서리 둥글기",
            ["Settings.DefaultTopMost"] = "기본으로 항상 위에 표시",
            ["Settings.DefaultAllDesktops"] = "기본으로 모든 가상 데스크톱에 표시",
            ["Settings.Section.Hotkeys"] = "전역 단축키",
            ["Settings.Hotkey.Selection"] = "영역 선택 오버레이 열기 (창 / 영역)",
            ["Settings.Hotkey.SelectionPlaceholder"] = "예: Ctrl+Shift+F",
            ["Settings.Hotkey.Toggle"] = "모든 플로팅 뷰 숨기기 / 표시",
            ["Settings.Hotkey.TogglePlaceholder"] = "예: Ctrl+Shift+H",
            ["Settings.Section.Updates"] = "업데이트",
            ["Settings.UpdateSource"] = "업데이트 서버",
            ["Settings.UpdateSource.Auto"] = "자동 (Gitee 우선)",
            ["Settings.UpdateSource.Gitee"] = "Gitee 전용 (미러)",
            ["Settings.UpdateSource.GitHub"] = "GitHub 전용 (공식)",
            ["Settings.CurrentVersion"] = "현재 버전: v{0}",
            ["Settings.CheckUpdate"] = "업데이트 확인",
            ["Settings.InstallUpdate"] = "다운로드 및 설치",
            ["Settings.Cancel"] = "취소",
            ["Settings.Save"] = "저장 및 적용",
            ["Settings.Error.InvalidHotkey"] = "단축키 형식이 올바르지 않습니다. 예: Ctrl+Shift+F",
            ["Settings.Error.InvalidFps"] = "사용자 지정 FPS는 1 ~ 240 사이의 정수여야 합니다.",

            ["Update.Checking"] = "Gitee / GitHub에서 최신 버전 확인 중...",
            ["Update.CheckFailed"] = "업데이트 확인에 실패했습니다. 잠시 후 다시 시도하세요.",
            ["Update.Found"] = "새 버전 v{0}{1}이(가) 있습니다. 오른쪽 버튼으로 설치할 수 있습니다.",
            ["Update.UpToDate"] = "최신 버전입니다 (v{0} · {1}에서 확인됨).",
            ["Update.DownloadingAsset"] = "{0} 다운로드 중...",
            ["Update.DownloadingPercent"] = "업데이트 다운로드 중... {0}%",
            ["Update.Extracting"] = "압축 해제 및 재시작 준비 중...",
            ["Update.InstallFailed"] = "다운로드 또는 설치 실패: {0}",
            ["Update.Source.Gitee"] = "Gitee 미러",
            ["Update.Error.NoConnection"] = "업데이트 서버에 연결할 수 없습니다 (Gitee: {0}; GitHub: {1}).",
            ["Update.Error.SingleSourceFailed"] = "{0} 업데이트 서버에 연결할 수 없습니다: {1}.",
            ["Update.Error.NoPackage"] = "사용 가능한 패키지 없음",
            ["Update.Error.InvalidResponse"] = "잘못된 응답 형식",
            ["Update.Error.NoZip"] = "ZIP 패키지를 찾을 수 없음",
            ["Update.Error.Timeout"] = "요청 시간 초과",
            ["Update.Error.MissingExe"] = "업데이트 패키지에서 WinFloat.App.exe를 찾을 수 없습니다."
        }
    };
}
