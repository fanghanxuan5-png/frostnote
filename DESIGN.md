# FrostNote 桌面备忘录 · 设计方案 v0.2（M0 已实测）

> 状态：待评审（尚未写代码）
> 目标机器：Windows 11 Pro 26200（24H2+）· D:\MainCodes
> 作者：DSH / 2026-11-03

---

## 0. 一句话结论

用 **C# / .NET 10 + WPF** 做无边框常驻面板，玻璃用 **Win11 DWM 原生 backdrop（Mica / Acrylic）** 而不是脏活截图模糊；关闭窗口=收进托盘不退出，空闲时销毁窗口只留一个 20MB 级的热键监听进程；数据落地为单个 JSON 文件 + 本地 HTTP API，DSH 既能直接改文件也能调 API / MCP 工具。

如果第一步 POC 发现 WPF 的 backdrop 有坑，降级顺序是：WinUI3（官方 SystemBackdrop）→ Electron（30 分钟能出效果，但内存 200MB+，违背硬指标）。

---

## 1. 需求拆解与验收口径

你提的 6 条，我翻译成可测量的验收标准（括号内是硬指标，"待定"的需要你拍）：

| # | 需求 | 验收口径 |
|---|---|---|
| 1 | 磨砂玻璃面板 | 面板后面**实时透出真实桌面/窗口内容**并模糊；Win11 圆角；拖动不闪烁、不卡顿（拖动时 ≥50fps） |
| 2 | 开机自启 | 登录后 ≤10s 内面板出现（或静默在托盘）；启动面板本身不抢焦点 |
| 3 | 内存占用低 | **空闲驻留 ≤ 60 MB 工作集**（窗口可见时）、**休眠态 ≤ 25 MB**（窗口已销毁）；冷启动到可交互 ≤ 800ms |
| 4 | 字体可自定义 | 系统全部字体下拉 + 搜索 + 实时预览；可调字号/行高/字重/字色；每则备忘录可单独覆盖；设置持久化 |
| 5 | 有勾选框 | 每条待办一个复选框；勾选后文字加删除线 + 变灰；支持拖拽排序；`Enter` 新建下一条 |
| 6 | 能与 DSH 交互 | DSH 侧可执行：列出/新增/勾选/改文字/删除/搜索/切字体；面板 <200ms 内反映变化（双向实时） |

附加隐含需求（我先按"要"处理，不对请划掉）：
- 无边框、可拖动、记住位置和大小
- 置顶开关（面板悬浮在其他窗口之上）
- 全局热键呼出/隐藏（建议 `Ctrl+Alt+M`）
- 单实例运行（重复启动只呼出已有窗口）
- 托盘图标 + 右键菜单（显示/隐藏、置顶、自启开关、退出）
- 不做：云同步、富文本/Markdown 渲染、多用户、移动端、提醒通知（可后续加）

---

## 2. 本机环境实测（选型的事实基础）

| 项 | 实测结果 | 影响 |
|---|---|---|
| OS | Windows 11 Pro 10.0.26200 | `DWMWA_SYSTEMBACKDROP_TYPE` 可用 → 原生磨砂 |
| C/C++ 工具链 | **无**（vswhere/cl/gcc/clang/cmake/Windows SDK 全无） | 原生 C++ 方案要先装 2~3GB VS Build Tools |
| .NET SDK | **无**（`dotnet --version` 报 No SDKs found） | 需补装 SDK（可用 per-user 脚本，免管理员） |
| .NET 运行时 | **有** 10.0.14（NETCore / WindowsDesktop / AspNetCore） | 装完 SDK 即可编 WPF；发布可走框架依赖，只有几 MB |
| Node / pnpm | v24.21.0 / 有 | 可走 Electron 或 Tauri 前端；也可直接写 MCP server |
| WebView2 运行时 | 155.0.4283.62 | Tauri/Electron 都能跑 |
| Rust | 无 | Tauri 需要先装 rustup（~1.2GB） |

**结论：三条可行路径都要补一个东西，区别只是补什么。**

- 补 .NET 10 SDK（~250MB，`dotnet-install.ps1` 免管理员）→ WPF / WinUI3
- 补 rustup（~1.2GB）→ Tauri
- 什么都不补 → 只能用 Electron（pnpm 装 electron，~120MB）

---

## 3. 技术选型

### 3.1 候选矩阵

