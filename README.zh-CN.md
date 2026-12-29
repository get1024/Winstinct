<h1 align="center">
  <a href="https://github.com/get1024/Winstinct"><img src="docs/images/icon.png" alt="Winstinct 应用图标" width="112" height="112"></a><br>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/winstinct-wordmark-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/images/winstinct-wordmark-light.svg">
    <img src="docs/images/winstinct-wordmark-light.svg" alt="Winstinct — Win + instinct" width="340">
  </picture>
</h1>

<p align="center">
  <strong>不止于启动器，更是 Windows 的本能直觉。</strong><br>
  按 <kbd>Alt</kbd>+<kbd>Space</kbd> 呼出原生 Windows 启动器，找应用、预览文件、查剪贴板、整理窗口。
</p>

<p align="center">
  <a href="#核心功能"><strong>核心功能</strong></a> ·
  <a href="#快速安装"><strong>快速安装</strong></a> ·
  <a href="#使用方式"><strong>使用方式</strong></a> ·
  <a href="#常用快捷键"><strong>常用快捷键</strong></a> ·
  <a href="#隐私与代码签名"><strong>隐私与签名</strong></a> ·
  <a href="README.md"><strong>English</strong></a>
</p>

<p align="center">
  <a href="https://github.com/get1024/Winstinct/releases/latest"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/DOWNLOAD-LATEST.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Download&amp;valueColor=60A5FA" /><img alt="下载最新版本" src="https://shieldcn.dev/badge/DOWNLOAD-LATEST.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Download&amp;valueColor=2563EB" /></picture></a>
  <a href="https://github.com/get1024/Winstinct/releases"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/downloads/get1024/Winstinct.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;label=DOWNLOADS&amp;logo=lu:CloudDownload&amp;valueColor=A78BFA" /><img alt="总下载量" src="https://shieldcn.dev/github/downloads/get1024/Winstinct.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;label=DOWNLOADS&amp;logo=lu:CloudDownload&amp;valueColor=7C3AED" /></picture></a>
  <a href="https://github.com/get1024/Winstinct/actions/workflows/ci.yml"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/ci/get1024/Winstinct.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;workflow=ci.yml&amp;label=BUILD&amp;logo=lu:Hammer&amp;valueColor=4ADE80" /><img alt="构建状态" src="https://shieldcn.dev/github/ci/get1024/Winstinct.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;workflow=ci.yml&amp;label=BUILD&amp;logo=lu:Hammer&amp;valueColor=16A34A" /></picture></a>
  <br>
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/WINDOWS-10%20%2F%2011.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Monitor&amp;valueColor=38BDF8" /><img alt="支持 Windows 10 与 11" src="https://shieldcn.dev/badge/WINDOWS-10%20%2F%2011.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Monitor&amp;valueColor=0284C7" /></picture>
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/ELECTRON-ZERO.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Zap&amp;valueColor=60A5FA" /><img alt="无 Electron" src="https://shieldcn.dev/badge/ELECTRON-ZERO.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Zap&amp;valueColor=2563EB" /></picture>
  <a href="LICENSE"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/LICENSE-AGPL--3.0.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Scale" /><img alt="开源协议：AGPL-3.0" src="https://shieldcn.dev/badge/LICENSE-AGPL--3.0.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Scale" /></picture></a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot-zh.png">
    <source media="(prefers-color-scheme: light)" srcset="docs/screenshot-zh-light.png">
    <img src="docs/screenshot-zh.png" width="768" alt="Winstinct 原生 Windows 液态玻璃启动器主界面">
  </picture>
</p>

---

## 核心功能

### 液态玻璃命令面板

按 <kbd>Alt</kbd>+<kbd>Space</kbd> 在当前窗口上方呼出面板。背后的画面变化时，玻璃背景也会实时更新。选中一条结果，按 <kbd>Ctrl</kbd>+<kbd>K</kbd> 就能查看可用操作。

<p align="center">
  <img src="docs/images/features/01-liquid-glass.gif" alt="在文档和代码编辑器上方滚动浏览玻璃面板中的应用列表" width="760">
</p>

