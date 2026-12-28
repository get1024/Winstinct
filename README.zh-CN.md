<h1 align="center">
  <a href="https://github.com/get1024/Spotright"><img src="docs/images/icon.png" alt="Spotright 应用图标" width="128" height="128"></a><br>
  Spotright
</h1>

<p align="center">
  采用液态玻璃美学的原生 Windows 快速启动器。极速、轻量、开源。
</p>

<p align="center">
  <a href="#特性"><strong>特性</strong></a> ·
  <a href="#安装"><strong>安装</strong></a> ·
  <a href="#快捷键"><strong>快捷键</strong></a> ·
  <a href="docs/architecture.md"><strong>架构文档</strong></a> ·
  <a href="README.md"><strong>English</strong></a>
</p>

<p align="center">
  <a href="https://github.com/get1024/Spotright/releases/latest"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/release/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;label=RELEASE&amp;logo=lu:Tag&amp;valueColor=60A5FA" /><img alt="最新版本" src="https://shieldcn.dev/github/release/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;label=RELEASE&amp;logo=lu:Tag&amp;valueColor=2563EB" /></picture></a>
  <a href="https://github.com/get1024/Spotright/releases"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/downloads/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;label=DOWNLOADS&amp;logo=lu:CloudDownload&amp;valueColor=A78BFA" /><img alt="总下载量" src="https://shieldcn.dev/github/downloads/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;label=DOWNLOADS&amp;logo=lu:CloudDownload&amp;valueColor=7C3AED" /></picture></a>
  <a href="https://github.com/get1024/Spotright/actions/workflows/release.yml"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/ci/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;workflow=release.yml&amp;label=BUILD&amp;logo=lu:Hammer&amp;valueColor=4ADE80" /><img alt="构建状态" src="https://shieldcn.dev/github/ci/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;workflow=release.yml&amp;label=BUILD&amp;logo=lu:Hammer&amp;valueColor=16A34A" /></picture></a>
  <br>
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/WINDOWS-10%2B.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Monitor&amp;valueColor=38BDF8" /><img alt="支持 Windows 10 与 11" src="https://shieldcn.dev/badge/WINDOWS-10%2B.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Monitor&amp;valueColor=0284C7" /></picture>
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/AVALONIA-12%20%2B%20.NET%2010.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=dotnet&amp;valueColor=A78BFA" /><img alt="Avalonia 12 与 .NET 10" src="https://shieldcn.dev/badge/AVALONIA-12%20%2B%20.NET%2010.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=dotnet&amp;valueColor=7C3AED" /></picture>
  <a href="LICENSE"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/LICENSE-AGPL--3.0.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Scale" /><img alt="开源协议：AGPL-3.0" src="https://shieldcn.dev/badge/LICENSE-AGPL--3.0.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Scale" /></picture></a>
</p>

<p align="center">
  <img src="docs/screenshot-zh.png" alt="Spotright 命令面板">
</p>

基于 Avalonia 12、SkiaSharp SkSL 光学着色器与 .NET 10 构建。真正的液态玻璃折射美学、深度 Windows 原生集成、无 Electron、无任何遥测。