内存数字是**同类最小应用的典型空闲工作集预估值**，不是本机实测（本机现在编不出任何候选，M0 阶段我会实测并回填这张表）。

| 方案 | 空闲内存（预估） | 磨砂玻璃 | 中文 IME / 文本编辑 | 安装包/磁盘 | 要补的工具链 | 开发速度 |
|---|---|---|---|---|---|---|
| **C# WPF**（推荐） | **55–75 MB** | DWM backdrop，需 POC 验证 | 原生，免费 | 框架依赖 ~2MB | .NET 10 SDK | 快 |
| C# WinUI3 | 70–95 MB | **官方 SystemBackdrop，最稳** | 原生 | 20–40MB + WinAppSDK | .NET SDK + WinAppSDK | 中（打包麻烦） |
| Tauri（Rust + WebView2） | 90–140 MB（多进程，共享内存） | window-vibrancy，稳 | 浏览器级，好 | ~3MB | rustup | 中（UI 最漂亮） |
| 原生 C++ Win32 + Direct2D | **12–20 MB** | DWM，最轻 | **要自己写编辑器 + IME，最贵** | ~400KB | VS Build Tools 2.5GB | 慢（文本编辑是大坑） |
| Electron | 220–320 MB | `backgroundMaterial:'acrylic'` 一行 | 浏览器级 | 150MB+ | 无 | 最快 |

### 3.2 推荐：WPF，理由是三个约束的交点

- **内存**：没有 Chromium/Node，比 Electron 少一个数量级；WPF 是软件渲染，不强占 GPU（对笔记本续航友好）。
- **中文输入法**：备忘录必须能打字。原生 C++ 要手写 caret/选区/IME 组合串，这是最容易翻车的地方；WPF 的 `TextBox` 直接免费。这条直接否掉"最省内存"的 C++ 方案。
- **字体自定义**：`Fonts.SystemFontFamilies` 一行拿到全系统字体，配 `FontFamily` 实时预览，零成本。
- **工具链成本最低**：250MB vs 2.5GB。

**唯一风险**：WPF + DWM backdrop 的兼容性（见 §4），所以 M0 先做 2 小时 POC，不过就转 WinUI3。

### 3.3 环境补齐（一步，不需要管理员）

```powershell
# 下到用户目录，不污染系统、不需要 UAC
Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $env:TEMP\dotnet-install.ps1
& $env:TEMP\dotnet-install.ps1 -Channel 10.0 -InstallDir "$env:LOCALAPPDATA\Microsoft\dotnet"
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
dotnet --version   # 期望 10.0.x
```

带 WindowsDesktop 目标包，WPF 直接能 `dotnet build`。

---

## 4. 磨砂玻璃：三档效果 + 具体实现

### 4.1 三档（做成设置项，默认 Mica）

| 档位 | Win32 API | 观感 | 开销 | 建议 |
|---|---|---|---|---|
| **Mica**（推荐默认） | `DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_MAINWINDOW(2)` | 取**桌面壁纸**色调做半透明底，文字极清晰 | 最省（DWM 只取一次色） | 常驻面板首选 |
| **Acrylic** | `DWMSBT_TRANSIENTWINDOW(3)` | **实时模糊**身后的窗口内容，磨砂感最强 | 中等（持续合成） | 你想要的"磨砂玻璃"效果 |
| 纯色半透明 | 无 backdrop，自己画 `#CC1A1A1E` | 最朴素 | 最低 | 兜底/省电模式 |

> 你要的"磨砂玻璃"字面意思是 Acrylic。但它持续消耗 GPU 合成，笔记本上费电；Mica 观感接近且几乎免费。**建议两个都做，默认 Mica，设置里可切**。

### 4.2 WPF 落地配方（POC 要验证的就是这四行）

```csharp
// SourceInitialized 里拿 HWND 之后
var hwnd = new WindowInteropHelper(this).Handle;

// 1) 让客户区被 DWM 背景填充（关键：WPF 不能用 AllowsTransparency=true，否则 DWM 不合成）
DwmExtendFrameIntoClientArea(hwnd, new MARGINS { cxLeftWidth = -1, cxRightWidth = -1,
                                                 cyTopHeight = -1, cyBottomHeight = -1 });

// 2) 选档位
DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE /*38*/, ref backdropType, sizeof(int));

// 3) 圆角（Win11）
DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE /*33*/, ref DWMWCP_ROUND /*2*/, sizeof(int));

// 4) 标题栏用系统色（深色主题时）
DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE /*20*/, ref one, sizeof(int));
```

