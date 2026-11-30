using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace LocalTranslator;

/// <summary>
/// MainForm 的消息处理：界面发来什么，就在这儿做什么。
///
/// 这一组方法原本和窗口代码混在一起。它们的共同点是**由界面触发**——
/// 每个 case 对应 index.html 里的一次 send({type: "..."})，
/// 和窗口的构造、托盘、热键、拖动缩放没有直接关系。
///
/// 拆开之后 MainForm.cs 只剩"窗口怎么活着"，这里只剩"消息怎么处理"，
/// 改动界面交互时不必在三千行里翻找。同样用 partial，访问权限不变。
/// </summary>
public sealed partial class MainForm
{
    private async Task HandleSaveConfigAsync(JsonElement cfgEl)
    {
        // API Key：只有显式传入非空值才覆盖，避免被掩码回传覆盖
        string? newKey = null;
        if (cfgEl.TryGetProperty("apiKey", out var keyEl) &&
            keyEl.ValueKind == JsonValueKind.String)
        {
            string k = (keyEl.GetString() ?? "").Trim();
            if (k.Length > 0) newKey = k;
        }

        bool changingKey = newKey is not null &&
                           !string.Equals(newKey, _cfg.ApiKey, StringComparison.Ordinal);

        // 换了新 Key 就必须先验证：只认格式不够，得真的有服务商接受它。
        // 存下一个谁都不认的 Key，之后每次翻译都只能给出含糊的报错，
        // 用户还得回来重填一遍——不如就在这里拦住并说清楚原因。
        if (changingKey)
        {
            KeyDiscovery.Outcome outcome;

            if (_verifiedOutcome is not null &&
                string.Equals(_verifiedKey, newKey, StringComparison.Ordinal))
            {
                outcome = _verifiedOutcome;
            }
            else
            {
                Post(new { type = "save-busy", message = "正在识别这个 Key 属于哪家服务商…" });
                try
                {
                    outcome = await KeyDiscovery.RunAsync(newKey, _cfg.ApiUrl, _cfg.Model);
                }
                catch (Exception ex)
                {
                    Post(new
                    {
                        type = "save-result",
                        ok = false,
                        message = "验证时出错：" + ex.Message,
                        detail = "请检查网络后重试。",
                    });
                    return;
                }
            }

            if (outcome.State == KeyDiscovery.DiscoverState.Fail)
            {
                // 不保存、不关面板：用户还在输入框里，可以立刻改
                Post(new
                {
                    type = "save-result",
                    ok = false,
                    message = outcome.Message,
                    detail = outcome.Detail,
                    log = outcome.Log,
                });
                return;
            }

            _cfg.ApiKey = newKey;
            _cfg.ApiUrl = outcome.ApiUrl;
            _cfg.Model = outcome.Model;
            _cfg.ProviderId = outcome.ProviderId;
            _verifiedKey = newKey;
            _verifiedOutcome = outcome;
        }

        if (cfgEl.TryGetProperty("clearApiKey", out var clearEl) &&
            clearEl.ValueKind == JsonValueKind.True)
        {
            _cfg.EncryptedApiKey = "";
            _cfg.ApiUrl = "";
            _cfg.Model = "";
            _cfg.ProviderId = "";
            _verifiedKey = null;
            _verifiedOutcome = null;
        }

        if (cfgEl.TryGetProperty("hotkey", out var hkEl) && hkEl.ValueKind == JsonValueKind.String)
        {
            string hk = (hkEl.GetString() ?? "").Trim();
            if (hk.Length > 0) _cfg.Hotkey = hk;
        }
        if (cfgEl.TryGetProperty("alwaysOnTop", out var topEl) &&
            (topEl.ValueKind == JsonValueKind.True || topEl.ValueKind == JsonValueKind.False))
        {
            _cfg.AlwaysOnTop = topEl.GetBoolean();
            TopMost = _cfg.AlwaysOnTop;
            ApplyTopMost();
        }
        if (cfgEl.TryGetProperty("hideOnBlur", out var blurEl) &&
            (blurEl.ValueKind == JsonValueKind.True || blurEl.ValueKind == JsonValueKind.False))
        {
            _cfg.HideOnBlur = blurEl.GetBoolean();
        }
        if (cfgEl.TryGetProperty("autoStart", out var asEl) &&
            (asEl.ValueKind == JsonValueKind.True || asEl.ValueKind == JsonValueKind.False))
        {
            _cfg.AutoStart = asEl.GetBoolean();
            ConfigStore.SetAutoStart(_cfg.AutoStart);
        }

        // ---- 语言选择 ----
        if (cfgEl.TryGetProperty("srcLang", out var slEl) && slEl.ValueKind == JsonValueKind.String)
            _cfg.SrcLang = slEl.GetString() ?? "auto";
        if (cfgEl.TryGetProperty("tgtLang", out var tlEl) && tlEl.ValueKind == JsonValueKind.String)
        {
            string t = tlEl.GetString() ?? "";
            if (t.Length > 0) _cfg.TgtLang = t;
        }

        // ---- 翻译历史开关 ----
        if (cfgEl.TryGetProperty("saveHistory", out var histEl) &&
            (histEl.ValueKind == JsonValueKind.True || histEl.ValueKind == JsonValueKind.False))
        {
            bool on = histEl.GetBoolean();

            // 关掉时顺手把已有记录清掉：用户关这个开关，多半就是不想留下痕迹，
            // 只停止写入而把旧的留在硬盘上，和"关掉"的预期不符。
            if (_cfg.SaveHistory && !on) HistoryStore.Clear();

            _cfg.SaveHistory = on;
        }

        ConfigStore.Save(_cfg);
        RegisterHotkey();
        Post(new { type = "config", config = ConfigForJs() });

        Post(new
        {
            type = "save-result",
            ok = true,
            message = Provider.ById(_cfg.ProviderId) is { } p
                ? $"已保存 · {p.Name} · {_cfg.Model}"
                : "已保存",
            // Key 有效但没额度：保存成功但翻译会失败，必须说清楚
            warning = _verifiedOutcome?.State == KeyDiscovery.DiscoverState.Quota
                ? _verifiedOutcome.Message
                : null,
        });
    }

