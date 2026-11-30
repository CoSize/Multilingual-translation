using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalTranslator;

/// <summary>
/// 图形化安装向导。
///
/// 为什么单独开一个窗体而不是复用 MainForm：两者的用途完全不同——
/// 一个装完就该退出，一个有托盘、热键、单实例。混在一起会让
/// MainForm 里堆满"这次到底是安装还是翻译"的判断。
///
/// 界面仍然走 WebView2 + HTML，和主程序共用同一套视觉语言：
/// 安装向导如果长成另一个样子，用户会怀疑自己装错了东西。
/// </summary>
internal sealed class InstallForm : Form
{
    private const int BaseWidth = 520;
    private const int BaseHeight = 560;

    private WebView2? _web;
    private bool _installing;
    private bool _done;

    /// <summary>
    /// 向导关掉之后要启动的程序。空表示不启动。
    ///
    /// 存在这个字段而不是装完立刻启动，是因为用户明确要求
    /// "先把安装向导关掉，再调出使用窗口"——两个窗口同时出现，
    /// 会让人以为安装流程还没走完。
    /// </summary>
    private string _launchAfterClose = "";

    /// <summary>调试用：非空时依次截图到该目录然后退出。</summary>
    private readonly string? _captureDir;

    public InstallForm(string? captureDir = null)
    {
        _captureDir = captureDir;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        BackColor = Color.White;
        Text = Installer.AppName + " — 安装";
        KeyPreview = true;
        DoubleBuffered = true;

        try { Icon = AppIcon.Create(); } catch { }

        // 先建句柄：DeviceDpi 在句柄创建前一律返回 96
        IntPtr forceHandle = Handle;
        ApplyLogicalSize();

        _ = InitializeAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.TryRoundCorners(Handle);
        ApplyLogicalSize();
    }

    private void ApplyLogicalSize()
    {
        float s = DeviceDpi / 96f;
        Width = (int)Math.Round(BaseWidth * s);
        Height = (int)Math.Round(BaseHeight * s);
        Left = (Screen.PrimaryScreen!.WorkingArea.Width - Width) / 2
             + Screen.PrimaryScreen.WorkingArea.Left;
        Top = (Screen.PrimaryScreen.WorkingArea.Height - Height) / 2
            + Screen.PrimaryScreen.WorkingArea.Top;
    }