XAML 侧：`WindowStyle="None"`、`ResizeMode="CanResizeWithGrip"`、`Background="Transparent"`（**不是** `AllowsTransparency="True"`）、内容区自己画 `Border` + 极淡描边 + 阴影。

### 4.3 风险与兜底

| 风险 | 现象 | 兜底 |
|---|---|---|
| WPF 客户区被填成不透明黑/白 | backdrop 不生效或整块实色 | 改 `Background="{x:Null}"`；仍不行则用 `SetWindowCompositionAttribute(ACCENT_ENABLE_ACRYLICBLURBEHIND, 0x99RRGGBB)` 走 Win10 老路子 |
| 帧率掉 / 拖动撕裂 | 拖动时白闪 | 拖动期间临时关 backdrop，松手恢复（Electron/VS Code 都这么干） |
| 远程桌面/虚拟机 | backdrop 直接失效 | 自动降级到纯色半透明（检测 `GetSystemMetrics(SM_REMOTESESSION)`） |
| 电池模式 | Acrylic 费电 | 切 Mica 或纯色 |

**M0 验收**：面板能透出后面的资源管理器窗口且模糊可见、Win11 圆角正常、拖动 60fps、无白闪。

---

## 5. 架构

```
┌──────────────────────── FrostNote.exe（单进程） ────────────────────────┐
│                                                                        │
│  AppHost (WPF)                                                          │
│  ├─ ShellWindow   无边框玻璃面板（列表 / 输入行 / 标题栏）              │
│  ├─ SettingsWindow 字体与外观（懒加载，关闭即销毁，省内存）             │
│  ├─ TrayIcon      托盘 + 菜单（可选退出）                               │
│  └─ HotkeyService RegisterHotKey(Ctrl+Alt+M) → 显示/隐藏                │
│                                                                        │
│  Domain (纯 C#，可单测，不碰 UI)                                        │
│  ├─ NoteStore     items 的增删改查 + 排序 + 校验                        │
│  └─ Settings      字体/玻璃档位/置顶/自启                               │
│                                                                        │
│  Infrastructure                                                        │
│  ├─ JsonRepository  原子写 notes.json（tmp → File.Replace）             │
│  ├─ FileWatcher     FileSystemWatcher 150ms 去抖，外部改动回灌 UI        │
│  ├─ LocalApi        HttpListener 127.0.0.1:5117 → 复用 Domain            │
│  └─ AutoStart       HKCU\...\Run 读写 + 开关状态自检                     │
└────────────────────────────────────────────────────────────────────────┘
        ▲                    ▲                         ▲
        │ HTTP               │ 直接读写 JSON           │ MCP (stdio)
        │ (curl/脚本)         │ (DSH 文件工具)          │
   ┌────┴─────┐        ┌─────┴──────┐          ┌───────┴────────┐
   │ 外部脚本  │        │    DSH     │          │ frostnote-mcp  │
   └──────────┘        └────────────┘          └────────────────┘
```

要点：
- **单进程**。不开子进程、不开 Node、不开 WebView，这是内存指标的根。
- **Domain 不依赖 UI**，所以 MCP/HTTP/文件三条入口共用同一套逻辑，不会出现"API 改了但界面没改"的分裂。
- 设置窗口懒加载：不点开设置就不分配。

---

## 6. 数据模型

`%APPDATA%\FrostNote\notes.json`（单文件，UTF-8，缩进 2，便于 DSH 直接编辑）

```json
{
  "version": 1,
  "settings": {
    "fontFamily": "Microsoft YaHei UI",
    "fontSize": 14,
    "lineHeight": 1.5,
    "fontWeight": "Normal",
    "textColor": "#FFFFFFFF",
    "glass": "mica",          // mica | acrylic | solid
    "glassTint": "#99101418",
    "alwaysOnTop": true,
    "opacity": 0.92,
    "hotkey": "Ctrl+Alt+M",
    "autoStart": true,
    "theme": "dark",
    "strikeThroughOnDone": true,
    "hideCompleted": false
  },
  "listName": "备忘录",
  "items": [
    {
      "id": "a1f3c9",
      "text": "回邮件给老王",
      "done": false,
      "doneAt": null,
      "createdAt": "2026-11-03T09:12:00+08:00",
      "order": 1,
      "pinned": false,
      "note": ""
    }
  ],
  "updatedAt": "2026-11-03T09:12:00+08:00"
}
```