    // ---------------------------------------------------------------- 翻译

    private async Task HandleTranslateAsync(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        string text = root.TryGetProperty("text", out var tEl) ? (tEl.GetString() ?? "") : "";
        string target = root.TryGetProperty("target", out var tgEl) ? (tgEl.GetString() ?? "English") : "English";

        // 源语言为空表示自动检测
        string? source = null;
        if (root.TryGetProperty("source", out var srcEl))
        {
            string s = srcEl.GetString() ?? "";
            if (!string.IsNullOrWhiteSpace(s) &&
                !s.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                source = s;
            }
        }

        if (string.IsNullOrWhiteSpace(text)) return;

        if (!_cfg.HasApiKey)
        {
            Post(new { type = "error", id, message = "还没有设置 API Key，请点击右上角齿轮填写" });
            return;
        }

        // 语言代码（zh / en / ja…）只用于历史记录的显示，
        // 提示词仍然用英文全名——模型对全名的理解更稳。
        string srcCode = Pick(root, "srcCode", "auto");
        string tgtCode = Pick(root, "tgtCode", "en");

        try
        {
            string result = await Translator.TranslateAsync(text, source, target, _cfg);

            if (_cfg.SaveHistory)
            {
                HistoryStore.Add(new HistoryItem
                {
                    Id = $"{DateTimeOffset.Now.ToUnixTimeMilliseconds()}-" +
                         Guid.NewGuid().ToString("N")[..8],
                    Time = DateTimeOffset.Now,
                    SourceLang = srcCode,
                    TargetLang = tgtCode,
                    SourceText = HistoryStore.Clip(text),
                    ResultText = HistoryStore.Clip(result),
                });
            }

            Post(new { type = "result", id, text = result });
        }
        catch (TaskCanceledException)
        {
            Post(new { type = "error", id, message = "请求超时，请检查网络后重试" });
        }
        catch (Exception ex)
        {
            Post(new { type = "error", id, message = ex.Message });
        }
    }

