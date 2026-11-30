# AGA MCP

把 AutoGameAssistant 的 MCP 服务接到 DeepSeek Harness。服务进程由 `aga --mcp` 在 stdio 上提供，工具注册为 `mcp__aga__<tool>`：

| 工具 | 作用 |
|---|---|
| `aga_observe` | 抓窗口一帧并返回 OCR 行（text + pct）+ 帧信号 `signal`，可选存 BMP、`settle_ms` 等待 |
| `aga_click` | 按本帧锚点文字点击（Fold 等值 → 唯一子串 → 编辑距离≤1），坐标由 AGA 现算，支持 `settle_ms` |
| `aga_press` | verb → key_map 发动作键或滚轮（`WheelUp`/`WheelDown` = ±120 一格），`times` 控制连按/格数，回 `changed` 画面变化回执 |
| `aga_compile` | 语义 plan（steps/verb/loop）→ 抓帧补坐标 → 编译 IR |
| `aga_pick` | 按 pct/at 取色回 ROI + HSV 哨兵片段，`wide` 标记渐变 |
| `aga_run_plan` | 前台执行通用页面动作 plan |
| `aga_job_start` | 准备后台 plan 任务，返回 `job_id`、`status_path` 和 `launch_command` |

## 后台任务

`aga_job_start` 只准备任务，不会代替 DSH 注册后台 Job。Agent 必须把返回的 `launch_command` 交给 DSH 的 `pwsh` 后台工具（`run_in_background: true`），然后结束回合。

- 运行中：模型不参与，稳态不消耗 token。
- 成功：`status.json` 写 `succeeded`，supervisor 保持休眠，不触发 DSH 完成通知。
- 失败：`status.json` 写 `needs_help`，supervisor 非零退出，DSH 唤醒当前 Session。
- 状态与日志：`%LOCALAPPDATA%\AGA\jobs\<job_id>\status.json`、`output.log`。
- 成功任务会留下一个休眠 supervisor，直到对应 DSH Job 被停止；这是成功静默的代价。

## 运行前提

- `dist/aga.exe` 已构建（`build-aot.bat`），且同目录有 `wgc_capture.dll`。
- **exe 必须放在工作区之外**（现装到 `%LOCALAPPDATA%\AGA\bin`）：工作区内的 exe 被 DSH 沙箱以受限令牌启动，`IGraphicsCaptureItemInterop::CreateForWindow` 返回 `0x80070005`，所有工具都会报「窗口未找到或捕获/OCR不可用」。同一个 exe 复制到 `%TEMP%` 或 `%LOCALAPPDATA%` 立刻恢复正常，与 cwd、AOT 无关。
- 目标游戏窗口可见、未最小化（WGC 依赖 DWM 合成）。
- 设置环境变量 `AGA_REPO` 为 AutoGameAssistant 仓库根目录，例如 `setx AGA_REPO C:\path\to\AutoGameAssistant`；`cwd: '%AGA_REPO%'` 用它解析相对配置路径。
- 坐标不跨 MCP：harness 只传锚点文字与窗口标题。

升级二进制：`build-aot.bat` 后把 `dist\aga.exe` 与 `dist\wgc_capture.dll` 拷到 `%LOCALAPPDATA%\AGA\bin`，再重载本插件。

## 配置

`cordis.patch.yml` 插入一行 `@deepseek-ai/dsh-mcp-client`：`serverName: aga`、`transport: stdio`、`command` 为 `%LOCALAPPDATA%\AGA\bin\aga.exe`、`args: ['--mcp']`、`cwd` 为 `%AGA_REPO%`（工具里的相对配置路径按它解析）。

## 出问题先看

1. `aga --mcp` 手动跑一次，喂 initialize/tools/list 看是否回 JSON-RPC。
2. 工具返回「窗口未找到或捕获/OCR不可用」：窗口标题子串不对，或 `wgc_capture.dll` 不在 exe 旁。
3. 连接不上时 `failOnStartupError: true` 会让插件激活失败，先修好再重载。