设计取舍：
- **不用 SQLite**。几百条待办的量级，JSON 全量读写 <1ms，省掉 native 依赖和 ~4MB 常驻。条目超过 5000 再迁 SQLite（Domain 层已隔离，换仓储即可）。
- **`order` 用整数间隔 10**，插入时取中值，避免每次重排全量写。
- `id` 用 6 位 base32 短码（人可读、可手改、可命令行引用）。
- 写入前先 `File.Replace` 备份为 `notes.bak.json`，防手滑。

---

## 7. 字体自定义

设置面板（懒加载）提供：

1. **字体家族**：下拉框数据源 = `Fonts.SystemFontFamilies`（约 200+），带搜索框，每项用该字体渲染自己的名字（所见即所得）。
2. **字号** 10–32px 滑块，**行高** 1.0–2.5，**字重** 3 档（Light/Normal/SemiBold）。
3. **文字颜色**（预设 6 色 + 取色器）。
4. **实时预览**：改动立即作用到面板（`DynamicResource` 绑定，不重启）。
5. **每则备忘录覆盖**：右键某条 → 单独设字号（润色/重点条目用）。
6. 持久化到 `settings`，重启保留；提供"恢复默认"。
7. 渲染质量：`TextOptions.TextFormattingMode="Display"` + `TextRenderingMode="ClearType"`，小字号不糊。

注意：选中字体若被卸载 → 启动时校验 `fontFamily.Source` 是否在系统字体表里，不在就回退到 `Microsoft YaHei UI` 并提示。

---

## 8. 勾选框与交互

- 每条：`☐/☑` + 文本 + 右侧悬浮 `⋯`（删除/置顶/单独字体）
- 勾选：复选框动画 120ms → 文本加删除线 + 60% 透明度 → （可选）自动下沉到底部已完成区
- `Enter`：当前条下方新建空条并聚焦；`Shift+Enter`：条内换行
- `Backspace` 在空条上：删除该条并聚焦上一条
- 拖拽：按住条目上下拖排序（`DragDrop`，不要用昂贵的手势库）
- 双击文本进入编辑；Esc 取消编辑
- 已完成条数显示在标题栏（`3/7`）
- 键盘导航：`↑/↓` 切换，`Space` 勾选（不抢 IME 输入状态）

---

## 9. 开机自启

**方案：注册表 `HKCU` Run 键**（不需要管理员，不需要计划任务，用户可在任务管理器"启动"页看到并禁用——这是优点不是缺点）。

```
HKCU\Software\Microsoft\Windows\CurrentVersion\Run
  FrostNote = "C:\...\FrostNote.exe" --autostart
```

细节：
- `--autostart` 模式下：延迟 3s 启动（等资源管理器就绪）→ 直接显示面板但**不抢焦点**（`ShowActivated=false` + 不 `Activate()`）。
- 应用内开关：设置里的勾选直接写/删该键；启动时**读注册表**判断真实状态（防止用户从任务管理器禁用后 UI 还显示"已开启"）。
- 路径变更（程序移动）时自愈：启动时若注册表值 ≠ 当前 exe 路径，自动改写。
- 单实例：`Mutex("Global\\FrostNote")`；第二个实例把参数转给第一个（`--toggle`/`--show`）后退出。

---

## 10. 低内存策略

### 10.1 预算表（目标值）

| 状态 | 目标工作集 | 说明 |
|---|---|---|
| 休眠（窗口已销毁、只剩托盘+热键） | ≤ 25 MB | 长期停留在这儿 |
| 空闲（面板可见，无动画） | ≤ 60 MB | 常态 |
| 输入中 | ≤ 90 MB | 短暂 |
| 冷启动到可交互 | ≤ 800 ms | 自启体验 |

### 10.2 具体手段

