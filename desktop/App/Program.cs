namespace LocalTranslator;

/// <summary>这一次启动到底是"用"、"装"、还是"卸"。</summary>
internal enum AppMode { App, Install, Uninstall }

internal static class Program
{
    private const string MutexName = @"Local\LocalTranslator.SingleInstance";
    private const string ShowEventName = @"Local\LocalTranslator.ShowRequested";

    /// <summary>
    /// 判断运行模式。
    ///
    /// 分发的三个 exe 是同一份二进制，靠文件名区分：
    ///   Install LocalTranslator.exe    → 安装
    ///   Uninstall LocalTranslator.exe  → 卸载
    ///   LocalTranslator.exe            → 使用
    ///
    /// 为什么这么做而不是编译三个程序：安装器要做的事（复制自己、写快捷方式、
    /// 写注册表、改数据指针）本来就是主程序里已有的逻辑，单独编一份等于
    /// 把 Installer.cs 抄一遍。同一份二进制既省体积也省得两套代码漂移。
    /// 显式参数优先于文件名，方便脚本和自检调用。
    /// </summary>
    private static AppMode DetectMode(string[] args)
    {
        bool Has(string s) => args.Any(a => a.Equals(s, StringComparison.OrdinalIgnoreCase));

        if (Has("--uninstall") || Has("/uninstall")) return AppMode.Uninstall;
        if (Has("--install") || Has("/install")) return AppMode.Install;

        // 自检参数一律当"跑测试"，不看文件名。
        // 否则用分发包（名字以 Install 开头）跑 --test-sizes 会被拉进安装向导，
        // 而调用方只会看到"什么都没输出"。这是"显式参数优先于文件名"的同一条规则。
        if (IsSelfTestArg(args)) return AppMode.App;

        string name = Path.GetFileNameWithoutExtension(
            Environment.ProcessPath ?? Application.ExecutablePath);

        // 先判 Uninstall：它并不以 Install 开头（"Uni" vs "Ins"），
        // 但顺序写反过一次，留个注释免得后人又踩
        if (name.StartsWith("uninstall", StringComparison.OrdinalIgnoreCase))
            return AppMode.Uninstall;
        if (name.StartsWith("install", StringComparison.OrdinalIgnoreCase))
            return AppMode.Install;

        return AppMode.App;
    }

    /// <summary>
    /// 命令行里是否带了任何自检/调试参数。
    ///
    /// 和 <see cref="IsDebugRun"/> 的区别：那个问的是"要不要快照用户数据"，
    /// 所以刻意排除 --install / --uninstall（它们是真实操作，必须落盘）；
    /// 这个只问"是不是在跑测试"，用于压过文件名判断。
    /// </summary>
    private static bool IsSelfTestArg(string[] args)
    {
        string[] prefixes =
        {
            "--test-", "--capture", "--install-capture", "--uninstall-capture",
            "--discover", "--list-models", "--make-icon",
        };

        return args.Any(a => prefixes.Any(p =>
            a.StartsWith(p, StringComparison.OrdinalIgnoreCase)));
    }

    [STAThread]
    private static void Main(string[] args)
    {
        // ---- 调试模式的兜底快照 ----
        // --test-* / --capture / --install-* 这些入口会真的搬家、删数据、改注册表。
        // 它们本该自己还原，但只要有一处漏了，用户真实的 Key 和历史就没了
        // （这个坑踩过不止一次）。所以在最外层再兜一道：进来先存一份，
        // 出去无论走哪条 return 都放回去。
        //
        // 正常启动（不带调试参数）不拍快照：那条路径不该有多余的磁盘读写。
        DataSnapshot? snap = null;
        if (IsDebugRun(args))
        {
            // 必须先 Initialize，否则 DataDir 还没定下来，快照会找错目录
            ConfigStore.Initialize();
            snap = DataSnapshot.Capture();
        }

        try
        {
            RunCore(args);
        }
        finally
        {
            snap?.Restore();
        }
    }

