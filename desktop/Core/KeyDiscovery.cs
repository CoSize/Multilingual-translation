using System.Diagnostics;

namespace LocalTranslator;

/// <summary>
/// 只凭一个 API Key，找出「该用哪家的接口地址」和「该用哪个模型」。
///
/// 为什么要有这一层：原来的做法是让用户自己填接口地址 + 模型名，默认值又是
/// 某一家服务商的。用户拿别家的 Key 填进去，请求带着这个 Key 发到那家服务器，
/// 得到的是一句"API Key 无效"——真正的原因（地址填错了）完全看不出来。
/// 与其教用户去查文档，不如直接拿 Key 去各家问一遍，谁能认就归谁。
///
/// 判定方式是"实际可用"而不是"格式像"：
///   1. 并发请求各家的 GET /models，200 且有模型列表 = 这家接受这个 Key；
///   2. 每家用最可能合适的模型真发一次极短的对话，能返回正文才算通过。
/// 只做第 1 步不够——模型列表里常混着不能对话、需要单独申请或被限流的模型；
/// 而且有的服务商（如智谱）根本不提供这个端点，只能靠第 2 步认出来。
///
/// 两步都是并发的，整体耗时被压到"最慢的那一家"，而不是各家相加。
/// </summary>
internal static class KeyDiscovery
{
    internal enum DiscoverState
    {
        /// <summary>找到可用组合，可以直接翻译。</summary>
        Ok,

        /// <summary>Key 被服务商接受，但账户没有额度，暂时翻译不了。</summary>
        Quota,

        /// <summary>没有任何服务商接受这个 Key。</summary>
        Fail,
    }

    internal sealed record Outcome(
        DiscoverState State,
        string ProviderId,
        string ProviderName,
        string ApiUrl,
        string Model,
        string Message,
        string Detail,
        string[] Log);

    public static Task<Outcome> RunAsync(
        string? apiKey, string? preferredUrl = null, string? preferredModel = null,
        string? onlyProviderId = null)
        => new Session(apiKey, preferredUrl, preferredModel, onlyProviderId).RunAsync();

    // ================================================================= 一次检测

    private sealed class Session
    {
        private readonly string _key;
        private readonly string? _preferredUrl;
        private readonly string? _preferredModel;
        /// <summary>调试用：只测这家服务商，跳过其余候选。</summary>
        private readonly string? _onlyProviderId;

        private readonly List<string> _log = new();
        private readonly List<string> _rejected = new();     // 明确返回 401/403
        private readonly List<string> _unreachable = new();  // 连不上
        private readonly Stopwatch _sw = new();

        /// <summary>对话探测的完成序号，用来按"谁先回来"挑结论。</summary>
        private int _finished;

        private const int ModelsTimeoutSec = 5;
        private const int ChatTimeoutSec = 10;

        public Session(string? apiKey, string? preferredUrl, string? preferredModel,
                       string? onlyProviderId = null)
        {
            _key = (apiKey ?? "").Trim();
            _preferredUrl = preferredUrl;
            _preferredModel = preferredModel;
            _onlyProviderId = onlyProviderId;
        }