    // ---------------------------------------------------------------- 翻译历史

    /// <summary>把历史列表整份发给界面。条数被钉死在 200，一次全传没有压力。</summary>
    private void PostHistory(string? id = null) => Post(new
    {
        type = "history",
        id,
        items = HistoryStore.Load().Select(x => new
        {
            id = x.Id,
            time = x.Time.ToString("o"),
            src = x.SourceLang,
            tgt = x.TargetLang,
            text = x.SourceText,
            result = x.ResultText,
        }).ToArray(),
    });

    private void HandleHistory(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        string op = Pick(root, "op", "list");

        switch (op)
        {
            case "delete":
                HistoryStore.Delete(Pick(root, "itemId", ""));
                break;
            case "clear":
                HistoryStore.Clear();
                break;
        }

        PostHistory(id);
    }

    // ---------------------------------------------------------------- 存储位置

    /// <summary>
    /// 改数据目录。用系统的文件夹选择框，而不是让用户手打路径——
    /// 手打路径的引号、反斜杠、中文空格问题占这类 bug 的大半。
    /// </summary>
    private async Task HandleChangeDataDirAsync(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;

        string? picked;
        using (var dlg = new FolderBrowserDialog
        {
            Description = "选择存放配置与翻译记录的文件夹",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(ConfigStore.DataDir)
                ? ConfigStore.DataDir
                : ConfigStore.DefaultDataDir,
        })
        {
            // 先把自己藏起来，否则对话框可能被主窗口盖在下面（置顶窗口尤其明显）
            var wasTopMost = TopMost;
            if (wasTopMost) Native.SetTopMost(Handle, false);
            Hide();
            try
            {
                picked = dlg.ShowDialog() == DialogResult.OK ? dlg.SelectedPath : null;
            }
            finally
            {
                ShowWindowAndFocus();
                if (wasTopMost) Native.SetTopMost(Handle, true);
            }
        }

        if (picked is null)
        {
            Post(new { type = "datadir-result", id, ok = false, canceled = true });
            return;
        }

        bool ok = ConfigStore.TrySetDataDir(picked, out string error);

        if (!ok)
        {
            Post(new { type = "datadir-result", id, ok = false, message = error });
            return;
        }

        // 配置已经跟着搬过去了，重新读一遍，避免内存里还是旧目录的内容
        var reloaded = ConfigStore.Load();

        // 关键：Key 是用 DPAPI 按当前用户加密的，搬目录不影响解密，
        // 但 EncryptedApiKey 是字符串，直接沿用即可。
        _cfg.EncryptedApiKey = reloaded.EncryptedApiKey;
        _cfg.SaveHistory = reloaded.SaveHistory;

        ConfigStore.Save(_cfg);

        Post(new { type = "datadir-result", id, ok = true, path = ConfigStore.DataDir });
        Post(new { type = "config", config = ConfigForJs() });
        PostHistory();
    }

    /// <summary>
    /// 在桌面重建快捷方式。
    ///
    /// 安装时已经建过一次，这个入口只为"误删了图标"准备——
    /// 为了一个图标去重装整程序，说不过去。
    ///
    /// 指向的是当前正在运行的 exe，不是"假定装在默认目录"：
    /// 用户可能装到了 D 盘，也可能就是从别处跑的。
    /// </summary>
    private void HandleCreateShortcut()
    {
        try
        {
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            string dir = Path.GetDirectoryName(exe) ?? "";

            if (!File.Exists(exe))
            {
                Post(new { type = "shortcutResult", ok = false, message = "找不到程序文件：" + exe });
                return;
            }

            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string lnk = Path.Combine(desktop, Installer.AppName + ".lnk");

            bool created = Installer.CreateShortcut(lnk, exe, dir);

            Post(new
            {
                type = "shortcutResult",
                ok = created,
                message = created
                    ? "已在桌面创建「" + Installer.AppName + "」"
                    : "创建失败，可能被安全软件拦住了",
            });
        }
        catch (Exception ex)
        {
            Post(new { type = "shortcutResult", ok = false, message = "创建失败：" + ex.Message });
        }
    }

