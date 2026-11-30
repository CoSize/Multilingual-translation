using System.Text.RegularExpressions;

namespace LocalTranslator;

/// <summary>
/// 各家服务商的预设（接口地址 + 默认模型），以及从 API Key 格式推断服务商。
///
/// 这份清单现在主要给 KeyDiscovery 当"候选池"用：用户只填 Key，程序拿 Key
/// 挨家问一遍，谁能认出来就归谁。ById / ByUrl 则用于把配置里存着的地址
/// 反查回服务商名字，显示成"已连接 智谱 GLM · glm-4-flash"。
/// </summary>
internal static class Provider
{
    internal sealed record Preset(
        string Id,
        string Name,
        string Url,
        string Model,
        string? Hint = null);

    /// <summary>已知服务商。Url 用 /chat/completions 结尾的完整地址，与配置格式一致。</summary>
    public static readonly Preset[] All =
    {
        new("zhipu", "智谱 GLM",
            "https://open.bigmodel.cn/api/paas/v4/chat/completions", "glm-4-flash",
            "glm-4-flash 可免费使用"),

        new("deepseek", "DeepSeek",
            "https://api.deepseek.com/v1/chat/completions", "deepseek-chat"),

        new("siliconflow", "硅基流动",
            "https://api.siliconflow.cn/v1/chat/completions", "Qwen/Qwen2.5-7B-Instruct"),

        new("moonshot", "Moonshot / Kimi",
            "https://api.moonshot.cn/v1/chat/completions", "moonshot-v1-8k"),

        new("dashscope", "通义千问",
            "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", "qwen-plus",
            "必须用 compatible-mode 这条路径"),

        new("openai", "OpenAI",
            "https://api.openai.com/v1/chat/completions", "gpt-4o-mini"),
    };

    public static Preset? ById(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 从接口地址判断是哪家。按域名匹配，允许用户填了路径变体。
    /// </summary>
    public static Preset? ByUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        string u = url.ToLowerInvariant();

        if (u.Contains("bigmodel.cn")) return ById("zhipu");
        if (u.Contains("deepseek.com")) return ById("deepseek");
        if (u.Contains("siliconflow")) return ById("siliconflow");
        if (u.Contains("moonshot.cn")) return ById("moonshot");
        if (u.Contains("dashscope.aliyuncs.com")) return ById("dashscope");
        if (u.Contains("api.openai.com")) return ById("openai");

        return null;
    }

    /// <summary>
    /// 从 Key 的格式推断服务商。
    ///
    /// 只有智谱能可靠识别：它的 Key 是 `{id}.{secret}` 形式，中间带点、
    /// 且没有 sk- 前缀。其余多数厂商都是 sk- 开头（DeepSeek、Moonshot、
    /// 硅基流动、OpenAI……），仅凭 Key 无法区分，返回 null 表示"看不出来"，
    /// 由 KeyDiscovery 逐个接口实测。
    /// </summary>
    public static Preset? ByKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;

        string k = key.Trim();

        // sk- 家族：无法区分具体厂商，交给实测
        if (k.StartsWith("sk-", StringComparison.OrdinalIgnoreCase)) return null;

        // 智谱：id.secret，就一段点号分隔
        if (Regex.IsMatch(k, @"^[0-9a-zA-Z]{8,}\.[0-9a-zA-Z]{8,}$"))
            return ById("zhipu");

        return null;
    }
}
