# AutoGameAssistant

基于 Windows 截图 OCR 的本地游戏自动化框架。模型只在编译期参与，运行期执行确定性 IR 或页面动作 plan。

## 环境

- Windows 10/11 x64
- .NET 10 SDK
- Visual Studio 2022+，包含 C++/WinRT 工作负载

## 构建

```powershell
build-aot.bat
# 指定日期版本（YYMMdd）
build-aot.bat 261130
```

版本号使用 `YYMMdd`，例如 `261130`。推送 `v261130` 标签会触发 GitHub Actions 构建并发布 Release；也可在 Actions 中手动运行并指定版本号。

产物在 `dist/`，包含 `aga.exe`、`wgc_capture.dll` 和 `version.txt`。

## 使用

```powershell
# MCP 服务
dist\aga.exe --mcp

# 离线校验 plan（全量错误 + lint 警告，不碰窗口）
dist\aga.exe --check-plan config\asphalt\daily-reward.plan.json

# 执行页面动作 plan（非提权；高完整性级别游戏窗口会被 UIPI 拦截）
dist\aga.exe run-plan config\asphalt\daily-reward.plan.json

# 从中间续跑（跳过 start_steps 前 3 步）
dist\aga.exe run-plan config\asphalt\daily-reward.plan.json --go-on 3

# 只读走位监督（零输入注入）
dist\aga.exe --reflect config\nte\walk-to-dialog.plan.json

# 查看帮助
dist\aga.exe --help
```

高完整性级别的游戏窗口需要提权跑 plan：通过 DSH 插件工具 `aga_run_elevated(plan=...)`，或命令行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools/dsh-aga-mcp/elevated-run.ps1 -Plan <plan.json>`。MCP 常驻（`aga.exe --mcp`）与提权跑 plan（`aga.exe run-plan`）共用 `%LOCALAPPDATA%\AGA\bin\aga.exe` 这一份二进制——Windows 允许多进程同时读执行同一 exe。覆盖 `aga.exe` 时它可能被 MCP 常驻进程锁住，所以更新二进制必须先停掉 MCP（重载插件 / 关掉侧栏连接），拷完再重启。观测类工具（`--read`/`--capture`/`aga_observe`）不需要提权。

### plan 中的事件驱动等待

等加载/战斗结束用固定 `wait_ms` 不稳定，优先按锚点判定：

```json
{"action":"wait","anchor":"任务完成","timeout_ms":300000}
{"action":"wait","anchor":"资源加载中","until_gone":true,"timeout_ms":120000}
```

`wait` 每 300ms 抓帧 OCR：默认任一锚点命中即停，`until_gone:true` 时等全部锚点消失。按页面 id 等待仍用 `expect`/`expect_any`。详见 `tools/dsh-aga-mcp/docs/DETAIL.md` 与 `skills/SKILL.md`。

### plan 控制流

| 动作 | 用法 |
|---|---|
| `goto_if` | 按页面识别结果跳到同段内更靠后的 `label`；只支持 `start_steps` / `loop.steps` / `loop.advance_steps` 内向前跳，编译期校验目标合法性（非法 exit 65） |
| `call_agent` | 挂起并交付现场包（退出码 70），输出 `reason`/`prompt`/`ocr_lines`/`snapshot` 等供 harness 离线判定；`once:true` 让 loop 内只首轮挂起 |

两者由 CLI `run-plan`/`--check-plan` 与 MCP `aga_run_plan` 共同支持。语法细节见 `skills/SKILL.md`。

## 测试

```powershell
dotnet test AutoGameAssistant.sln
```

## 目录

- `src/`：C# NativeAOT 主程序
- `native/wgc_capture/`：C++ WGC 捕获 DLL
- `config/`：模板与页面动作 plan
- `skills/`：harness 使用手册
- `tests/`：自动化测试

## IR 引擎状态（2026-12-08 冻结）

IR/Episode 引擎（`--config`/`--compile-ir`/`TickLoop` 那套）**已冻结，不再是主线**：新功能一律走 page-action（`run-plan`/`aga_run_plan` + `*.plan.json`）。IR 代码保留可编译可测试，仅作算法参考，需要时从中搬运实现到 plan：

| 参考点 | 位置 |
|---|---|
| 位置量化观测指纹（bucket 2%+内容 id+哈希） | `ObservationCompiler.ElementBox` / `Digest` |
| 元素级 diff（appeared/moved/textChanged） | `ObservationDiff` |
| 失败现场落盘格式 | `FailureDump` |
| 经验库/自训练晋升机制 | `ConfigCatalog`/`Experience`（搁置） |

搬运进度见 `TODO.md`。