    private async Task InitializeAsync()
    {
        try
        {
            string webDir = MainForm.ExtractWebAssets("index.html", "install.html");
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

            core.Navigate("https://app.local/install.html");

            if (_captureDir is not null) _ = CaptureAsync(_captureDir);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "无法初始化安装界面（WebView2）。\n\n" +
                "请先安装 Microsoft Edge WebView2 运行时后重试：\n" +
                "https://developer.microsoft.com/microsoft-edge/webview2/\n\n" +
                "错误详情：" + ex.Message,
                Installer.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    /// <summary>
    /// 界面自检：把每个步骤都走一遍并截图，同时采集关键元素的尺寸。
    ///
    /// 安装向导最怕两种毛病：小窗口下按钮被挤出可视区、长路径撑破布局。
    /// 这两种光看截图不明显，所以一并量出来。
    /// </summary>
    private async Task CaptureAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new System.Text.StringBuilder();

        // 自检会真的装一份、改指针、动快捷方式，先留个后路：
        // 跑完必须把用户的真实状态原样放回去，否则"测一下"
        // 就把人装好的东西搞乱了。
        string anchor = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");
        string? anchorBackup = File.Exists(anchor)
            ? File.ReadAllText(anchor, System.Text.Encoding.UTF8)
            : null;

        var lnkPaths = new[]
        {
            Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.DesktopDirectory), Installer.AppName + ".lnk"),
            Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.Programs), Installer.AppName + ".lnk"),
            // 开始菜单卸载项也要纳入还原检查：自检过程中它会被删掉再重建，
            // 不盯着就会漏掉"卸载入口跑一次自检就没了"这种问题
            Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.Programs), Installer.UninstallLinkName + ".lnk"),
        };

        // 自检会用临时目录装一遍，安装过程会覆盖同名快捷方式。
        // 先记下"用户本来有没有装、图标指向哪"，跑完按原样恢复——
        // 删掉桌面上真实的图标属于不可接受的副作用。
        var lnkBefore = lnkPaths.ToDictionary(p => p, File.Exists);
        string realDirBefore = Installer.DetectInstallDir();
        string realExeBefore = Path.Combine(realDirBefore, Installer.AppExeName);
        bool hadRealInstall = File.Exists(realExeBefore);

        async Task<string> Js(string js)
        {
            string s = await _web!.CoreWebView2.ExecuteScriptAsync(js);
            return Unquote(s);
        }

        async Task Shot(string name)
        {
            await using var fs = File.Create(Path.Combine(dir, name + ".png"));
            await _web!.CoreWebView2.CapturePreviewAsync(
                CoreWebView2CapturePreviewImageFormat.Png, fs);
        }

        try
        {
            await Task.Delay(1400);

            await Js("""
                window.__probe = () => {
                  const r = (el) => {
                    if (!el) return null;
                    const b = el.getBoundingClientRect();
                    return { x: Math.round(b.left), y: Math.round(b.top),
                             w: Math.round(b.width), h: Math.round(b.height) };
                  };
                  const page = document.querySelector('.page.active');
                  const foot = document.querySelector('.foot');
                  const input = document.getElementById('installDir');
                  return {
                    vw: innerWidth, vh: innerHeight,
                    page: page ? page.id : null,
                    pageScrolls: page ? page.scrollHeight > page.clientHeight + 1 : null,
                    pageOverflowPx: page ? page.scrollHeight - page.clientHeight : null,
                    foot: r(foot),
                    footInView: (() => {
                      const b = foot.getBoundingClientRect();
                      return b.bottom <= innerHeight + 1 && b.top >= 0;
                    })(),
                    nextBtn: (() => {
                      const b = document.getElementById('btnNext');
                      return { disabled: b.disabled, text: b.textContent, ...r(b) };
                    })(),
                    installInputOverflow: input ? input.scrollWidth > input.clientWidth + 1 : null,
                    installVal: input ? input.value : '',
                    dataVal: document.getElementById('dataDir').value,
                    installNoteShown: document.getElementById('installNote').classList.contains('show'),
                    stepsActive: document.querySelector('.step.active')?.textContent.trim() || ''
                  };
                };
                'ok'
                """);

            log.AppendLine("① 选项页: " + await Js("JSON.stringify(window.__probe())"));
            await Shot("1-options");

            // 文档用的截图不应带出本机用户名，先换成演示路径再拍一张
            await Js("""
                document.getElementById('installDir').value = 'D:\\Apps\\LocalTranslator';
                document.getElementById('dataDir').value = 'D:\\Apps\\LocalTranslatorData';
                document.getElementById('installDir').dispatchEvent(new Event('input',{bubbles:true}));
                document.getElementById('dataDir').dispatchEvent(new Event('input',{bubbles:true}));
                'ok'
                """);
            await Task.Delay(1000);
            await Shot("1-options-clean");

            // 第二步也拍一张：文档要能看出"分步"这件事本身。
            // 同样用演示路径，不把本机的临时目录拍进去。
            await Js("""
                document.getElementById('btnNext').click();
                'ok'
                """);
            await Task.Delay(1100);
            await Shot("2-step2-clean");
            await Js("document.getElementById('btnBack').click()");
            await Task.Delay(700);

            // ---- 填一个非法路径，看红框与提示 ----
            await Js("""
                (() => {
                  const i = document.getElementById('installDir');
                  i.value = 'C:\\Program Files\\Bad';
                  i.dispatchEvent(new Event('input', {bubbles:true}));
                  i.dispatchEvent(new Event('blur', {bubbles:true}));
                  return 'ok';
                })()
                """);
            await Task.Delay(900);
            log.AppendLine("② 非法路径: " + await Js("""
                JSON.stringify({
                  noteShown: document.getElementById('installNote').classList.contains('show'),
                  noteText: document.getElementById('installNoteText').textContent,
                  inputBad: document.getElementById('installDir').classList.contains('bad'),
                  nextDisabled: document.getElementById('btnNext').disabled
                })
                """));
            await Shot("2-invalid");

            // ---- 换成一个长路径，量输入框是否溢出 ----
            string longPath = @"D:\一个很长很长的文件夹名称用来测试路径显示\LocalTranslatorProgramFiles";
            await Js($"document.getElementById('installDir').value = {System.Text.Json.JsonSerializer.Serialize(longPath)};"
                + "document.getElementById('installDir').dispatchEvent(new Event('input',{bubbles:true}));"
                + "'ok'");
            await Task.Delay(900);
            log.AppendLine("③ 长路径: " + await Js("""JSON.stringify(window.__probe())"""));

            // ---- 恢复合法值并开始安装 ----
            await Js("""
                (() => {
                  const i = document.getElementById('installDir');
                  i.value = document.getElementById('installDir').dataset.orig || i.value;
                  return 'ok';
                })()
                """);
            await Js("""
                (() => {
                  const i = document.getElementById('installDir');
                  i.dispatchEvent(new Event('input', {bubbles:true}));
                  i.dispatchEvent(new Event('blur', {bubbles:true}));
                  return 'ok';
                })()
                """);
            await Task.Delay(800);

            // 用合法的临时路径走完整流程
            string testApp = Path.Combine(dir, "app");
            string testData = Path.Combine(dir, "data");
            string jsApp = System.Text.Json.JsonSerializer.Serialize(testApp);
            string jsData = System.Text.Json.JsonSerializer.Serialize(testData);

            await Js("""
                document.getElementById('installDir').value = __APP__;
                document.getElementById('dataDir').value = __DATA__;
                document.getElementById('optAutoStart').checked = false;
                document.getElementById('optLaunch').checked = false;
                document.getElementById('installDir').dispatchEvent(new Event('input',{bubbles:true}));
                document.getElementById('dataDir').dispatchEvent(new Event('input',{bubbles:true}));
                'ok'
                """.Replace("__APP__", jsApp).Replace("__DATA__", jsData));
            await Task.Delay(1100);
            log.AppendLine("④ 合法路径后按钮: " + await Js("""
                JSON.stringify({
                  nextDisabled: document.getElementById('btnNext').disabled,
                  installNote: document.getElementById('installNote').classList.contains('show'),
                  dataNote: document.getElementById('dataNote').classList.contains('show')
                })
                """));

            // 分步向导：第一次点"下一步"从安装位置走到数据位置，
            // 第二次才真正开始安装。所以要确认两次，
            // 顺便验证"上一步"能退回去。
            log.AppendLine("⑤ 第一步状态: " + await Js("""
                JSON.stringify({
                  page: document.querySelector('.page.active').id,
                  nextText: document.getElementById('btnNext').textContent,
                  backVisible: document.getElementById('btnBack').classList.contains('show'),
                  steps: document.querySelectorAll('.step').length
                })
                """));
            await Shot("2-step1");

            await Js("document.getElementById('btnNext').click()");
            await Task.Delay(900);

            log.AppendLine("⑥ 第二步状态: " + await Js("""
                JSON.stringify({
                  page: document.querySelector('.page.active').id,
                  nextText: document.getElementById('btnNext').textContent,
                  backVisible: document.getElementById('btnBack').classList.contains('show'),
                  activeStep: document.querySelector('.step.active').textContent.trim(),
                  pageOverflow: (() => {
                    const p = document.querySelector('.page.active');
                    return p.scrollHeight - p.clientHeight;
                  })()
                })
                """));
            await Shot("2-step2");

            // 上一步应该退回第一步
            await Js("document.getElementById('btnBack').click()");
            await Task.Delay(600);
            log.AppendLine("⑦ 点上一步后: " + await Js("""
                JSON.stringify({
                  page: document.querySelector('.page.active').id,
                  backVisible: document.getElementById('btnBack').classList.contains('show')
                })
                """));

            // 再往前走回第二步，然后开始安装
            await Js("document.getElementById('btnNext').click()");
            await Task.Delay(900);
            await Js("document.getElementById('btnNext').click()");
            await Task.Delay(600);
            log.AppendLine("⑧ 安装中: " + await Js("JSON.stringify(window.__probe())"));
            await Shot("3-progress");

            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(400);
                string page = await Js("document.querySelector('.page.active').id");
                if (page == "pageDone") break;
            }

            log.AppendLine("⑨ 完成页: " + await Js("""JSON.stringify(window.__probe())"""));
            log.AppendLine("   完成信息: " + await Js("""
                JSON.stringify({
                  title: document.getElementById('doneTitle').textContent,
                  sumInstall: document.getElementById('sumInstall').textContent,
                  sumData: document.getElementById('sumData').textContent,
                  failShown: document.getElementById('failNote').style.display !== 'none',
                  nextText: document.getElementById('btnNext').textContent
                })
                """));
            await Shot("4-done");

            log.AppendLine("DONE");
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }

        // 收尾：删掉自检装的那一份，并还原用户原来的指针与快捷方式
        try
        {
            string testApp = Path.Combine(dir, "app");
            string testData = Path.Combine(dir, "data");

            foreach (string f in lnkPaths)
                if (File.Exists(f)) File.Delete(f);

            // 原来有真实安装就按原样把快捷方式放回去
            if (hadRealInstall) Installer.RepairShortcuts(realExeBefore);

            if (Directory.Exists(testApp)) Directory.Delete(testApp, recursive: true);
            if (Directory.Exists(testData)) Directory.Delete(testData, recursive: true);

            if (anchorBackup is not null)
                File.WriteAllText(anchor, anchorBackup, new System.Text.UTF8Encoding(false));
            else if (File.Exists(anchor))
                File.Delete(anchor);

            // 断言：跑完之后用户环境应该和跑之前一模一样。
            // 这条检查比"看起来还原了"可靠——它可以真的失败。
            var stillThere = lnkPaths.Where(f => lnkBefore[f] && File.Exists(f)).Count();
            int shouldBe = lnkBefore.Count(kv => kv.Value);
            bool envOk = stillThere == shouldBe;

            log.AppendLine("已还原：" + (anchorBackup is null ? "指针文件（原本不存在）" : "指针文件")
                + (hadRealInstall ? "、快捷方式" : "、快捷方式（原本未安装，未恢复）"));
            log.AppendLine(envOk
                ? $"环境检查: 通过（原有 {shouldBe} 个快捷方式都在）"
                : $"环境检查: 失败——原有 {shouldBe} 个快捷方式，只剩 {stillThere} 个");
        }
        catch (Exception ex)
        {
            log.AppendLine("还原时出错: " + ex.Message);
        }

        // 日志必须等收尾跑完再写：否则"已还原""环境检查"这些收尾结论
        // 只会出现在变量里，文件里看不到——而这些恰恰是要确认的部分。
        File.WriteAllText(Path.Combine(dir, "installtest.log"), log.ToString(),
            new System.Text.UTF8Encoding(false));

        Close();
    }

    private static string Unquote(string s)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<string>(s) ?? s; }
        catch { return s; }
    }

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
                    Post(new
                    {
                        type = "init",
                        appName = Installer.AppName,
                        installDir = Installer.DefaultInstallDir,
                        dataDir = ConfigStore.DefaultDataDir,
                        exePath = Installer.SourceExe,
                        version = Application.ProductVersion.Split('+')[0],
                        alreadyInstalled = Directory.Exists(Installer.DetectInstallDir()) &&
                                          File.Exists(Path.Combine(
                                              Installer.DetectInstallDir(), "LocalTranslator.exe")),
                    });
                    break;

                case "drag":
                    Native.ReleaseCapture();
                    Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, Native.HTCAPTION, IntPtr.Zero);
                    break;

                case "browse":
                    {
                        string which = root.TryGetProperty("target", out var tEl)
                            ? (tEl.GetString() ?? "") : "";
                        Post(new { type = "picked", target = which, path = BrowseForFolder(which) });
                        break;
                    }

                case "validate":
                    {
                        string which = root.TryGetProperty("target", out var vw)
                            ? (vw.GetString() ?? "") : "";
                        string path = root.TryGetProperty("path", out var pEl)
                            ? (pEl.GetString() ?? "") : "";

                        string? err = which == "install"
                            ? Installer.ValidateInstallDir(path)
                            : Installer.ValidateDataDir(path);

                        Post(new { type = "validated", target = which, ok = err is null, message = err ?? "" });
                        break;
                    }

                case "install":
                    _ = RunInstallAsync(root);
                    break;

                case "close":
                    if (_installing && !_done) return;   // 安装中不许关
                    Close();
                    break;
            }
        }
    }

    /// <summary>
    /// 选择文件夹。弹出前把自己藏起来，否则置顶/焦点原因会让对话框
    /// 跑到窗口后面去——用户点了"浏览"却什么都没发生，最容易让人放弃。
    /// </summary>
    private string BrowseForFolder(string which)
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = which == "install" ? "选择安装位置" : "选择数据存储位置",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = which == "install"
                ? Installer.DefaultInstallDir
                : ConfigStore.DefaultDataDir,
        };

        bool wasTopMost = TopMost;
        if (wasTopMost) Native.SetTopMost(Handle, false);
        Hide();
        try
        {
            return dlg.ShowDialog() == DialogResult.OK ? dlg.SelectedPath : "";
        }
        finally
        {
            Show();
            Activate();
            if (wasTopMost) Native.SetTopMost(Handle, true);
        }
    }

    private async Task RunInstallAsync(JsonElement root)
    {
        if (_installing) return;

        var opt = new InstallOptions
        {
            InstallDir = Str(root, "installDir"),
            DataDir = Str(root, "dataDir"),
            DesktopShortcut = Bool(root, "desktop", true),
            StartMenuShortcut = Bool(root, "startMenu", true),
            AutoStart = Bool(root, "autoStart", true),
            LaunchAfter = Bool(root, "launch", true),
        };

        _installing = true;

        try
        {
            // 安装要杀进程、写注册表、复制文件，放后台线程跑，
            // 免得界面卡住——卡住的安装向导最让人怀疑是不是死机了
            var result = await Task.Run(() => Installer.Install(opt, step =>
                Post(new { type = "progress", step })));

            _done = result.Ok;

            // 只在成功时记下待启动路径。失败时不该去开一个可能装坏的程序。
            // 自检模式（--install-capture）也不启动：那是测试，
            // 不该在用户机器上真的弹出一个窗口。
            if (result.Ok && result.LaunchTarget.Length > 0 && _captureDir is null)
                _launchAfterClose = result.LaunchTarget;

            Post(new
            {
                type = "done",
                ok = result.Ok,
                error = result.Error,
                steps = result.Steps.ToArray(),
                installDir = result.InstallDir.Length > 0 ? result.InstallDir : opt.InstallDir,
                dataDir = result.DataDir.Length > 0 ? result.DataDir : opt.DataDir,
                willLaunch = _launchAfterClose.Length > 0,
            });
        }
        catch (Exception ex)
        {
            Post(new { type = "done", ok = false, error = ex.Message, steps = Array.Empty<string>() });
        }
        finally
        {
            _installing = false;
        }
    }

    private static string Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? "") : "";

    private static bool Bool(JsonElement o, string name, bool fallback) =>
        o.TryGetProperty(name, out var el) &&
        (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            ? el.GetBoolean() : fallback;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);

        // 向导已经消失，这时候再把主窗口叫出来。
        // 放在 Closed 而不是 Closing：Closing 里窗口还在屏幕上，
        // 启动的程序会被挡在后面，用户以为没启动成功。
        if (_launchAfterClose.Length == 0) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _launchAfterClose,
                UseShellExecute = true,
            });
        }
        catch
        {
            // 启动失败不该拦着用户关窗口，托盘里也没有东西可清理
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 安装进行中不允许关闭：文件复制到一半退出会留下半套安装
        if (_installing && !_done)
        {
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && !_installing)
        {
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
