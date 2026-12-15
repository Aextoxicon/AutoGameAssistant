# AGA MCP

把 AutoGameAssistant 的 MCP 服务接到 DeepSeek Harness。服务进程由 `aga --mcp` 在 stdio 上提供，工具注册为 `mcp__aga__<tool>`：

| 工具 | 作用 |
|---|---|
| `aga_observe` | 抓窗口一帧并返回 OCR 行（text + pct）+ 帧信号 `signal`，可选存 BMP、`settle_ms` 等待 |
| `aga_click` | 按本帧锚点文字点击（Fold 等值 → 唯一子串 → 编辑距离≤1），坐标由 AGA 现算，支持 `settle_ms` |
| `aga_press` | verb → key_map 发动作键或滚轮（`WheelUp`/`WheelDown` = ±120 一格），`times` 控制连按/格数，回 `changed` 画面变化回执 |
| `aga_compile` | 语义 plan（steps/verb/loop）→ 抓帧补坐标 → 编译 IR |
| `aga_pick` | 按 pct/at 取色回 ROI + HSV 哨兵片段，`wide` 标记渐变 |
| `aga_drag` | 按住左键从 from 拖到 to（pct 坐标），用于翻页等手势 |
| `aga_spatial` | 小地图空间读数：箭头朝向 + 目标方位 + 可走距离，给走/转(dx)建议 |
| `aga_validate_plan` | 纯离线校验 plan 合法性（与执行同一编译器），返回全部 errors 与 lint warnings；改完 plan 先跑这个 |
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
- **exe 必须放在工作区之外**（现装到 `%LOCALAPPDATA%\AGA\bin`）：工作区内的 exe 被 DSH 沙箱以受限令牌启动，`IGraphicsCaptureItemInterop::CreateForWindow` 返回 `0x80070005`，所有工具都会报“窗口未找到或捕获/OCR不可用”。同一个 exe 复制到 `%TEMP%` 或 `%LOCALAPPDATA%` 立刻恢复正常，与 cwd、AOT 无关。
- 目标游戏窗口可见、未最小化（WGC 依赖 DWM 合成）。
- `cordis.patch.yml` 里 `command` 与 `cwd` 已写成绝对路径（exe 在 `%LOCALAPPDATA%\AGA\bin`，cwd 是仓库根目录）；换机器时同步改这两行。
- 坐标不跨 MCP：harness 只传锚点文字与窗口标题。

升级二进制：`build-aot.bat` 后把 `dist\aga.exe` 与 `dist\wgc_capture.dll` 拷到 `%LOCALAPPDATA%\AGA\bin`，再重载本插件。**单 exe 方案**：MCP 常驻（`aga.exe --mcp`）与提权跑 plan（`aga.exe run-plan`）共用同一份 `aga.exe`——Windows 允许多进程同时读执行同一 exe，不冲突。代价是覆盖 `aga.exe` 时它可能被 MCP 常驻进程锁住，所以**更新二进制必须先停掉 MCP（重载插件 / 关掉侧栏连接），拷完再重启**。（历史方案曾用独立的 `aga-runner.exe` 副本以便热更新 runner，2026-12-14 主人拍板改为单 exe + 更新时重启 MCP。）

## 以管理员权限跑 plan（`aga_run_elevated`）

游戏窗口是高完整性级别，MCP 的 `aga_click` 会被 UIPI 拦截，跑 plan 必须提权。插件注册了 `aga_run_elevated` 工具，底层是 `elevated-run.ps1`：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dsh-aga-mcp/elevated-run.ps1 -Plan config/gfl2/daily-full.plan.json
```

两段式设计：外层非提权脚本用 `Start-Process -Verb RunAs` 启动提权的 PowerShell runner，runner 自己把 `aga.exe run-plan` 的输出和 RC 写进 `build/aga-elevated-*.txt`，外层再读回。原因是提权进程无法继承 DSH 的 stdio 句柄——所以 MCP 观察类工具保持非提权，只有跑 plan 这条路径提权，两者互不干扰。提权进程与 MCP 常驻进程共用同一份 `aga.exe`，靠参数（`--mcp` / `run-plan`）区分角色。

工具返回 `{ok, rc, output, error}`，`ok` 表示 `RC=0`。战斗 plan 可能跑几分钟，调用时需相应调高工具超时。

## 配置

`cordis.patch.yml` 插入两项：`@deepseek-ai/dsh-mcp-client`（`serverName: aga`、`transport: stdio`、`command` 为 exe 绝对路径、`args: ['--mcp']`、`cwd` 为仓库根目录）和 `@local/aga-mcp`（本插件自身，注册 `aga_run_elevated` 工具）。

## 事件驱动等待（避免固定延时）

`wait` 除 `expect`/`expect_any`（按页面 ID，取锚点命中数最高的页）外，还支持按裸锚点文本轮询，绕开页面打分：

```json
{ "action": "wait", "anchor": "任务完成", "timeout_ms": 300000 }
{ "action": "wait", "anchor": "资源加载中", "until_gone": true, "timeout_ms": 120000 }
```

每 300ms 抓帧 OCR，命中锚点即停（出现模式）/ 锚点消失即停（`until_gone`），超时失败。`anchor`/`anchors` 任一命中即算出现；`until_gone` 要求全部消失。等待期间全局点击照常生效（如“全部跳过”）。

## 出问题先看

1. `aga --mcp` 手动跑一次，喂 initialize/tools/list 看是否回 JSON-RPC。
2. 工具返回“窗口未找到或捕获/OCR不可用”：窗口标题子串不对，或 `wgc_capture.dll` 不在 exe 旁。
3. 连接不上时 `failOnStartupError: true` 会让插件激活失败，先修好再重载。
