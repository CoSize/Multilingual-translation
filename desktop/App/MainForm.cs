using System.Drawing.Drawing2D;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalTranslator;

public sealed partial class MainForm : Form
{
    private const int HotkeyId = 0x4C54;
    /// <summary>试注册用的临时 ID，与正式 ID 分开，测完立刻注销。</summary>
    private const int HotkeyTestId = 0x4C55;
    private const int ErrorHotkeyAlreadyRegistered = 1409;
    private const int BaseWidth = 480;
    // 448 而不是更矮：标题栏和语言条占掉不少高度后，
    // 404 高时结果区只剩 4 行，看长译文要频繁滚动。
    // 448 仍是小工具尺寸，但输入 5 行、结果 6 行，实用性明显更好。
    private const int BaseHeight = 448;

    // 缩放下限：再小就放不下按钮和结果区了
    private const int MinLogicalWidth = 390;
    private const int MinLogicalHeight = 320;

    private readonly bool _silent;
    private readonly EventWaitHandle _showRequest;
    private readonly AppConfig _cfg = ConfigStore.Load();
    private readonly string? _capturePath;
    private string? _sizeTestDir;
    private string? _uiTestDir;
    private string? _hotkeyTestDir;
    private string? _toastTestDir;
    private string? _hintTestDir;
    private string? _detectTestDir;
    private string? _historyTestDir;
    private string? _shortcutTestDir;

    private WebView2? _web;
    private NotifyIcon? _tray;
    private bool _settingsOpen;
    private bool _hotkeyOk;
    private string _hotkeyReason = "";
    /// <summary>启动时原热键不可用、被自动替换时，记下原值用于提示用户。</summary>
    private string _hotkeyReplacedFrom = "";
    private bool _reallyExit;
    private bool _inSizeMove;
    private Size _minPhysical;

    // ---------------------------------------------------------------- 启动

    public MainForm(bool silent, EventWaitHandle showRequest, string? capturePath = null,
                    string? sizeTestDir = null, string? uiTestDir = null,
                    string? hotkeyTestDir = null, string? toastTestDir = null,
                    string? hintTestDir = null, string? detectTestDir = null,
                    string? historyTestDir = null,
                    string? shortcutTestDir = null)
    {
        _silent = silent;
        _showRequest = showRequest;
        _capturePath = capturePath;
        _sizeTestDir = sizeTestDir;
        _uiTestDir = uiTestDir;
        _hotkeyTestDir = hotkeyTestDir;
        _toastTestDir = toastTestDir;
        _hintTestDir = hintTestDir;
        _detectTestDir = detectTestDir;
        _historyTestDir = historyTestDir;
        _shortcutTestDir = shortcutTestDir;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.White;
        Text = "多语言翻译";
        // 窗口图标与 exe、托盘共用同一份 app.ico，任务栏与 Alt+Tab 里保持一致
        try { Icon = AppIcon.Create(); } catch { }
        KeyPreview = true;
        DoubleBuffered = true;
        // 这里只记录意图，真正设置放到 OnHandleCreated：
        // 句柄未创建时 WinForms 不会调用 SetWindowPos（见 Native.SetTopMost 注释）
        TopMost = _cfg.AlwaysOnTop;

        // 必须先建句柄：
        //   1) 它会安装 WinForms 同步上下文，后续 await 才能回到 UI 线程
        //   2) DeviceDpi 在句柄创建前一律返回 96，尺寸会按错误的缩放算
        IntPtr forceHandle = Handle;

        ApplyLogicalSize();
        RestorePosition();

        BuildTray();
        RegisterHotkey(notify: true);   // 启动时若热键有问题，用气泡告诉用户
        ApplyAutoStart();
        HookSingleInstanceActivation();

        MigratePlaintextKey();

        _ = InitializeAsync();           // 最后启动异步初始化
    }

    /// <summary>老配置里若存的是明文 Key，自动转成 DPAPI 加密再落盘。</summary>
    private void MigratePlaintextKey()
    {
        string raw = _cfg.EncryptedApiKey;
        if (string.IsNullOrEmpty(raw)) return;
        if (raw.StartsWith("dpapi:", StringComparison.Ordinal)) return;

        string plain = _cfg.ApiKey;      // 兼容读取明文
        if (string.IsNullOrWhiteSpace(plain)) return;

        _cfg.ApiKey = plain;             // setter 内部加密
        ConfigStore.Save(_cfg);
    }

