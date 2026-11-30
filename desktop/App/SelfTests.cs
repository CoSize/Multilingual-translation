using System.Text;
using Microsoft.Win32;

namespace LocalTranslator;

/// <summary>
/// 命令行自检。
///
/// 这些入口本来是写在 <see cref="Program.RunCore"/> 里的：每个都是
/// "找参数 → 解析 → 跑一遍 → 写日志 → return"，加起来五百多行，
/// 把真正的启动逻辑（读配置、判模式、开窗口）埋到了中间看不见。
///
/// 挪出来之后 Program.cs 只剩主干，读的人一眼能看出程序是怎么起来的；
/// 自检坏了也不会顺手改坏启动路径。
///
/// 约定：每个 TryRun 返回 true 表示"这个参数我处理了，调用方直接退出"。
/// 之所以不用返回值表示成功失败，是因为自检的成败写在日志文件里，
/// 进程退出码对批处理没有意义，反而容易让人以为失败要重试。
/// </summary>
internal static class SelfTests
{
    /// <summary>
    /// --test-datadir &lt;临时目录&gt;
    ///
    /// 验证"换数据目录"的核心逻辑：搬家、指针、以及拒绝覆盖别人的 config.json。
    /// 会真的搬动数据文件，所以先整份备份，跑完原样放回。
    /// </summary>
    internal static bool TryRunDataDirTest(string[] args)
    {
        int i = Array.FindIndex(args, a =>
            a.Equals("--test-datadir", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length) return false;

        string root = args[i + 1];
        string outPath = Path.Combine(root, "datadirtest.txt");
        var log = new System.Text.StringBuilder();
        // 这个自检会真的搬动数据文件。先整份备份，跑完原样放回去——
        // 否则"测一下"就会把用户正在用的 Key 和历史搬走甚至删掉。
        string backupDir = Path.Combine(root, "_backup");
        var backup = new Dictionary<string, string?>();
        string anchorPath = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");
        void SaveAll()
        {
            Directory.CreateDirectory(backupDir);
            foreach (string name in new[] { "config.json", "history.json", "datadir.txt" })
            {
                string src = name == "datadir.txt"
                    ? anchorPath
                    : Path.Combine(ConfigStore.DataDir, name);
                if (!File.Exists(src)) { backup[name] = null; continue; }
                string dst = Path.Combine(backupDir, name);
                File.Copy(src, dst, overwrite: true);
                backup[name] = dst;
            }
        }
        void RestoreAll()
        {
            foreach (var (name, saved) in backup)
            {
                string dst = name == "datadir.txt"
                    ? anchorPath
                    : Path.Combine(ConfigStore.DefaultDataDir, name);
                try
                {
                    if (saved is null)
                    {
                        if (File.Exists(dst)) File.Delete(dst);
                    }
                    else
                    {
                        File.Copy(saved, dst, overwrite: true);
                    }
                }
                catch { }
            }
            ConfigStore.Initialize();
        }
        try
        {
            Directory.CreateDirectory(root);
            SaveAll();
            string original = ConfigStore.DataDir;
            log.AppendLine($"原始数据目录: {original}");
            log.AppendLine($"是默认位置: {ConfigStore.IsDefaultDataDir}");
            log.AppendLine($"config.json 存在: {File.Exists(ConfigStore.ConfigPath)}");
            // ---- 1. 切到一个空目录 ----
            string target = Path.Combine(root, "moved");
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            bool ok = ConfigStore.TrySetDataDir(target, out string err);
            log.AppendLine($"\n① 切到空目录: ok={ok} err={err}");
            log.AppendLine($"   DataDir 现在: {ConfigStore.DataDir}");
            log.AppendLine($"   config.json 已搬过去: {File.Exists(Path.Combine(target, "config.json"))}");
            string anchor = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");
            log.AppendLine($"   指针文件: {File.Exists(anchor)} 内容={(File.Exists(anchor) ? File.ReadAllText(anchor).Trim() : "")}");
            // 重新初始化一次，模拟"重启后能否找到新目录"
            ConfigStore.Initialize();
            log.AppendLine($"   模拟重启后 DataDir: {ConfigStore.DataDir}");
            // ---- 2. 指向已有外来 config.json 的目录，应被拒绝 ----
            string foreign = Path.Combine(root, "foreign");
            Directory.CreateDirectory(foreign);
            File.WriteAllText(Path.Combine(foreign, "config.json"),
                "{\"name\":\"someone else\",\"version\":2}");
            bool ok2 = ConfigStore.TrySetDataDir(foreign, out string err2);
            log.AppendLine($"\n② 切到含外来 config.json 的目录: ok={ok2}");
            log.AppendLine($"   拒绝理由: {err2}");
            log.AppendLine($"   外来文件未被改动: "
                + (File.ReadAllText(Path.Combine(foreign, "config.json")).Contains("someone else")));
            // ---- 3. 相对路径应被拒绝 ----
            bool ok3 = ConfigStore.TrySetDataDir("relative\\path", out string err3);
            log.AppendLine($"\n③ 相对路径: ok={ok3} 理由={err3}");
            // ---- 4. 切回原目录 ----
            bool ok4;
            string err4 = "";
            if (original == ConfigStore.DefaultDataDir)
            {
                ok4 = ConfigStore.TryResetDataDir(out err4);
            }
            else
            {
                ok4 = ConfigStore.TrySetDataDir(original, out err4);
            }
            log.AppendLine($"\n④ 切回原目录: ok={ok4} err={err4}");
            log.AppendLine($"   DataDir 现在: {ConfigStore.DataDir}");
            log.AppendLine($"   回到默认位置: {ConfigStore.IsDefaultDataDir}");
            // ---- 5. 搬回默认位置时，文件要真的跟着回来 ----
            // 这一步专门盯一个真实踩过的坑：早期版本只改指针不搬文件，
            // 结果配置在旧目录里"不见了"。
            string restored = Path.Combine(ConfigStore.DefaultDataDir, "config.json");
            log.AppendLine($"\n⑤ 默认目录里的 config.json 已回来: {File.Exists(restored)}");
            log.AppendLine("\nDONE");
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }
        finally
        {
            RestoreAll();
            log.AppendLine("已还原测试前的数据与指针");
            try { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true); } catch { }
        }
        File.WriteAllText(outPath, log.ToString(), new System.Text.UTF8Encoding(false));
        return true;
    }

