# release/ — 分发文件

**已编译好的程序，随仓库提交。clone 下来就能用，不用自己构建。**

| 文件 | 大小 | 用途 |
| :--- | ---: | :--- |
| `Install LocalTranslator.exe` | 1.8 MB | **双击安装** |
| `Uninstall LocalTranslator.exe` | 1.8 MB | 卸载（连程序装哪都忘了时用这个） |

两个文件的**字节完全相同**——都是同一份二进制，程序按自己的文件名决定这次干什么。

## 只放两个，不放第三个

不放 `LocalTranslator.exe` 是有意的：

- 免安装运行不是支持的使用路径。安装本身就是一次双击，没有"先试试"的需求
- 目录里多一个可双击的 exe，"我该点哪个"就会成为下载后的第一个问题

`Uninstall` 必须放，因为它是**最后一道保险**：用户装完就忘了程序在哪，
而下载来的两个文件是一对，卸载不用回忆安装路径。

## 装好之后这两个文件就不用管了

日常用桌面或开始菜单的快捷方式。卸载有四个入口（开始菜单、
`设置 → 应用`、程序目录、这里），随便挑一个。

## 这两个文件怎么来的

```bash
cd ../desktop
build.bat
```

`build.bat` 做三件事：

1. 删掉上一版可能遗留的 `LocalTranslator.exe`（避免 release 里出现第三个可双击的 exe）
2. `dotnet publish` 单文件、自包含 native 库，输出到这里的 `LocalTranslator.exe`
3. 把它改名成 `Install LocalTranslator.exe`，再复制一份成 `Uninstall LocalTranslator.exe`

**改名就是打包步骤**——程序靠文件名切换模式（见 `desktop/App/Program.cs`
的 `AppMode`），不需要第二个安装器项目。

## 依赖

需要 **.NET 10 Desktop Runtime** 和 **WebView2 Runtime**。
Win11 两者一般都自带；Win10 若缺会由系统提示安装。

不想要求运行时：在 `desktop/` 下跑 `build-standalone.bat`，
生成自包含版（约 70 MB，双击即用）。那个产物不进仓库。

## 关于体积

两个 exe 各 1.8 MB，都进 Git 历史。每次重新构建提交，仓库会再涨 3.6 MB。

偶尔发版没问题。如果长期频繁更新，考虑改用 GitHub Releases 存二进制、
仓库里只留源码——但那样 clone 下来就不能直接用了，得去 Releases 页面下载。
**现在的取舍是"clone 即可用"优先。**
