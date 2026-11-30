# desktop/Core/ — 翻译引擎与数据层

六个文件，**不引用 `System.Windows.Forms`**。界面怎么变都不影响这里，
所以翻译逻辑和识别逻辑可以独立验证。

| 文件 | 行数 | 职责 |
| :--- | ---: | :--- |
| `Translator.cs` | 626 | 发翻译请求、清洗模型输出、把错误翻译成人话 |
| `AppConfig.cs` | 512 | 配置读写、DPAPI 加密 Key、开机自启、数据目录指针与迁移 |
| `KeyDiscovery.cs` | 420 | 只凭 Key 识别服务商与模型 |
| `HistoryStore.cs` | 151 | 翻译历史，200 条上限、去重、原子替换 |
| `DataSnapshot.cs` | 136 | 自检前给用户数据拍快照，`finally` 里无条件还原 |
| `Provider.cs` | 92 | 各家服务商预设、从地址或 Key 格式反查归属 |

## Translator.cs — 翻译请求

请求在 **C# 侧**用 `HttpClient` 发出，原因有两条：

- 绕开 WebView 的 CORS 限制
- **API Key 不进页面 JavaScript**，页面拿不到你的 Key

翻译由提示词驱动——把文本和目标语言写进一次普通对话请求，
而不是调用某个"翻译专用 API"。所以换服务商只影响译文质量和速度，功能本身不受影响。

输出清洗是这里比较脏的一块：模型有时会把译文包在「好的，以下是翻译：」里、
有时加引号、有时保留 markdown 标记。这些都在这儿剥掉。

## KeyDiscovery.cs — 只凭 Key 认出是哪家

这一层存在的理由：原来的做法是让用户自己填接口地址 + 模型名，
默认值又常常对不上，于是"填了 Key 却报错"成了最高频的求助。

现在的做法是**拿 Key 去实测**，不猜：

1. **并发读各家模型列表**（`GET {base}/models`，不消耗额度）。
   谁返回 200 且有模型，就说明这家认这个 Key。
2. **并发真发一次极短对话**。模型列表里混着大量不能对话的模型
   （embedding、需单独申请、未开通计费），只有拿到回复才算通过。
   这一步同时覆盖**不提供 `/models` 的服务商**（例如智谱），直接试它的默认模型。
3. 两步都并发，总耗时约等于"最慢的那一家"，通常 2～6 秒；无效 Key 约 6 秒出结论。

**模型名不写死**：服务商提供 `/models` 就动态读取，按"适合翻译"排序
（`chat` / `instruct` 优先，`embedding` / `tts` / `rerank` 排到最后并灰显），
再挑合适的真发一次请求验证。服务商上新模型不需要改代码。

## AppConfig.cs — 配置与 Key

Key 用 Windows **DPAPI**（`ProtectedData`）加密后存进 `config.json`，
只有当前 Windows 账户能解开。换账户或换机器都解不开——这也是为什么
文档里反复提醒"顺手把 Key 记在别处"。

数据目录可以搬到别的盘。为了读配置前先知道数据在哪，
`%APPDATA%\LocalTranslator\datadir.txt` 是唯一的固定落点，里面只写一行绝对路径。
指针文件损坏、内容为空、不是绝对路径——**任何一种情况都退回默认目录**，
而不是报错退出。路径写坏了顶多回到默认位置，不该让程序起不来。

## HistoryStore.cs — 翻译历史

明文 JSON，结构简单到不值得上数据库：

```json
{ "items": [
  { "id": "...", "time": "2026-11-30T09:35:12+08:00",
    "sourceLang": "zh", "targetLang": "en",
    "source": "...", "target": "..." }
]}
```

三个刻意的处理：

- **重复翻译同一段不堆记录** —— 跟最新一条内容完全相同就只更新时间
- **超长文本截断保存** —— 单条上限 2 万字符，末尾标注"原文过长，仅保存前 N 字符"
- **原子替换** —— 先写临时文件再 `Move`，中途崩溃不会留下半个 JSON

明文存储是有意的：历史是为了回看方便，加了密反而没法排查问题。
在意的话在设置里关掉这个功能，关闭时会同时清空已有记录。

## DataSnapshot.cs — 自检的兜底

所有 `--test-*` / `--capture` / `--install-capture` 这类入口都会真的动东西：
搬数据目录、删快捷方式、改注册表。每个入口自己都写了还原，
但**依赖"每个入口都记得还原"这件事本身不可靠**——历史上漏过不止一次，
最严重的一次把用户真实的 API Key 和翻译历史清空了。

所以在这一层再兜一道：

```
Main()
  if (IsDebugRun(args)) { ConfigStore.Initialize(); snap = DataSnapshot.Capture(); }
  try     { RunCore(args); }          // 里面随便怎么折腾
  finally { snap?.Restore(); }        // 无论从哪条 return 退出、有没有抛异常
```

只覆盖三个文件：`config.json`、`history.json`、`datadir.txt`。
WebView2 缓存故意不管——它随时能重建，体积大，而且经常被浏览器进程占用。
连**修改时间**都一并写回，否则跑一次自检，用户会发现配置文件"修改日期"变了。

两个刻意的例外：

- **正常启动不拍快照**。不带调试参数的路径不该有任何多余磁盘读写。
- **`--install` / `--uninstall` / `--install-silent` 不算调试**。它们是用户的真实操作，
  写进去的数据指针、快捷方式、自启项都必须留下。
  （`--install-capture` 是另一回事：它只是模拟安装来截图，所以要拍快照。）

## Provider.cs — 服务商清单

各家预设（接口地址 + 默认模型），以及从 Key 格式反查归属。
现在主要给 `KeyDiscovery` 当"候选池"用。

清单里的六家都能被自动识别：

| 服务商 | 默认尝试的模型 | 备注 |
| :--- | :--- | :--- |
| DeepSeek | `deepseek-chat` | |
| 智谱 GLM | `glm-4-flash` | 有免费档；不提供 `/models`，靠对话探测 |
| 硅基流动 | `Qwen/Qwen2.5-7B-Instruct` | 聚合平台，一个 Key 能调上百个模型 |
| Moonshot / Kimi | `moonshot-v1-8k` | |
| 通义千问 | `qwen-plus` | 走 `compatible-mode` 路径 |
| OpenAI | `gpt-4o-mini` | 国内直连常需代理 |

判断标准是**接口格式**，不是模型名字：任何兼容 OpenAI `/chat/completions` 的服务商都能用。