[v1.2.4 的界面修复](https://github.com/get1024/Winstinct/commit/164f86dc02201adf65fcda9a382897f97fc742c8)让主面板圆角更平滑，菜单描边在转角处保持连续，也消除了光标闪烁时出现的竖向色块。

### 深浅主题

在「设置 → 外观」中选择跟随 Windows，或固定使用[深色玻璃](docs/screenshot-zh.png)或[浅色玻璃](docs/screenshot-zh-light.png)。可以只显示紧凑搜索栏，输入时再展开，也可以让面板始终展开。

<p align="center">
  <img src="docs/images/features/08-dark-to-light.gif" alt="深色与浅色液态玻璃自动切换" width="760">
</p>

### 应用、系统设置与拼音搜索

输入拼音首字母 `wx` 就能找到微信。桌面应用、商店应用和 Windows 设置都支持模糊搜索，还可以给常用应用设置别名和独立快捷键。

<p align="center">
  <img src="docs/images/features/02-instant-search.gif" alt="应用瞬搜与中文拼音直达" width="760">
</p>

### 计算器、汇率、单位与色值预览

输入 `100 USD to CNY` 按缓存汇率换算货币，输入 `180 cm in ft` 换算长度，或输入 `#4DA3FF` 预览颜色。按 <kbd>Enter</kbd> 即可复制结果。

<p align="center">
  <img src="docs/images/features/03-inline-calculator.gif" alt="内联计算器、汇率与颜色转换" width="760">
</p>

### 文件搜索与分栏预览

按 <kbd>Tab</kbd> 带着当前关键词进入「搜索文件」，再按 <kbd>Ctrl</kbd>+<kbd>P</kbd> 按类型筛选。上下移动选中项，右侧就会显示对应的源码、文本或缩略图。

<p align="center">
  <img src="docs/images/features/04-file-search.gif" alt="快速文件搜索与分栏预览" width="760">
</p>

### 剪贴板历史与图片文字识别

找回复制过的链接、命令或色值，固定常用条目，或按顺序粘贴多条内容。在「设置 → 剪贴板历史」中可以排除敏感应用，开启本地 OCR 索引后还能搜索截图里的文字。

<p align="center">
  <img src="docs/images/features/05-clipboard-ocr.gif" alt="在剪贴板历史中依次预览复制过的文本、命令和颜色" width="760">
</p>

### 窗口分屏与布局

用快捷键把编辑器放在左半屏，浏览器和终端分别放在右上角和右下角。还可以保存多屏布局，用工作空间（Rooms）分组，或通过窗口切换器跳到目标窗口。

<p align="center">
  <img src="docs/images/features/06-window-management.gif" alt="桌面窗口分屏与整理" width="760">
</p>

### 实时小组件

直接在面板里查看 CPU 和内存占用曲线，对照不同时区的时间。还可以添加天气、正在播放的内容和即将开始的会议。

<p align="center">
  <img src="docs/images/features/07-widgets-ai.gif" alt="实时液态玻璃桌面小组件" width="760">
</p>

### AI 对话与划词快捷操作

使用本地 Ollama 模型，或用自己的 API 密钥接入 OpenAI、Anthropic、Gemini 或 OpenRouter。选中文字后运行快捷操作，逐处核对改动，再决定是否替换原文。两个玻璃窗口可以独立调整大小，窗口变窄时底部快捷键提示会自动换行。

<p align="center">
  <img src="docs/images/features/ai-suite-zh.png" alt="液态玻璃 AI 对话与划词内联对比窗口" width="760">
</p>

### 更多能力，开箱即用

| | | |
| :--- | :--- | :--- |
| **文本片段与自动展开** | **快捷链接与网页直达** | **650+ 表情符号网格** |
| **悬浮 Markdown 速记** | **离线英汉双语词典** | **32 项原生系统控制** |
| **前台应用菜单检索** | **日程提醒与一键入会** | **镜像相机快速自检** |
| **本地语音听写** | **自定义命令与扩展插件** | **可选端到端加密同步** |

> [!NOTE]
> 全盘文件搜索功能需配合运行 [voidtools Everything](https://www.voidtools.com/)（1.4 或更高版本）。若本机尚未启动 Everything，进入「搜索文件」时将提供一键启动或下载入口。

---

## 快速安装

支持 **Windows 10（1903 及以上）** 与 **Windows 11**（`x64` / `ARM64`）。安装包已内置全部运行环境，**无需额外安装任何运行时**。

1. **Windows 安装包（推荐）** —— 前往 [**GitHub Releases**](https://github.com/get1024/Winstinct/releases) 下载 `Winstinct-*-win-x64-Setup.exe`（ARM64 设备选 `win-arm64-Setup.exe`）双击安装。默认仅当前用户安装（无需管理员权限），也可按需为所有用户安装。
2. **便携绿色版** —— 下载对应架构的 `.zip` 压缩包，解压到任意目录后直接运行 `Winstinct.exe`。

---

## 使用方式

1. 随时按下 <kbd>Alt</kbd>+<kbd>Space</kbd>，在当前光标所在的屏幕上呼出 Winstinct。
2. 直接输入应用名、拼音首字母、算式、系统设置或内置命令，按 <kbd>Enter</kbd> 立即执行。
3. 按 <kbd>Tab</kbd> 切换至「搜索文件」，按 <kbd>Ctrl</kbd>+<kbd>K</kbd> 展开当前条目的更多操作，或输入 **Winstinct 设置** 按喜好自定义快捷键、外观与小组件。

---

## 常用快捷键

| 快捷键 | 功能 |
| --- | --- |
| <kbd>Alt</kbd>+<kbd>Space</kbd> | 显示或隐藏面板（可自定义） |
| <kbd>↑</kbd> <kbd>↓</kbd> | 移动选中项（紧凑模式下按 <kbd>↓</kbd> 展开） |
| <kbd>Enter</kbd> | 执行主操作 |
| <kbd>Ctrl</kbd>+<kbd>K</kbd> | 打开当前选中项的操作菜单 |
| <kbd>Tab</kbd> | 携带关键词在主搜索与「搜索文件」间切换 |
| <kbd>Ctrl</kbd>+<kbd>1</kbd>…<kbd>9</kbd> | 主搜索框为空时，启动对应编号的收藏项 |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F</kbd> | 添加或移出收藏 |
| <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | 在资源管理器中打开文件所在位置 |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Enter</kbd> | 以管理员身份运行 |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>C</kbd> | 复制路径或文件 |
| <kbd>Ctrl</kbd>+<kbd>P</kbd> | 切换文件类型筛选（搜索文件视图） |
| <kbd>Esc</kbd> | 清空搜索、返回上一层、收起或隐藏面板 |
| <kbd>Ctrl</kbd>+<kbd>Esc</kbd> | 直接返回主搜索 |

---

## 隐私与代码签名

### 隐私政策

Winstinct 在本机保存设置、收藏、剪贴板历史、笔记、片段与 AI 对话记录，**零遥测**。Windows 按用户加密保护 API 密钥与同步凭据。默认设置下，更新检查、汇率换算和天气可能发起网络请求。日历订阅、远程 AI 和加密同步会连接你配置的服务。

### 代码签名政策

**v1.2.3 和 [v1.2.4](https://github.com/get1024/Winstinct/releases/tag/v1.2.4) 的安装包均未签名。** Winstinct 已向 [SignPath Foundation](https://signpath.org/) 申请免费代码签名。自动[发布流程](.github/workflows/release.yml)要求通过 [SignPath](https://signpath.io/) 签名并验证发布者身份后才会发布。

- GitHub Actions 从发布标签构建 `Winstinct.exe`、`Winstinct.dll`、`Winstinct.Core.dll` 及 x64 和 ARM64 安装包。Everything SDK 和 .NET 运行库保留原厂商签名。
- [@get1024](https://github.com/get1024) 负责代码提交、审核和签名审批。
- 要**验证已签名版本**，请右键点击安装包或 `Winstinct.exe`，打开「属性 → 数字签名」，确认签名者为 [SignPath Foundation](https://signpath.org/)。

---

## 开发者与架构

想了解底层分层设计、渲染原理或从源码自行构建，请参阅 [架构文档（docs/architecture.md）](docs/architecture.md)。

## 致谢

Winstinct 最初受 [@abue-ammar](https://github.com/abue-ammar) 打造的优秀 macOS 启动器 [Tinycast](https://github.com/abue-ammar/tinycast) 启发，并面向 Windows 独立重写演进。非常感谢 Abue Ammar 极速、克制、本地优先的产品理念！Winstinct 为独立维护的社区开源项目——如果你使用 macOS，欢迎前往体验原版 **Tinycast**！

## 开源协议

本项目基于 [AGPL-3.0 协议](LICENSE) 开源。随包分发的 Everything SDK 动态库版权归 David Carpenter 所有，遵循 MIT 协议（详见 [NOTICE.md](NOTICE.md)）。
