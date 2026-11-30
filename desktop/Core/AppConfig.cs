using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace LocalTranslator;

/// <summary>应用配置，持久化到 %APPDATA%\LocalTranslator\config.json。</summary>
public sealed class AppConfig
{
    public string EncryptedApiKey { get; set; } = "";

    /// <summary>
    /// 接口地址与模型由 KeyDiscovery 自动识别后写入，用户不需要填。
    /// 留空表示"还没检测过"——首次粘贴 Key 成功后会立刻填上。
    /// 高级用户可以手工改成自建/本机地址，识别时会优先使用它。
    /// </summary>
    public string ApiUrl { get; set; } = "";
    public string Model { get; set; } = "";

    /// <summary>识别出的服务商 id（zhipu / deepseek / …），仅用于界面显示名字。</summary>
    public string ProviderId { get; set; } = "";

    public string Hotkey { get; set; } = "Ctrl+Alt+T";
    public bool AutoStart { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = true;
    public bool HideOnBlur { get; set; } = true;

    // ---- 语言选择（"auto" 表示自动检测） ----
    public string SrcLang { get; set; } = "auto";
    public string TgtLang { get; set; } = "en";

    /// <summary>是否记录翻译历史（历史文件同样放在数据目录里，仅本机）。</summary>
    public bool SaveHistory { get; set; } = true;

    public int WinX { get; set; } = int.MinValue;
    public int WinY { get; set; } = int.MinValue;

    /// <summary>窗口逻辑尺寸（96 DPI 下的像素），0 表示用默认值。</summary>
    public int WinW { get; set; }
    public int WinH { get; set; }

    /// <summary>明文 Key，只在内存中使用，落盘前经 DPAPI 加密。</summary>
    [JsonIgnore]
    public string ApiKey
    {
        get => SecretStore.Unprotect(EncryptedApiKey);
        set => EncryptedApiKey = SecretStore.Protect(value);
    }

    [JsonIgnore]
    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>用 Windows DPAPI 按当前用户加密，其他账户/别的机器无法解密。</summary>
internal static class SecretStore
{
    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        try
        {
            byte[] cipher = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(cipher);
        }
        catch
        {
            return "";
        }
    }

    public static string Unprotect(string stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return "";
        if (!stored.StartsWith("dpapi:", StringComparison.Ordinal)) return stored; // 兼容旧明文
        try
        {
            byte[] raw = Convert.FromBase64String(stored["dpapi:".Length..]);
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return "";
        }
    }
}

/// <summary>配置文件的读写与开机自启注册表维护。</summary>
public static class ConfigStore
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LocalTranslator";

    /// <summary>
    /// 默认数据目录。用户可以在设置里换成别的盘（比如怕 C 盘满、或者想放进同步盘）。
    /// </summary>
    public static string DefaultDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LocalTranslator");

    /// <summary>
    /// 记录"数据目录到底在哪"的指针文件。
    ///
    /// 这个文件必须留在固定位置，否则就成了鸡生蛋：想知道数据在哪，
    /// 得先读配置；想读配置，得先知道数据在哪。所以指针只有一个固定落点，
    /// 里面写真正的数据目录绝对路径，其余所有文件都跟着它走。
    /// </summary>
    private static string AnchorPath => Path.Combine(DefaultDataDir, "datadir.txt");

    private static string _dataDir = DefaultDataDir;

    /// <summary>数据文件（config.json / history.json）所在目录。</summary>
    public static string DataDir
    {
        get => _dataDir;
        private set => _dataDir = value;
    }

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string HistoryPath => Path.Combine(DataDir, "history.json");

    /// <summary>程序自身的安装目录，仅供界面展示。</summary>
    public static string InstallDir =>
        Path.GetDirectoryName(Environment.ProcessPath ?? Application.ExecutablePath) ?? "";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // 不转义 + 和中文，配置文件保持可读、可手工编辑
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 启动时解析一次数据目录。指针文件缺失、内容为空、指向的目录不可用，
    /// 都退回默认目录——宁可回到默认，也不能因为路径写坏了就整个程序起不来。
    /// </summary>
    public static void Initialize()
    {
        try
        {
            if (!File.Exists(AnchorPath)) return;

            string saved = File.ReadAllText(AnchorPath, Encoding.UTF8).Trim();
            if (saved.Length == 0) return;

            if (!Path.IsPathFullyQualified(saved)) return;

            // 目录还不存在不算错（可能是换了盘符顺序），建一下就好；
            // 建不出来才说明这个路径真的不能用。
            Directory.CreateDirectory(saved);
            DataDir = saved;
        }
        catch
        {
            DataDir = DefaultDataDir;
        }
    }

