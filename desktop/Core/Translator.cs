using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalTranslator;

/// <summary>
/// 翻译与语音合成都在 C# 侧发出：
/// 不受 WebView 的 CORS 限制，API Key 也不会进入页面 JS。
///
/// 说明：这里用的是「提示词驱动」的翻译 —— 把待译文本和目标语言写进 chat 请求，
/// 由大模型完成翻译，而不是调用专门的翻译 API。因此只要接口兼容 OpenAI 的
/// /chat/completions 格式，换任何模型都能用，翻译质量取决于模型本身。
/// </summary>
internal static class Translator
{
    private static readonly HttpClient Http = CreateHttp(useProxy: true);

    /// <summary>
    /// 访问本机服务用的客户端：禁用代理。
    /// 系统里配了 HTTP_PROXY / 企业代理时，127.0.0.1 的请求也会被转发出去，
    /// 结果就是本机模型服务连不上（表现为 502 或超时）。本地服务必须直连。
    /// </summary>
    private static readonly HttpClient LocalHttp = CreateHttp(useProxy: false);

    private static HttpClient CreateHttp(bool useProxy) =>
        new(new HttpClientHandler { UseProxy = useProxy })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };

    private const string SystemPrompt =
        "You are a professional translation engine. " +
        "Output ONLY the translated text. " +
        "Never add a preamble, heading, label, commentary, or note. " +
        "Never state which language you detected or which language you translated from. " +
        "No quotation marks around the result, no markdown code fences, no romanization, " +
        "no repetition of the source text. " +
        "Preserve the original line breaks, paragraph structure and formatting. " +
        "Translate naturally and idiomatically, keeping the original tone and register.";

    /// <summary>翻译。source 为 null 或空表示自动检测源语言。</summary>
    public static async Task<string> TranslateAsync(
        string text, string? source, string target, AppConfig cfg)
    {
        // 本机模型（如 Ollama、LM Studio）通常不校验身份，无需 Key；
        // 这样整套流程可以完全不联网、不申请任何 Key。
        bool isLocal = IsLocalEndpoint(cfg.ApiUrl);

        if (string.IsNullOrWhiteSpace(cfg.ApiKey) && !isLocal)
            throw new InvalidOperationException(
                "还没有设置 API Key，请点击右上角齿轮粘贴 Key；" +
                "如果用的是本机模型服务，可以在配置文件的接口地址里指向 127.0.0.1 开头的地址，这样不需要 Key");

        if (string.IsNullOrWhiteSpace(cfg.ApiUrl) || string.IsNullOrWhiteSpace(cfg.Model))
            throw new InvalidOperationException(
                "还没有检测到可用的服务商和模型，请打开设置重新粘贴 API Key");

        string instruction = string.IsNullOrWhiteSpace(source)
            ? $"Translate the following text into {target}. " +
              "The source language is detected automatically — " +
              "do not mention it, just output the translation:"
            : $"Translate the following text from {source} into {target}. " +
              "Output the translation only:";

        var payload = new
        {
            model = cfg.Model,
            messages = new object[]
            {
                new { role = "system", content = SystemPrompt },
                new { role = "user", content = $"{instruction}\n\n{text}" },
            },
            temperature = 0,
            stream = false,
        };

        using var doc = await PostJsonAsync(cfg.ApiUrl, payload, cfg.ApiKey, isLocal);

        var root = doc.RootElement;
        if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            throw new InvalidOperationException("接口返回格式异常，未找到翻译结果");

        var choice = choices[0];
        string content = ExtractContent(choice);

        if (string.IsNullOrWhiteSpace(content))
        {
            // 某些推理模型把正文放在 reasoning_content，或返回空
            throw new InvalidOperationException(
                "接口返回了空结果。若使用推理类模型，请换用普通的对话模型（如 deepseek-chat）");
        }

        if (choice.TryGetProperty("finish_reason", out var fr) &&
            fr.GetString() == "length")
        {
            content = content.TrimEnd() + "\n\n（原文较长，结果可能不完整，建议分段翻译）";
        }

        return Clean(content);
    }

    // ------------------------------------------------------- 供 KeyDiscovery 使用

    /// <summary>一次探测的结论。不抛异常，让调用方按状态码决定下一步试什么。</summary>
    internal sealed record ProbeResult(
        bool Ok, int Status, string Content, string Message, bool Quota);

    /// <summary>
    /// 用最便宜的一问一答验证「地址 + Key + 模型」这组参数真的能出正文。
    ///
    /// 只读 /models 不足以下结论：列表里常混着不能对话的模型（embedding、
    /// 需要单独申请的、按量计费未开通的），必须真发一次请求才算数。
    /// </summary>
    internal static async Task<ProbeResult> ProbeChatAsync(
        string url, string model, string apiKey, int timeoutSec = 20)
    {
        bool isLocal = IsLocalEndpoint(url);

        var payload = new
        {
            model,
            messages = new[] { new { role = "user", content = "Say OK." } },
            temperature = 0,
            stream = false,
            max_tokens = 8,
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
            req.Content = new StringContent(
                JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
            HttpClient client = isLocal ? LocalHttp : Http;
            using var resp = await client.SendAsync(req, cts.Token);

            string body = await resp.Content.ReadAsStringAsync();

            if (!resp.IsSuccessStatusCode)
            {
                int status = (int)resp.StatusCode;

                // 智谱等厂商用 429 表示"余额/资源包不足"，这类要单独识别：
                // 它说明 Key 和模型都是对的，只是没钱了。
                bool quota = status == 402 ||
                             (status == 429 && ContainsAny(body,
                                 "余额", "资源包", "充值", "quota", "insufficient",
                                 "balance", "arrears"));

                return new ProbeResult(false, status, "", DescribeError(resp.StatusCode, body), quota);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return new ProbeResult(false, 200, "", "返回的不是 OpenAI 兼容格式", false);

            var choice = choices[0];
            string content = ExtractContent(choice);

            // 推理模型正文可能在 reasoning_content，或因为 max_tokens 太小只回了空串；
            // 只要 chat 接口正常吐出了 message，就说明这组参数能用。
            bool ok = !string.IsNullOrWhiteSpace(content) ||
                      (choice.TryGetProperty("message", out var msg) &&
                       msg.ValueKind == JsonValueKind.Object);

            return new ProbeResult(ok, 200, content, ok ? "" : "接口返回了空结果", false);
        }
        catch (TaskCanceledException)
        {
            return new ProbeResult(false, 0, "", "请求超时", false);
        }
        catch (HttpRequestException ex)
        {
            return new ProbeResult(false, 0, "", "网络错误：" + ex.Message, false);
        }
        catch (JsonException)
        {
            return new ProbeResult(false, 200, "", "返回的内容不是 JSON", false);
        }
    }

    /// <summary>
    /// 用 API Key 拉取该服务商可用的模型列表。
    ///
    /// 走 OpenAI 兼容的 GET {base}/models，实测 DeepSeek、硅基流动、Moonshot、
    /// 智谱、通义（compatible-mode）都提供这个端点，因此填完 Key 就能自动发现
    /// 模型名，不必再让用户去文档里抄。
    /// </summary>
    /// <returns>模型 id 列表，按"适合翻译"的程度排过序</returns>
    public static async Task<List<string>> FetchModelsAsync(AppConfig cfg)
    {
        bool isLocal = IsLocalEndpoint(cfg.ApiUrl);
        if (string.IsNullOrWhiteSpace(cfg.ApiKey) && !isLocal)
            throw new InvalidOperationException("请先填写 API Key");

        var errors = new List<string>();
        bool sawAuthError = false;

        foreach (string url in DeriveModelsUrls(cfg.ApiUrl))
        {
            try
            {
                var ids = await TryFetchModelsAsync(url, cfg.ApiKey, isLocal);
                if (ids.Count > 0) return RankForTranslation(ids);
            }
            catch (ModelListException ex)
            {
                if (ex.Status is 401 or 403) sawAuthError = true;
                errors.Add($"{Shorten(url)} → {ex.Message}");
            }
            catch (Exception ex)
            {
                errors.Add($"{Shorten(url)} → {ex.Message}");
            }
        }

        // 是 Key 的问题就直说，别让用户以为是接口不支持
        if (sawAuthError)
        {
            throw new InvalidOperationException(
                "API Key 无效或没有读取模型列表的权限，请检查 Key 是否填错、是否已过期。\n" +
                string.Join("\n", errors));
        }

        throw new InvalidOperationException(
            "没能读到模型列表。可能是这个服务商不提供 /models 接口，" +
            "请按服务商文档手动填写模型名。\n" +
            string.Join("\n", errors));
    }

    /// <summary>
    /// 读一次指定地址的模型列表。供 KeyDiscovery 用来判断"这家接不接受这个 Key"。
    /// 超时给得比较短：各家 /models 都在毫秒级返回，慢的只可能是网络不通，
    /// 而这里要连试好几家，不能让一次卡住的请求拖垮整体体验。
    /// </summary>
    internal static async Task<List<string>> FetchModelsFromAsync(
        string url, string apiKey, int timeoutSec = 5)
        => await TryFetchModelsAsync(url, apiKey, IsLocalEndpoint(url), timeoutSec);

    /// <summary>带上 HTTP 状态码的异常，便于上层区分"Key 错了"和"接口没有"。</summary>
    internal sealed class ModelListException : Exception
    {
        public ModelListException(int status, string message) : base(message)
            => Status = status;

        public int Status { get; }
    }

    private static async Task<List<string>> TryFetchModelsAsync(
        string url, string apiKey, bool isLocal, int timeoutSec = 20)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        HttpClient client = isLocal ? LocalHttp : Http;
        using var resp = await client.SendAsync(req, cts.Token);

        string body = await resp.Content.ReadAsStringAsync();

        if (!resp.IsSuccessStatusCode)
            throw new ModelListException((int)resp.StatusCode, FirstLine(body));

        using var doc = JsonDocument.Parse(body);
        var ids = new List<string>();
        CollectModelIds(doc.RootElement, ids, depth: 0);

        return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// 从响应里递归收集模型 id。
    /// 各家结构不完全一样（OpenAI 是 data[].id，个别服务直接给数组或
    /// 用 models 字段），所以按"找对象里的 id/name 字符串"的方式宽松解析，
    /// 而不是硬编码某一种形状。
    /// </summary>
    private static void CollectModelIds(JsonElement el, List<string> into, int depth)
    {
        if (depth > 6 || into.Count > 500) return;

        switch (el.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in el.EnumerateArray())
                    CollectModelIds(item, into, depth + 1);
                break;

            case JsonValueKind.Object:
                // 优先看常见的 id 字段
                foreach (string key in new[] { "id", "model", "model_name", "name" })
                {
                    if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                    {
                        string s = v.GetString() ?? "";
                        if (LooksLikeModelId(s))
                        {
                            into.Add(s);
                            return;   // 这个对象已经取到 id，不必再往下钻
                        }
                    }
                }

                // 容器字段继续递归
                foreach (var prop in el.EnumerateObject())
                {
                    if (prop.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                        CollectModelIds(prop.Value, into, depth + 1);
                }
                break;
        }
    }

    /// <summary>排除明显不是模型名的字符串（URL、描述、空串等）。</summary>
    private static bool LooksLikeModelId(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 120) return false;
        if (s.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
        if (s.Contains(' ')) return false;
        return true;
    }

    /// <summary>
    /// 把"能翻译"的模型排在前面。
    /// 直接按服务商返回的顺序展示的话，列表里往往夹杂 embedding、tts、
    /// rerank 等完全不能对话的模型，用户很难挑。
    /// </summary>
    internal static List<string> RankForTranslation(List<string> ids)    {
        static int Score(string id)
        {
            string s = id.ToLowerInvariant();

            // 明确不能用于对话的，排到最后
            string[] exclude =
            {
                "embed", "embedding", "tts", "whisper", "dall-e", "image",
                "moderation", "rerank", "bge-", "m3e", "audio", "speech",
                "stable-diffusion", "flux", "sd3", "video", "ocr", "vl-",
            };
            if (exclude.Any(k => s.Contains(k))) return 100;

            int score = 50;

            // 推理类模型翻译会返回空内容（正文在 reasoning_content），
            // 提示用户优先选普通对话模型
            if (s.Contains("reasoner") || s.Contains("reasoning") || s.Contains("-r1")) score += 25;
            if (s.Contains("o1") || s.Contains("o3") || s.Contains("o4")) score += 25;

            // 常见的对话模型家族往前放
            if (s.Contains("chat")) score -= 20;
            if (s.Contains("instruct")) score -= 15;
            if (s.Contains("gpt-4o") || s.Contains("gpt-4.1") || s.Contains("gpt-4")) score -= 8;
            if (s.Contains("qwen") || s.Contains("deepseek") || s.Contains("glm")
                || s.Contains("moonshot") || s.Contains("kimi")) score -= 6;

            return score;
        }

        return ids.OrderBy(Score).ThenBy(x => x.Length).ToList();
    }

    /// <summary>从对话接口地址推出该服务商的模型列表端点（取第一个候选）。</summary>
    internal static string ModelsUrlFrom(string apiUrl)
    {
        var candidates = DeriveModelsUrls(apiUrl).ToList();
        return candidates.Count > 0 ? candidates[0] : "";
    }

    /// <summary>从对话接口地址推导 /models 端点，给出多个候选依次尝试。</summary>
    private static IEnumerable<string> DeriveModelsUrls(string apiUrl)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(apiUrl)) return list;

        string u = apiUrl.Trim().TrimEnd('/');

        // …/v1/chat/completions → …/v1/models
        foreach (string suffix in new[] { "/chat/completions", "/completions" })
        {
            if (u.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(u[..^suffix.Length] + "/models");
                break;
            }
        }

        // 已经是 …/models 就直接用
        if (u.EndsWith("/models", StringComparison.OrdinalIgnoreCase)) list.Add(u);

        // …/v1 → …/v1/models
        if (u.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) list.Add(u + "/models");

        // 只给了域名：常见两种都试
        if (!u.Contains("/v1", StringComparison.OrdinalIgnoreCase) &&
            !u.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
        {
            list.Add(u + "/v1/models");
            list.Add(u + "/models");
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Shorten(string url) =>
        url.Length <= 52 ? url : "…" + url[^50..];

    private static string FirstLine(string body)
    {
        string s = body.Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length <= 100 ? s : s[..100] + "…";
    }

    /// <summary>判断地址是否指向本机。本地模型服务无需 API Key，失败也更容易排查。</summary>
    private static bool IsLocalEndpoint(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (u.IsLoopback) return true;

        string host = u.Host.ToLowerInvariant();
        return host is "localhost" or "127.0.0.1" or "0.0.0.0" or "::1";
    }

    // ---------------------------------------------------------------- 内部工具

    private static async Task<JsonDocument> PostJsonAsync(
        string url, object payload, string apiKey, bool isLocal = false)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);

        // 本机服务不需要身份头；不加空 Bearer 也能少一类报错
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);

        req.Content = new StringContent(
            JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        // 本机模型在 CPU 上推理较慢，放宽超时；并且必须直连，不能被系统代理截走
        using var cts = new CancellationTokenSource(
            TimeSpan.FromSeconds(isLocal ? 180 : 60));

        HttpClient client = isLocal ? LocalHttp : Http;
        using var resp = await client.SendAsync(req, cts.Token);
        string body = await resp.Content.ReadAsStringAsync();

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(DescribeError(resp.StatusCode, body));

        try
        {
            return JsonDocument.Parse(body);
        }
        catch
        {
            string preview = body.Length > 160 ? body[..160] + "…" : body;
            throw new InvalidOperationException(
                "接口返回的不是合法 JSON，可能不是 OpenAI 兼容接口。响应片段：" + preview);
        }
    }

    private static string DescribeError(HttpStatusCode code, string body)
    {
        // 有些服务商（如智谱）用 429 表示"余额不足/没有资源包"，
        // 一律翻成"请求太频繁"会把人带偏。先看响应体里有没有额度关键词。
        bool looksLikeQuota = ContainsAny(body,
            "余额", "资源包", "充值", "quota", "insufficient", "balance", "arrears");

        string msg = code switch
        {
            HttpStatusCode.Unauthorized => "API Key 无效或已失效，请在设置中重新填写",
            HttpStatusCode.PaymentRequired => "账户余额不足，请前往服务商充值",
            HttpStatusCode.TooManyRequests when looksLikeQuota =>
                "账户额度不足或没有可用的资源包，请前往服务商充值",
            HttpStatusCode.TooManyRequests => "请求太频繁，请稍候再试",
            HttpStatusCode.Forbidden => "没有访问权限，请检查 Key 的权限或所在地区限制",
            HttpStatusCode.NotFound => ContainsAny(body, "model")
                ? "模型名不被支持"
                : "接口地址不存在",
            HttpStatusCode.BadRequest => "请求被拒绝，可能是模型名或参数不被支持",
            _ => looksLikeQuota
                ? "账户额度不足，请前往服务商充值"
                : $"请求失败（HTTP {(int)code}）",
        };

        try
        {
            using var errDoc = JsonDocument.Parse(body);
            var rootEl = errDoc.RootElement;

            // 兼容 { error: { message } } 与 { message } 两种常见形态
            if (rootEl.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object &&
                    err.TryGetProperty("message", out var m))
                {
                    string d = m.GetString() ?? "";
                    if (d.Length > 0) msg += " · " + Clip(d);
                }
            }
            else if (rootEl.TryGetProperty("message", out var m2))
            {
                string d = m2.GetString() ?? "";
                if (d.Length > 0) msg += " · " + Clip(d);
            }
        }
        catch
        {
            // 错误体不是 JSON，忽略
        }

        return msg;
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        if (string.IsNullOrEmpty(haystack)) return false;

        // 不少服务商把中文错误信息写成 \u4f59\u989d 这种转义形式，
        // 直接搜"余额"会漏掉，于是"额度不足"被误报成"请求太频繁"。
        string s = haystack.Contains("\\u", StringComparison.Ordinal)
            ? UnescapeUnicode(haystack)
            : haystack;

        foreach (string n in needles)
        {
            if (s.Contains(n, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string UnescapeUnicode(string s) =>
        Regex.Replace(s, @"\\u([0-9a-fA-F]{4})",
            m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    private static string Clip(string s) => s.Length > 120 ? s[..120] + "…" : s;

    private static string ExtractContent(JsonElement choice)
    {
        if (!choice.TryGetProperty("message", out var msg) ||
            msg.ValueKind != JsonValueKind.Object)
        {
            return "";
        }

        if (!msg.TryGetProperty("content", out var c))
        {
            // 少数接口把正文放在 reasoning_content
            if (msg.TryGetProperty("reasoning_content", out var rc))
                return rc.GetString() ?? "";
            return "";
        }

        // content 可能是字符串，也可能是分段数组
        if (c.ValueKind == JsonValueKind.String) return c.GetString() ?? "";

        if (c.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in c.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var t))
                    sb.Append(t.GetString());
            }
            return sb.ToString();
        }

        return "";
    }

    /// <summary>
    /// 清掉模型爱加的包装：markdown 代码块、引号、以及"译文："这类前缀。
    /// 换模型时这一步能挡掉大部分格式差异。
    /// </summary>
    private static string Clean(string s)
    {
        s = s.Trim();

        // ```lang\n ... \n```
        var fence = Regex.Match(s, @"^```[a-zA-Z0-9_-]*\s*\n(?<body>[\s\S]*?)\n?```\s*$");
        if (fence.Success) s = fence.Groups["body"].Value.Trim();

        // 整体被引号包住（中英文引号）
        if (s.Length > 1)
        {
            char a = s[0], z = s[^1];
            bool quoted = (a == '"' && z == '"') || (a == '\'' && z == '\'') ||
                          (a == '“' && z == '”') || (a == '「' && z == '」') ||
                          (a == '『' && z == '』');
            if (quoted) s = s[1..^1].Trim();
        }

        // 前缀："Translation: xxx" / "译文：xxx" / "中文：" 等
        var prefix = Regex.Match(s,
            @"^(?:translation|translated text|译文|翻译|中译英|英译中|结果)\s*[:：]\s*",
            RegexOptions.IgnoreCase);
        if (prefix.Success) s = s[prefix.Length..].Trim();

        // 模型有时会先报告"检测到 XX 语言"，把那类首个短句去掉。
        // 只处理明显属于"语言说明"的行，避免误删真正的译文。
        var lines = s.Split('\n');
        if (lines.Length > 1)
        {
            var first = lines[0].Trim();
            bool isLangNote =
                first.Length <= 80 &&
                Regex.IsMatch(first,
                    @"(detected|language|検出|语言|語言|언어|langue|sprache|idioma|язык)",
                    RegexOptions.IgnoreCase) &&
                Regex.IsMatch(first, @"[:：。.]|です|しました");

            if (isLangNote)
            {
                s = string.Join('\n', lines.Skip(1)).Trim();
            }
        }

        return s;
    }
}