    /// <summary>
    /// --test-uninstall &lt;临时目录&gt;
    ///
    /// 装一遍再卸一遍，验证"点 Install 装出来的东西"能被"点 Uninstall"干净清掉。
    /// 会真的动快捷方式和注册表，跑完必须还原成用户原来的样子。
    /// </summary>
    internal static bool TryRunUninstallTest(string[] args)
    {
        int i = Array.FindIndex(args, a =>
            a.Equals("--test-uninstall", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length) return false;

        string root = args[i + 1];
        var log = new System.Text.StringBuilder();

        string realDir = "";
        string? runBackup = null;
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        // 卸载会连"默认数据目录"一起清掉 —— 那正是用户真实数据所在。
        // 所以跑之前必须把三个数据文件整份备份，跑完原样放回。
        // （这个坑真实踩过：不加备份跑一次，用户的 Key 和历史就没了。）
        var dataBackup = new Dictionary<string, byte[]?>();
        string anchorNow = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");

        void BackupRealData()
        {
            var dirs = new List<string> { ConfigStore.DefaultDataDir };
            try
            {
                if (File.Exists(anchorNow))
                {
                    string custom = File.ReadAllText(anchorNow).Trim();
                    if (custom.Length > 0 && Path.IsPathFullyQualified(custom))
                        dirs.Add(custom);
                }
            }
            catch { }

            foreach (string d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (string name in new[] { "config.json", "history.json" })
                {
                    string f = Path.Combine(d, name);
                    dataBackup[f] = File.Exists(f) ? File.ReadAllBytes(f) : null;
                }
            }

            dataBackup[anchorNow] = File.Exists(anchorNow)
                ? File.ReadAllBytes(anchorNow) : null;
        }

        void RestoreRealData()
        {
            foreach (var (path, bytes) in dataBackup)
            {
                try
                {
                    if (bytes is null)
                    {
                        if (File.Exists(path)) File.Delete(path);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.WriteAllBytes(path, bytes);
                    }
                }
                catch { }
            }
        }

        try
        {
            Directory.CreateDirectory(root);

            // ---- 记下真实环境，跑完还原 ----
            BackupRealData();
            realDir = Installer.DetectInstallDir();
            bool realInstalled = File.Exists(Path.Combine(realDir, Installer.AppExeName));

            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey))
                runBackup = k?.GetValue(Installer.RunValueName) as string;

            string app = Path.Combine(root, "app");
            string data = Path.Combine(root, "data");

            // ---- 安装 ----
            var ins = Installer.Install(new InstallOptions
            {
                InstallDir = app,
                DataDir = data,
                DesktopShortcut = true,
                StartMenuShortcut = true,
                AutoStart = true,
                // 故意设为 true：验证"安装器只记下要启动什么，自己不开进程"。
                // 如果这里直接 Start，下面那条断言就会失败——
                // 而这正是用户反馈的"向导还开着，使用窗口就弹出来了"。
                LaunchAfter = true,
            });

            log.AppendLine("① 安装: " + (ins.Ok ? "OK" : "FAIL " + ins.Error));
            log.AppendLine("   程序文件: " + File.Exists(Path.Combine(app, Installer.AppExeName)));

            // 安装器本身不该启动程序，只应返回"装完要开哪个"
            // 用 GetFullPath 归一化再比：调用方传进来的路径可能带正斜杠，
            // 而 LaunchTarget 是 Installer 内部归一化过的，直接比较会假阴性
            string wantExe = Path.GetFullPath(Path.Combine(app, Installer.AppExeName));
            bool recorded = string.Equals(ins.LaunchTarget, wantExe,
                StringComparison.OrdinalIgnoreCase);
            bool notStarted = !System.Diagnostics.Process
                .GetProcessesByName("LocalTranslator")
                .Any(p =>
                {
                    try { return string.Equals(p.MainModule?.FileName, wantExe,
                                                StringComparison.OrdinalIgnoreCase); }
                    catch { return false; }
                });

            log.AppendLine("   记录待启动路径: " + recorded
                + (recorded ? "" : "  期望=[" + wantExe + "] 实际=[" + ins.LaunchTarget + "]"));
            log.AppendLine("   安装器未自行启动: " + notStarted);
            log.AppendLine("   卸载程序: " + File.Exists(Path.Combine(app, Installer.UninstallExeName)));

            string anchor = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");
            log.AppendLine("   数据指针: " + (File.Exists(anchor)
                ? File.ReadAllText(anchor).Trim() : "(无)"));

            string deskLnk = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Installer.AppName + ".lnk");
            log.AppendLine("   桌面快捷方式: " + File.Exists(deskLnk));

            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey))
                log.AppendLine("   开机自启: " + (k?.GetValue(Installer.RunValueName) is not null));

            // 这两个入口是"用户找不到卸载在哪"之后补的，必须有断言守着。
            // 它们都在注册表/开始菜单里，肉眼看不出有没有生效，
            // 只能靠自检在安装后立刻读一遍。
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string unLnk = Path.Combine(programs, Installer.UninstallLinkName + ".lnk");
            log.AppendLine("   开始菜单卸载项: " + File.Exists(unLnk));

            using (var uk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LocalTranslator"))
            {
                log.AppendLine("   系统应用列表登记: " + (uk is not null));
                log.AppendLine("     DisplayName: " + (uk?.GetValue("DisplayName") ?? "(无)"));
                log.AppendLine("     UninstallString: " + (uk?.GetValue("UninstallString") ?? "(无)"));
            }

            // ---- 卸载（含数据）----
            var un = Installer.Uninstall(new UninstallOptions
            {
                InstallDir = app,
                RemoveData = true,
            });

            log.AppendLine("\n② 卸载: " + (un.Ok ? "OK" : "FAIL " + un.Error));
            log.AppendLine("   安装目录已移除: " + !Directory.Exists(app));
            log.AppendLine("   数据文件已清除: " + !File.Exists(Path.Combine(data, "config.json")));
            log.AppendLine("   数据指针已清除: " + !File.Exists(anchor));
            log.AppendLine("   桌面快捷方式已删除: " + !File.Exists(deskLnk));

            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey))
                log.AppendLine("   开机自启已移除: " + (k?.GetValue(Installer.RunValueName) is null));

            log.AppendLine("   开始菜单卸载项已删除: " + !File.Exists(unLnk));

            using (var uk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LocalTranslator"))
            {
                log.AppendLine("   系统应用列表已移除: " + (uk is null));
            }

            log.AppendLine("\n③ 卸载输出:");
            foreach (string s in un.Steps) log.AppendLine("   · " + s);

            log.AppendLine("\nDONE");
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }
        finally
        {
            // ---- 还原用户原来的样子 ----
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser
                    .OpenSubKey(runKey, writable: true);
                if (k is not null)
                {
                    if (runBackup is null) k.DeleteValue(Installer.RunValueName, false);
                    else k.SetValue(Installer.RunValueName, runBackup);
                }

                if (realDir.Length > 0)
                    Installer.RepairShortcuts(Path.Combine(realDir, Installer.AppExeName));

                RestoreRealData();
                log.AppendLine("已还原测试前的数据、快捷方式与自启项");
            }
            catch (Exception ex)
            {
                log.AppendLine("还原时出错: " + ex.Message);
            }
        }

        File.WriteAllText(Path.Combine(root, "uninstalltest.txt"),
            log.ToString(), new System.Text.UTF8Encoding(false));
        return true;
    }
}
