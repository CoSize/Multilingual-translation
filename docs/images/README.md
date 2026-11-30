# docs/images/ — 界面截图

七张图，README 和 `DESIGN.md` 引用。都是 **440px 宽**，在 Markdown 里并排显示。

| 文件 | 拍的是什么 |
| :--- | :--- |
| `main.png` | 主界面：输入中文，右侧显示英文译文 |
| `settings.png` | 设置面板：只有 API Key 输入框和识别状态 |
| `history.png` | 翻译历史：每条显示语言对、时间和原文/译文摘要 |
| `storage.png` | 设置面板底部：翻译历史开关与数据/安装位置 |
| `installer.png` | 安装向导第一步：选择安装位置 |
| `installer-2.png` | 安装向导第二步：数据位置与四个开关 |
| `installer-done.png` | 安装完成页：显示快捷键、装到了哪 |

## 怎么重新拍

```bash
# 主界面（含状态数据）
LocalTranslator.exe --capture out.png

# 安装向导三步
LocalTranslator.exe --install-capture <输出目录>
```

`--capture` 抓出来的图带真实状态（语言、热键、识别结果），不是空白界面。
`--install-capture` 会把三步都走一遍并截图，同时量出按钮位置和页面是否溢出。

**这两个入口都不会留下痕迹**——它们属于调试入口，跑完由
`desktop/Core/DataSnapshot.cs` 兜底还原用户数据。

## 换图时注意

- **保持 440px 宽**。别的宽度会让 README 里的图文排版散掉
- **别拍到真实 Key**。截图前把 Key 输入框清空，或用一个假的
- **界面改了要重拍**。截图和实际界面对不上，比没有截图更误导人

## 图片和文档的引用关系

改文件名要同步改两处引用：

- `README.md`（仓库根）
- `docs/DESIGN.md`

改完跑一遍链接检查，确认没有引用到不存在的图。