    /// <summary>
    /// 是否属于"只应看结果、不该留下痕迹"的自检入口。
    ///
    /// **安装和卸载不算**。它们本来就是用户的真实操作，写进去的
    /// 数据目录指针、快捷方式、自启项都必须留下——如果也套快照，
    /// 装完一退出就把 anchor 还原成装之前，等于白装。
    ///
    /// 之前这里用 "--install" 当前缀匹配，把 --install-capture 和
    /// --install-silent 一起圈了进来，前者是对的、后者是错的。
    /// 所以现在分成显式列举，不再共用前缀。
    /// </summary>
    private static bool IsDebugRun(string[] args)
    {
        bool SelfTest(string a) =>
            a.StartsWith("--test-", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--capture", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--install-capture", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--uninstall-capture", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("--discover", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("--list-models", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("--make-icon", StringComparison.OrdinalIgnoreCase);

        return args.Any(SelfTest);
    }

    private static void RunCore(string[] args)
    {
        // 必须在任何一次 ConfigStore.Load() 之前：数据目录可能被用户改到了别的盘，
        // 这里先读指针文件把它定下来，后面的配置和历史才找得到正确位置。
        ConfigStore.Initialize();

        bool silent = args.Any(a =>
            a.Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/silent", StringComparison.OrdinalIgnoreCase));

        // 调试：--install-capture <目录> 安装向导界面自检
        int ici = Array.FindIndex(args, a =>
            a.Equals("--install-capture", StringComparison.OrdinalIgnoreCase));
        if (ici >= 0 && ici + 1 < args.Length)
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new InstallForm(args[ici + 1]));
            return;
        }

        // 调试：--uninstall-capture <目录> 卸载界面自检
        int uci = Array.FindIndex(args, a =>
            a.Equals("--uninstall-capture", StringComparison.OrdinalIgnoreCase));
        if (uci >= 0 && uci + 1 < args.Length)
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new UninstallForm(args[uci + 1]));
            return;
        }

        // ---- 静默安装（给脚本/批量部署用）----
        //
        // 与图形向导共用 Installer.Install，只是不显示界面——
        // 两套实现容易漂移，所以这里绝不重复写安装步骤。
        //   --install-silent [安装目录] [数据目录]
        //
        // 必须排在 DetectMode 之前：分发文件名叫 "Install LocalTranslator.exe"，
        // 而 DetectMode 只看文件名就会判定"打开安装向导"。如果排到后面，
        // 带 --install-silent 的调用会弹出图形界面，参数形同虚设（真踩过）。
        // 规则：显式参数永远优先于文件名。
        int isi = Array.FindIndex(args, a =>
            a.Equals("--install-silent", StringComparison.OrdinalIgnoreCase));
        if (isi >= 0)
        {
            string installDir = isi + 1 < args.Length && !args[isi + 1].StartsWith("--")
                ? args[isi + 1] : Installer.DefaultInstallDir;
            string dataDir = isi + 2 < args.Length && !args[isi + 2].StartsWith("--")
                ? args[isi + 2] : ConfigStore.DefaultDataDir;

            var res = Installer.Install(new InstallOptions
            {
                InstallDir = installDir,
                DataDir = dataDir,
                DesktopShortcut = !args.Any(a => a.Equals("--no-desktop", StringComparison.OrdinalIgnoreCase)),
                StartMenuShortcut = true,
                AutoStart = !args.Any(a => a.Equals("--no-autostart", StringComparison.OrdinalIgnoreCase)),
                LaunchAfter = false,
            });

            string outPath = Path.Combine(AppContext.BaseDirectory, "install-result.txt");
            var lines = new List<string> { res.Ok ? "OK" : "FAIL: " + res.Error };
            lines.AddRange(res.Steps);
            try
            {
                File.WriteAllText(outPath, string.Join("\n", lines), new System.Text.UTF8Encoding(false));
            }
            catch { }
            return;
        }

        switch (DetectMode(args))
        {
            // ---- 安装向导 ----
            // 单独一个窗体、单独一次运行，装完就退出，不碰单实例互斥
            case AppMode.Install:
                ApplicationConfiguration.Initialize();
                Application.Run(new InstallForm());
                return;

            // ---- 卸载 ----
            case AppMode.Uninstall:
                ApplicationConfiguration.Initialize();
                Application.Run(new UninstallForm());
                return;
        }

        // 调试：--capture <png 路径>
        string? capturePath = null;
        int ci = Array.FindIndex(args, a => a.Equals("--capture", StringComparison.OrdinalIgnoreCase));
        if (ci >= 0 && ci + 1 < args.Length) capturePath = args[ci + 1];

        // 调试：--test-sizes <目录> 多尺寸布局自检
        string? sizeTestDir = null;
        int si = Array.FindIndex(args, a => a.Equals("--test-sizes", StringComparison.OrdinalIgnoreCase));
        if (si >= 0 && si + 1 < args.Length) sizeTestDir = args[si + 1];

        // 调试：--make-icon <路径.ico>  生成程序图标（用于 exe 的 ApplicationIcon）
        int mi = Array.FindIndex(args, a => a.Equals("--make-icon", StringComparison.OrdinalIgnoreCase));
        if (mi >= 0 && mi + 1 < args.Length)
        {
            ApplicationConfiguration.Initialize();
            try
            {
                AppIcon.SaveIco(args[mi + 1]);
                Console.WriteLine("已生成: " + args[mi + 1]);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("失败: " + ex.Message);
            }
            return;
        }

        // 调试：--test-hints <目录> 交互细节自检（按钮提示、拖动缩放）
        string? hintTestDir = null;
        int hti = Array.FindIndex(args, a => a.Equals("--test-hints", StringComparison.OrdinalIgnoreCase));
        if (hti >= 0 && hti + 1 < args.Length) hintTestDir = args[hti + 1];

        // 调试：--test-toast <目录> 提示系统自检
        string? toastTestDir = null;
        int tti = Array.FindIndex(args, a => a.Equals("--test-toast", StringComparison.OrdinalIgnoreCase));
        if (tti >= 0 && tti + 1 < args.Length) toastTestDir = args[tti + 1];

        // 调试：--test-hotkey-ui <目录> 快捷键冲突检测自检
        string? hotkeyTestDir = null;
        int hi = Array.FindIndex(args, a => a.Equals("--test-hotkey-ui", StringComparison.OrdinalIgnoreCase));
        if (hi >= 0 && hi + 1 < args.Length) hotkeyTestDir = args[hi + 1];

        // 调试：--test-detect <目录> 「只填 Key」链路自检
        string? detectTestDir = null;
        int dti = Array.FindIndex(args, a => a.Equals("--test-detect", StringComparison.OrdinalIgnoreCase));
        if (dti >= 0 && dti + 1 < args.Length) detectTestDir = args[dti + 1];

        // 调试：--test-datadir <临时目录>
        // 换数据目录的核心逻辑：搬家、指针、拒绝覆盖别人的 config.json
        if (SelfTests.TryRunDataDirTest(args)) return;

        // 调试：--test-uninstall <临时目录>
        // 装一遍再卸一遍，验证装出来的东西能被干净清掉
        if (SelfTests.TryRunUninstallTest(args)) return;


        // 调试：--test-history <目录> 翻译历史链路自检
        string? historyTestDir = null;
        int hti2 = Array.FindIndex(args, a => a.Equals("--test-history", StringComparison.OrdinalIgnoreCase));
        if (hti2 >= 0 && hti2 + 1 < args.Length) historyTestDir = args[hti2 + 1];

        // 调试：--test-ui <目录> 界面交互自检
        string? uiTestDir = null;
        int ui = Array.FindIndex(args, a => a.Equals("--test-ui", StringComparison.OrdinalIgnoreCase));
        if (ui >= 0 && ui + 1 < args.Length) uiTestDir = args[ui + 1];

        // 调试：--test-shortcut <目录> 设置面板「创建桌面快捷方式」自检
        string? shortcutTestDir = null;
        int sc = Array.FindIndex(args, a =>
            a.Equals("--test-shortcut", StringComparison.OrdinalIgnoreCase));
        if (sc >= 0 && sc + 1 < args.Length) shortcutTestDir = args[sc + 1];

        // 调试：--discover [API Key]
        // 不启动界面，只跑一次"只凭 Key 识别服务商与模型"，把结论和探测日志写进 discover.txt
        int di = Array.FindIndex(args, a => a.Equals("--discover", StringComparison.OrdinalIgnoreCase));
        if (di >= 0)
        {
            string outPath = Path.Combine(AppContext.BaseDirectory, "discover.txt");
            string key = di + 1 < args.Length && !args[di + 1].StartsWith("--") &&
                         args[di + 1].Trim().Length > 0
                ? args[di + 1]
                : ConfigStore.Load().ApiKey;
            // 调试：可选第三个参数只测某一家（zhipu / deepseek / …），
            // 用来绕开"某家接口在本机被代理劫持"这类环境问题。
            string? only = di + 2 < args.Length && !args[di + 2].StartsWith("--")
                ? args[di + 2]
                : null;

            try
            {
                // 带上配置里已有的地址/模型，这样"自定义地址"这条路径也能被测到
                var saved = ConfigStore.Load();
                var outcome = KeyDiscovery
                    .RunAsync(key, saved.ApiUrl, saved.Model, only)
                    .GetAwaiter().GetResult();
                var lines = new List<string>
                {
                    $"Key 形态: 长度 {key.Length}，点数 {key.Count(c => c == '.')}，" +
                    $"前缀 {(key.Length > 3 ? key[..3] : key)}****",
                    $"结论: {outcome.State}",
                    $"服务商: {outcome.ProviderName} ({outcome.ProviderId})",
                    $"地址: {outcome.ApiUrl}",
                    $"模型: {outcome.Model}",
                    $"提示: {outcome.Message}",
                    $"说明: {outcome.Detail}",
                    "",
                    "---- 探测过程 ----",
                };
                lines.AddRange(outcome.Log);
                File.WriteAllText(outPath, string.Join("\n", lines), new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                File.WriteAllText(outPath, "ERR: " + ex.Message,
                    new System.Text.UTF8Encoding(false));
            }
            return;
        }

        // 调试：--list-models [接口地址] [API Key]  验证模型自动检测
        int lmi = Array.FindIndex(args, a => a.Equals("--list-models", StringComparison.OrdinalIgnoreCase));
        if (lmi >= 0)
        {
            string outPath = Path.Combine(AppContext.BaseDirectory, "models.txt");
            try
            {
                var cfg = ConfigStore.Load();
                if (lmi + 1 < args.Length && !args[lmi + 1].StartsWith("--"))
                    cfg.ApiUrl = args[lmi + 1];
                if (lmi + 2 < args.Length && !args[lmi + 2].StartsWith("--"))
                    cfg.ApiKey = args[lmi + 2];

                var list = Translator.FetchModelsAsync(cfg).GetAwaiter().GetResult();
                File.WriteAllText(outPath,
                    $"OK 共 {list.Count} 个模型\n" + string.Join("\n", list),
                    new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                File.WriteAllText(outPath, "ERR: " + ex.Message,
                    new System.Text.UTF8Encoding(false));
            }
            return;
        }

        // 调试：--test-translate "<文本>" [源语言] [目标语言]
        // 不启动界面，直接跑一次翻译并写结果
        int ti = Array.FindIndex(args, a => a.Equals("--test-translate", StringComparison.OrdinalIgnoreCase));
        if (ti >= 0 && ti + 1 < args.Length)
        {
            string outPath = Path.Combine(AppContext.BaseDirectory, "selftest.txt");
            string? src = ti + 2 < args.Length ? args[ti + 2] : null;
            string tgt = ti + 3 < args.Length ? args[ti + 3] : "Chinese";
            if (src != null && src.Equals("auto", StringComparison.OrdinalIgnoreCase)) src = null;

            try
            {
                var cfg = ConfigStore.Load();
                string r = Translator.TranslateAsync(args[ti + 1], src, tgt, cfg)
                    .GetAwaiter().GetResult();
                File.WriteAllText(outPath, "OK: " + r, new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                File.WriteAllText(outPath, "ERR: " + ex.Message, new System.Text.UTF8Encoding(false));
            }
            return;
        }

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirstInstance);

        if (!isFirstInstance)
        {
            // 已经有实例在运行：让它把窗口调出来，本进程直接退出
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(ShowEventName);
                showEvent.Set();
            }
            catch
            {
                // 旧实例还没建好事件，忽略
            }
            return;
        }

        ApplicationConfiguration.Initialize();

        using var showRequest = new EventWaitHandle(
            initialState: false, EventResetMode.AutoReset, ShowEventName);

        using var form = new MainForm(silent, showRequest, capturePath, sizeTestDir,
                                      uiTestDir, hotkeyTestDir, toastTestDir, hintTestDir,
                                      detectTestDir, historyTestDir, shortcutTestDir);
        Application.Run(new FormContext(form));

        GC.KeepAlive(showRequest);
    }
}

/// <summary>不自动显示主窗体的消息循环宿主。</summary>
internal sealed class FormContext : ApplicationContext
{
    public FormContext(Form form)
    {
        form.FormClosed += (_, _) => ExitThread();
    }
}