> Spotright 最初源于对 macOS 启动器 [Tinycast](https://github.com/abue-ammar/tinycast) 的 Windows 移植与重构，并在此基础上演进为独立的原生 Windows 启动器。如果你使用 macOS，强烈推荐直接使用原版 **Tinycast**！

## 特性

- **SkSL 光学液态玻璃命令面板**：随时按下 <kbd>Alt</kbd>+<kbd>Space</kbd> 呼出。26px G² 连续超椭圆轮廓、基于斯涅尔定律的边缘折射与微弱色散、底部胶囊实时二次光学折射，自动适配 Windows 深色与浅色主题。
- **极速应用与 Windows 设置启动**：直接索引 `shell:AppsFolder` 全部桌面与商店（MSIX）应用以及 55 项中英双语 Windows 设置与系统工具，支持自定义别名、独立快捷键与内置 ICU 中文拼音检索（`wx` 秒搜「微信」），并采用预乘 Lanczos-3 重采样渲染清晰无锯齿的应用图标。
- **内联计算器、单位、汇率、日期与颜色转换**：在搜索框直接输入算式、单位换算（`180 cm in ft`）、汇率（`100 USD to CNY`）、日期推算或颜色值（`#3B82F6`），即时弹出液态玻璃结果横幅并记录可检索的计算历史。
- **剪贴板历史、OCR 与顺序粘贴**：基于 SQLite + FTS5 记录文本、链接、颜色、图片（支持可选 Windows 原生 OCR 文字索引）与文件，支持分栏预览、固定、编辑、隐私应用排除与 FIFO/LIFO 顺序粘贴队列。
- **文本片段与全局关键词自动展开**：以可读 Markdown + YAML 文件存储片段，支持 `{clipboard}`、`{date}`、`{time}`、`{uuid}`、`{cursor}`、`{argument}` 等动态占位符，并可开启全局关键词自动展开。
- **快捷链接与二维表情符号网格**：支持带 `{argument}` 动态参数与关键词前缀（如 `g 搜索词`）的网页/本地路径快捷链接；内置 650+ 中英/拼音双语表情与符号，支持方向键二维网格导航与肤色切换。
- **Everything 驱动的文件搜索**：深度集成 [voidtools Everything](https://www.voidtools.com/) 实现毫秒级 NTFS 检索。输入 3 个字符即在主面板内联展示文件，按 <kbd>Tab</kbd> 进入分栏视图，支持类型筛选、缩略图与源码预览。
- **窗口管理、多屏布局、空间（Rooms）与窗口切换器**：内置 39 项带 DWM 隐形边框补偿的窗口排列命令（半屏/三分/四分/跨屏投送/居中/撤销），内置 FancyZones / Rectangle / Magnet / Spectacle 快捷键预设、多屏布局快照、虚拟工作空间（Rooms）与 MRU 窗口切换器。
- **系统操作、液态玻璃 HUD 与应用菜单检索**：32 项原生 Windows 系统操作（音量、亮度、深浅色切换、蓝牙/Wi-Fi、睡眠/锁屏/清空回收站，高危操作带确认门槛），配点击穿透式液态玻璃 HUD；支持通过 UI Automation 实时搜索当前前台应用的菜单栏命令。
- **悬浮 Markdown 速记、离线双语词典与自定义命令**：置顶悬浮 Markdown 速记本（支持交互勾选复选框）、内置音标与词形还原的离线英汉词典、带 Win32 Job Object 与流式 ANSI 输出的自定义命令、严格仅移入回收站的安全应用卸载器与 Windows 自动化脚本管理。
- **自带密钥 AI 对话、快捷 AI、MCP 与划词快捷操作**：流式支持 OpenAI、Anthropic、Gemini、OpenRouter、本地 Ollama 与 CLI，支持 `<think>` 推理块折叠、引用角标、Token/费用统计、`@handle` 调用 MCP 工具（含 PKCE OAuth 与三态信任确认），以及划词快捷操作与逐词内联对比（Diff）窗；所有密钥仅经 Windows DPAPI 加密存于 `secrets.dpapi`。
- **日历会议、镜像相机、12 栏仪表盘小组件、本地听写与扩展插件**：支持 ICS 日程订阅与 12+ 会议平台（Zoom、Teams、Google Meet、飞书、钉钉、腾讯会议等）一键/自动入会、关闭即断硬件灯的 WinRT 镜像相机预览、主面板 12 栏实时液态玻璃小组件（CPU/内存/网络折线图、世界时钟、天气、正在播放、日程）、21 段音频波形 HUD 本地语音听写，以及独立进程 JSON-RPC 扩展插件。
- **24 标签原生设置中心、端到端加密云同步与深链接**：24 个已全部实装的原生设置标签页，支持实时模糊搜索、交互式快捷键录制、Hyper 键重映射、加密备份与 `.rayconfig` 导入、`spotright://` 深链接、零知识 AES-256-GCM 云同步（本地/OneDrive 文件夹或 WebDAV）以及 GitHub Releases 更新检查。

> [!NOTE]
> 文件搜索功能需要运行 **Everything 1.4 或更高版本**。Spotright 通过 MIT 协议的 Everything SDK 与其通信；若未检测到 Everything，搜索文件界面将提供一键启动或下载入口。

## 安装

支持 Windows 10（1903 及以上）与 Windows 11（`x64` 与 `ARM64`）：

- **Windows 安装包（推荐）**：前往 [Releases](https://github.com/get1024/Spotright/releases) 下载 `Spotright-*-win-x64-Setup.exe`（ARM64 设备选 `win-arm64-Setup.exe`）双击安装。默认仅当前用户安装（无需管理员权限），也可按需选择为所有用户安装。
- **便携压缩包**：下载对应架构的 `.zip` 压缩包，解压后直接运行 `Spotright.exe`。

两种方式均内置运行时，无需额外安装 .NET 运行时。

## 快捷键

| 快捷键 | 功能 |
| --- | --- |
| <kbd>Alt</kbd>+<kbd>Space</kbd> | 显示或隐藏面板（可自定义） |
| <kbd>↑</kbd> <kbd>↓</kbd> | 移动选中项；紧凑模式下按 <kbd>↓</kbd> 展开面板 |
| <kbd>Enter</kbd> | 执行主操作 |
| <kbd>Ctrl</kbd>+<kbd>K</kbd> | 打开当前选中项的操作菜单 |
| <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | 打开文件所在位置 / 在资源管理器中显示 |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Enter</kbd> | 以管理员身份运行 |
| <kbd>Alt</kbd>+<kbd>Enter</kbd> | 查看文件属性 |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>C</kbd> | 复制路径（应用）/ 复制文件（文件） |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F</kbd> | 添加或移出收藏 |
| <kbd>Ctrl</kbd>+<kbd>1</kbd>…<kbd>9</kbd> | 快速启动对应收藏项 |
| <kbd>Ctrl</kbd>+<kbd>P</kbd> | 切换文件类型筛选（搜索文件视图） |
| <kbd>Ctrl</kbd>+<kbd>Delete</kbd> | 将文件移至回收站 |
| <kbd>Tab</kbd> | 携带当前关键词在主搜索与搜索文件之间快速切换 |
| <kbd>Esc</kbd> | 清空搜索 → 返回上一层 → 收起面板 → 隐藏窗口 |

## 配置

配置文件位于 `%LOCALAPPDATA%\Spotright\settings.json`（Debug 构建位于 `Spotright Dev`），每次呼出面板时自动热加载。可通过左下角应用菜单、系统托盘或 **Spotright 设置** 命令快速打开。

```json
{
  "hotkey": "Alt+Space",
  "windowMode": "compact",
  "searchSensitivity": "medium",
  "fileResultsInLauncher": true,
  "showSuggestions": true,
  "followCursor": true,
  "popToRootSeconds": 90,
  "launchAtLogin": false
}
```

排序学习记录（`launcher-ranking.json`）与收藏列表（`favorites.json`）均仅保存在本地同一目录中。

## 从源码构建

需要 Windows 10 1903+（推荐 Windows 11）及 [.NET 10 SDK](https://dotnet.microsoft.com/download)，无需安装 Visual Studio。

```powershell
dotnet test --project tests/Spotright.Core.Tests
dotnet build src/Spotright/Spotright.csproj -p:Platform=x64
.\src\Spotright\bin\x64\Debug\net10.0-windows10.0.22621.0\Spotright.exe
```

发布独立便携版：

```powershell
dotnet publish src/Spotright/Spotright.csproj -c Release -r win-x64 -p:Platform=x64 -o publish
```

更多分层设计与实现细节请参阅 [架构文档](docs/architecture.md)。

## 代码签名政策

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).（由 [SignPath.io](https://signpath.io/) 提供免费代码签名，证书由 [SignPath Foundation](https://signpath.org/) 签发。）

### 签名范围与构建来源
- **Spotright 核心二进制文件**：`Spotright.exe`、`Spotright.dll`、`Spotright.Core.dll`（`win-x64` 与 `win-arm64`），同时包含在便携 `.zip` 包与 Windows 安装包中。
- **Windows 安装包**：`Spotright-*-win-x64-Setup.exe` 与 `Spotright-*-win-arm64-Setup.exe`。
- **可信构建来源**：所有已签名的发布包均仅由本公开仓库的发布标签通过 GitHub Actions（GitHub 官方托管 Runner）自动构建并提交签名，绝不对本地开发机编译产物签名。
- **第三方二进制文件排除说明**：第三方组件严格保留原厂商数字签名，绝不使用本项目证书重新签名——包括 MIT 协议的 `Everything64.dll` / `EverythingARM64.dll`（由 `voidtools PTY LTD` 签名）以及内置的 .NET / 运行时库（由 Microsoft 签名）。

### 团队角色
- **作者 / 提交者（Authors / Committers）**：[@get1024](https://github.com/get1024)
- **审核者（Reviewers）**：[@get1024](https://github.com/get1024)（所有外部 Pull Request 合并前均需人工代码审核）
- **签名审批者（Approvers）**：[@get1024](https://github.com/get1024)（每次正式发布均在 SignPath 控制台人工核验构建来源后手动批准签名）
- 所有拥有仓库写权限或签名审批权限的 GitHub 与 SignPath 账号均强制启用多因素认证（MFA）。

### 隐私声明
This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.（除非用户或安装/操作该程序的人员明确请求，否则本程序不会向其他网络系统传输任何信息。）

Spotright 的设置、剪贴板历史、AI 对话记录、文本片段、速记笔记、快捷链接、排序学习记录与收藏数据均仅保存在本地 `%LOCALAPPDATA%\Spotright\` 目录中；API 密钥、OAuth 令牌与同步凭据均经 Windows DPAPI 加密存于本机 `secrets.dpapi`，绝不写入 `settings.json`。可选的文件搜索功能仅通过本地 IPC 与已安装的 Everything 通信。所有网络访问均完全可选或由用户主动配置，且零遥测：计算器公开汇率（`api.frankfurter.dev`）、可选 GitHub Releases 更新检查（`api.github.com`）、可选天气小组件（`api.met.no`）、用户订阅的 ICS 日历源、用户自配的 BYOK AI / MCP 端点，以及可选的零知识端到端加密云同步（本地/OneDrive 同步目录或用户自建 WebDAV）。

### 验证数字签名
右键点击下载的安装包或 `Spotright.exe` → **属性** → **数字签名**，确认签名者为 **SignPath Foundation**；或在 PowerShell 中运行：

```powershell
Get-AuthenticodeSignature .\Spotright-*-Setup.exe | Format-List Status, SignerCertificate
```

## 致谢

Spotright 最初基于 [@abue-ammar](https://github.com/abue-ammar) 开发的优秀 macOS 启动器 [Tinycast](https://github.com/abue-ammar/tinycast) 进行 Windows 移植与重构。

非常感谢 Abue Ammar 清晰的架构设计、搜索排序算法以及「极速、轻量、本地优先」的产品理念，为本项目奠定了重要基础。在此之上，Spotright 采用 .NET 10 与 Avalonia 12 面向 Windows 平台进行了深度重写与功能扩展，加入了 SkSL 光学液态玻璃渲染、Everything 极速文件搜索、中文拼音检索、剪贴板 OCR 以及原生多标签设置中心等特性。

Spotright 为独立维护的开源项目，与原版 Tinycast 无官方隶属关系，使用中遇到的问题请直接在本仓库提交 Issue。如果你是 macOS 用户，欢迎前往体验原版 [Tinycast](https://github.com/abue-ammar/tinycast)！

## 开源协议

Spotright 采用 [AGPL-3.0 协议](LICENSE)开源。`third_party/Everything-SDK` 目录中分发的 Everything SDK 动态库版权归 David Carpenter 所有，遵循 MIT 协议（详见 [NOTICE.md](NOTICE.md)）。