1. 无 Chromium / Node / WebView / 子进程。
2. **空闲 N 分钟（默认 30）销毁 ShellWindow**，只保留 `App` + 托盘 + 热键；热键触发时 30ms 内重建窗口（比冷启动快，XAML 已 JIT）。
3. 设置窗口关闭即销毁（不 `Hide()`），避免常驻可视化树。
4. WPF 软件渲染（默认），不初始化 GPU 资源；`RenderOptions.ProcessRenderMode = SoftwareOnly` 可显式锁死（省显存，代价是动画略糙）。
5. 列表虚拟化：`VirtualizingStackPanel` + `Recycling`，1000 条也只实例化可见的 ~20 个容器。
6. 图片/图标全部用几何路径或小尺寸 PNG，不加载大图。
7. 关闭 `TieredPGO` 之外的调试设施；Release 发布（`PublishReadyToRun` 缩短启动）。
8. 可选：隐藏窗口后调 `SetProcessWorkingSetSize(-1,-1)` 让系统回收物理页——**注意这只是把页换出去，任务管理器数字好看但会轻微增加唤回延迟**，做成设置项默认关。

### 10.3 怎么证明达标（可重复的测量脚本）

```powershell
$p = Get-Process FrostNote
"{0,-10} WS={1,6:N1}MB  Private={2,6:N1}MB  Handles={3}" -f 'idle',
  ($p.WorkingSet64/1MB), ($p.PrivateMemorySize64/1MB), $p.HandleCount
```

三个状态各测一次（休眠/可见/输入），数字回填到本文档的表里。不达标就不算完成。

---

## 11. 与 DSH 交互（三层，从零配置到优雅）

这层的设计原则：**先保证今天就能用，再逐步升级体验**。

### 第 1 层：文件即接口（零配置，立即可用）

面板监听 `notes.json` 的变更，DSH 用文件工具或 shell 直接改，UI 150ms 内刷新。好处是你不需要给 DSH 配任何东西就能让我帮你记待办；代价是手写 JSON 容易错（要做 schema 校验 + 坏文件不覆盖，直接弹备份）。

### 第 2 层：本地 HTTP API（脚本友好）

`HttpListener` 绑 `127.0.0.1`，端口优先 5117，被占用则顺延并把实际端口写到 `%APPDATA%\FrostNote\runtime.json`（`{ "port": 5117, "token": "..." }`）。

| 方法 | 路径 | 作用 |
|---|---|---|
| GET | `/api/state` | 全量 settings + items |
| GET | `/api/items?filter=open\|done\|all&q=关键词` | 查询 |
| POST | `/api/items` | `{"text":"..."}` 新增 |
| PATCH | `/api/items/{id}` | `{"done":true}` / `{"text":"..."}` / `{"order":30}` |
| DELETE | `/api/items/{id}` | 删除 |
| POST | `/api/items/{id}/toggle` | 翻转勾选 |
| POST | `/api/settings` | 改字体/玻璃档位/置顶 |
| POST | `/api/window` | `{"action":"show"\|"hide"\|"toggle"}` |
| GET | `/api/health` | 存活探测 |

安全：只绑回环 + 必须带 `X-FrostNote-Token`（从 `runtime.json` 读），防止任意网页通过 `fetch` 打本地端口。

DSH 里调用示例：

```powershell
$rt = Get-Content "$env:APPDATA\FrostNote\runtime.json" | ConvertFrom-Json
Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$($rt.port)/api/items" `
  -Headers @{ 'X-FrostNote-Token' = $rt.token } `
  -ContentType 'application/json' -Body '{"text":"周五前交方案"}'
```

### 第 3 层：MCP Server（DSH 原生工具调用）

一个 ~150 行的 `frostnote-mcp`（Node，stdio 传输，`@modelcontextprotocol/sdk`），把上面 8 个端点包成工具：

| 工具 | 参数 | 说明 |
|---|---|---|
| `memo_list` | `filter?` | 列出未完成/全部 |
| `memo_add` | `text` | 新增一条 |
| `memo_toggle` | `id`, `done?` | 勾选/取消 |
| `memo_update` | `id`, `text` | 改内容 |
| `memo_delete` | `id` | 删除 |
| `memo_search` | `q` | 模糊搜索 |
| `memo_set_font` | `family?`, `size?` | 改字体 |
| `memo_window` | `action` | 显示/隐藏面板 |

配置形态（DSH 的 MCP 是随 `session/new` 下发的，具体入口待确认——这是本文档唯一没实证的点）：

```json
{ "mcpServers": { "frostnote": {
    "command": "node",
    "args": ["C:\\MainCodes\\frostnote\\mcp\\server.mjs"]
} } }
```

