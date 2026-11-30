# desktop/App/ — 窗口本体

六个文件，其中三个是 `MainForm` 的 `partial` 分部。

| 文件 | 行数 | 职责 |
| :--- | ---: | :--- |
| `MainForm.cs` | 1122 | 无边框窗口、全局热键、托盘、拖动与八向缩放 |
| `MainForm.Messages.cs` | 738 | 消息处理，每个 case 对应界面的一次 `send()` |
| `MainForm.SelfTests.cs` | 1605 | 界面自检，只在带 `--test-*` 时执行 |
| `Program.cs` | 414 | 入口、按文件名判定模式、单实例互斥、快照兜底 |
| `SelfTests.cs` | 359 | 命令行自检（数据目录、安装卸载往返） |
| `Native.cs` | 174 | Win32 互操作声明 |

## 为什么 MainForm 拆成三个文件

`MainForm.cs` 一度是 3424 行，里面混着三类完全不同的东西：窗口本身、
界面消息处理和测试代码。改一处要在三千行里翻半天，而且测试代码和窗口逻辑
互相看得见，容易写出"只有测试能走通的路径"。

**为什么用 partial 而不是拆成独立类**：这些方法要用 `_web`、`Js()`、`Post()`
这些私有成员。抽成独立类就得把它们全改成 `internal` 甚至 `public`，
为文件整齐牺牲封装不划算。`partial` 让编译器把它们当同一个类，
封装边界一点没松。

## Program.cs — 一个 exe 三种角色

同一份二进制，按**自己的文件名**决定这次干什么：

```csharp
internal enum AppMode { App, Install, Uninstall }
```

| 文件名开头 | 模式 |
| :--- | :--- |
| `install` | 安装向导 |
| `uninstall` | 卸载界面 |
| 其他 | 正常启动翻译窗口 |

显式参数（`--install` / `--uninstall`）优先于文件名。

启动顺序有讲究：

1. **单实例互斥** —— 已有一个在跑就唤出它，不另开一个
2. **`ConfigStore.Initialize()`** —— 确定数据目录，必须早于任何读取
3. **调试入口拍快照** —— 见 `Core/DataSnapshot.cs`
4. **`RunCore(args)`** —— 分发到具体的模式

## 无边框窗口怎么做到能拖能缩

`WS_THICKFRAME` + `WM_NCCALCSIZE` 把系统边框去掉但保留缩放能力。
八个方向的热区由**页面**回传给宿主——因为 WebView2 盖住了客户区，
父窗口收不到边缘的鼠标消息。

代价是要自己处理 `WM_NCHITTEST`、`WM_NCCALCSIZE`、`WM_DPICHANGED`
这些消息，都在 `MainForm.cs` 里。

## 热键

全局热键走 Win32 `RegisterHotKey`，不是键盘钩子——后者要装驱动级钩子，
杀软容易报毒。

改快捷键时会**先试着注册**，被别的程序占了就当场提示并给出一键选用的替代组合，
不会存下一个按不出来的组合。

## MainForm.Messages.cs — 界面发来什么就做什么

界面（WebView2 里的 HTML）和宿主之间靠 `postMessage` 通信。
每个 `case` 对应界面上的一次 `send()`，比如：

```
translate      翻译
setKey         保存 Key（含平台识别结果）
pickFolder     弹出文件夹选择框
createShortcut 重建桌面快捷方式
historyClear   清空历史
```

**新增一个界面动作要同时改两处**：`web/index.html` 里的 `send()`，
和这里的 `case`。漏了会表现为"点了没反应"，不报错。

## 两个自检文件

| 文件 | 管什么 |
| :--- | :--- |
| `SelfTests.cs` | 不依赖窗口的：数据目录切换、安装卸载往返 |
| `MainForm.SelfTests.cs` | 要真开窗口的：多尺寸布局、按钮提示、快捷键冲突、提示气泡 |

界面自检会真的把窗口渲染出来、量每个元素的位置和是否溢出，
结论写进指定目录。跑完由 `Core/DataSnapshot.cs` 兜底还原用户数据。