        public async Task<Outcome> RunAsync()
        {
            // ---------------- 0. 本地就能判断的问题，不必发请求 ----------------
            var bad = SanityCheck(_key);
            if (bad is not null) return Fail(bad.Value.Message, bad.Value.Detail);
            if (LooksForeign(_key) is { } foreign) return Fail(foreign.Message, foreign.Detail);

            var candidates = BuildCandidates();
            _log.Add("候选服务商: " + string.Join("、", candidates.Select(c => c.Name)));
            _sw.Start();

            // ---------------- 1. 并发读各家的 /models ----------------
            var probes = await Task.WhenAll(candidates.Select(ProbeModelsAsync));

            foreach (var p in probes)
            {
                _log.Add($"{p.Preset.Name} /models → {p.Describe()}");
                if (p.Ids.Count == 0)
                {
                    if (p.NetworkError) _unreachable.Add(p.Preset.Name);
                    else if (p.Status is 401 or 403) _rejected.Add(p.Preset.Name);
                }
            }

            // ---------------- 2. 对每家并发发一次真实对话 ----------------
            // 有模型列表的挑两个候选，没有的用服务商默认模型（覆盖智谱这类）。
            var jobs = new List<(Provider.Preset Preset, string Model)>();
            foreach (var p in probes)
            {
                // 连不上的就别再发对话了：只会再等一次超时，
                // 白白把"无效 Key"的反馈从 5 秒拖到 15 秒。
                // 注意判据是"网络错误"，不是 401/404——智谱这类
                // 不提供 /models 的服务商必须继续走对话探测。
                if (p.NetworkError) continue;

                foreach (string model in ModelsToTry(p))
                    jobs.Add((p.Preset, model));
            }

            if (jobs.Count == 0)
            {
                return Fail("没能确认这个 Key 属于哪家服务商",
                    "接口有响应，但没有任何模型可以试。请确认这个 Key 有调用对话模型的权限。");
            }

            var attempts = await Task.WhenAll(
                jobs.Select(j => ProbeChatAsync(j.Preset, j.Model)));

            // 先回来的优先：用户等待时间里，第一个可用组合就是答案。
            // 排序只为让日志和结论稳定，不代表"优先级"。
            foreach (var a in attempts.OrderBy(x => x.Order))
            {
                if (a.Probe.Ok) return Succeed(a.Preset, a.Model);

                if (a.Probe.Status is 401 or 403) _rejected.Add(a.Preset.Name);
                else if (a.Probe.Status == 0) _unreachable.Add(a.Preset.Name);
            }

            // 都没成功，但有人明确说"余额不足"：这时 Key 和模型其实都是对的
            var quota = attempts.OrderBy(x => x.Order).FirstOrDefault(x => x.Probe.Quota);
            if (quota is not null) return NoQuota(quota.Preset, quota.Model);

            return NoProviderAccepted();
        }

        // ------------------------------------------------------------ 候选排序

