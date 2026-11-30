using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace LocalTranslator;

/// <summary>安装选项。全部由安装界面填写。</summary>
internal sealed class InstallOptions
{
    public string InstallDir = "";
    public string DataDir = "";
    public bool DesktopShortcut = true;
    public bool StartMenuShortcut = true;
    public bool AutoStart = true;
    public bool LaunchAfter = true;
}

/// <summary>安装结果，逐步记录做了什么，供界面展示。</summary>
internal sealed class InstallResult
{
    public bool Ok;
    public string Error = "";

    /// <summary>归一化之后的实际路径，供界面显示（用户输入可能带正斜杠）。</summary>
    public string InstallDir = "";
    public string DataDir = "";

    /// <summary>
    /// 装完后要启动的程序，空表示不启动。
    ///
    /// 不在这里直接 Process.Start，是因为启动时机不该由安装逻辑决定：
    /// 向导还开着就把主窗口弹出来，两个窗口会叠在一起，
    /// 用户会以为安装还没结束。交给调用方在窗口关闭后再启动。
    /// </summary>
    public string LaunchTarget = "";

    public readonly List<string> Steps = new();

    public void Step(string text) => Steps.Add(text);
}

/// <summary>
/// 安装流程。界面（InstallForm）与脚本都走这里，避免两套逻辑各写一遍。
///
/// 全程不需要管理员权限：装到用户目录、快捷方式写用户桌面、
/// 自启项写 HKCU。唯一会被拒绝的是 Program Files 这类需要提权的地方，
/// 那种情况在 ValidateInstallDir 里就提前挡掉了。
/// </summary>
internal static class Installer
{
    internal const string AppName = "多语言翻译";
    internal const string RunValueName = "LocalTranslator";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>
    /// 系统「设置 → 应用」里那一项的注册表键。
    ///
    /// 写 HKCU 而不是 HKLM：装到用户目录不需要提权，写 HKLM 反而会失败。
    /// HKCU 下的项同样会出现在"应用和功能"列表里，且只对当前用户可见——
    /// 这和"装到 %LOCALAPPDATA%"的范围是一致的。
    /// </summary>
    private const string UninstallKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LocalTranslator";

    /// <summary>开始菜单里那个卸载快捷方式的名字。</summary>
    internal const string UninstallLinkName = "卸载 " + AppName;

    /// <summary>程序本体在安装目录里的文件名。</summary>
    internal const string AppExeName = "LocalTranslator.exe";

    /// <summary>
    /// 卸载程序的文件名。安装时由安装器把自己复制一份改名放进来——
    /// 三个 exe 是同一份二进制，靠文件名切换模式（见 Program.DetectMode）。
    /// </summary>
    internal const string UninstallExeName = "Uninstall LocalTranslator.exe";