    private void HandleResetDataDir(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;

        if (ConfigStore.IsDefaultDataDir)
        {
            Post(new { type = "datadir-result", id, ok = false, message = "已经在使用默认位置" });
            return;
        }

        bool ok = ConfigStore.TryResetDataDir(out string error);
        if (!ok)
        {
            Post(new { type = "datadir-result", id, ok = false, message = error });
            return;
        }

        var reloaded = ConfigStore.Load();
        _cfg.EncryptedApiKey = reloaded.EncryptedApiKey;
        _cfg.SaveHistory = reloaded.SaveHistory;
        ConfigStore.Save(_cfg);

        Post(new { type = "datadir-result", id, ok = true, path = ConfigStore.DataDir });
        Post(new { type = "config", config = ConfigForJs() });
        PostHistory();
    }

    // ------------------------------------------------------- 只凭 Key 识别服务商

    /// <summary>最近一次识别成功的 Key 与结论，用于避免对同一个 Key 反复探测。</summary>
    private string? _verifiedKey;
    private KeyDiscovery.Outcome? _verifiedOutcome;
    private bool _detecting;

    /// <summary>
    /// 用户只填一个 API Key，其余全部由探测决定：挨家读 /models，
    /// 再用一次真实对话确认模型可用，最后把接口地址和模型定下来。
    ///
    /// 之所以要"真发对话"：只凭 /models 返回 200 不能说明能用——列表里常混着
    /// 不能对话的模型，或者 Key 有读权限但没有调用额度。
    /// </summary>
    private async Task HandleDetectKeyAsync(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;

        string typed = Pick(root, "apiKey", "");
        string key = string.IsNullOrWhiteSpace(typed) ? _cfg.ApiKey : typed;

        if (string.IsNullOrWhiteSpace(key))
        {
            Post(new
            {
                type = "detect-result", id, state = "fail", ok = false,
                message = "请先粘贴 API Key",
                detail = "接口地址和模型都不用填，粘贴 Key 后会自动识别。",
                log = Array.Empty<string>(),
            });
            return;
        }

        // 同一个 Key 刚验过就直接复用结论，省掉一次网络往返
        if (_verifiedOutcome is not null &&
            string.Equals(_verifiedKey, key, StringComparison.Ordinal))
        {
            PostDetectResult(id, _verifiedOutcome, cached: true);
            return;
        }

        if (_detecting) return;
        _detecting = true;
        try
        {
            var outcome = await KeyDiscovery.RunAsync(key, _cfg.ApiUrl, _cfg.Model);

            if (outcome.State != KeyDiscovery.DiscoverState.Fail)
            {
                _verifiedKey = key;
                _verifiedOutcome = outcome;
            }

            PostDetectResult(id, outcome, cached: false);
        }
        catch (Exception ex)
        {
            Post(new
            {
                type = "detect-result", id, state = "fail", ok = false,
                message = "检测时出错：" + ex.Message,
                detail = "请稍后重试；若一直失败，请检查网络是否正常。",
                log = Array.Empty<string>(),
            });
        }
        finally
        {
            _detecting = false;
        }
    }

    /// <summary>
    /// 老版本配置里没有 providerId 记录：地址和模型可能是用户手填的，
    /// 也可能因为"只换了 Key 没换地址"而张冠李戴。启动后在后台重新核对一次，
    /// 成功就静默修正（用户下次翻译直接可用），失败就保持原样、不打扰。
    /// </summary>
    private async Task HealProviderAsync()
    {
        if (!_cfg.HasApiKey) return;
        if (!string.IsNullOrWhiteSpace(_cfg.ProviderId)) return;
        if (_detecting) return;

        _detecting = true;
        try
        {
            var outcome = await KeyDiscovery.RunAsync(_cfg.ApiKey, _cfg.ApiUrl, _cfg.Model);
            if (outcome.State == KeyDiscovery.DiscoverState.Fail) return;

            _cfg.ApiUrl = outcome.ApiUrl;
            _cfg.Model = outcome.Model;
            _cfg.ProviderId = outcome.ProviderId;
            _verifiedKey = _cfg.ApiKey.Trim();
            _verifiedOutcome = outcome;

            ConfigStore.Save(_cfg);
            Post(new { type = "config", config = ConfigForJs() });
        }
        catch
        {
            // 自愈失败无所谓：用户点测试或重新填 Key 时还会再走一遍
        }
        finally
        {
            _detecting = false;
        }
    }

