using System.Text;

namespace LocalTranslator;

/// <summary>
/// 真实数据目录的一次性快照。
///
/// 存在的理由很直接：`--test-*` / `--capture` / `--install-*` 这些调试入口
/// 会真的搬家、删文件、改注册表。每个入口自己都做了还原，但历史上
/// 漏过不止一次——最严重的一次把用户真实的 API Key 和翻译历史清空了。
///
/// 与其继续依赖"每个入口都记得还原"，不如在最外层兜一道：
/// 进来存一份，无论怎么退出都放回去。
///
/// 只覆盖三个文件（配置、历史、数据目录指针）。WebView2 缓存故意不管：
/// 它随时可以重建，而且体积大、经常被浏览器进程占用。
/// </summary>
internal sealed class DataSnapshot
{
    private static readonly string[] Names = { "config.json", "history.json", "datadir.txt" };

    /// <summary>路径 → 内容（null 表示文件原本不存在）。</summary>
    private readonly Dictionary<string, byte[]?> _files = new();

    /// <summary>原文件的时间戳，还原时一并写回，避免改动"修改日期"。</summary>
    private readonly Dictionary<string, DateTime> _stamps = new();

    private DataSnapshot() { }

    public static DataSnapshot Capture()
    {
        var snap = new DataSnapshot();

        foreach (string dir in CandidateDirs())
        {
            foreach (string name in Names)
            {
                string path = Path.Combine(dir, name);
                if (snap._files.ContainsKey(path)) continue;

                try
                {
                    if (File.Exists(path))
                    {
                        snap._files[path] = File.ReadAllBytes(path);
                        snap._stamps[path] = File.GetLastWriteTimeUtc(path);
                    }
                    else
                    {
                        snap._files[path] = null;
                    }
                }
                catch
                {
                    // 读不到就当不存在，还原时也不会去碰它
                }
            }
        }

        return snap;
    }

    /// <summary>
    /// 把目录恢复成快照时的样子。
    ///
    /// 原来有 → 写回原字节（保留时间戳）
    /// 原来没有 → 删掉（测试过程中新建的也要清掉）
    /// </summary>
    public void Restore()
    {
        foreach (var (path, bytes) in _files)
        {
            try
            {
                if (bytes is null)
                {
                    if (File.Exists(path)) File.Delete(path);
                    continue;
                }

                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                File.WriteAllBytes(path, bytes);

                if (_stamps.TryGetValue(path, out DateTime stamp))
                    File.SetLastWriteTimeUtc(path, stamp);
            }
            catch
            {
                // 单个文件还原失败不该让程序起不来；
                // 下次正常启动会重新读，最坏情况是用户重填一次 Key
            }
        }
    }

    /// <summary>
    /// 需要纳入快照的目录：默认目录 + 指针指向的自定义目录。
    /// 后者不能漏——用户把数据放在 D 盘时，指针文件在默认目录，
    /// 真正的 config.json 在 D 盘。
    /// </summary>
    private static IEnumerable<string> CandidateDirs()
    {
        yield return ConfigStore.DefaultDataDir;

        string custom = "";
        try
        {
            string anchor = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");
            if (File.Exists(anchor))
            {
                custom = File.ReadAllText(anchor, Encoding.UTF8).Trim();
            }
        }
        catch { }

        if (custom.Length > 0 && Path.IsPathFullyQualified(custom) &&
            !string.Equals(custom, ConfigStore.DefaultDataDir, StringComparison.OrdinalIgnoreCase))
        {
            yield return custom;
        }
    }

    /// <summary>
    /// 给自检用的可读摘要：丢文件时能立刻看出是哪一个。
    /// </summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        foreach (var (path, bytes) in _files.OrderBy(kv => kv.Key))
        {
            sb.AppendLine($"{(bytes is null ? "(无)" : bytes.Length + " B")}  {path}");
        }
        return sb.ToString();
    }
}