    public static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "LocalTranslator");

    /// <summary>当前正在运行的 exe，即分发包里的那份。</summary>
    public static string SourceExe =>
        Environment.ProcessPath ?? Application.ExecutablePath;

    // ------------------------------------------------------------ 校验

    /// <summary>
    /// 安装目录检查。返回 null 表示可用。
    ///
    /// 系统目录和 Program Files 一律拒绝：前者写坏了要出事，
    /// 后者没有管理员权限根本写不进去——与其让 Copy 抛一个
    /// 看不懂的"拒绝访问"，不如在这里说清楚。
    /// </summary>
    public static string? ValidateInstallDir(string dir)
    {
        dir = Normalize(dir);
        if (dir.Length == 0) return "请填写安装位置";

        if (!Path.IsPathFullyQualified(dir))
            return "请填写完整路径，例如 D:\\Apps\\LocalTranslator";

        if (IsUnder(dir, Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
            return "不能装到 Windows 目录";

        foreach (var pf in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                 })
        {
            if (!string.IsNullOrEmpty(pf) && IsUnder(dir, pf))
                return "不能装到 " + pf + "（需要管理员权限）。" +
                       "建议装到 D:\\Apps\\LocalTranslator 或用户目录下";
        }

        // 盘符根目录：把 exe 直接扔在 D:\ 下不合适，而且容易和别的程序混在一起
        if (string.Equals(Path.GetFullPath(dir).TrimEnd('\\'),
                Path.GetPathRoot(Path.GetFullPath(dir))!.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
            return "请选择一个文件夹，不要直接用磁盘根目录";

        return null;
    }

    /// <summary>数据目录检查。不存在就建，顺便验证可写。</summary>
    public static string? ValidateDataDir(string dir)
    {
        dir = Normalize(dir);
        if (dir.Length == 0) return "请填写数据存储位置";

        if (!Path.IsPathFullyQualified(dir))
            return "请填写完整路径，例如 D:\\MyData\\LocalTranslator";

        // 各数据文件直接落在所选目录里，所以必须是专属目录而不是根目录，
        // 否则 config.json 会散落在 D:\ 下面
        if (string.Equals(Path.GetFullPath(dir).TrimEnd('\\'),
                Path.GetPathRoot(Path.GetFullPath(dir))!.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
            return "请选择一个文件夹，不要直接用磁盘根目录";

        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            return "这个目录无法创建：" + ex.Message;
        }

        if (!ConfigStore.TryProbeWritable(dir, out string err)) return err;

        // 目标里已有一个别人的 config.json 时拒绝，别覆盖用户的文件
        string cfg = Path.Combine(dir, "config.json");
        if (File.Exists(cfg) && !LooksLikeOurConfig(cfg))
            return "这个目录里有另一个程序（或别的文件）的 config.json，" +
                   "请换一个空目录，避免覆盖";

        return null;
    }

    private static bool LooksLikeOurConfig(string path)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(path, Encoding.UTF8));
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
                return false;
            return doc.RootElement.TryGetProperty("hotkey", out _) &&
                   doc.RootElement.TryGetProperty("tgtLang", out _);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>去掉引号、尾部斜杠，展开环境变量（用户可能粘进 %USERPROFILE%\...）。</summary>
    internal static string Normalize(string? p)
    {
        if (string.IsNullOrWhiteSpace(p)) return "";
        string s = p.Trim().Trim('"');
        try { s = Environment.ExpandEnvironmentVariables(s); } catch { }

        // 盘符根（D:\）去掉斜杠会变成 "D:"，那是个"当前盘目录"而不是根目录，
        // 会让后面的 IsPathFullyQualified 判定出错。根目录保留斜杠。
        string trimmed = s.TrimEnd('\\', '/');
        if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";

        return trimmed;
    }

    private static bool IsUnder(string dir, string parent)
    {
        if (string.IsNullOrEmpty(parent)) return false;
        string d = Path.GetFullPath(dir).TrimEnd('\\');
        string p = Path.GetFullPath(parent).TrimEnd('\\');
        return d.Equals(p, StringComparison.OrdinalIgnoreCase) ||
               d.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------ 安装

    public static InstallResult Install(InstallOptions opt, Action<string>? onStep = null)
    {
        var r = new InstallResult();

        void Step(string s)
        {
            r.Step(s);
            onStep?.Invoke(s);
        }

        try
        {
            string dir = Normalize(opt.InstallDir);
            string data = Normalize(opt.DataDir);

            // ---- 0. 再校验一遍（界面上可能填了但没触发过 blur 校验）----
            if (ValidateInstallDir(dir) is { } e1)
            {
                r.Error = e1;
                return r;
            }
            if (ValidateDataDir(data) is { } e2)
            {
                r.Error = e2;
                return r;
            }

            // 归一化成标准的 Windows 路径：用户可能输入 C:/Apps\\LT，
            // 原样显示在完成页上会很难看，而且和后面拼出来的路径不一致
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            data = Path.GetFullPath(data).TrimEnd('\\');
            r.InstallDir = dir;
            r.DataDir = data;

            string source = SourceExe;
            string target = Path.Combine(dir, AppExeName);

            // ---- 1. 关掉正在运行的实例，否则 exe 被占用 ----
            // 一个例外：如果用户就是在目标位置运行的（重复安装），
            // 那当前进程锁着自己的 exe，没法覆盖自己——但这种情况下
            // 文件已经是新版了，直接跳过复制即可。
            bool samePlace = string.Equals(
                Path.GetFullPath(source), Path.GetFullPath(target),
                StringComparison.OrdinalIgnoreCase);

            if (!samePlace)
            {
                int killed = StopRunningInstances();
                if (killed > 0) Step($"已关闭 {killed} 个正在运行的实例");
            }

            // ---- 2. 复制程序 ----
            Directory.CreateDirectory(dir);

            if (samePlace)
            {
                Step("程序已在目标位置，跳过复制");
            }
            else
            {
                File.Copy(source, target, overwrite: true);
                Step("已安装程序到 " + dir);
            }

            if (!File.Exists(target))
            {
                r.Error = "复制后没有找到程序文件：" + target;
                return r;
            }

            // ---- 2.5 卸载程序 ----
            // 把安装器自己复制一份改名，作为卸载入口放在程序旁边。
            // 这样用户装的这个版本永远带着"配对的"卸载器，不会出现
            // 下载页上的卸载器和已装版本对不上的情况。
            string uninstTarget = Path.Combine(dir, UninstallExeName);
            try
            {
                string self = SourceExe;
                if (!string.Equals(Path.GetFullPath(self),
                        Path.GetFullPath(uninstTarget), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(self, uninstTarget, overwrite: true);
                    Step("已放置卸载程序");
                }
            }
            catch (Exception ex)
            {
                // 卸载器放不进去不该让整次安装失败——程序本身已经能用了
                Step("卸载程序放置失败：" + ex.Message);
            }

            // ---- 3. 快捷方式 ----
            var links = ShortcutTargets(opt);
            foreach (var (path, kind) in links)
            {
                if (CreateShortcut(path, target, dir))
                    Step("已创建" + kind + "快捷方式");
                else
                    Step("创建" + kind + "快捷方式失败（不影响使用）");
            }

            // 开始菜单里单放一个卸载项。
            // 只靠在程序目录里双击 Uninstall 是不够的——用户装完就不记得路径了。
            if (opt.StartMenuShortcut)
            {
                string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                string unLnk = Path.Combine(programs, UninstallLinkName + ".lnk");
                string unExe = Path.Combine(dir, UninstallExeName);

                if (File.Exists(unExe) && CreateShortcut(unLnk, unExe, dir))
                    Step("已创建开始菜单卸载项");
            }

            // 登记到「设置 → 应用」，让卸载和别的软件一样能找到
            RegisterUninstallEntry(dir, target);
            Step("已登记到系统应用列表");

            // 旧名字留下的快捷方式删掉
            RemoveLegacyShortcuts();

            // ---- 4. 开机自启 ----
            if (opt.AutoStart) SetAutoStart(target, true);
            else SetAutoStart(target, false);
            Step(opt.AutoStart ? "已加入开机自启" : "未开启开机自启");

            // ---- 5. 数据目录 ----
            // 用户选的位置与当前实际位置不同时，把已有数据搬过去。
            // 这里用复制而不是移动：安装阶段要以"不丢数据"为第一优先，
            // 旧目录留着当备份，用户确认没问题后可以自己删（设置里换位置才会移动）。
            string anchorDir = ResolveAnchorDir();
            if (!string.Equals(data, anchorDir, StringComparison.OrdinalIgnoreCase))
            {
                int moved = MigrateData(anchorDir, data);
                ConfigStore.WriteAnchor(data);
                Step(moved > 0
                    ? $"已把 {moved} 个数据文件迁到 {data}"
                    : "数据存储位置已设为 " + data);
            }
            else
            {
                ConfigStore.WriteAnchor(data);
                Step("数据存储位置：" + data);
            }

            // ---- 6. 记录待启动的程序 ----
            // 只记下来，不在这里启动：向导关掉之后再开主窗口，
            // 否则两个窗口叠着，用户分不清"装完了没有"。
            if (opt.LaunchAfter)
            {
                r.LaunchTarget = target;
                Step("安装完成后将自动打开");
            }

            r.Ok = true;
            return r;
        }
        catch (Exception ex)
        {
            r.Error = ex.Message;
            return r;
        }
    }

    // ------------------------------------------------------------ 各步骤实现

    /// <summary>结束其他正在运行的实例。返回关闭了几个。</summary>
    private static int StopRunningInstances()
    {
        int count = 0;
        int self = Environment.ProcessId;

        foreach (var p in System.Diagnostics.Process.GetProcessesByName("LocalTranslator"))
        {
            if (p.Id == self) continue;
            try
            {
                p.Kill();
                p.WaitForExit(3000);
                count++;
            }
            catch
            {
                // 没权限或已退出，忽略
            }
        }

        if (count > 0) Thread.Sleep(400);
        return count;
    }

    /// <summary>
    /// 把程序登记进「设置 → 应用」，让用户能像卸载别的软件一样卸载它。
    ///
    /// 之前没做这一步，卸载入口只剩"手动进 %LOCALAPPDATA%\Programs\LocalTranslator\
    /// 双击 Uninstall"这一条，藏得太深了——用户找不到卸载在哪，是真实反馈过的问题。
    ///
    /// EstimatedSize 以 KB 为单位（Windows 的约定），用于列表里显示占用。
    /// NoModify / NoRepair 告诉系统"不要显示修复按钮"，因为我们没实现修复。
    /// </summary>
    private static void RegisterUninstallEntry(string installDir, string exe)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
            if (key is null) return;

            string uninstaller = Path.Combine(installDir, UninstallExeName);
            string version = typeof(Installer).Assembly.GetName().Version is { } v
                ? $"{v.Major}.{v.Minor}.{v.Build}"
                : "1.0.0";

            key.SetValue("DisplayName", AppName);
            key.SetValue("DisplayVersion", version);
            key.SetValue("Publisher", AppName);
            key.SetValue("InstallLocation", installDir);

            // 图标必须指向存在的文件，否则列表里会显示成一个空白方块
            key.SetValue("DisplayIcon", File.Exists(exe) ? exe : uninstaller);

            // 带引号：路径可能含空格，不加引号系统会按空格切成两段命令行
            key.SetValue("UninstallString", $"\"{uninstaller}\"");

            key.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));

            try
            {
                long bytes = new FileInfo(exe).Length + new FileInfo(uninstaller).Length;
                key.SetValue("EstimatedSize", (int)(bytes / 1024),
                    Microsoft.Win32.RegistryValueKind.DWord);
            }
            catch { }
        }
        catch
        {
            // 写不进去也不该让安装失败：这只是让卸载更方便，
            // 程序目录里的 Uninstall 仍然能用
        }
    }

    /// <summary>撤销 <see cref="RegisterUninstallEntry"/> 写下的内容。</summary>
    private static void RemoveUninstallEntry()
    {
        try
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(
                UninstallKeyPath, throwOnMissingSubKey: false);
        }
        catch { }
    }

    private static List<(string Path, string Kind)> ShortcutTargets(InstallOptions opt)
    {
        var list = new List<(string, string)>();

        if (opt.DesktopShortcut)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            list.Add((Path.Combine(desktop, AppName + ".lnk"), "桌面"));
        }

        if (opt.StartMenuShortcut)
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            list.Add((Path.Combine(programs, AppName + ".lnk"), "开始菜单"));
        }

        return list;
    }

    /// <summary>
    /// 用 WScript.Shell 建快捷方式。
    ///
    /// 走 COM 而不是写 .url 或手搓 .lnk 二进制：.lnk 的格式没公开文档，
    /// 手写容易在中文路径、非默认图标索引这些地方出问题。
    /// COM 用晚绑定（反射）调用，省掉一个 Interop 程序集依赖。
    ///
    /// internal 而不只是 private：设置面板的「重建桌面快捷方式」也要用它。
    /// </summary>
    internal static bool CreateShortcut(string linkPath, string targetExe, string workDir)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return false;

            object shell = Activator.CreateInstance(shellType)!;

            object lnk = shellType.InvokeMember(
                "CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                new object[] { linkPath })!;

            var t = lnk.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { targetExe });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { workDir });
            t.InvokeMember("Description", BindingFlags.SetProperty, null, lnk,
                new object[] { "多语言翻译 — 用全局快捷键随时调出的翻译小工具" });
            t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk,
                new object[] { targetExe + ",0" });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);

            return File.Exists(linkPath);
        }
        catch
        {
            return false;
        }
    }

    private static void RemoveLegacyShortcuts()
    {
        foreach (var folder in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                 })
        {
            try
            {
                string old = Path.Combine(folder, "中英互译.lnk");
                if (File.Exists(old)) File.Delete(old);
            }
            catch { }
        }
    }

    private static void SetAutoStart(string exe, bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            if (enabled) key.SetValue(RunValueName, $"\"{exe}\" --silent");
            else if (key.GetValue(RunValueName) is not null)
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch
        {
            // 注册表写不进去不影响程序使用
        }
    }

    /// <summary>读指针文件，得到当前实际的数据目录。</summary>
    private static string ResolveAnchorDir()
    {
        try
        {
            string anchor = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");
            if (File.Exists(anchor))
            {
                string s = File.ReadAllText(anchor, Encoding.UTF8).Trim();
                if (s.Length > 0 && Path.IsPathFullyQualified(s)) return s;
            }
        }
        catch { }

        return ConfigStore.DefaultDataDir;
    }

    /// <summary>把已有数据复制到新目录，返回复制了几个文件。</summary>
    private static int MigrateData(string from, string to)
    {
        int n = 0;
        try
        {
            Directory.CreateDirectory(to);

            foreach (string name in new[] { "config.json", "history.json" })
            {
                string src = Path.Combine(from, name);
                if (!File.Exists(src)) continue;

                // 新目录里已经有一份（比如用户之前装过）就别覆盖——
                // 安装阶段的目标是"能跑起来"，不是"以哪份为准"，
                // 覆盖会把用户在那个位置攒的历史记录冲掉。
                string dst = Path.Combine(to, name);
                if (File.Exists(dst)) continue;

                File.Copy(src, dst, overwrite: false);
                n++;
            }
        }
        catch
        {
            // 迁移失败不阻断安装：程序照样能启动，只是首次要重新填 Key
        }
        return n;
    }

    // ------------------------------------------------------------ 卸载

    /// <summary>从快捷方式和注册表反查实际安装目录。</summary>
    public static string DetectInstallDir()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");

            foreach (var folder in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                         Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                     })
            {
                string lnkPath = Path.Combine(folder, AppName + ".lnk");
                if (!File.Exists(lnkPath) || shellType is null) continue;

                object shell = Activator.CreateInstance(shellType)!;
                object lnk = shellType.InvokeMember("CreateShortcut",
                    BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath })!;
                string? target = lnk.GetType().InvokeMember("TargetPath",
                    BindingFlags.GetProperty, null, lnk, null) as string;

                if (!string.IsNullOrWhiteSpace(target)) return Path.GetDirectoryName(target)!;
            }
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            if (key?.GetValue(RunValueName) is string cmd)
            {
                var m = System.Text.RegularExpressions.Regex.Match(cmd, "\"([^\"]+)\"");
                if (m.Success) return Path.GetDirectoryName(m.Groups[1].Value)!;
            }
        }
        catch { }

        // 上面两条都依赖"装的时候留了快捷方式或自启项"。用户可能把桌面图标
        // 和自启都关了，这时唯一还记着装在哪的就是卸载登记里的 InstallLocation。
        // release/ 里那个 Uninstall 就是为这种情况准备的，得让它找得到。
        try
        {
            using var uk = Registry.CurrentUser.OpenSubKey(UninstallKeyPath);
            if (uk?.GetValue("InstallLocation") is string loc &&
                !string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc))
            {
                return loc;
            }
        }
        catch { }

        return DefaultInstallDir;
    }

    // ------------------------------------------------------------ 卸载

    /// <summary>
    /// 真的执行卸载。删除顺序是有讲究的：
    ///
    ///   1. 先断开机自启和快捷方式 —— 否则程序文件删了，快捷方式还指着
    ///      一个不存在的 exe，用户点一下才发现东西坏了
    ///   2. 再删数据（可选）
    ///   3. 最后删程序文件
    ///
    /// 删除一律用"只删自己认识的那几个文件，目录空了才移除"，
    /// 不用递归删目录：数据目录可能被用户设成 D:\我的资料 这种已有文件夹，
    /// 一个递归删除就是灾难。
    /// </summary>
    public static UninstallResult Uninstall(UninstallOptions opt, Action<string>? onStep = null)
    {
        var r = new UninstallResult();

        void Step(string s)
        {
            r.Step(s);
            onStep?.Invoke(s);
        }

        try
        {
            string dir = Normalize(opt.InstallDir);
            if (dir.Length == 0) dir = DetectInstallDir();
            r.InstallDir = dir;

            // ---- 1. 关掉正在运行的实例 ----
            int killed = StopRunningInstances();
            if (killed > 0) Step($"已关闭 {killed} 个正在运行的窗口");

            // ---- 2. 开机自启 ----
            SetAutoStart("", false);
            Step("已移除开机自启项");

            // ---- 3. 快捷方式 ----
            int links = RemoveShortcuts();
            Step(links > 0 ? $"已删除 {links} 个快捷方式" : "没有需要删除的快捷方式");

            // ---- 3.5 系统应用列表 ----
            // 放在删程序文件之前：RemoveUninstallEntry 只动注册表，
            // 但如果顺序反过来，"应用列表里这个程序消失了"的视觉效果
            // 会和"卸载器自己正在删自己"叠在一起，用户容易以为卡住了
            RemoveUninstallEntry();
            Step("已从系统应用列表移除");

            // ---- 4. 数据 ----
            if (opt.RemoveData)
            {
                // 数据可能在用户改过的位置，先看指针文件
                var dataDirs = new List<string> { ConfigStore.DefaultDataDir };

                string anchor = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");
                if (File.Exists(anchor))
                {
                    try
                    {
                        string custom = File.ReadAllText(anchor, Encoding.UTF8).Trim();
                        if (custom.Length > 0 && Path.IsPathFullyQualified(custom))
                            dataDirs.Add(custom);
                    }
                    catch { }
                }

                foreach (string d in dataDirs.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    int n = DeleteOwnFiles(d, DataFileNames);
                    if (File.Exists(anchor) &&
                        string.Equals(d, ConfigStore.DefaultDataDir, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(anchor); } catch { }
                    }

                    // 清完自己的文件后目录空了就移除；非空说明还有别的东西，留着
                    try
                    {
                        if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any())
                            Directory.Delete(d);
                    }
                    catch { }

                    if (n > 0) Step($"已清除配置与历史：{d}");
                }

                // WebView2 的缓存一直在 LocalAppData，与数据目录设置无关。
                // 这个目录完全由我们生成（web\ 与 WebView2\），可以整体递归删。
                string cache = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LocalTranslator");

                if (Directory.Exists(cache))
                {
                    try
                    {
                        // WebView2 的浏览器进程可能还占着文件，给它一点时间退干净
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        Directory.Delete(cache, recursive: true);
                        Step("已清除界面缓存");
                    }
                    catch
                    {
                        Step("界面缓存有文件被占用，重启后可手动删除：" + cache);
                    }
                }
            }
            else
            {
                Step("已保留配置与翻译历史");
            }

            // ---- 5. 程序文件 ----
            int removed = 0;
            foreach (string name in new[] { AppExeName, UninstallExeName })
            {
                string f = Path.Combine(dir, name);
                if (!File.Exists(f)) continue;

                try
                {
                    File.Delete(f);
                    removed++;
                }
                catch
                {
                    // 正在运行的那个删不掉（就是卸载器自己），交给收尾步骤处理
                }
            }
            if (removed > 0) Step("已删除程序文件");

            // ---- 6. 目录 ----
            // 空了才移除；非空说明用户往里放了别的东西，留着
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                try
                {
                    Directory.Delete(dir);
                    Step("已移除安装目录");
                }
                catch { }
            }

            r.Ok = true;
            return r;
        }
        catch (Exception ex)
        {
            r.Error = ex.Message;
            return r;
        }
    }

    private static readonly string[] DataFileNames = { "config.json", "history.json" };

    /// <summary>只删指定名字的文件，返回删掉了几个。目录不删除。</summary>
    private static int DeleteOwnFiles(string dir, string[] names)
    {
        int n = 0;
        if (!Directory.Exists(dir)) return 0;

        foreach (string name in names)
        {
            string f = Path.Combine(dir, name);
            if (!File.Exists(f)) continue;
            try { File.Delete(f); n++; } catch { }
        }
        return n;
    }

    /// <summary>删掉本程序建的快捷方式（含旧名字），返回删了几个。</summary>
    private static int RemoveShortcuts()    {
        int n = 0;
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        };

        foreach (string folder in folders)
        {
            // 卸载项只在开始菜单里，但两个目录都试一遍也没坏处：
            // 文件不存在时 File.Exists 直接跳过
            foreach (string name in new[] { AppName + ".lnk", UninstallLinkName + ".lnk", "中英互译.lnk" })
            {
                string f = Path.Combine(folder, name);
                if (!File.Exists(f)) continue;
                try { File.Delete(f); n++; } catch { }
            }
        }
        return n;
    }

    /// <summary>
    /// 重建指向指定 exe 的快捷方式。
    ///
    /// 只服务于自检：`--test-uninstall` 会真的装一遍再卸一遍，
    /// 中途把用户现有的快捷方式删掉。跑完得把它们放回去，
    /// 否则"跑个测试"就把人家桌面图标弄没了。
    /// </summary>
    internal static void RepairShortcuts(string exePath)
    {
        if (!File.Exists(exePath)) return;
        string dir = Path.GetDirectoryName(exePath)!;

        foreach (string folder in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                 })
        {
            CreateShortcut(Path.Combine(folder, AppName + ".lnk"), exePath, dir);
        }

        // 开始菜单卸载项 + 系统应用列表也要补回来。
        // 它们的注册表键名是固定的（不随安装目录变），所以自检装到临时目录
        // 再卸载时，删掉的正是用户真实安装的那一条——不补回来，
        // 用户会在"设置 → 应用"里发现程序凭空消失了。
        string unExe = Path.Combine(dir, UninstallExeName);
        if (File.Exists(unExe))
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            CreateShortcut(Path.Combine(programs, UninstallLinkName + ".lnk"), unExe, dir);
        }

        RegisterUninstallEntry(dir, exePath);
    }

    /// <summary>
    /// 安排"删掉自己"。
    ///
    /// 运行中的 exe 在 Windows 上删不掉，所以交给一个短命的 cmd：
    /// 等我们退出 → 删 exe → 目录空了再删目录。cmd 的工作目录设成临时目录，
    /// 否则它就占着安装目录，最后那步 rmdir 一定失败。
    ///
    /// 只在"自己确实位于安装目录里"时才做：用户可能从下载文件夹直接
    /// 运行卸载器，那种情况下删掉它反而是毁了用户的下载文件。
    /// </summary>
    public static void ScheduleSelfRemoval(string selfPath, string installDir)
    {
        try
        {
            string self = Path.GetFullPath(selfPath);
            string dir = Path.GetFullPath(installDir).TrimEnd('\\');

            if (!self.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return;

            string args =
                "/c timeout /t 2 /nobreak >nul & " +
                $"del /f /q \"{self}\" & " +
                $"rmdir \"{dir}\"";

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = args,
                WorkingDirectory = Path.GetTempPath(),
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            };

            System.Diagnostics.Process.Start(psi);
        }
        catch
        {
            // 删不掉就当残留，不该因此报错给用户
        }
    }
}

/// <summary>卸载选项。</summary>
internal sealed class UninstallOptions
{
    public string InstallDir = "";

    /// <summary>是否连配置与翻译历史一起删。</summary>
    public bool RemoveData = true;
}

internal sealed class UninstallResult
{
    public bool Ok;
    public string Error = "";
    public string InstallDir = "";
    public readonly List<string> Steps = new();

    public void Step(string text) => Steps.Add(text);
}
