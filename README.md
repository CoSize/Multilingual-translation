<div align="center">

# 多语言翻译

**按一下快捷键就出现的翻译小窗 · 只填一个 API Key，接口和模型全部自动识别**

[![License: MIT](https://img.shields.io/badge/license-MIT-2c6ff7.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078d4.svg)](#系统要求)
[![.NET](https://img.shields.io/badge/.NET-10-512bd4.svg)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Size](https://img.shields.io/badge/size-1.8%20MB-16a34a.svg)](release/Install%20LocalTranslator.exe)

<img src="docs/images/main.png" width="440" alt="主界面：输入中文，右侧显示英文译文">

</div>

---

## 这是什么

一个常驻 Windows 托盘的翻译小工具。按 `Ctrl + Alt + T` 随时唤出一个小窗，
输入或粘贴文本，`Ctrl + Enter` 拿到译文，再按一次收起。

和同类工具相比只做了一件不同的事：**你只需要粘贴一个 API Key**。
不用填接口地址，不用查文档找模型名，也不用纠结"我用的是哪家"——
程序拿你的 Key 去实测，接上哪家就用哪家，通常 2～6 秒出结果。

> 不内置任何 Key。你用自己的 Key，请求直接发往你自己选的服务商，不经过任何中转。

---

## 三步用起来

### 1. 拿到安装包

仓库里 `release/` 下有两个文件，都已经是编译好的，
**clone 下来就能用，不用装开发工具、不用自己构建**：

| 文件 | 用途 |
| :--- | :--- |
| `Install LocalTranslator.exe` | **点这个安装** |
| `Uninstall LocalTranslator.exe` | 以后想卸载又找不到程序在哪时，点它 |

装好之后日常用桌面或开始菜单的快捷方式，不用再碰这两个文件。

### 2. 双击安装

跟着向导走两步——装到哪、数据放哪，其余保持默认即可。

<img src="docs/images/installer.png" width="440" alt="安装向导第一步：选择安装位置">
<img src="docs/images/installer-2.png" width="440" alt="安装向导第二步：数据位置与快捷方式、启动选项">

装完关掉向导，翻译窗口会自动打开。装好后你会得到：

```
%LOCALAPPDATA%\Programs\LocalTranslator\
├── LocalTranslator.exe            日常使用（也可以直接用桌面快捷方式）
└── Uninstall LocalTranslator.exe  卸载
```

同时会做四件事，让程序像个正经软件那样能被找到、也能被干净删掉：

- 桌面 + 开始菜单各一个启动快捷方式
- 开始菜单里再放一个「卸载 多语言翻译」
- 登记进 `设置 → 应用`，和别的软件一样从那里卸载
- 开机自启（可以在设置里关）

### 3. 填一个 Key

设置面板里只有一个输入框。粘贴 Key，停手约半秒自动开始识别：

<img src="docs/images/settings.png" width="440" alt="设置面板：只有 API Key 输入框和识别状态">

| 状态 | 显示 | 你要做什么 |
| :--- | :--- | :--- |
| ✅ | 已连接 DeepSeek · deepseek-chat | 直接翻译，「保存」即可 |
| ⚠ | Key 有效，但账户没有可用额度 | Key 是对的，去服务商充值或用免费额度 |
| ❌ | 这个 Key 没有被任何服务商接受 | 重新复制，或换一家的 Key |

失败时**不会保存**这个 Key，面板留在原地让你直接改——免得存一个连不上、却每天报错的配置。

> 💡 **顺手把 Key 记在别处**（密码管理器、备忘录都行）。它加密存在本机，
> 只有你这台电脑这个账户能解开。换机器、重装系统、或者卸载时删了数据，
> 都拿不回来——只能去服务商后台重新复制一个。

**不知道去哪申请 Key？** 这些都是 OpenAI 兼容接口，注册后就能拿 Key：

| 服务商 | 特点 |
| :--- | :--- |
| DeepSeek | 便宜，新账号通常有赠送额度 |
| 智谱 GLM | `glm-4-flash` 有免费档，适合先试试 |
| 硅基流动 | 聚合平台，一个 Key 能调上百个模型 |
| Moonshot / Kimi、通义千问、OpenAI | 同样支持 |

不兼容的：Claude / Gemini 的**原生**接口（不是 OpenAI 格式），以及百度翻译、腾讯翻译君
这类翻译专用接口。填进去会当场告诉你原因。

> 想接自建服务或本机 Ollama？界面刻意没留地址框，确有需要时改 `config.json`
> 的 `apiUrl` 和 `model` 两个字段（位置见[怎么管理](#怎么管理)）。

---

## 日常怎么用

| 操作 | 说明 |
| :--- | :--- |
| `Ctrl + Alt + T` | 唤出 / 收起窗口（可改） |
| `Ctrl + Enter` | 翻译，全窗口生效，不必点按钮 |
| `Esc` | 收起窗口 |
| 语言下拉框 | 源语言可「自动检测」，目标语言 26 选 1 |
| 中间 ⇄ | 交换源语言与目标语言 |
| 时钟按钮 | 打开翻译历史 |
| 图钉按钮 | 窗口置顶 |
| 复制按钮 | 复制译文到剪贴板 |
| 托盘图标右键 | 设置 / 显示 / 退出 |

窗口大小和位置会记住（默认 480 × 448，最小 390 × 320，可自由拖动缩放）。
如果置顶和失焦隐藏同时开启，置顶只在窗口显示期间有意义——界面里会写明这个关系，
免得你以为是坏的。

### 翻译历史

每翻一次自动记一条：原文、译文、语言对、时间。最多 200 条，超出从最旧的开始丢。
点标题栏的时钟按钮打开：

<img src="docs/images/history.png" width="440" alt="翻译历史：每条显示语言对、时间和原文/译文摘要">

- **点任意一条** → 原文、译文、当时的语言对一起填回编辑区，不是只填原文让你重翻
- **右上角 ×** → 删这一条（鼠标移上去才出现，不刷一片叉）
- **清空** → 点一次变「确认清空？」，4 秒内再点才生效，防手滑

三个细节：重复翻译同一段不会堆记录（只更新时间）；超长文本单条上限 2 万字符，
末尾标注"原文过长，仅保存前 N 字符"；可以整个关掉，关掉时同时清空已有记录。

---

## 怎么管理

所有设置都在**托盘图标右键 → 设置**，以及标题栏的齿轮按钮里。

| 想改什么 | 在哪改 | 现有数据会怎样 |
| :--- | :--- | :--- |
| 换 API Key | 设置 → 重新粘贴 | 旧 Key 被覆盖 |
| 换数据存储位置 | 设置 → 存储位置 → 更改 | Key 和历史**一起搬过去**，不会丢 |
| 换唤出快捷键 | 设置 → 唤出快捷键 → 按新组合 | 冲突会先提示，不会存一个按不出来的 |
| 窗口置顶 / 失焦隐藏 / 开机自启 | 设置 → 三个独立开关 | 不影响已有数据 |
| 记录 / 不记录翻译历史 | 设置 → 记录翻译历史 | 关掉时**清空已有记录** |
| 桌面图标误删了 | 设置 → 桌面快捷方式 → 创建 | 只重建图标，不动任何数据 |
| 换程序安装位置 | 重新运行安装向导，选新位置 | Key 和历史不受影响 |

### 换数据位置时会发生什么

设置里点「更改」，选个新文件夹：

- 现有 `config.json` 和 `history.json` **一起搬过去**
- 搬之前**逐字节校验**，确认新位置文件完整才删旧的
- 目标目录里已有**别的程序的** `config.json` 时会拒绝——你随手选 `D:\工作文档`
  而那里正好有同名文件，覆盖就是在毁数据

搬回默认位置：把「数据存储位置」改回默认目录即可。

### 东西都存在哪

程序把三类东西分开放，**能不能改不一样**：

| 内容 | 位置 | 能改吗 |
| :--- | :--- | :--- |
| 程序本体 | `%LOCALAPPDATA%\Programs\LocalTranslator\` | 只在安装时；之后重跑向导可换 |
| 配置 + 翻译历史 | `%APPDATA%\LocalTranslator\` | 随时改（见上） |
| 界面缓存 | `%LOCALAPPDATA%\LocalTranslator\` | 不用管，可随时删，会自动重建 |

设置面板底部会把前两项显示出来，安装位置只读、数据位置带「更改」按钮：

<img src="docs/images/storage.png" width="440" alt="设置面板底部：翻译历史开关与数据/安装位置">

> 如果你把数据改到了 D 盘，程序靠 `%APPDATA%\LocalTranslator\datadir.txt` 这个
> 小指针文件记住真实位置。**别手动删它**，否则程序会当成新装的。手动挪文件程序也不会跟着搬，
> 它只认指针里写的路径。

---

## 怎么删干净

### 四个卸载入口，任选一个

装完之后不用记路径，下面任何一处都能卸载：

| 入口 | 怎么找 |
| :--- | :--- |
| **开始菜单** | 搜「多语言翻译」→ 点「卸载 多语言翻译」 |
| **设置 → 应用** | 在应用列表里找「多语言翻译」→ 卸载 |
| **程序目录** | `%LOCALAPPDATA%\Programs\LocalTranslator\` 里的 `Uninstall LocalTranslator.exe` |
| **release 目录** | 下载来的那个 `Uninstall LocalTranslator.exe` |

> 最后一条是给"已经找不到程序装哪了"准备的——下载的那两个文件是一对，
> Install 用来装，Uninstall 用来卸，都存在同一个文件夹里。

卸载界面会列出将被删除的内容，其中**配置与翻译历史可以取消勾选保留**——
保留的话，下次重新安装后 Key 和历史都还在。

> ⚠️ **取消勾选才有保留。** 默认是删除。一旦勾着删除卸载，Key 就找不回来了——
> 它用 Windows DPAPI 加密存储，只有原来那个账户能解开，程序不保留任何副本，
> 也没法"忘记密码找回"。卸载前想清楚，或者先把 Key 记在别处。

删除顺序是先断自启和快捷方式、再删数据、最后删程序文件，
不会留下"程序删了但快捷方式还指着一个不存在的 exe"。卸载器最后会把自己也删掉。

### 删完之后，这七处都应该没了

卸载器会清这七处。如果哪一处还在，说明有东西没删干净：

| # | 位置 | 里面是什么 |
| :--- | :--- | :--- |
| 1 | `%LOCALAPPDATA%\Programs\LocalTranslator\` | 程序本体（整个目录消失） |
| 2 | `%APPDATA%\LocalTranslator\` | 配置、历史、数据目录指针 |
| 3 | `%LOCALAPPDATA%\LocalTranslator\` | 界面缓存（WebView2 + html） |
| 4 | 桌面 `多语言翻译.lnk` | 桌面快捷方式 |
| 5 | 开始菜单 `多语言翻译.lnk` | 开始菜单启动项 |
| 6 | 开始菜单 `卸载 多语言翻译.lnk` | 开始菜单卸载项 |
| 7 | 注册表两处：`…\CurrentVersion\Run` 下的 `LocalTranslator`，以及 `…\CurrentVersion\Uninstall\LocalTranslator` | 开机自启 + 系统应用列表登记 |

自查方法：

- 前 3 项：把路径粘进资源管理器地址栏，**应该都打不开**
- 第 4–6 项：桌面和开始菜单里搜「多语言翻译」，**应该搜不到**
- 第 7 项：`设置 → 应用` 里搜「多语言翻译」，**应该搜不到**

> 第 2 项要特别注意：如果你的数据目录改到过 D 盘，卸载器会顺着指针文件把 D 盘那份
> 也清掉。想保留就取消勾选"删除配置与历史"。

### 想彻底不留痕

- 卸载时**不要**取消勾选"删除配置与历史"
- 如果之前手动挪过数据文件，检查你挪去的地方还有没有 `config.json` / `history.json`
- 备份过的 Key 记得自己处理（程序不会外传，但你自己存哪它管不着）

### 卸载器打不开怎么办

极少数情况（文件损坏、被杀软拦）可以手动清理，按上面七处依次删干净即可。
删之前先退出程序：托盘图标右键 → 退出。

---

## 出问题了

<details>
<summary><b>一直提示 Key 无效</b></summary>

先看设置面板里的完整提示，它会区分三种情况：

- **这个 Key 没有被任何服务商接受** —— Key 已删除/过期，或复制成了项目 ID 之类的东西
- **连不上任何服务商** —— 网络、系统代理或防火墙
- **XX 都拒绝了，而 OpenAI 因网络原因没测到** —— 国内直连 `api.openai.com` 常常不通，
  这时不能断定 Key 有问题

也可以用命令行单独验证，结论会写进 `discover.txt`：

```bash
LocalTranslator.exe --discover "<你的 Key>"
```
</details>

<details>
<summary><b>Key 有效但没有额度</b></summary>

服务商侧的额度问题，与工具无关。智谱的 `glm-4-flash` 有免费额度，
DeepSeek 新账号通常也有赠送额度，用完需要充值。配置已经自动填好，充值后无需重新设置。
</details>

<details>
<summary><b>模型名不被支持</b></summary>

说明这家服务商的模型列表变了（下线旧模型、改名）。重新粘贴一次 Key 让它重新识别，
或看控制台里现在的模型名，写进 `config.json` 的 `model` 字段。
</details>

<details>
<summary><b>快捷键按了没反应</b></summary>

打开设置看快捷键区域：如果显示"这个组合已被其他程序占用"，点推荐的组合即可。
保存时会先试注册，冲突的组合不会被存下来。
</details>

<details>
<summary><b>长文本译文不完整</b></summary>

模型有单次输出上限，超长文本会被截断并给出提示。建议分段翻译，或换上下文更长的模型。
</details>

<details>
<summary><b>窗口不见了</b></summary>

它常驻托盘。点任务栏通知区域的图标，或按一次快捷键。
</details>

<details>
<summary><b>改了数据目录，配置怎么没跟过来</b></summary>

在设置里改会自动搬。如果是手动改 `datadir.txt` 或直接挪文件，程序不会自动搬——
它只认指针里写的路径。想搬回默认位置，在设置里把「数据存储位置」改回默认目录即可。
</details>

<details>
<summary><b>翻译历史会不会被别人看到</b></summary>

`history.json` 是明文 JSON，同一台电脑上其他账户读不到（各自的 `%APPDATA%` 分开），
但如果别人能登录你的账户就能看到。在意的话在设置里关掉「记录翻译历史」，会同时清空。
</details>

---

## 给开发者

### 自己构建

只在改了代码之后需要。需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)：

```bash
cd desktop
build.bat
```

产物覆盖 `release/` 下的 `Install` 和 `Uninstall` 两个文件（同一份二进制复制两份），
提交后别人 pull 下来就能直接装。

只想跑起来调试：`dotnet build -c Release`，产物在
`build/out/Release/net10.0-windows/`（不带 RID 子目录，不进仓库），
双击里面的 `LocalTranslator.exe` 即可，不必走安装流程。

> 注意 `build.bat` 的产物位置不同——它在 `build/out/Release/net10.0-windows/win-x64/`。
> 验证源码改动时先看一眼文件时间戳，别拿着旧产物排查了半天。

不想装 .NET 运行时：`desktop/build-standalone.bat` 生成自包含版，约 70 MB，双击即用。

### 目录结构

```
LocalTranslator-github/
├── desktop/
│   ├── Core/            翻译引擎与数据，不依赖界面
│   │   ├── Translator.cs      翻译请求、输出清洗
│   │   ├── KeyDiscovery.cs    只凭 Key 识别服务商与模型
│   │   ├── Provider.cs        服务商预设、从地址/Key 格式反查归属
│   │   ├── HistoryStore.cs    翻译历史读写
│   │   ├── AppConfig.cs       配置读写、DPAPI 加密、数据目录迁移
│   │   └── DataSnapshot.cs    自检前给用户数据拍快照，退出时无条件还原
│   ├── App/             主程序
│   │   ├── Program.cs         入口、按文件名判定模式、快照兜底
│   │   ├── SelfTests.cs       命令行自检
│   │   ├── MainForm.cs        窗口、热键、托盘、缩放
│   │   ├── MainForm.Messages.cs   消息处理
│   │   ├── MainForm.SelfTests.cs  界面自检
│   │   └── Native.cs          Win32 互操作声明
│   ├── Setup/           安装与卸载
│   │   ├── Installer.cs       安装/卸载逻辑（唯一实现）
│   │   ├── InstallForm.cs     安装向导（WebView2 + HTML）
│   │   └── UninstallForm.cs   卸载界面（原生自绘，不依赖 WebView2）
│   ├── web/             界面
│   │   ├── index.html         主界面、语言表、交互逻辑
│   │   └── install.html       安装向导界面
│   ├── mock_provider.py 本地 mock 服务商，用于回归测试识别链路
│   ├── build.bat        构建 → release/ 下的安装器与卸载器
│   └── build-standalone.bat   自包含版
├── release/             安装器 + 卸载器（随仓库提交）
├── docs/                设计文档与截图
└── build/               构建中间产物（已 gitignore）
```

**每个目录都有自己的 README**，说明里面每个文件干什么、为什么这样分：

| 目录 | 讲什么 |
| :--- | :--- |
| [desktop/](desktop/) | 源码总览、依赖方向、改代码从哪进 |
| [desktop/Core/](desktop/Core/) | 翻译请求、Key 识别、配置加密、历史、快照兜底 |
| [desktop/App/](desktop/App/) | 窗口、热键、托盘、无边框拖缩、消息路由 |
| [desktop/Setup/](desktop/Setup/) | 安装流程、路径校验、四个卸载入口、删除顺序 |
| [desktop/web/](desktop/web/) | 界面为什么用 HTML、怎么打进 exe、和 C# 怎么通信 |
| [docs/](docs/) | 设计文档的章节索引、截图说明、改文档的注意事项 |
| [release/](release/) | 分发文件怎么来的、为什么不放第三个 |

### 一个 exe，三种模式

`release/` 里的 `Install` 和 `Uninstall` **字节完全相同**，程序按**自己的文件名**
决定做什么：

| 文件名开头 | 模式 |
| :--- | :--- |
| `install` | 打开安装向导 |
| `uninstall` | 打开卸载界面（安装时复制一份进程序目录） |
| 其他 | 正常启动翻译窗口 |

安装不只是复制改名——`Installer.cs` 那套路径校验只有一份实现，装和卸用的是同一套规则。
显式参数（`--install` / `--uninstall`）优先于文件名。

### 识别是怎么做的

不是靠 Key 格式瞎猜（多数厂商都是 `sk-xxxx`，猜不出来），而是拿 Key 去实测：

1. **并发读各家模型列表**（`GET {base}/models`，不消耗额度）。谁返回 200 且有模型，
   就说明这家认这个 Key。
2. **并发真发一次极短对话**。模型列表里混着大量不能对话的模型（embedding、需单独申请、
   未开通计费），只有拿到回复才算通过。这一步同时覆盖**不提供 `/models` 的服务商**
   （例如智谱），直接试它的默认模型。
3. 两步并发，总耗时约等于"最慢的那家"，通常 2～6 秒；无效 Key 约 6 秒出结论。

**模型名不写死**：服务商提供 `/models` 就动态读取，按"适合翻译"排序
（`chat` / `instruct` 优先，`embedding` / `tts` / `rerank` 排到最后并灰显），
再挑合适的真发一次请求验证。服务商上新模型不需要改代码。

### 调试参数

```bash
LocalTranslator.exe --silent                     # 静默启动，只驻留托盘
LocalTranslator.exe --capture out.png            # 抓界面预览图与状态后退出
LocalTranslator.exe --test-translate "Hello" auto Japanese   # 不开界面直连测试翻译
LocalTranslator.exe --discover "<Key>" [服务商]   # 只跑识别，结论写入 discover.txt
LocalTranslator.exe --list-models [地址] [Key]    # 单独验证 /models 是否可读
LocalTranslator.exe --install / --uninstall      # 等同改名为 Install / Uninstall ...
LocalTranslator.exe --install-silent [装] [数据]   # 静默安装
LocalTranslator.exe --install-silent --no-desktop --no-autostart   # 连快捷方式和自启也不要
LocalTranslator.exe --make-icon app.ico          # 重新生成图标
```

界面与流程自检（都会把结论写进指定目录，跑完还原用户环境）：

```bash
--test-ui --test-detect --test-history --test-datadir --test-uninstall
--test-sizes --test-hints --test-toast --test-hotkey-ui
--test-shortcut --install-capture --uninstall-capture
```

这些自检会真的搬数据、删快捷方式、改注册表。还原靠两层，缺一不可：

| 层 | 谁负责 | 覆盖什么 |
| :--- | :--- | :--- |
| 外层兜底 | `Core/DataSnapshot.cs` | 进 `Main` 时给三个数据文件拍快照，`finally` 里无条件写回 |
| 各自收尾 | 每个自检自己的 `finally` | 快捷方式、注册表项、临时目录 |

只有内层是不够的——历史上漏过不止一次，最严重的一次把真实 Key 和历史清空了。
所以外层用 `try/finally` 兜住：**不管从哪条 return 退出、有没有抛异常，数据都会回来**。

正常启动（不带调试参数）不拍快照，那条路径不该有多余磁盘读写。

### 技术实现

| 层 | 选型 | 理由 |
| :--- | :--- | :--- |
| 外壳 | .NET 10 + WinForms | 原生窗口、托盘、全局热键，体积和内存都远小于 Electron |
| 界面 | WebView2 + 内嵌 HTML/CSS | CSS 做布局和动效比 WinForms 控件省事，且能自由控制细节 |
| 网络 | C# `HttpClient` | 绕开页面 CORS，API Key 不进入 JavaScript |
| 加密 | DPAPI (`ProtectedData`) | 系统级按用户加密，不需要自己管密钥 |

无边框窗口通过 `WS_THICKFRAME` + `WM_NCCALCSIZE` 获得系统级缩放能力，
八个方向的热区由页面回传给宿主——因为 WebView2 盖住了客户区，父窗口收不到边缘鼠标消息。

更多实现细节与踩坑记录见 [docs/DESIGN.md](docs/DESIGN.md)。

---

## 隐私

- API Key 用 Windows **DPAPI** 加密后存在 `config.json` 里，
  只有当前 Windows 账户能解开；换账户或换机器都解不开
- 翻译请求由程序直接发往**你自己配置的服务商**，不经过任何中转服务器
- 无遥测、无统计、无自动更新、不访问与翻译无关的域名
- **翻译历史是明文存的**（`history.json`），没有额外加密。它是为了回看方便，
  如果翻过敏感内容可以随时清空，或在设置里关掉这个功能
- 需要知道的一点：**待翻译的文本会发送给你选定的服务商**，这由大模型接口本身决定，
  隐私敏感内容请自行评估

## 系统要求

| 项目 | 要求 |
| :--- | :--- |
| 系统 | Windows 10 1809 或更高 / Windows 11 |
| 运行时 | .NET 10 Desktop Runtime（[下载](https://dotnet.microsoft.com/download/dotnet/10.0)） |
| 浏览器内核 | WebView2 Runtime（Win11 内置；Win10 若缺失会由系统提示安装） |

## 贡献

欢迎 issue 和 PR。改动识别逻辑时请用 `desktop/mock_provider.py` 覆盖
成功 / 无额度 / 401 / 无 `/models` / 模型不存在这几种情况，避免误判。

```bash
python desktop/mock_provider.py 8911 full       # 正常服务商
python desktop/mock_provider.py 8912 nomodels   # 不提供 /models 的服务商
```

## 许可证

[MIT](LICENSE)
