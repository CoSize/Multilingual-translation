# desktop/ — 全部源码

一个 csproj 编译出主程序和安装器。四个子目录按**改动时会同时动到哪些文件**划分，
而不是按代码量。

```
desktop/
├── Core/     翻译引擎与数据层 —— 不引用 System.Windows.Forms，可单独测试
├── App/      窗口本体 —— 热键、托盘、无边框拖动与缩放、消息处理
├── Setup/    安装与卸载 —— 图形向导 + 一套安装逻辑
├── web/      界面 HTML/CSS —— 打进 exe 作为嵌入资源
├── LocalTranslator.csproj      项目文件，版本号与图标在这里配
├── Directory.Build.props       把 bin/obj 收到仓库根的 build/，源码树保持干净
├── build.bat                   构建发布包 → release/
├── build-standalone.bat        自包含版（约 70 MB，免装 .NET 运行时）
├── mock_provider.py            本地 mock 服务商，回归测试识别链路
├── app.ico                     8 个尺寸（16～256px），由代码按比例绘制
└── app.manifest                DPI 感知等清单项
```

## 依赖方向

```
App/  ──→  Core/
 │
 └──→  Setup/  ──→  Core/
```

`Core/` 不依赖上面任何一层，所以翻译逻辑和识别逻辑可以脱离界面独立想清楚、独立验证。
`Setup/` 只用到 `Core/` 里的配置与路径工具，与窗口无关。

## 为什么只有一个 csproj

主程序、安装器、卸载器**是同一份二进制**，靠**自己的文件名**决定这次干什么
（`App/Program.cs` 里的 `DetectMode`）：

| 文件名开头 | 模式 |
| :--- | :--- |
| `install` | 安装向导 |
| `uninstall` | 卸载界面 |
| 其他 | 正常启动翻译窗口 |

安装时把这份 exe 复制一份改名成 `Uninstall LocalTranslator.exe` 放进程序目录。
不单独编一个安装器项目的理由很实在：`Setup/Installer.cs` 那套路径校验
（拒绝 Program Files、拒绝磁盘根目录、拒绝覆盖别人的 config.json）如果抄两遍，
两份迟早漂移，而漂移的地方往往正是最危险的校验。

## 构建

```bash
cd desktop
build.bat                          # 产物进 ../release/
```

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

只想跑起来调试，不用出安装包：

```bash
dotnet build -c Release
# 产物：../build/out/Release/net10.0-windows/LocalTranslator.exe
```

注意两个入口的产物路径不同，验证改动前先看时间戳：

| 命令 | 产物位置 |
| :--- | :--- |
| `build.bat` | `build/out/Release/net10.0-windows/win-x64/` |
| `dotnet build` | `build/out/Release/net10.0-windows/`（无 RID 子目录） |

## 改代码从哪进

| 想改什么 | 去哪个目录 |
| :--- | :--- |
| 翻译质量、提示词、输出清洗 | [Core/](Core/) → `Translator.cs` |
| 支持新的服务商 | [Core/](Core/) → `Provider.cs` |
| 识别逻辑（怎么从 Key 认出是哪家） | [Core/](Core/) → `KeyDiscovery.cs` |
| 窗口行为、热键、缩放 | [App/](App/) → `MainForm*.cs` |
| 安装流程、路径校验 | [Setup/](Setup/) → `Installer.cs` |
| 界面样式与文案 | [web/](web/) → `index.html` / `install.html` |

各目录的细节看各自的 README。

## 自检

改完代码建议跑一遍（都在仓库根执行，结论写进指定目录）：

```bash
LocalTranslator.exe --test-sizes <目录>       # 7 种窗口尺寸的布局
LocalTranslator.exe --test-uninstall <目录>   # 装一遍再卸一遍的往返
LocalTranslator.exe --test-translate "Hello" auto Japanese   # 直连测试翻译
```

这些自检会真的动数据、删快捷方式、改注册表。兜底机制在
[Core/DataSnapshot.cs](Core/DataSnapshot.cs)：进 `Main` 时拍快照，`finally` 里无条件还原。
