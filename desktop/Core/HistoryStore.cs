using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalTranslator;

/// <summary>一条翻译记录。原文和译文都存全文，方便回看时不用重新翻一遍。</summary>
public sealed class HistoryItem
{
    public string Id { get; set; } = "";
    public DateTimeOffset Time { get; set; }

    /// <summary>源语言代码；"auto" 表示当时用的是自动检测。</summary>
    public string SourceLang { get; set; } = "auto";
    public string TargetLang { get; set; } = "en";

    public string SourceText { get; set; } = "";
    public string ResultText { get; set; } = "";
}

/// <summary>
/// 翻译历史，存成数据目录下的 history.json。
///
/// 为什么用 JSON 而不是 SQLite：记录量被上限钉死在 200 条，
/// 读的时候整个文件一次读进内存也就几十 KB，为此引入一个数据库引擎
/// 反而让"单文件程序"这个卖点站不住。真需要检索时再说。
///
/// 所有写操作都走"写临时文件 → 原子替换"，避免掉电或崩溃时
/// 留下一个截断的 JSON，导致历史记录整个读不出来。
/// </summary>
public static class HistoryStore
{
    /// <summary>最多保留多少条。超出的从最旧的开始丢。</summary>
    public const int MaxItems = 200;

    /// <summary>
    /// 单条文本的长度上限。极长的输入（整篇文档）会让历史文件迅速膨胀，
    /// 而这种记录回看时也没法用——截断保存，前面留足够多的上下文。
    /// </summary>
    private const int MaxTextChars = 20000;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private sealed class FileModel
    {
        public List<HistoryItem> Items { get; set; } = new();
    }

    public static List<HistoryItem> Load()
    {
        try
        {
            if (!File.Exists(ConfigStore.HistoryPath)) return new List<HistoryItem>();

            var model = JsonSerializer.Deserialize<FileModel>(
                File.ReadAllText(ConfigStore.HistoryPath, Encoding.UTF8), JsonOpts);

            var items = model?.Items ?? new List<HistoryItem>();

            // 手工改坏的文件（缺字段、重复 id）不该让界面崩掉，就地修一遍
            return items
                .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Id))
                .GroupBy(x => x.Id)
                .Select(g => g.First())
                .Take(MaxItems)
                .ToList();
        }
        catch
        {
            return new List<HistoryItem>();
        }
    }

    /// <summary>
    /// 追加一条记录并返回最新列表。
    ///
    /// 去重规则：跟最新一条内容完全相同就不重复记，只把时间更新成现在。
    /// 用户常对同一段文字反复点翻译（换语言、或者手滑），
    /// 历史里堆十条一模一样的记录没有任何意义。
    /// </summary>
    public static List<HistoryItem> Add(HistoryItem item)
    {
        var list = Load();

        if (list.Count > 0)
        {
            var head = list[0];
            if (head.SourceText == item.SourceText &&
                head.ResultText == item.ResultText &&
                head.SourceLang == item.SourceLang &&
                head.TargetLang == item.TargetLang)
            {
                head.Time = item.Time;
                Save(list);
                return list;
            }
        }

        list.Insert(0, item);

        if (list.Count > MaxItems)
            list.RemoveRange(MaxItems, list.Count - MaxItems);

        Save(list);
        return list;
    }

    public static List<HistoryItem> Delete(string id)
    {
        var list = Load();
        list.RemoveAll(x => x.Id == id);
        Save(list);
        return list;
    }

    public static void Clear() => Save(new List<HistoryItem>());

    private static void Save(List<HistoryItem> items)
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.DataDir);

            string tmp = ConfigStore.HistoryPath + ".tmp";
            string json = JsonSerializer.Serialize(new FileModel { Items = items }, JsonOpts);

            File.WriteAllText(tmp, json, new UTF8Encoding(false));

            // File.Move(overwrite) 在同一卷上是原子替换；
            // 跨卷会退化成复制+删除，但仍然比直接覆写原文件安全。
            File.Move(tmp, ConfigStore.HistoryPath, overwrite: true);
        }
        catch
        {
            // 历史记录写失败不该影响翻译本身
        }
    }

    /// <summary>按上限截断文本，并在末尾标一句，免得用户以为原文就这么短。</summary>
    public static string Clip(string s) =>
        s.Length <= MaxTextChars
            ? s
            : s[..MaxTextChars] + "\n…（原文过长，仅保存前 " + MaxTextChars + " 字符）";
}