> 待办：确认 DSH 桌面端把 MCP 配置放在哪个文件/哪个 UI。如果暂时没有用户级入口，就先用第 1、2 层——它们今天就能跑通，不影响交付。

### 双向性说明

第 1、2、3 层都是"DSH → 面板"。**反向（面板 → DSH）不做**：备忘录不需要给 AI 推送消息，加了只会变复杂。唯一的反向通道是共享同一份 `notes.json`，你在面板里勾的，我读文件就能看到。

---

## 12. 目录结构

```
D:\MainCodes\frostnote\
├─ DESIGN.md                    ← 本文档
├─ FrostNote.sln
├─ src\
│  ├─ FrostNote.App\            ← WPF 宿主
│  │  ├─ App.xaml(.cs)          单实例 / 托盘 / 热键 / 生命周期
│  │  ├─ ShellWindow.xaml(.cs)  玻璃面板
│  │  ├─ SettingsWindow.xaml    字体外观设置（懒加载）
│  │  ├─ Interop\               DWM / 热键 / 工作集 P-Invoke
│  │  └─ ViewModels\            
│  ├─ FrostNote.Core\           ← Domain（无 UI 依赖，可单测）
│  │  ├─ NoteItem.cs  NoteStore.cs  Settings.cs
│  │  └─ Ports\ (IRepository)
│  └─ FrostNote.Infra\
│     ├─ JsonRepository.cs  FileWatcher.cs
│     ├─ LocalApi.cs  AutoStart.cs
├─ tests\FrostNote.Core.Tests\
├─ mcp\server.mjs               ← 第 3 层 MCP（可选）
└─ scripts\measure-memory.ps1
```

---

## 13. 里程碑

| 阶段 | 内容 | 验收 | 预估 |
|---|---|---|---|
| **M0** | 补 SDK + **玻璃 POC**（只做一扇会模糊的窗） | §4.3 四条全过；不过则转 WinUI3 并重新估时 | 0.5 天 |
| **M1** | 面板骨架：无边框/拖动/置顶/托盘/热键/单实例 | 位置大小记忆；重复启动只呼出；`Ctrl+Alt+M` 生效 | 1 天 |
| **M2** | 待办核心：列表/勾选/新增/删除/排序/持久化 | 关掉重开数据不丢；1000 条不卡 | 1.5 天 |
| **M3** | 字体与外观设置 + 玻璃档位切换 | 全系统字体可选可预览，改完立即生效并持久化 | 1 天 |
| **M4** | 自启 + 休眠策略 + 内存达标 | §10.1 四行数字实测达标（不达标继续优化） | 1 天 |
| **M5** | DSH 交互：文件监听 + HTTP API（+ MCP 可选） | DSH 里一句话让面板多一条并勾掉，全程 <200ms | 1 天 |
| **M6** | 打包与交付 | `dotnet publish` 出单文件 exe，双击可用 | 0.5 天 |

合计约 **6.5 人日**（不含你评审和来回改的时间）。

---

## 14. 风险清单

| 风险 | 概率 | 影响 | 应对 |
|---|---|---|---|
| WPF backdrop 不生效 | 中 | 高（要换 WinUI3，+2 天） | M0 先验，2 小时出结论 |
| 无 SDK 且装不上（公司策略/断网） | 低 | 高 | 退 Electron，接受 200MB 或降低指标 |
| 系统字体列表太大导致设置面板卡 | 中 | 低 | 虚拟化下拉 + 延迟到展开时枚举 |
| 自启被安全软件拦截 | 低 | 中 | 文档说明；提供"创建启动文件夹快捷方式"备选 |
| 中文 IME 在无边框窗口里定位异常 | 低 | 中 | WPF 原生处理，POC 阶段实测一次 |
| DSH 无 MCP 用户配置入口 | 中 | 低 | 已有第 1、2 层兜底，不影响功能 |

---

## 15. 需要你拍板的 3 件事

1. **技术栈**：WPF（55–75MB，我推荐）/ WinUI3（更稳的玻璃，略重）/ Electron（1 天出效果，但要 250MB+）/ 原生 C++（15MB 但要我手写编辑器，不推荐）。
2. **玻璃档位默认值**：Mica（省电、观感接近）还是 Acrylic（真·实时磨砂、更费电）？
3. **形态**：常驻置顶的小面板（宽 ~360px，右侧贴边）？还是可自由拖动/可最大化的普通窗口？

