# desktop/Setup/ — 安装与卸载

三个文件，装和卸**共用同一套逻辑**。

| 文件 | 行数 | 职责 |
| :--- | ---: | :--- |
| `Installer.cs` | 945 | 安装/卸载的唯一实现：路径校验、复制、快捷方式、自启、卸载登记、数据迁移 |
| `InstallForm.cs` | 657 | 图形安装向导（WebView2 + HTML，四步一问一件事） |
| `UninstallForm.cs` | 583 | 卸载界面（原生 GDI+ 自绘，不依赖 WebView2） |

## 装了什么

装完之后，系统里会多出这些（这是"删干净"时要清的全部）：

| # | 位置 | 内容 |
| :--- | :--- | :--- |
| 1 | `%LOCALAPPDATA%\Programs\LocalTranslator\` | 程序本体 + 卸载器 |
| 2 | `%APPDATA%\LocalTranslator\` | 配置、历史、数据目录指针 |
| 3 | `%LOCALAPPDATA%\LocalTranslator\` | 界面缓存（WebView2 + html） |
| 4 | 桌面 `多语言翻译.lnk` | 启动快捷方式 |
| 5 | 开始菜单 `多语言翻译.lnk` | 启动快捷方式 |
| 6 | 开始菜单 `卸载 多语言翻译.lnk` | 卸载入口 |
| 7 | `HKCU\...\Run\LocalTranslator` + `HKCU\...\Uninstall\LocalTranslator` | 开机自启 + 系统应用列表登记 |

**全在 HKCU**，不需要管理员权限。这也是为什么拒绝装到 `Program Files`——
那儿没提权写不进去。

## 四个卸载入口

装完之后用户不用记路径，四处都能卸：

| 入口 | 给谁 |
| :--- | :--- |
| 设置 → 应用 → 多语言翻译 | 按 Windows 习惯找的人 |
| 开始菜单「卸载 多语言翻译」 | 习惯点开始菜单的人 |
| 程序目录里的 `Uninstall ....exe` | 已经翻到目录的人 |
| `release/` 里的 `Uninstall ....exe` | 连装哪都忘了的人 |

第三、四个都是文件，不依赖注册表。用户可能把图标删了、自启也关了，
所以 `DetectInstallDir()` 做了**三级回退**：

1. 桌面 / 开始菜单快捷方式的 `TargetPath`（最准，直接指向 exe）
2. 注册表自启项的命令行（用户关了自启就失效）
3. **`Uninstall\LocalTranslator` 的 `InstallLocation`**（最后兜底）

第三级是后加的。前两级都依赖"装的时候留下了快捷方式或自启项"，
而 `release/` 里那个 Uninstall 存在的理由恰恰是"连装哪都忘了"——
没有第三级它就成了摆设。

## 路径校验的三条规则

填错了**当场标红并说明原因**，不会等你点完安装才失败：

| 规则 | 为什么 |
| :--- | :--- |
| 拒绝 `Program Files`、`Windows` | 没管理员权限根本写不进去 |
| 拒绝磁盘根目录（`D:\`） | 数据文件会散落一地 |
| 拒绝覆盖**别人的** `config.json` | 判断依据是文件里有没有 `hotkey` + `tgtLang` 这对本程序特有的字段。你随手选了 `D:\工作文档` 而那里正好有同名文件，覆盖就是在毁数据 |

## 卸载的删除顺序

顺序是有讲究的：

```
1. 断开机自启和快捷方式
2. 从系统应用列表移除
3. 删数据（可选）
4. 删程序文件
5. 删掉自己
```

先断自启和快捷方式，是因为**程序文件删了但快捷方式还指着一个不存在的 exe**，
用户点一下才发现东西坏了。

两处刻意的保守处理：

- **只删 `LocalTranslator.exe`**，不递归删整个安装目录。
  用户完全可能把 exe 放进自己的文件夹，递归删除会连带别人的文件。目录空了才移除
- **数据目录同理**：只删 `config.json` / `history.json` / `datadir.txt` 三个文件。
  数据目录可能被设成 `D:\我的资料` 这种已有目录，一个 `-Recurse` 就是灾难

## 删掉自己

运行中的 exe 在 Windows 上删不掉，所以交给一个短命的 `cmd`：
等程序退出 → 删 exe → 目录空了再删目录。

cmd 的工作目录要设成临时目录，否则它自己就占着安装目录，最后那步 `rmdir` 一定失败。

## 为什么安装器不单独编一个

安装器和主程序是**同一份二进制**（见 [../App/](../App/) 的 `Program.DetectMode`）。
安装时把这份 exe 复制一份改名成 `Uninstall LocalTranslator.exe` 放进程序目录。

不单独编的理由：`Installer.cs` 那套路径校验如果抄两遍，两份迟早漂移，
而漂移的地方往往正是最危险的校验。

## 无人值守安装

给脚本 / 批量部署用：

```bash
"Install LocalTranslator.exe" --install-silent "D:\Apps\LocalTranslator" "D:\LTData"
"Install LocalTranslator.exe" --install-silent --no-desktop --no-autostart
```

与图形向导调用**同一份安装逻辑**，不会出现两套行为不一致。