    private void PostDetectResult(string? id, KeyDiscovery.Outcome o, bool cached)    {
        Post(new
        {
            type = "detect-result",
            id,
            state = o.State.ToString().ToLowerInvariant(),
            ok = o.State != KeyDiscovery.DiscoverState.Fail,
            provider = o.ProviderName,
            model = o.Model,
            url = o.ApiUrl,
            message = o.Message,
            detail = o.Detail,
            cached,
            log = o.Log,
        });
    }

    private static string Pick(JsonElement root, string name, string fallback)
    {
        if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String)
            return fallback;
        string v = (el.GetString() ?? "").Trim();
        return v.Length > 0 ? v : fallback;
    }

    /// <summary>
    /// 「测试」：把当前 Key 重新识别一遍，再真翻一句，确认整条链路通。
    /// 只报告结果，不改配置——用户在面板里改的东西，点「保存」才生效。
    /// </summary>
    private async Task HandleTestAsync(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;

        string typed = Pick(root, "apiKey", "");
        string key = string.IsNullOrWhiteSpace(typed) ? _cfg.ApiKey : typed;

        try
        {
            var outcome = await KeyDiscovery.RunAsync(key, _cfg.ApiUrl, _cfg.Model);

            if (outcome.State == KeyDiscovery.DiscoverState.Fail)
            {
                Post(new
                {
                    type = "test-result", id, ok = false,
                    message = outcome.Message + "。" + outcome.Detail,
                });
                return;
            }

            if (outcome.State == KeyDiscovery.DiscoverState.Quota)
            {
                Post(new
                {
                    type = "test-result", id, ok = false,
                    message = outcome.Message + "。" + outcome.Detail,
                });
                return;
            }

            // 识别出的组合只用于这次的示例翻译，不写回配置
            var probe = new AppConfig
            {
                ApiUrl = outcome.ApiUrl,
                Model = outcome.Model,
                ProviderId = outcome.ProviderId,
            };
            probe.ApiKey = key;

            string sample = await Translator.TranslateAsync("hello", "English", "Chinese", probe);

            _verifiedKey = key;
            _verifiedOutcome = outcome;

            Post(new
            {
                type = "test-result", id, ok = true,
                message = $"{outcome.ProviderName} · {outcome.Model} 可用，翻译示例：{sample}",
            });
        }
        catch (TaskCanceledException)
        {
            Post(new { type = "test-result", id, ok = false, message = "请求超时，请检查网络后重试" });
        }
        catch (Exception ex)
        {
            Post(new { type = "test-result", id, ok = false, message = ex.Message });
        }
    }

    // ---------------------------------------------------------------- 热键

    /// <param name="notify">
    /// 是否用托盘气泡告知结果。仅启动时开启——保存配置时前端自己会提示，
    /// 再弹气泡是多余的打扰。
    /// </param>
    private void RegisterHotkey(bool notify = false)
    {
        if (_hotkeyOk)
        {
            Native.UnregisterHotKey(Handle, HotkeyId);
            _hotkeyOk = false;
        }

        _hotkeyReason = "";
        // 每次重新注册都先清掉"曾被替换"的标记：
        // 否则用户手动改好并保存后，设置里还会一直显示旧警告
        _hotkeyReplacedFrom = "";

        var (mods, vk) = ParseHotkey(_cfg.Hotkey);
        if (vk == 0 || mods == 0)
        {
            _hotkeyReason = "组合键格式无效";
            UpdateTrayText();
            return;
        }

        _hotkeyOk = Native.RegisterHotKey(Handle, HotkeyId, mods | Native.MOD_NOREPEAT, vk);
        if (_hotkeyOk)
        {
            UpdateTrayText();
            return;
        }

        int err = Marshal.GetLastWin32Error();
        string failReason = err == ErrorHotkeyAlreadyRegistered
            ? "这个组合已被其他程序占用"
            : $"系统拒绝注册（错误码 {err}）";

        _hotkeyReason = failReason;
        string wanted = _cfg.Hotkey;

        // 兜底：退回 Ctrl+Alt+T，并明确告知用户热键被换了
        if (_cfg.Hotkey != "Ctrl+Alt+T")
        {
            var (m2, v2) = ParseHotkey("Ctrl+Alt+T");
            if (Native.RegisterHotKey(Handle, HotkeyId, m2 | Native.MOD_NOREPEAT, v2))
            {
                _hotkeyOk = true;
                _cfg.Hotkey = "Ctrl+Alt+T";
                ConfigStore.Save(_cfg);

                // 注册已经成功，不再是"失败"状态；改为"已自动替换"
                _hotkeyReason = "";
                _hotkeyReplacedFrom = wanted;
            }
        }

        UpdateTrayText();
        if (notify) NotifyHotkeyIssue();
    }

    /// <summary>托盘悬浮提示要跟着当前热键走，否则用户看到的是过期信息。</summary>
    private void UpdateTrayText()
    {
        if (_tray is null) return;

        string text = _hotkeyOk
            ? $"多语言翻译 · {_cfg.Hotkey} 唤出"
            : "多语言翻译 · 快捷键不可用，请点托盘右键→设置";

        // NotifyIcon.Text 上限 63 字符，超了会抛异常
        if (text.Length > 63) text = text[..63];
        _tray.Text = text;
    }

    /// <summary>热键出问题时用托盘气泡提醒——窗口通常是隐藏的，气泡才看得到。</summary>
    private void NotifyHotkeyIssue()
    {
        if (_tray is null || !_tray.Visible) return;

        string? title = null;
        string body = "";
        ToolTipIcon icon = ToolTipIcon.Info;

        if (_hotkeyReplacedFrom.Length > 0)
        {
            title = "快捷键已自动更换";
            body = $"{_hotkeyReplacedFrom} 被其他程序占用，已改用 {_cfg.Hotkey}。" +
                   "可在设置里重新指定。";
            icon = ToolTipIcon.Warning;
        }
        else if (!_hotkeyOk && _hotkeyReason.Length > 0)
        {
            title = "快捷键注册失败";
            body = $"{_cfg.Hotkey} {_hotkeyReason}。点击托盘图标 → 设置 可换一个。";
            icon = ToolTipIcon.Warning;
        }

        if (title is null)
        {
            // 热键正常，但如果是第一次运行，得告诉用户怎么唤出窗口
            if (IsFirstRun())
            {
                title = "多语言翻译已就绪";
                body = $"按 {_cfg.Hotkey} 随时唤出窗口。窗口隐藏后，" +
                       "也可以点托盘图标打开。";
            }
            else
            {
                return;
            }
        }

        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = body;
        _tray.BalloonTipIcon = icon;
        _tray.ShowBalloonTip(8000);
    }

    /// <summary>首次运行判定：配置文件是我们刚创建的，或里面还没有 Key。</summary>
    private bool IsFirstRun() => !_cfg.HasApiKey;

    /// <summary>
    /// 试注册一个组合键，判断是否可用；不可用时附带一条推荐组合。
    /// 只做探测：成功就立刻注销，不会影响正在生效的热键。
    /// </summary>
    private void HandleTestHotkey(JsonElement root)
    {
        string combo = root.TryGetProperty("combo", out var cEl)
            ? (cEl.GetString() ?? "")
            : "";

        var (ok, reason) = ProbeHotkey(combo);
        var suggestions = ok ? new List<string>() : FindFreeHotkeys(combo, 3);

        Post(new
        {
            type = "hotkey-test",
            combo,
            available = ok,
            reason,
            suggestion = suggestions.Count > 0 ? suggestions[0] : null,
            suggestions,
        });
    }
}