    /// <summary>
    /// 把「置顶」真正应用到窗口上。
    ///
    /// 直接调 Native.SetTopMost 而不是依赖 Form.TopMost 属性：
    /// 属性在句柄创建前赋值时 WinForms 只记状态、不调 SetWindowPos，
    /// 之后也不会补，导致开关显示为开但窗口并未置顶（实测 WS_EX_TOPMOST 位为 0）。
    /// </summary>
    private void ApplyTopMost()
    {
        if (!IsHandleCreated) return;
        Native.SetTopMost(Handle, _cfg.AlwaysOnTop);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTopMost();
        Native.TryRoundCorners(Handle);

        // 句柄建好后 DPI 才准确，这里按真实缩放重算一次尺寸与最小尺寸
        ApplyLogicalSize();
    }

    /// <summary>
    /// 无边框窗口加投影。
    /// 同时补上 WS_THICKFRAME：没有它系统不认为窗口可缩放，
    /// SendMessage(WM_NCLBUTTONDOWN, HTxxx) 也不会进入缩放循环。
    /// </summary>
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000;   // CS_DROPSHADOW
            cp.Style |= 0x00040000;        // WS_THICKFRAME
            return cp;
        }
    }

    /// <summary>当前窗口所在显示器的缩放系数。句柄未建时退回 96 DPI。</summary>
    private float DpiScale
    {
        get
        {
            uint dpi = IsHandleCreated ? Native.GetDpiForWindow(Handle) : 0;
            if (dpi == 0) dpi = (uint)DeviceDpi;
            if (dpi == 0) dpi = 96;
            return dpi / 96f;
        }
    }

    private void ApplyLogicalSize()
    {
        float s = DpiScale;

        // 用用户上次调整过的尺寸；没有则用默认值。尺寸按逻辑像素存，跨 DPI 也正确
        int logicalW = _cfg.WinW > 0 ? _cfg.WinW : BaseWidth;
        int logicalH = _cfg.WinH > 0 ? _cfg.WinH : BaseHeight;

        logicalW = Math.Max(MinLogicalWidth, logicalW);
        logicalH = Math.Max(MinLogicalHeight, logicalH);

        // 不超出当前屏幕工作区，避免换了小屏后窗口跑出边界
        var wa = Screen.FromPoint(
            _cfg.WinX != int.MinValue ? new Point(_cfg.WinX, _cfg.WinY) : Cursor.Position
        ).WorkingArea;

        int maxW = (int)Math.Round(wa.Width / s);
        int maxH = (int)Math.Round(wa.Height / s);
        logicalW = Math.Min(logicalW, maxW);
        logicalH = Math.Min(logicalH, maxH);

        _minPhysical = new Size(
            (int)Math.Round(MinLogicalWidth * s),
            (int)Math.Round(MinLogicalHeight * s));

        SetSizeExact(
            (int)Math.Round(logicalW * s),
            (int)Math.Round(logicalH * s));
    }


    /// <summary>
    /// 精确设置客户区尺寸。
    /// 用 Size 而不是 ClientSize：WM_NCCALCSIZE 已让客户区等于整个窗口，
    /// 而 ClientSize setter 仍会按 WS_THICKFRAME 的边框做补偿，导致偏大；
    /// 也不能直接 SetWindowPos——那样绕过 WinForms 的内部状态，Show 时会还原成旧尺寸。
    /// </summary>
    private void SetSizeExact(int w, int h)
    {
        var target = new Size(w, h);
        if (Size != target) Size = target;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyLogicalSize();
    }

    // ---------------------------------------------------------------- 初始化

    private async Task InitializeAsync()
    {
        try
        {
            string webDir = ExtractWebAssets("index.html", "install.html");
            string dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LocalTranslator", "WebView2");
            Directory.CreateDirectory(dataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);

            _web = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.White,
            };
            Controls.Add(_web);

            await _web.EnsureCoreWebView2Async(env);

            var core = _web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(
                "app.local", webDir, CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessage;

            var st = core.Settings;
            st.AreDefaultContextMenusEnabled = false;
            st.AreDevToolsEnabled = false;
            st.IsStatusBarEnabled = false;
            st.IsZoomControlEnabled = false;
            st.IsPinchZoomEnabled = false;

            core.Navigate("https://app.local/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "无法初始化界面组件（WebView2）。\n\n" +
                "请先安装 Microsoft Edge WebView2 运行时后重试：\n" +
                "https://developer.microsoft.com/microsoft-edge/webview2/\n\n" +
                "错误详情：" + ex.Message,
                "多语言翻译", MessageBoxButtons.OK, MessageBoxIcon.Error);
            QuitApp();
        }
    }

    /// <summary>
    /// 把嵌入的 html 释放到本地，供虚拟主机映射。
    /// 主界面和安装界面共用这一套：两个页面在同一个目录里，
    /// 安装向导只需换一个文件名。
    /// </summary>
    internal static string ExtractWebAssets(params string[] names)
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LocalTranslator", "web");
        Directory.CreateDirectory(dir);

        if (names.Length == 0) names = new[] { "index.html" };

        foreach (string name in names)
        {
            string target = Path.Combine(dir, name);
            try
            {
                using var stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("LocalTranslator.web." + name);
                if (stream is null) continue;

                using var fs = File.Create(target);
                stream.CopyTo(fs);
            }
            catch
            {
                // 文件被占用时使用已有版本
            }
        }

        return dir;
    }

    // ---------------------------------------------------------------- 消息通道

    private void Post(object payload)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => Post(payload))); } catch { }
            return;
        }
        try
        {
            _web?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
        }
        catch { }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(e.WebMessageAsJson); }
        catch { return; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("type", out var typeEl)) return;

            switch (typeEl.GetString())
            {
                case "ready":
                    Post(new { type = "config", config = ConfigForJs() });

                    // 正常启动：直接显示；开机静默启动：没配好 Key 时也要显示出来引导设置
                    bool usable = _cfg.HasApiKey &&
                                  !string.IsNullOrWhiteSpace(_cfg.ApiUrl) &&
                                  !string.IsNullOrWhiteSpace(_cfg.Model);

                    if (!_silent || !usable)
                    {
                        ShowWindowAndFocus();
                        if (!usable) Post(new { type = "open-settings" });
                    }

                    // 老版本存下的配置没有识别记录，地址/模型可能是错的
                    // （用户只换了 Key，地址还留着上一家的）。后台悄悄核对一次。
                    if (usable) _ = HealProviderAsync();

                    if (_capturePath is not null) _ = CaptureDebugAsync(_capturePath);
                    else if (_sizeTestDir is not null) _ = RunSizeTestAsync(_sizeTestDir);
                    else if (_uiTestDir is not null) _ = RunUiTestAsync(_uiTestDir);
                    else if (_hotkeyTestDir is not null) _ = RunHotkeyTestAsync(_hotkeyTestDir);
                    else if (_toastTestDir is not null) _ = RunToastTestAsync(_toastTestDir);
                    else if (_hintTestDir is not null) _ = RunHintTestAsync(_hintTestDir);
                    else if (_detectTestDir is not null) _ = RunDetectTestAsync(_detectTestDir);
                    else if (_historyTestDir is not null) _ = RunHistoryTestAsync(_historyTestDir);
                    else if (_shortcutTestDir is not null) _ = RunShortcutTestAsync(_shortcutTestDir);
                    break;

                case "drag":
                    StartDrag();
                    break;

                case "resize-start":
                    {
                        string edge = root.TryGetProperty("edge", out var eEl)
                            ? (eEl.GetString() ?? "")
                            : "";
                        StartResize(edge);
                        break;
                    }

                case "translate":
                    _ = HandleTranslateAsync(root);
                    break;

                case "test-api":
                    _ = HandleTestAsync(root);
                    break;

                case "detect-key":
                    _ = HandleDetectKeyAsync(root);
                    break;

                case "history":
                    HandleHistory(root);
                    break;

                case "change-datadir":
                    _ = HandleChangeDataDirAsync(root);
                    break;

                case "create-shortcut":
                    HandleCreateShortcut();
                    break;

                case "reset-datadir":
                    HandleResetDataDir(root);
                    break;

                case "save-config":
                    if (root.TryGetProperty("config", out var cfgEl))
                        _ = HandleSaveConfigAsync(cfgEl);
                    break;

                case "test-hotkey":
                    HandleTestHotkey(root);
                    break;

                case "settings-open":
                    _settingsOpen = true;
                    break;

                case "settings-close":
                    _settingsOpen = false;
                    break;

                case "hide":
                    HideWindow();
                    break;

                case "quit":
                    QuitApp();
                    break;

                case "toggle-topmost":
                    _cfg.AlwaysOnTop = !_cfg.AlwaysOnTop;
                    TopMost = _cfg.AlwaysOnTop;
                    ApplyTopMost();
                    ConfigStore.Save(_cfg);
                    Post(new { type = "config", config = ConfigForJs() });
                    break;
            }
        }
    }

    private object ConfigForJs() => new
    {
        hasApiKey = _cfg.HasApiKey,
        apiKeyHint = MaskKey(_cfg.ApiKey),
        apiUrl = _cfg.ApiUrl,
        model = _cfg.Model,
        hotkey = _cfg.Hotkey,
        hotkeyOk = _hotkeyOk,
        hotkeyReason = _hotkeyReason,
        hotkeyReplacedFrom = _hotkeyReplacedFrom,
        autoStart = ConfigStore.IsAutoStartEnabled(),
        alwaysOnTop = _cfg.AlwaysOnTop,
        hideOnBlur = _cfg.HideOnBlur,
        srcLang = _cfg.SrcLang,
        tgtLang = _cfg.TgtLang,

        // 存储位置与历史：界面上要显示"装在哪、数据在哪"
        saveHistory = _cfg.SaveHistory,
        dataDir = ConfigStore.DataDir,
        defaultDataDir = ConfigStore.DefaultDataDir,
        isDefaultDataDir = ConfigStore.IsDefaultDataDir,
        installDir = ConfigStore.InstallDir,

        // 识别出来的服务商，界面上显示成"智谱 GLM · glm-4-flash"
        providerName = Provider.ById(_cfg.ProviderId)?.Name ?? Provider.ByUrl(_cfg.ApiUrl)?.Name,

        // 配置是否真的能翻译：有 Key 且识别出了地址与模型
        ready = _cfg.HasApiKey &&
                !string.IsNullOrWhiteSpace(_cfg.ApiUrl) &&
                !string.IsNullOrWhiteSpace(_cfg.Model),
    };

    private static string MaskKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "";
        if (key.Length <= 12) return key[..2] + new string('•', 6);
        return key[..6] + "••••••" + key[^4..];
    }

    /// <summary>探测某个组合是否可用。返回 (是否可用, 原因说明)。</summary>
    private (bool ok, string reason) ProbeHotkey(string spec)
    {
        var (mods, vk) = ParseHotkey(spec);

        if (vk == 0) return (false, "没有识别到主键，请重新按一次完整组合键");
        if (mods == 0) return (false, "需要至少一个修饰键（Ctrl / Alt / Shift / Win）");

        // Windows 自己抢先处理的组合：即使注册成功也收不到，必须拦掉
        if (IsReservedByShell(mods, vk, out string reservedReason))
            return (false, reservedReason);

        // 就是当前正在用的这一组，当然可用
        if (_hotkeyOk && string.Equals(spec, _cfg.Hotkey, StringComparison.OrdinalIgnoreCase))
            return (true, "当前正在使用");

        bool registered = Native.RegisterHotKey(
            Handle, HotkeyTestId, mods | Native.MOD_NOREPEAT, vk);

        if (registered)
        {
            Native.UnregisterHotKey(Handle, HotkeyTestId);
            return (true, "可用");
        }

        int err = Marshal.GetLastWin32Error();
        return err == ErrorHotkeyAlreadyRegistered
            ? (false, "这个组合已被其他程序占用")
            : (false, $"系统拒绝注册（错误码 {err}）");
    }

    /// <summary>Windows 保留的组合键，注册了也不会触发。</summary>
    private static bool IsReservedByShell(uint mods, uint vk, out string reason)
    {
        reason = "";

        if ((mods & Native.MOD_WIN) == 0) return false;

        // Win + 单字母，且没有其它修饰键：基本都是系统功能
        if ((mods & (Native.MOD_CONTROL | Native.MOD_ALT)) != 0) return false;

        var reserved = new Dictionary<uint, string>
        {
            ['L'] = "锁定屏幕",
            ['D'] = "显示桌面",
            ['E'] = "打开资源管理器",
            ['R'] = "运行对话框",
            ['S'] = "搜索",
            ['A'] = "操作中心",
            ['I'] = "系统设置",
            ['X'] = "快捷菜单",
            ['P'] = "投影",
            [9]   = "任务视图",      // Tab
        };

        if (reserved.TryGetValue(vk, out string? what))
        {
            reason = $"Win + {(vk == 9 ? "Tab" : ((char)vk).ToString())} 是 Windows 系统快捷键（{what}），程序收不到";
            return true;
        }

        return false;
    }

    /// <summary>在一组常用组合里找出若干真正可用的，作为推荐。</summary>
    private List<string> FindFreeHotkeys(string exclude, int max)
    {
        // 按"好按且不易被占用"排序，避开常见的编辑器/终端占用
        string[] candidates =
        {
            "Ctrl+Alt+T", "Ctrl+Alt+G", "Ctrl+Alt+Y", "Ctrl+Alt+Space",
            "Ctrl+Alt+Q", "Ctrl+Alt+W", "Ctrl+Alt+K", "Ctrl+Alt+J",
            "Ctrl+Shift+T", "Ctrl+Shift+A", "Ctrl+Shift+Space",
            "Alt+Shift+T", "Alt+Shift+A", "Alt+Q", "Alt+W",
            "Ctrl+Alt+1", "Ctrl+Alt+2", "Ctrl+Shift+F",
        };

        var found = new List<string>();
        foreach (string c in candidates)
        {
            if (found.Count >= max) break;
            if (string.Equals(c, exclude, StringComparison.OrdinalIgnoreCase)) continue;
            if (ProbeHotkey(c).ok) found.Add(c);
        }
        return found;
    }

    private static (uint mods, uint vk) ParseHotkey(string spec)    {
        uint mods = 0, vk = 0;
        foreach (var part in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control": mods |= Native.MOD_CONTROL; break;
                case "alt": mods |= Native.MOD_ALT; break;
                case "shift": mods |= Native.MOD_SHIFT; break;
                case "win": mods |= Native.MOD_WIN; break;
                default:
                    if (part.Length == 1) vk = char.ToUpperInvariant(part[0]);
                    else if (Enum.TryParse<Keys>(part, ignoreCase: true, out var k)) vk = (uint)k;
                    break;
            }
        }
        return (mods, vk);
    }

    protected override void WndProc(ref Message m)
    {
        // 最小尺寸直接交给系统处理。
        // 不用 Form.MinimumSize：它会按"非客户区"补偿，而我们已经把非客户区压成 0，
        // 两套逻辑叠加会让窗口多出十几个像素。
        if (m.Msg == Native.WM_GETMINMAXINFO)
        {
            var mmi = Marshal.PtrToStructure<Native.MINMAXINFO>(m.LParam);
            if (_minPhysical.Width > 0 && _minPhysical.Height > 0)
            {
                mmi.ptMinTrackSize.X = _minPhysical.Width;
                mmi.ptMinTrackSize.Y = _minPhysical.Height;
                Marshal.StructureToPtr(mmi, m.LParam, false);
            }
            m.Result = IntPtr.Zero;
            return;
        }

        // WS_THICKFRAME 会带出几像素的系统边框，把客户区扩展到整个窗口，
        // 这样既保留了系统的缩放能力，外观上又看不出边框
        if (m.Msg == Native.WM_NCCALCSIZE && m.WParam != IntPtr.Zero &&
            WindowState == FormWindowState.Normal)
        {
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
        {
            ToggleWindow();
            return;
        }

        // 拖动缩放期间禁止自动隐藏：否则窗口会在拖拽中途消失
        if (m.Msg == Native.WM_ENTERSIZEMOVE)
        {
            _inSizeMove = true;
        }
        else if (m.Msg == Native.WM_EXITSIZEMOVE)
        {
            _inSizeMove = false;
            SavePosition();     // 松手时同时记住新位置和尺寸
            Post(new { type = "resized" });
        }

        base.WndProc(ref m);
    }

    // ---------------------------------------------------------------- 显示 / 隐藏

    private void ToggleWindow()
    {
        if (Visible && Native.GetForegroundWindow() == Handle) HideWindow();
        else ShowWindowAndFocus();
    }

    public void ShowWindowAndFocus()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(ShowWindowAndFocus)); } catch { }
            return;
        }

        if (!Visible)
        {
            RestorePosition();
            Show();
        }
        ApplyTopMost();
        Activate();
        Native.SetForegroundWindow(Handle);

        // 前台可能被系统拒绝（用户正在操作别的窗口、或有程序持有前台锁）。
        // 没拿到前台的话，"失去焦点自动隐藏"就失去了前提——窗口看起来是
        // 显示的，但永远不会因为失焦而收起。这里强制补一次。
        if (!IsForeground()) ForceForeground();

        _web?.Focus();
        Post(new { type = "focus-input" });
    }

    private void HideWindow()
    {
        if (!Visible) return;
        SavePosition();
        Hide();
        _settingsOpen = false;
        Post(new { type = "blur-reset" });
    }

    private void RestorePosition()
    {
        if (_cfg.WinX != int.MinValue && _cfg.WinY != int.MinValue)
        {
            var proposed = new Rectangle(_cfg.WinX, _cfg.WinY, Width, Height);
            foreach (var screen in Screen.AllScreens)
            {
                if (screen.WorkingArea.IntersectsWith(proposed))
                {
                    Location = new Point(_cfg.WinX, _cfg.WinY);
                    return;
                }
            }
        }

        // 首次启动：水平居中、垂直偏上——视线更舒服
        var wa = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(
            wa.Left + (wa.Width - Width) / 2,
            wa.Top + (int)(wa.Height * 0.26));
    }

    private void SavePosition()
    {
        if (WindowState != FormWindowState.Normal) return;

        _cfg.WinX = Location.X;
        _cfg.WinY = Location.Y;

        // 尺寸按逻辑像素存，换显示器/改缩放后仍是同一"看起来的大小"
        float s = DeviceDpi / 96f;
        _cfg.WinW = (int)Math.Round(ClientSize.Width / s);
        _cfg.WinH = (int)Math.Round(ClientSize.Height / s);

        ConfigStore.Save(_cfg);
    }

    private void StartDrag()
    {
        Native.ReleaseCapture();
        Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, Native.HTCAPTION, IntPtr.Zero);
    }

    /// <summary>
    /// 页面铺满整个客户区，父窗口收不到鼠标消息，所以由 JS 判断落在哪条边，
    /// 再回到这里进入系统的缩放循环。
    /// </summary>
    private void StartResize(string edge)
    {
        int hit = edge switch
        {
            "LEFT" => Native.HTLEFT,
            "RIGHT" => Native.HTRIGHT,
            "TOP" => Native.HTTOP,
            "BOTTOM" => Native.HTBOTTOM,
            "TOPLEFT" => Native.HTTOPLEFT,
            "TOPRIGHT" => Native.HTTOPRIGHT,
            "BOTTOMLEFT" => Native.HTBOTTOMLEFT,
            "BOTTOMRIGHT" => Native.HTBOTTOMRIGHT,
            _ => 0,
        };
        if (hit == 0) return;

        Native.ReleaseCapture();
        Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, hit, IntPtr.Zero);
    }

    /// <summary>恢复默认尺寸（托盘菜单用）。</summary>
    private void ResetSize()
    {
        _cfg.WinW = 0;
        _cfg.WinH = 0;
        ApplyLogicalSize();
        RestorePosition();
        ConfigStore.Save(_cfg);
        Post(new { type = "resized" });
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);

        if (!_cfg.HideOnBlur || _settingsOpen || !Visible || _inSizeMove) return;

        // 稍作延迟，避免和托盘菜单、系统对话框抢焦点
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (!IsDisposed && Visible && !_settingsOpen && !_inSizeMove && !IsForeground())
                {
                    HideWindow();
                }
            }));
        }
        catch
        {
            // 窗口正在销毁时 BeginInvoke 会抛，忽略
        }
    }

    /// <summary>
    /// 强行把窗口提到前台。
    /// Windows 有前台锁：非前台进程调用 SetForegroundWindow 可能被静默忽略。
    /// 标准绕法是先把当前线程的输入队列挂到前台窗口的线程上。
    /// </summary>
    private void ForceForeground()
    {
        if (!IsHandleCreated) return;

        try
        {
            IntPtr fg = Native.GetForegroundWindow();
            uint fgThread = Native.GetWindowThreadProcessId(fg, out _);
            uint myThread = Native.GetCurrentThreadId();

            bool attached = false;
            if (fgThread != 0 && fgThread != myThread)
                attached = Native.AttachThreadInput(myThread, fgThread, true);

            Native.BringWindowToTop(Handle);
            Native.SetForegroundWindow(Handle);
            Native.SetFocus(Handle);

            if (attached)
                Native.AttachThreadInput(myThread, fgThread, false);
        }
        catch
        {
            // 尽力而为，失败不影响主流程
        }
    }

    /// <summary>
    /// 本窗口（含其子窗口）现在是否是前台。
    ///
    /// 不能用 Control.ContainsFocus 判断：WebView2 的 Chromium 子窗口会在
    /// 宿主窗口失焦后仍持有 Windows 焦点，GetFocus() 依然指回我们的窗口树，
    /// 导致 ContainsFocus 一直为 true —— 于是"失去焦点自动隐藏"永远不会触发。
    /// 实测日志：窗口已非前台，但 containsFocus=True。
    /// </summary>
    private bool IsForeground()
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (fg == Handle) return true;

        // 前台可能是我们的子窗口，向上找根窗口再比
        IntPtr root = Native.GetAncestor(fg, Native.GA_ROOT);
        return root == Handle;
    }

    // ---------------------------------------------------------------- 托盘

    private void BuildTray()
    {
        var menu = new ContextMenuStrip { Font = new Font("Microsoft YaHei UI", 9f) };

        menu.Items.Add("显示 / 隐藏", null, (_, _) => ToggleWindow());
        menu.Items.Add("设置…", null, (_, _) => { ShowWindowAndFocus(); Post(new { type = "open-settings" }); });
        menu.Items.Add("恢复默认大小", null, (_, _) => { ShowWindowAndFocus(); ResetSize(); });
        menu.Items.Add(new ToolStripSeparator());

        var autoItem = new ToolStripMenuItem("开机自启动")
        {
            CheckOnClick = true,
            Checked = ConfigStore.IsAutoStartEnabled(),
        };
        autoItem.CheckedChanged += (_, _) =>
        {
            _cfg.AutoStart = autoItem.Checked;
            ConfigStore.SetAutoStart(autoItem.Checked);
            ConfigStore.Save(_cfg);
            Post(new { type = "config", config = ConfigForJs() });
        };
        menu.Items.Add(autoItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => QuitApp());

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Create(),
            Text = "多语言翻译 · " + _cfg.Hotkey + " 唤出",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ToggleWindow();
        };
    }

    private void ApplyAutoStart()
    {
        // 让注册表项始终指向当前 exe：程序被移动位置或重装后自启依然有效
        if (!_cfg.AutoStart)
        {
            if (ConfigStore.IsAutoStartEnabled()) ConfigStore.SetAutoStart(false);
            return;
        }

        string exe = Environment.ProcessPath ?? Application.ExecutablePath;
        string expected = $"\"{exe}\" --silent";

        if (!string.Equals(ConfigStore.GetAutoStartCommand(), expected, StringComparison.OrdinalIgnoreCase))
            ConfigStore.SetAutoStart(true);
    }

    private void HookSingleInstanceActivation()
    {
        ThreadPool.RegisterWaitForSingleObject(
            _showRequest,
            (_, _) => { try { BeginInvoke(new Action(ShowWindowAndFocus)); } catch { } },
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    // ---------------------------------------------------------------- 退出

    private void QuitApp()
    {
        _reallyExit = true;
        SavePosition();
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideWindow();
            return;
        }

        if (_hotkeyOk) Native.UnregisterHotKey(Handle, HotkeyId);
        _tray?.Dispose();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray?.Dispose();
            _web?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// 程序图标。托盘、exe、窗口标题栏共用同一套视觉：
/// 蓝紫渐变圆角方块 + 白色双向箭头。
///
/// 所有尺寸都由 Draw() 按比例绘制，不依赖外部位图，
/// 因此 16px 的托盘图标和 256px 的 exe 图标风格始终一致。
/// </summary>
internal static class AppIcon
{
    private static Icon? _cached;

    /// <summary>需要生成的尺寸。16/20/24 给托盘，32 给任务栏，48 给资源管理器，256 给大图标视图。</summary>
    private static readonly int[] Sizes = { 16, 20, 24, 32, 48, 64, 128, 256 };

    /// <summary>
    /// 从嵌入的 app.ico 读取图标（与 exe 图标完全同一份文件）。
    /// ICO 内含 16~256 共 8 个尺寸，Windows 会按当前 DPI 与用途自动挑选，
    /// 因此托盘、任务栏、窗口标题栏看起来都一致且清晰。
    /// </summary>
    public static Icon Create()
    {
        if (_cached is not null) return _cached;

        try
        {
            using var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("LocalTranslator.app.ico");

            if (stream is not null)
            {
                _cached = new Icon(stream);
                return _cached;
            }
        }
        catch
        {
            // 嵌入资源缺失时退回运行时绘制
        }

        _cached = DrawToIcon(32);
        return _cached;
    }

    /// <summary>按指定尺寸绘制并转成 Icon。用于嵌入资源不可用的兜底。</summary>
    public static Icon DrawToIcon(int size)
    {
        using var bmp = Draw(size);

        // 透明背景位图转图标，避免出现黑色方框
        IntPtr h = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(h);
            return (Icon)tmp.Clone();
        }
        finally
        {
            Native.DestroyIcon(h);
        }
    }

    /// <summary>按指定尺寸绘制图标。</summary>
    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);

        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Color.Transparent);

        float k = size / 64f;

        // 圆角背景：无论大小都用平滑绘制
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float pad = Math.Max(0f, 2f * k);
        var rect = new RectangleF(pad, pad, size - pad * 2, size - pad * 2);

        using (var path = RoundedRect(rect, 15f * k))
        using (var brush = new LinearGradientBrush(
            new RectangleF(0, 0, size, size),
            ColorTranslator.FromHtml("#2c6ff7"),
            ColorTranslator.FromHtml("#5e5ce6"),
            45f))
        {
            g.FillPath(brush, path);
        }

        // 统一用描线绘制，保证所有尺寸风格一致。
        // 笔宽保底 2px 是关键：之前用 1.4px 时，20px 尺寸的横线会被
        // GDI+ 的亚像素舍入完全吃掉（实测横线消失），而 125% DPI 的托盘正好用 20px。
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float penW = Math.Max(2.0f, 4.6f * k);

        using var pen = new Pen(Color.White, penW)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };

        // 箭头的半高必须小于两排箭头的半间距（9k），否则上下两条会粘在一起。
        // 16px 空间尤其紧，再压一档留出空隙。
        float headScale = size <= 16 ? 0.78f : size <= 24 ? 0.86f : 0.9f;
        float hw = 9f * k * headScale;    // 箭头半高
        float hd = 10f * k * headScale;   // 箭头长度

        float y1 = 23f * k;   // 上排
        float y2 = 41f * k;   // 下排

        // 上排：向右
        g.DrawLine(pen, 16 * k, y1, 48 * k - hd * 0.5f, y1);
        g.DrawLines(pen, new[]
        {
            new PointF(48 * k - hd, y1 - hw),
            new PointF(48 * k, y1),
            new PointF(48 * k - hd, y1 + hw),
        });

        // 下排：向左
        g.DrawLine(pen, 16 * k + hd * 0.5f, y2, 48 * k, y2);
        g.DrawLines(pen, new[]
        {
            new PointF(16 * k + hd, y2 - hw),
            new PointF(16 * k, y2),
            new PointF(16 * k + hd, y2 + hw),
        });

        return bmp;
    }

    /// <summary>
    /// 生成多尺寸 .ico 文件。
    /// 用 PNG 压缩存储（Vista 及以上都支持），256px 也能正常显示。
    /// </summary>
    public static void SaveIco(string path)
    {
        var pngs = new List<(int size, byte[] data)>();

        foreach (int size in Sizes)
        {
            using var bmp = Draw(size);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            pngs.Add((size, ms.ToArray()));
        }

        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);

        // ICONDIR
        w.Write((ushort)0);              // reserved
        w.Write((ushort)1);              // type = icon
        w.Write((ushort)pngs.Count);

        // 图像数据紧跟在目录之后
        int offset = 6 + 16 * pngs.Count;

        foreach (var (size, data) in pngs)
        {
            w.Write((byte)(size >= 256 ? 0 : size));   // 0 表示 256
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);            // colorCount
            w.Write((byte)0);            // reserved
            w.Write((ushort)1);          // planes
            w.Write((ushort)32);         // bitCount
            w.Write(data.Length);
            w.Write(offset);
            offset += data.Length;
        }

        foreach (var (_, data) in pngs)
        {
            w.Write(data);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();

        // 半径不能超过边长一半
        d = Math.Min(d, Math.Min(r.Width, r.Height));

        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
