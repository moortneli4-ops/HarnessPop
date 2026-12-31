# HarnessPop

在等 AI 写完代码时，你可以放心切去剪视频、画图或者打音游。等回答结束，HarnessPop 会在 Windows 主屏上弹出一张漫画风全屏卡片。看完点一下，提醒就收起来，下一次有新消息再出现。

![HarnessPop 的 GPT 主题，展示两条模拟任务](docs/harnesspop-gpt.png)

## 多个窗口，一次看完

| 来源 | 提醒内容 |
| --- | --- |
| Codex Desktop | 回答完成、异常中断、用量耗尽与预计刷新 |
| DSH | 顶层会话完成，跳过子代理 |
| Cursor | 主会话回答完成 |
| Antigravity | 会话从工作状态回到空闲 |

每个来源都有自己的配色。多条消息合并后，背景色条按各来源的消息数分配。每页展示两条，每 5 秒翻页。点击任意位置会清空当前全部提醒，后台监听继续运行。

| DSH | Cursor | Antigravity |
| --- | --- | --- |
| ![DSH](docs/harnesspop-dsh.png) | ![Cursor](docs/harnesspop-cursor.png) | ![Antigravity](docs/harnesspop-antigravity.png) |

截图来自程序内置的模拟任务。回答结束并不保证任务执行成功，额度刷新也以客户端实际读数为准。

## 在 Windows 上使用

适用于 Windows 10 / 11 x64。需要 .NET Framework 4.8 和系统自带的 WPF、WinSQLite。下载仓库 ZIP 并完整解压，进入包含 `Pop.cs` 的目录，在 PowerShell 中运行下面两条命令。

```powershell
.\build.cmd
.\HarnessPop.exe preview | Out-Null
```

第一条命令使用系统的 C# 编译器生成 `HarnessPop.exe`。第二条命令只在当前目录生成四张 `harnesspop-*.png` 预览图，使用虚构任务，无需登录或启动任何 AI 客户端。

### 开启和关闭

**开启会同时设置当前用户登录时自动启动。** 首次开启前，请把整个文件夹移到准备长期使用的位置。开启后会读取本机的会话记录，建议先阅读下方隐私说明。

```powershell
.\HarnessPop.exe on | Out-Null
```

停止提醒并移除登录自启动项，运行以下命令。

```powershell
.\HarnessPop.exe off | Out-Null
```

| 命令参数 | 行为 |
| --- | --- |
| `status` | 查询进程是否正在监听，退出码 0 表示运行中，2 表示未运行 |
| `saved` | 查询保存的开关，退出码 0 表示开启，2 表示关闭 |
| `resume` | 按保存的开关启动，也是双击程序时的默认行为 |

在 PowerShell 中执行 `.\HarnessPop.exe status | Out-Null` 后，用 `$LASTEXITCODE` 查看退出码。开关命令返回 9 时，请检查当前用户的配置目录和注册表写入权限。卸载时先执行 `off`，再删除程序目录。可按需清理 `%LOCALAPPDATA%\CodexPop` 下的开关与额度提醒状态。

## 本地数据与隐私

程序在本机轮询客户端记录，无需 API Key。启动时跳过已有的完成记录。支持的来源包括 Codex 的会话索引和日志、DSH 的压缩会话日志、Cursor 的项目记录和本地数据库，以及 Antigravity 的会话摘要和对话记录。客户端目录或记录格式变化可能导致漏报。

**提醒可能显示会话标题、请求或回答片段。** 录屏、直播或共享桌面前建议先执行 `off`。本仓库不包含个人会话、账户信息或本机运行状态。登录启动项位于当前用户的 `Software\Microsoft\Windows\CurrentVersion\Run` 下，名称为 `CodexPop`。为了兼容更名前的版本，状态目录和启动项沿用旧名称。升级前请先用旧程序执行 `off`，再用 `HarnessPop.exe on` 启用新版。

## 自定义形象

默认圆形徽章显示来源名称。你可以在程序旁放置自己有权使用的透明 PNG，例如 `pet-gpt.png`、`pet-dsh.png`、`pet-cursor.png`、`pet-antigravity.png`。中断表情在文件名末尾加 `-error`，例如 `pet-gpt-error.png`。更换后重新启动程序即可。

项目随附 [Zstandard](https://github.com/facebook/zstd) 1.5.7 的 Windows x64 动态库，用于读取 DSH 压缩日志。请保留 [第三方许可](libzstd-LICENSE.txt)。

### 用实际模型选择形象（DSH）

DSH 提醒沿用原有蓝色背景和 DSH 来源标识，但立绘会根据本轮回答记录中的实际模型 ID 自动选择。若记录没有实际模型，则使用同轮请求记录；未知或无法匹配时沿用来源默认形象。GPT、DeepSeek、Claude、Gemini、GLM、Kimi、Qwen、Grok 均可识别。同一 Harness 的不同模型可以同时出现在合并提醒上，背景颜色仍由 Harness 分配。其他 Harness 在无法可靠识别实际模型时继续沿用原默认形象。

可在程序旁放置对应的透明 PNG（未放置时仍兼容原有来源 PNG）：

| 模型家族 | 文件名 |
| --- | --- |
| GPT | pet-model-gpt.png |
| DeepSeek | pet-model-dsh1.png |
| Claude | pet-model-claude.png |
| Gemini | pet-model-gemini.png |
| GLM | pet-model-glm.png |
| Kimi | pet-model-kimi.png |
| Qwen | pet-model-qwen.png |
| Grok | pet-model-grok-witch.png |

异常表情在扩展名前加 -error。图像必须由使用者自行提供，本仓库不分发本机桌宠立绘。模型识别完全在本地进行，不调用 API，也不上传日志。