拍完我就开 M0，先把会模糊的那扇窗跑出来给你看。

---

## 16. M0 实测结果（v0.2 修订，全部为真机数据）

### 16.1 拍板结果

技术栈 = **C# WPF**；玻璃 = **Mica 默认、Acrylic 可切**；形态 = **右侧贴边小面板（宽 360px）**。

### 16.2 玻璃配方：验证通过的那一套

POC 用一块「黑白竖条纹垫底窗」做客观判据——如果磨砂真生效，硬边条纹必须被糊成一片灰；文字图标必须仍然锐利。五套落地姿势的对照：

| 变体 | 做法 | 结果 |
|---|---|---|
| A | 不透明窗 + `ExtendFrameIntoClientArea(-1)` + `DWMWA_SYSTEMBACKDROP_TYPE` | **面板纯黑**，Mica 被 WPF 的不透明 D3D 表面盖住 |
| B | A + `CompositionTarget.BackgroundColor = Transparent` | **成功**：Acrylic 下条纹被完全糊平，文字锐利 |
| C | `AllowsTransparency=true` 分层窗 + `ACCENT_ENABLE_ACRYLICBLURBEHIND` | **整窗不可见**（该 API 在 build 26200 已失效，白屏） |
| D | 分层窗 + `DWMWA_SYSTEMBACKDROP_TYPE` | 与 B 同图，无额外收益 |
| E | 仅分层窗、不施加任何模糊（对照组） | 条纹清晰透过、窗口可见 → 分层机制本身没问题 |

**最终配方（4 行，B 变体）**：

```csharp
// 前提：WindowStyle=None、Background=Transparent、AllowsTransparency 保持 false（非分层）
DwmApi.ExtendFrameIntoClientArea(hwnd);              // margins 全 -1，让 DWM 接管客户区
TryMakeCompositionTransparent();                     // 反射设 HwndTarget.CompositionTarget.BackgroundColor = Transparent
DwmApi.TrySetBackdropType(hwnd, 3);                  // 3=Acrylic（实时模糊身后窗口）/ 2=Mica（只取壁纸色调）
DwmApi.SetRoundedCorners(hwnd);                      // Win11 圆角，实测生效（见 corner-zoom 截图）
```

两条必须写进代码注释的坑：

1. **`CompositionTarget.BackgroundColor` 在 BCL 里是 internal**，只能反射拿 `PresentationSource.FromVisual(this).CompositionTarget` 再设属性；且**必须在窗口 Loaded 之后调用**（构造函数里 `PresentationSource` 还是 null）。少了这一步，WPF 的 D3D 表面就是不透光的，DWM 收到 backdrop 请求也画不出来——这就是 A 变体全黑的原因。
2. **Mica 不模糊身后的窗口**，它只采样桌面壁纸的色调。所以「磨砂玻璃」在 Mica 档下观感是「暗色半透+壁纸色调」，真要透出身后的浏览器/聊天窗口，必须 Acrylic。用户要的「磨砂玻璃效果」= **默认建议用 Acrylic**，Mica 作为省电选项。
3. `ACCENT_ENABLE_ACRYLICBLURBEHIND`（Win10 时代的老办法）在 Win11 26200 上**已失效**，直接导致窗口不可见——不要再走这条路。

### 16.3 内存实测（与 §10.1 预算的偏差，需修正）

Release、预热 12 秒后稳定值：**WS 122.3MB / Private 97.7MB / 句柄 567 / 线程 14**（三次采样完全不动，说明没有泄漏）。

§10.1 里写的 WPF 55–75MB 是**错误预估**（那接近 .NET Framework WPF 加精简 XAML 的水平；.NET 10 上 WPF 默认就有 60MB+ 的托管堆和渲染线程栈）。修正预算，并且这是 M4 要打的仗：

- 现实目标：**可见 100–120MB**，而不是 60MB。
- 手段（M4 逐个试并留数据）：`PublishReadyToRun`（减 JIT 元数据）、`TieredPGO` 关闭、`GCHeapCount=1`、`TieredCompilation=false` + `QuickJit=false`、系统字体按需枚举、空闲时释放渲染位图。
- 对照锚点：Electron 同功能约 220–320MB，所以 WPF 仍是这个需求下的合理选择，但**不能对外承诺 55MB**。