    /// <summary>
    /// 换一个数据目录，并把现有数据搬过去。
    ///
    /// 顺序是「复制 → 校验 → 改指针 → 删源文件」，每一步失败都往回退：
    ///   · 复制阶段失败：指针没动，用户还在用旧目录，什么都没丢
    ///   · 改指针失败：源文件还在，只是多了一份副本
    ///   · 删源失败：不影响使用（数据已经在用新位置了），只是白占空间
    /// 绝不能反过来"先删后复制"——那才是真正会丢数据的写法。
    /// </summary>
    /// <param name="moveFiles">
    /// true 表示搬走（删掉旧目录里的文件）；安装流程里用 false，
    /// 因为那时用户可能还没决定要不要保留原有的程序目录。
    /// </param>
    public static bool TrySetDataDir(string newDir, out string error, bool moveFiles = true)
    {
        error = "";

        try
        {
            newDir = (newDir ?? "").Trim().TrimEnd('\\', '/');
            if (newDir.Length == 0)
            {
                error = "路径不能为空";
                return false;
            }

            if (!Path.IsPathFullyQualified(newDir))
            {
                error = "请给出完整路径（例如 D:\\MyData\\LocalTranslator）";
                return false;
            }

            string full = Path.GetFullPath(newDir);

            if (string.Equals(full, DataDir, StringComparison.OrdinalIgnoreCase))
            {
                error = "这个目录就是当前正在用的目录";
                return false;
            }

            // 目标目录里已经有一个 config.json 时，先确认它是不是本程序的。
            // 用户随手选了 D:\工作文档 而那里正好有个同名文件，直接覆盖
            // 就是在毁别人的数据——宁可拒绝，也不要"贴心"地覆盖。
            if (IsForeignConfig(Path.Combine(full, "config.json")))
            {
                error = "这个目录里已有一个 config.json，但它不是本程序的配置文件。" +
                        "请换一个空目录，避免覆盖你自己的文件。";
                return false;
            }

            // 真的写一个文件试试。只看路径格式不够：
            // 只读盘、没权限的目录、被策略限制的路径都要到写的时候才暴露。
            Directory.CreateDirectory(full);
            if (!TryProbeWritable(full, out error)) return false;

            // ---- 1. 复制 ----
            var copied = new List<string>();
            foreach (string name in DataFiles)
            {
                string from = Path.Combine(DataDir, name);
                string to = Path.Combine(full, name);
                if (!File.Exists(from)) continue;

                // 目标已存在时覆盖：用户明确选了这里，以当前正在用的数据为准
                File.Copy(from, to, overwrite: true);
                copied.Add(name);
            }

            // ---- 2. 校验 ----
            // 只看"复制没抛异常"不够：磁盘满的时候 Copy 可能在中途失败，
            // 留下一个截断的文件。逐字节比一遍最省事也最可靠。
            foreach (string name in copied)
            {
                string from = Path.Combine(DataDir, name);
                string to = Path.Combine(full, name);
                if (new FileInfo(from).Length != new FileInfo(to).Length ||
                    !FilesEqual(from, to))
                {
                    error = $"复制 {name} 后校验不一致，已保留原位置的数据";
                    return false;
                }
            }

            // ---- 3. 改指针 ----
            WriteAnchor(full);
            string oldDir = DataDir;
            DataDir = full;

            // ---- 4. 删源（移动语义）----
            if (moveFiles)
            {
                foreach (string name in copied)
                {
                    // 删不掉不算失败：数据已经在新位置可用了。
                    // 常见原因是文件被别的程序打开着，那种情况让用户自己清理。
                    try { File.Delete(Path.Combine(oldDir, name)); } catch { }
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>数据目录里由程序自己管理的文件。</summary>
    private static readonly string[] DataFiles = { "config.json", "history.json" };

    /// <summary>试写一个探针文件，确认目录真的可写。</summary>
    public static bool TryProbeWritable(string dir, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = "这个目录不可写：" + ex.Message;
            return false;
        }
    }

    /// <summary>逐个字节比较，用于确认复制后的文件与源一致。</summary>
    private static bool FilesEqual(string a, string b)
    {
        try
        {
            using var fa = File.OpenRead(a);
            using var fb = File.OpenRead(b);
            if (fa.Length != fb.Length) return false;

            var bufA = new byte[81920];
            var bufB = new byte[81920];

            while (true)
            {
                int na = fa.Read(bufA, 0, bufA.Length);
                int nb = fb.Read(bufB, 0, bufB.Length);
                if (na != nb) return false;
                if (na == 0) return true;

                for (int i = 0; i < na; i++)
                    if (bufA[i] != bufB[i]) return false;
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 单独写指针文件。安装器用它把数据目录定到用户选的位置，
    /// 而不改动当前进程正在使用的目录（安装向导自己的 DataDir 无关紧要）。
    /// </summary>
    public static void WriteAnchor(string dir)
    {
        Directory.CreateDirectory(DefaultDataDir);
        File.WriteAllText(AnchorPath, Path.GetFullPath(dir).TrimEnd('\\', '/'),
            new UTF8Encoding(false));
    }

    /// <summary>
    /// 判断某个 config.json 是不是"别人的"。
    ///
    /// 不能靠反序列化是否成功来判断——AppConfig 的字段全都有默认值，
    /// 任何 JSON 对象都能反序列化成功。改成看字段名：
    /// 同时有 hotkey 和 tgtLang 这两个键，基本只能是本程序写的。
    /// </summary>
    private static bool IsForeignConfig(string path)
    {
        if (!File.Exists(path)) return false;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return true;

            bool hasHotkey = doc.RootElement.TryGetProperty("hotkey", out _);
            bool hasTgt = doc.RootElement.TryGetProperty("tgtLang", out _);
            return !(hasHotkey && hasTgt);
        }
        catch
        {
            // 连 JSON 都不是，肯定不是我们的。
            // 但一个坏掉的 config.json 也不该阻止用户选这个目录……
            // 权衡下来仍然拒绝：让用户换个干净目录，成本远低于误覆盖。
            return true;
        }
    }

    /// <summary>
    /// 恢复到默认数据目录，并把当前目录里的数据搬回来。
    ///
    /// 这里必须搬文件，不能只改指针：数据原来在 D 盘，指针一改就再也
    /// 找不到那份 config.json 了——用户的 Key 和历史会像凭空消失一样。
    /// （这个坑真实踩过：早期版本只改指针，测试时直接把配置弄丢了。）
    /// </summary>
    public static bool TryResetDataDir(out string error)
    {
        error = "";

        try
        {
            if (IsDefaultDataDir)
            {
                // 已经在默认位置：只需要确保目录存在、指针清掉
                Directory.CreateDirectory(DefaultDataDir);
                if (File.Exists(AnchorPath)) File.Delete(AnchorPath);
                return true;
            }

            string from = DataDir;
            string to = DefaultDataDir;
            Directory.CreateDirectory(to);

            // 先复制再改指针，和 TrySetDataDir 同样的顺序
            var copied = new List<string>();
            foreach (string name in DataFiles)
            {
                string src = Path.Combine(from, name);
                if (!File.Exists(src)) continue;

                string dst = Path.Combine(to, name);
                File.Copy(src, dst, overwrite: true);
                if (!FilesEqual(src, dst))
                {
                    error = $"复制 {name} 时校验失败，数据仍保留在 {from}";
                    return false;
                }
                copied.Add(name);
            }

            if (File.Exists(AnchorPath)) File.Delete(AnchorPath);
            DataDir = to;

            // 搬完才删源文件。删不掉不影响使用，只是白占空间
            foreach (string name in copied)
            {
                try { File.Delete(Path.Combine(from, name)); } catch { }
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool IsDefaultDataDir =>
        string.Equals(DataDir, DefaultDataDir, StringComparison.OrdinalIgnoreCase);

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                // ReadAllText 会自动跳过 BOM，兼容手工编辑过的文件
                var cfg = JsonSerializer.Deserialize<AppConfig>(
                    File.ReadAllText(ConfigPath, Encoding.UTF8), JsonOpts);
                if (cfg is not null) return cfg;
            }
        }
        catch
        {
            // 配置损坏则回到默认值
        }
        return new AppConfig();
    }

    public static void Save(AppConfig cfg)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            // 不带 BOM，便于用其它工具查看/编辑
            File.WriteAllText(
                ConfigPath,
                JsonSerializer.Serialize(cfg, JsonOpts),
                new UTF8Encoding(false));
        }
        catch
        {
            // 写入失败不致命
        }
    }

    /// <summary>把自身写入 HKCU Run 项，实现开机自启（无需管理员权限）。</summary>
    public static bool SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return false;

            if (enabled)
            {
                string exe = Environment.ProcessPath ?? Application.ExecutablePath;
                key.SetValue(RunValueName, $"\"{exe}\" --silent");
            }
            else if (key.GetValue(RunValueName) is not null)
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>读取自启项里登记的命令行，用于判断是否仍指向当前 exe。</summary>
    public static string? GetAutoStartCommand()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) as string;
        }
        catch
        {
            return null;
        }
    }
}
