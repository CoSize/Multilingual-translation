# desktop/web/ — 界面

两个 HTML 文件，纯静态，没有构建步骤、没有框架、没有 npm。

| 文件 | 行数 | 用途 |
| :--- | ---: | :--- |
| `index.html` | 2848 | 主界面：翻译小窗、设置面板、翻译历史 |
| `install.html` | 1000 | 安装向导的四步界面 |

## 为什么用 HTML/CSS 而不是 WinForms 控件

- **CSS 做布局和动效省事**：圆角、阴影、过渡、flex 对齐，用 WinForms 控件要写一堆自绘
- **细节能控住**：字号阶梯、对比度、间距这些，用 CSS 变量统一改一处全局生效

代价是要处理 HTML 和 C# 之间的通信，以及界面资源得打进 exe。

## 怎么打进 exe

两个 HTML 作为**嵌入资源**编进程序集，启动时释放到本地临时目录，
再用 WebView2 的**虚拟主机映射**加载：

```
https://localfiles/index.html
```

不用 `file://` 是因为那样会丢掉一部分 WebView2 的能力（比如某些 API 的同源策略行为）。
虚拟主机让页面以为自己在一个正常的 https 站点上。

## 和 C# 怎么通信

**页面 → 宿主**：`window.chrome.webview.postMessage({ type: "...", ... })`

**宿主 → 页面**：C# 侧 `ExecuteScriptAsync` 调用页面上的全局函数

消息类型在 C# 里分发，实现在 `App/MainForm.cs` 的 `switch` 和
`App/MainForm.Messages.cs` 的各个 `Handle*` 方法里：

| type | 做什么 |
| :--- | :--- |
| `ready` | 页面加载完成，宿主回填当前配置 |
| `translate` | 翻译 |
| `detect-key` | 保存 Key 并触发服务商识别 |
| `save-config` | 保存设置（语言、开关、热键） |
| `test-api` | 设置面板里的「测试」按钮 |
| `test-hotkey` | 改快捷键时先试注册，冲突当场提示 |
| `history` | 翻译历史：list / delete / clear |
| `change-datadir` | 弹系统文件夹选择框，搬家 |
| `reset-datadir` | 数据目录改回默认 |
| `create-shortcut` | 重建桌面快捷方式（误删了用） |
| `settings-open` / `settings-close` | 设置面板展开 / 收起 |
| `toggle-topmost` | 窗口置顶开关 |
| `drag` / `resize-start` | 无边框窗口的拖动与八向缩放 |
| `hide` / `quit` | 收起窗口 / 退出程序 |

**新增一个界面动作要同时改两处**：这里的 `postMessage` 和 C# 的 `case`。
漏了会表现为"点了没反应"，不报错——这是这块最容易踩的坑。

## 无边框窗口的边缘热区

WebView2 盖住了整个客户区，父窗口收不到边缘的鼠标消息。
所以八个方向（四边 + 四角）的判定**在页面里做**：鼠标进入边缘区域就发
`resize-start` 带上方向，C# 侧接管后续的缩放。

## 视觉规范集中在 `:root`

所有颜色、字号、圆角、阴影都是 CSS 变量，定义在各自 HTML 的 `:root` 里。
改视觉细节前先看 `docs/DESIGN.md` 的「视觉规范」一节——
不然很容易又滑回"每个角都不一样"的状态。

几个已经定下来的约定：

- **字体**：拉丁优先 `Segoe UI Variable`，中文落 `Microsoft YaHei UI`
- **字号阶梯**：不是随手写 px，有固定几档
- **一行控件要看起来像一组**：间距和圆角统一，避免参差
- **一级表面要有厚度**：靠阴影和边框层次，不是纯色块堆叠

## 改完怎么验

```bash
# 布局：7 种窗口尺寸，检查每个元素是否溢出、是否被裁
LocalTranslator.exe --test-sizes <输出目录>

# 交互：按钮提示、拖动缩放
LocalTranslator.exe --test-hints <输出目录>

# 直接看长什么样
LocalTranslator.exe --capture out.png
```

自检会真的把窗口渲染出来，量每个元素的位置、是否溢出（`pageOverflowPx`），
结论和截图一起写进指定目录。