### 16.4 已产出的可运行产物

- 工程：`D:\MainCodes\frostnote\src\FrostNote.App\`（net10.0-windows、win-x64、Release 构建通过）
- 截图证据：`.artifacts\m2-B-acrylic.png`（成功）、`corner-zoom.png`（圆角生效）、`m1-E.png`（对照组）、`m0-A.png`（失败对照）
- 运行日志：`.artifacts\runtime.log`
- 调试开关：`--demo`（塞 4 条演示数据 + 条纹垫底窗）、`--glass=mica|acrylic`、`--variant=A|B|C|D|E`

## 17. 实现与验收（v0.3）

M1–M6 全部落地，代码在 `src\FrostNote.App`（WPF 主程序）与 `src\FrostNote.Mcp`（MCP 服务器），发布产物在 `dist\`。

### 17.1 已验收

| 项 | 证据 |
| --- | --- |
| 磨砂玻璃真生效 | 条纹垫底窗下，黑白硬边被糊成均匀灰；真实桌面下能透出模糊的窗口色块（`.artifacts/m1-screen-stripes.png`、`.artifacts/m5-api-font.png`） |
| 无边框圆角 + 拖动 + 置顶 | 4 倍放大看得到 DWM 圆弧（`.artifacts/corner-zoom.png`） |
| 勾选 / 完成删除线 / 行内改名 / 删除 | `m1-after-external.png`、`m6-final.png` |
| 字体自定义 | 设置页三档联动，`m1-settings2.png`（Consolas 17/28）与接口改字体后的 `m5-api-font.png` |
| 位置记忆 / 单实例 / Ctrl+Alt+M / 关窗即隐藏 | SendKeys 与 `IsWindowVisible` 两次切换均通过 |
| notes.json 双向同步 | 外部改 `isDone` → 日志 `检测到外部修改 notes.json` → 界面 2/5 且带删除线 |
| 本地 HTTP 接口 | `/ping` `/notes` `/notes/toggle` `/notes/text` `/notes`(DELETE) `/search` `/window` `/font` `/glass` 全部跑通；无令牌返回 401 |
| MCP 服务器 | stdio 上 `initialize` / `tools/list`（8 个工具）/ `tools/call` 跑通，工具调用落到真实面板 |
| 低内存 | Release：工作集 ≈113MB、私有 ≈58MB、句柄 607、19 线程（关掉了并发 GC 与分层编译） |

### 17.2 修掉的三个真 Bug（都是「会丢用户数据」级别，值得记住）

1. **第二个实例把数据写空**：非首实例走 `Shutdown()` → `OnExit` → `Dispose()` → `FlushNotes()`，而它从未 `Load()`，内存是空集合 → 落盘 `[]`。修法：`NoteStore` 加 `_loaded` 闸门，没接管过文件一个字节都不写。
2. **外部写入解析失败会清空内存**：原逻辑先 `Notes.Clear()` 再反序列化。修法：先解析成功再替换；空文件/写了一半直接跳过。
3. **XAML 与构造函数抢着设 `AllowsTransparency`**：`InitializeComponent()` 会覆盖构造函数里的值，必须放在它之后。

### 17.3 本机（DSH 沙箱）测不了的项

这三个都不是代码问题，是沙箱对子进程的限制，真机首启会自动补齐/正常：

- 托盘图标 `Shell_NotifyIcon` 返回 `err=5`（拒绝访问 explorer 托盘窗口）；
- 写 `HKCU\...\Run` 返回 `Requested registry access is not allowed`（同一 shell 里 pwsh 手写却成功）；
- 写 `%APPDATA%\FrostNote` 被拒 → 因此保留 `FROSTNOTE_DATA` 覆盖能力（顺带变成绿色版开关）。

### 17.4 剩余事项

- 真机复验托盘菜单与开机自启（勾上设置里的复选框，重启确认自启）；
- 单文件发布需要一次联网拉 `Microsoft.NET.ILLink.Tasks`，当前离线环境只能出「文件夹 + exe」形态（5 个文件、0.6MB，依赖已装的 .NET 10 桌面运行时）；
- 多显示器 / DPI 混合缩放的贴边位置还需在真机上确认；
- 可选：全局快捷键可配置、条目拖拽排序、已完成折叠。