        /// <summary>
        /// 候选列表＝「用户以前手工配过的自定义地址」＋「能从 Key 格式认出来的」＋「其余已知服务商」。
        /// </summary>
        private List<Provider.Preset> BuildCandidates()
        {
            var list = new List<Provider.Preset>();

            // 用户手动在 config.json 里配过非预设地址（自建、本地、小众服务商）→ 优先尊重它
            if (!string.IsNullOrWhiteSpace(_preferredUrl) && Provider.ByUrl(_preferredUrl) is null)
            {
                list.Add(new Provider.Preset(
                    "custom", "当前配置的接口", _preferredUrl!, _preferredModel ?? ""));
            }

            // 智谱的 Key 是 id.secret 形式，能直接认出来
            if (Provider.ByKey(_key) is { } byKey) list.Add(byKey);

            foreach (string id in PreferredOrder(_key))
            {
                var preset = Provider.ById(id);
                if (preset is not null && list.All(x => x.Id != preset.Id)) list.Add(preset);
            }

            // 地址去重：自定义地址可能恰好等于某个预设
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = list.Where(p => seen.Add(p.Url)).ToList();

            // 调试：只保留指定的一家（custom 表示"只测自定义地址"）
            if (!string.IsNullOrWhiteSpace(_onlyProviderId))
            {
                string only = _onlyProviderId!.Trim();
                var filtered = result
                    .Where(p => p.Id.Equals(only, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (filtered.Count > 0) return filtered;
            }

            return result;
        }

        /// <summary>sk- 家族占了绝大多数，按用户量排；认得出格式的直接置顶。</summary>
        private static string[] PreferredOrder(string key)
        {
            if (key.StartsWith("sk-proj-", StringComparison.OrdinalIgnoreCase))
                return new[] { "openai", "deepseek", "siliconflow", "moonshot", "dashscope", "zhipu" };

            if (key.StartsWith("sk-", StringComparison.OrdinalIgnoreCase))
                return new[] { "deepseek", "siliconflow", "moonshot", "dashscope", "openai", "zhipu" };

            // 不带 sk- 前缀的，最可能是智谱（id.secret）或自建服务
            return new[] { "zhipu", "deepseek", "siliconflow", "moonshot", "dashscope", "openai" };
        }

        // ------------------------------------------------------------ 阶段一

        private sealed record ModelsProbe(
            Provider.Preset Preset, List<string> Ids, int Status, string Error, bool NetworkError)
        {
            public string Describe() =>
                Ids.Count > 0 ? $"{Ids.Count} 个模型"
                : NetworkError ? "连不上（" + Error + "）"
                : Status > 0 ? $"HTTP {Status}"
                : Error;
        }

        private async Task<ModelsProbe> ProbeModelsAsync(Provider.Preset preset)
        {
            string url = Translator.ModelsUrlFrom(preset.Url);
            if (string.IsNullOrWhiteSpace(url))
                return new ModelsProbe(preset, new List<string>(), 0, "地址格式无效", true);

            try
            {
                var ids = await Translator.FetchModelsFromAsync(url, _key, ModelsTimeoutSec);
                return new ModelsProbe(preset, ids, 200, "", false);
            }
            catch (Translator.ModelListException ex)
            {
                return new ModelsProbe(preset, new List<string>(), ex.Status, ex.Message, false);
            }
            catch (Exception ex)
            {
                return new ModelsProbe(preset, new List<string>(), 0, ex.Message, true);
            }
        }

        /// <summary>
        /// 每家最多试两个模型：有列表的按"适合翻译"排序取前两个；
        /// 没有列表的（智谱这类）用服务商默认模型。
        /// </summary>
        private static IEnumerable<string> ModelsToTry(ModelsProbe probe)
        {
            if (probe.Ids.Count > 0)
            {
                return PickModels(Translator.RankForTranslation(probe.Ids), probe.Preset)
                    .Take(2).ToList();
            }

            return string.IsNullOrWhiteSpace(probe.Preset.Model)
                ? Array.Empty<string>()
                : new[] { probe.Preset.Model };
        }

        /// <summary>
        /// 选模型：服务商自己的默认模型（已知能用）→ 便宜快的（flash/mini/7b…）→ 列表前几个。
        /// 翻译这种短任务用不上旗舰模型，而试错要花用户的时间。
        /// </summary>
        private static IEnumerable<string> PickModels(List<string> ranked, Provider.Preset preset)
        {
            static bool Light(string id)
            {
                string s = id.ToLowerInvariant();
                return s.Contains("flash") || s.Contains("mini") || s.Contains("turbo") ||
                       s.Contains("lite") || s.Contains("air") || s.Contains("-7b") ||
                       s.Contains("8b") || s.Contains("small") || s.Contains("chat");
            }

            var picks = new List<string>();

            if (!string.IsNullOrWhiteSpace(preset.Model) &&
                ranked.Contains(preset.Model, StringComparer.OrdinalIgnoreCase))
                picks.Add(preset.Model);

            picks.AddRange(ranked.Where(Light).Take(2));
            picks.AddRange(ranked.Take(3));

            return picks
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------ 阶段二

        private sealed record Attempt(
            Provider.Preset Preset, string Model, int Order, Translator.ProbeResult Probe);

        private async Task<Attempt> ProbeChatAsync(Provider.Preset preset, string model)
        {
            var r = await Translator.ProbeChatAsync(preset.Url, model, _key, ChatTimeoutSec);

            int order = Interlocked.Increment(ref _finished);
            _log.Add($"{preset.Name} · {model} → {(r.Ok ? "可用" : r.Message)}");
            return new Attempt(preset, model, order, r);
        }

        // ------------------------------------------------------------ 结论

        private Outcome Succeed(Provider.Preset preset, string model)
        {
            _sw.Stop();
            return new Outcome(
                DiscoverState.Ok, preset.Id, preset.Name, preset.Url, model,
                $"已连接 {preset.Name} · {model}",
                "翻译将通过这个模型完成。换 Key 或换服务商后会自动重新识别。",
                _log.ToArray());
        }

        /// <summary>
        /// Key 是对的、模型也能用，只是账户没额度。这种情况必须单独说清楚——
        /// 报成"Key 无效"会让用户去反复重填一个本来正确的 Key。
        /// </summary>
        private Outcome NoQuota(Provider.Preset preset, string model)
        {
            _sw.Stop();
            return new Outcome(
                DiscoverState.Quota, preset.Id, preset.Name, preset.Url, model,
                $"{preset.Name} 的 Key 有效，但账户没有可用额度",
                "地址和模型已经自动填好，去服务商控制台充值或领取免费额度后即可直接翻译。",
                _log.ToArray());
        }

        private Outcome NoProviderAccepted()
        {
            _sw.Stop();

            var rejected = _rejected.Distinct().ToList();
            var unreachable = _unreachable.Distinct().ToList();

            if (rejected.Count == 0 && unreachable.Count == 0)
            {
                return Fail(
                    "没能确认这个 Key 属于哪家服务商",
                    "接口有响应，但没有一个模型能真正对话。请确认这个 Key 有调用对话模型的权限，" +
                    "或换一个服务商的 Key 试试。");
            }

            if (rejected.Count == 0 && unreachable.Count > 0)
            {
                return Fail(
                    "连不上任何服务商",
                    "请求全部失败，请检查网络、系统代理或防火墙设置后重试。");
            }

            if (rejected.Count > 0 && unreachable.Count == 0)
            {
                return Fail(
                    "这个 Key 没有被任何服务商接受",
                    "常见原因：Key 复制不完整、已被删除或过期、或者复制成了别的东西（比如项目 ID）。" +
                    "请回服务商控制台确认这个 Key 仍然有效，再重新复制一次。");
            }

            // 有拒绝也有连不上：两种情况都要说，否则用户不知道该改 Key 还是改网络
            return Fail(
                "没能确认这个 Key 属于哪家服务商",
                $"{string.Join("、", rejected)} 都拒绝了这个 Key，"
                + $"而 {string.Join("、", unreachable)} 因网络原因没测到。"
                + "如果 Key 来自前者，说明 Key 本身有问题；如果来自后者，请先解决网络再重试。");
        }

        private Outcome Fail(string message, string detail)
        {
            _sw.Stop();
            _log.Add("结论: " + message);
            return new Outcome(DiscoverState.Fail, "", "", "", "",
                message, detail, _log.ToArray());
        }

        // ------------------------------------------------------------ 本地预检

        private static (string Message, string Detail)? SanityCheck(string key)
        {
            if (key.Length == 0)
            {
                return ("还没有填写 API Key",
                        "粘贴服务商控制台里的 Key 就行，接口地址和模型都不用手填。");
            }

            if (key.Length < 12)
            {
                return ("这个 Key 看起来没复制完整",
                        "完整的 Key 一般有 30 个字符以上，请回控制台重新复制一次。");
            }

            if (key.Any(char.IsWhiteSpace))
            {
                return ("这个 Key 里混进了空格或换行",
                        "多半是复制时多带上了空白字符，重新粘贴一次即可。");
            }

            // 只允许 Base64 / hex / JWT 常见的字符集
            if (!key.All(c => char.IsLetterOrDigit(c) || "-._~+/=:".Contains(c)))
            {
                return ("这个 Key 的格式不像接口密钥",
                        "常见的 Key 形如 sk-xxxxxx（多数厂商）或 xxxxxxxx.xxxxxxxx（智谱）。" +
                        "请确认复制的是 API Key，而不是账号、密码或项目编号。");
            }

            return null;
        }

        /// <summary>
        /// 有些厂商的 Key 格式一眼就能看出来，但它们的接口不是 OpenAI 兼容格式。
        /// 直接说明"不支持"，比让用户看六条 401 强。
        /// </summary>
        private static (string Message, string Detail)? LooksForeign(string key)
        {
            if (key.StartsWith("sk-ant-", StringComparison.OrdinalIgnoreCase))
            {
                return ("这是 Anthropic（Claude）的 Key",
                        "Claude 的官方接口不是 OpenAI 兼容格式，本工具无法直接使用。" +
                        "可以改用 OpenAI、DeepSeek、智谱、硅基流动等兼容服务商的 Key。");
            }

            if (key.StartsWith("AIza", StringComparison.Ordinal))
            {
                return ("这是 Google AI Studio 的 Key",
                        "Gemini 的官方接口不是 OpenAI 兼容格式，本工具无法直接使用。" +
                        "可以改用 OpenAI、DeepSeek、智谱、硅基流动等兼容服务商的 Key。");
            }

            return null;
        }
    }
}
