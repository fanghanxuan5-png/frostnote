# FrostNote 霜笺

右侧贴边的磨砂玻璃备忘录。WPF / .NET 10，鼠标键盘即用，也能被 DSH（或任何脚本、任何 AI 助手）直接读写。

![面板](.artifacts/m5-api-font.png)

## 现在能做什么

| 能力 | 说明 |
| --- | --- |
| 磨砂玻璃面板 | Windows 11 的 DWM Acrylic（`DWMSBT_TRANSIENTWINDOW`），真实模糊身后的窗口；可切「云母 / 纯色」省电档 |
| 无边框 + 圆角 | 自绘标题栏，拖动即移动；位置、大小记忆到 `settings.json` |
| 待办勾选 | 自绘复选框，完成项加删除线并变暗；双击正文行内改名，悬停右侧 ✕ 删除 |
| 字体自定义 | 字体族 / 字号 / 行高，设置页即时预览，也可以用接口改 |
| 随时呼出 | `Ctrl+Alt+M` 显示 / 隐藏；关窗口 = 收到托盘（不是退出） |
| 单实例 | 重复启动只会把已有窗口叫出来，不会开第二个；也不会碰坏数据文件 |
| 开机自启 | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，不需要管理员；启动时按 `settings.json` 反向对账，挪了 exe 位置也能自愈 |
| 低内存 | Release 实测：工作集 **≈113MB**，私有内存 **≈58MB**，句柄 607，19 线程（对照 Electron 同类 220–320MB） |
| 与 DSH 交互 | 文件即接口 / 本地 HTTP 接口 / MCP 服务器，三层任选 |

## 快速开始

```powershell
# 已经发布好的版本
D:\MainCodes\frostnote\dist\FrostNote\FrostNote.exe

# 从源码构建 + 发布
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet"
& "$env:DOTNET_ROOT\dotnet.exe" publish src\FrostNote.App\FrostNote.App.csproj -c Release -o dist\FrostNote
```

首次启动会在 `%APPDATA%\FrostNote` 生成四个文件：

| 文件 | 用途 |
| --- | --- |
| `notes.json` | 全部备忘，字段即对外契约：`id / text / isDone / createdAt / updatedAt` |
| `settings.json` | 字体、玻璃档位、自启开关、窗口位置、接口端口与令牌 |
| `app.log` | 排障用日志（启动、玻璃应用、外部改动同步、接口错误） |
| `app.ico` | 从程序里摊出来的托盘图标 |

数据目录可以用环境变量 `FROSTNOTE_DATA` 覆盖（绿色版 / 多套数据 / 自动化测试都靠它）。

调试开关：`--demo`（塞 4 条演示数据）、`--settings`（启动即展开外观设置）、`--stripes`（磨砂验收用的条纹垫底窗）。

## 和 DSH 交互

### 第 1 层：文件即接口（零配置）

改 `%APPDATA%\FrostNote\notes.json`，应用会在一瞬间同步进来，界面立刻变。

```json
[
  {
    "id": "a1b2c3d4",
    "text": "买牛奶",
    "isDone": false,
    "createdAt": "2026-11-03T09:00:00+08:00",
    "updatedAt": "2026-11-03T09:00:00+08:00"
  }
]
```

安全设计：解析失败（写了一半、写错格式）时**保持内存原样**，绝不把用户数据清空。

### 第 2 层：本地 HTTP 接口

只绑 `127.0.0.1:5117`，不对外；每个请求都要带令牌（`settings.json` 里的 `apiToken`，首次运行自动生成），
令牌放请求头 `X-FrostNote-Token`，或查询串 `?token=`。

用 `TcpListener` 而不是 `HttpListener`：后者要 URL ACL / 管理员权限，和「开机自启双击即用」冲突。

```powershell
$tok = (Get-Content "$env:APPDATA\FrostNote\settings.json" -Raw | ConvertFrom-Json).apiToken
$h = @{ 'X-FrostNote-Token' = $tok }

# 列表 / 新增 / 勾选 / 删掉
Invoke-RestMethod 'http://127.0.0.1:5117/notes' -Headers $h
Invoke-RestMethod 'http://127.0.0.1:5117/notes' -Method Post -Headers $h `
  -ContentType 'application/json; charset=utf-8' `
  -Body ([Text.Encoding]::UTF8.GetBytes('{"text":"来自 DSH 的一条"}'))
Invoke-RestMethod 'http://127.0.0.1:5117/notes/toggle?id=a1b2c3d4' -Method Post -Headers $h
Invoke-RestMethod 'http://127.0.0.1:5117/notes?id=a1b2c3d4' -Method Delete -Headers $h
```

> PowerShell 5.1 的 `-Body '中文'` 会按 ASCII 发出去变成问号，中文一定要先 `[Text.Encoding]::UTF8.GetBytes()`。

| 路由 | 作用 |
| --- | --- |
| `GET /ping` | 存活 + 条数 + 数据文件路径 + 当前字体/玻璃 |
| `GET /notes` | 全部备忘 |
| `POST /notes` | 新增，body `{"text":"..."}` |
| `POST /notes/toggle?id=` | 完成 / 未完成切换 |
| `POST /notes/text?id=` | 改正文，body `{"text":"..."}` |
| `DELETE /notes?id=` | 删除 |
| `POST /clear-completed` | 清掉所有已完成 |
| `GET /search?q=` | 关键词搜索 |
| `POST /window` | `{"action":"show"\|"hide"\|"toggle"}` |
| `POST /font` | `{"family":"Consolas","size":16,"lineHeight":26}` |
| `POST /glass` | `{"mode":"acrylic"\|"mica"\|"solid"}` |

设置里把 `apiEnabled` 改成 `false` 就完全不监听端口。

### 第 3 层：MCP 服务器

`frostnote-mcp.exe` 走 stdio 讲 MCP，内部转调上面的 HTTP 接口——所以面板会跟着实时刷新，也不会和应用抢文件。

```json
{
  "mcpServers": {
    "frostnote": {
      "command": "D:\\MainCodes\\frostnote\\dist\\frostnote-mcp\\frostnote-mcp.exe"
    }
  }
}
```

令牌默认从 `%APPDATA%\FrostNote\settings.json` 读；也可以给环境变量 `FROSTNOTE_TOKEN` / `FROSTNOTE_PORT` / `FROSTNOTE_DATA` 覆盖。

八个工具：`memo_list`、`memo_add`、`memo_toggle`、`memo_update`、`memo_delete`、`memo_search`、`memo_set_font`、`memo_window`。
