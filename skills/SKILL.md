---
name: aga-harness
description: |
  通过 AGA MCP 工具（observe/click/drag/press/compile/pick/spatial/job_start/run_plan）在编译期探索游戏界面，把自然语言需求烘焙成可执行 IR 或结构化扫描计划。当用户说“给这个游戏写自动化”“编译一段游戏操作”“探索这个游戏怎么点”“自动玩这个游戏”时使用。只管编译期，不管稳态运行期，也不管单步点击。
---

# AutoGameAssistant · harness 操作手册

给接在 `aga --mcp` 上的模型看。目标：按本手册走完“需求 → 探索 → 烘焙 IR”，产出一条 `--check` 能过、`--arm` 真能跑的 IR。

AGA 只暴露确定性工具，坐标永不跨 MCP：你只传窗口标题和锚点文字，坐标由 AGA 按当帧画面算。**你负责决策与验收，AGA 负责观测与执行。**

## 边界（先读，避免误用）

| 场景 | 用不用本手册 |
|---|---|
| 给游戏编一段自动化流程、探索陌生界面、把需求烘焙成 IR | ✅ 用，走下面的探索循环 |
| 用户说“点一下保存”“按一下 E”“看看屏幕现在有什么” | ❌ 直接调 `aga_click` / `aga_press` / `aga_observe`，不要起整套探索 |
| 稳态 IR 跑挂了 | ❌ 不归你。框架走 `failure_policy`（gap → suspend → calibration_request），那时才会临时把叫回来重新编译 |

你**不**负责：稳态自治、运行期分诊、任何需要改 AGA 代码的事。你是编译期的规划器兼裁判，烘焙完就退出。

## 一、开工三问（第一件事，先问用户）

在碰工具之前先问，答案直接决定后面怎么规划。游戏自带的能力比自己复刻便宜几个数量级——**能借游戏的，别自己写**。

| 问 | 为什么 | 答案怎么用 |
|---|---|---|
| 游戏有没有自动/辅助功能？自动寻路、自动战斗/托管、辅助驾驶（如 TouchDrive）、一键领取/扫荡、自动跳过对话；开关在哪？ | 有→AGA 只做“触发自动 → 设目标 → 等待 → 确认结果” | 有就**不写**细粒度操作 |
| 流程是固定菜单，还是自由操作？ | 菜单→锚点序列好写；自由操作→状态不有限，探索难收敛 | 决定 plan 是一次性链还是带环 |
| 有没有原生手柄？ | 手柄 UI 会把按键提示画在屏幕上（A 确认 / RT 闪避），OCR 一读就知道按哪个 | 有→优先手柄 verb；没有→键鼠，键位要问用户或查 key_map |

三问答不齐就带着默认值继续，但要在最终产出里标明哪些是假设。

## 二、工具用法与边界

### `aga_observe`
- 参数：`window`（窗口标题子串，必填）、`lang`（可选）、`snapshot`（可选，把整帧原图存成 BMP 的路径）、`settle_ms`（可选，抓帧前等待毫秒，0~10000）、`force_refresh`（可选，忽略 OCR 缓存强制重识别）、`config`（可选，含 `pages` 签名的配置文件路径）。OCR 统一使用纯 C# SimdPaddleOCR，无 winocr 兼容模式。
- 返回：`width`/`height`、`lines`（每条含 `text` 和 `pct` 四元组）；给了 `snapshot` 会返回 `snapshot` 路径（写盘失败返回 `snapshot_error`，不影响 OCR）。传了 `config` 时额外返回 `page.status`（`unique`/`ambiguous`/`unknown`）、唯一命中时的 `page.current_page` 与 `page.candidates`。
- **页面识别**：`unique` 才可按 `current_page` 决策；`ambiguous` 不要猜，改用截图确认；`unknown` 可能是过场帧、OCR 缺失或页面未配置，等 `settle_ms` 后重试。当前页面锚点是单行 OCR 文本，标题被拆成多行时不要直接写整句。
- 返回 `signal`（帧特征）：`digest`（帧字节 hash，同帧稳定、画面变则变）、`distinct_colors`（采样到的不同颜色数）、`diversity`（0~1，颜色多样性）、`kind`（`text`/`plain`/`textured`）。
- **`lines` 为空时看 `signal.kind`**：`plain`（大面积纯色）多半是 splash/加载页，等 `settle_ms` 再 observe；`textured`（画面有内容却没文字）多半是无文字场景或过场，别当加载页反复等。连续两次 `digest` 相同且 `kind` 为 `plain` 就是静止加载页；`digest` 在变说明画面在动（转圈/过场）。
- **判预期必须带 `snapshot`**：你要看的是截图，不是光靠 OCR 文本。BMP 是本地路径，读图判断在你侧完成。
- 这是唯一只读的观测入口，每步执行后都要调一次。

### `aga_click`
- 参数：`window`、`anchor`（本帧 OCR 行文字，**原样复制**；抄不全时给**唯一子串**也行）。
- 行为：按锚点文字找坐标，匹配顺序 = 精确等值（先 Fold：去空格、全角转半角、统一小写）→ 唯一子串（≥2字）→ 编辑距离≤1 的唯一最佳（≥4字）。多处命中一律不点，报错。
- 报错：`锚点“X”不在当前画面里` = 锚点写错、或界面已经变了；先 observe 看当前帧，再判断是抄整行还是换唯一子串。
- 坐标不需要也不能由你提供。

### `aga_pick`
- 参数：`window`、`at`（像素 `x,y`）或 `pct`（`0~1` 的 `x,y`，二选一）、`radius`（取样半径像素，默认 20）。
- 行为：抓当前帧 → 在指定点周围取色 → 回可直接写进 IR 的 `pct` 与 `hsv_min`/`hsv_max`/`min_ratio`。
- 用途：**颜色类锚点**（血条、氮气条、选中项高亮）靠它落地，你只需在截图上指一个点，不用碰 HSV 数值。
- 返回里 `wide: true` 表示这块是渐变或混色，不太适合当哨兵；换更纯的色块或缩小 `radius` 再采。

### `aga_drag`
- 参数：`window`、`from`/`to`（客户区 pct `x,y`，如 `0.8,0.5` → `0.3,0.5`）、`ms`（拖动总时长，默认 300）、`settle_ms`（可选）。
- 用途：分页滑动等手势。坐标用 pct，别用像素。

### `aga_press`
- 参数：`window`、`verb`（必填）、`times`（可选，连按/滚轮格数，默认 1）、`config`（可选，配置文件路径）、`settle_ms`（可选，按键前等待）、`wait_ms`（可选，按键后取变化回执的等待窗，默认 400，传 0 关闭）。
- 行为：给了 `config` 就按里面的 `key_map` 把 verb 映射成键；不给就把 verb 当键名直发（单字符键或 `Esc` 这类）。返回 `changed:true/false` 表示等待窗内画面是否变化，取不到帧时为 `null`，这只是弱证据，不代表按键已生效。
- `WheelUp` / `WheelDown` 是滚轮一格（鼠标滚轮 `WHEEL_DELTA` = ±120），配合 `times` 可连续滚多格；也可在 `key_map` 里把 `zoom_in` 之类 verb 映射到这两个键名。
- 7 个 verb：`move_vec`、`look`、`confirm`、`cancel`、`dodge`、`attack`、`skill`。`cancel` 默认映射 `Esc`，用于回退。
- 节奏值（连按间隔、冷却）在 `config` 里，拿不准就问用户，**不要照抄别的游戏**。

### `aga_compile`
- 参数：`window`、`source`（源配置路径，必填）、`nomination`（JSON）或 `steps`（`[{name,anchor,verb,loop}]`，二选一）、`goal`（可选）、`output`（可选）、`force`（可选）、`mode`（可选，默认 `merge`）。
- `mode`：`merge` 保留已有元素/ROI/loop，新增或复用，同名 loop 整体替换并留在原位置；`replace` 全量重建，只保留源配置的词汇、按键与失败策略；`loops` 只整体替换本次指定的 loop，其他 loop 与元素全部保留。
- 行为：内部抓帧给锚点补坐标 → 按 `mode` 合并或替换 → 编译 IR → 落盘（默认源同名 `.ir.json`）。
- 返回：`ok`、`path`、元素/ROI/环数量；`unresolved` 是没命中锚点的警告清单，**只警告不阻塞**。
- **当前编译能力**：`steps` 每一步可写 `name`/`anchor`/`verb`/`loop`。`verb` 填配置里已声明的动作 id，缺省 `confirm`。`loop` 相同的**连续**步骤归为一环；末环末锚点是终点证据，中间环末锚点触发跳下一环。不写 `loop` 时全部合成单环（兼容旧行为）。`anchor` 留空表示该步是纯动作（方向键扫描、滚轮回退这类无屏幕文字的操作），编成 `else` 分支**持续执行**该 `verb`，与同段有锚点的步骤配合：没看到锚点就一直发动作键，看到就走锚点步。一段里多个空锚点步只取第一个 `verb`。

### `aga_spatial`
- 参数：`window`（必填）、`gain`（度/鼠标像素，默认 0.1）、`tol`（直走角度容差，默认 12）、`settle_ms`（可选）。
- 返回：箭头朝向、青色目标方位、沿朝向的可走距离，以及该车走/转（给 dx 像素）/转向开阔。只用于判断走位，不替用户做实时瞄准或走位。

### `aga_job_start`
- 参数：`plan`（已存在的 plan JSON 路径）。
- 行为：返回 `job_id`、`status_path` 和 `launch_command`；必须用 DSH 后台工具（`run_in_background=true`）执行 `launch_command` 后结束回合，成功静默，`needs_help` 时由后台任务退出通知。
- 运维（2026-12-16）：`status.json` 的 `state` 有 `prepared/running/succeeded/needs_help/terminated`，带 `pid` 与 `updated_at`；`running` 是非终态。后台任务被强杀（如 DSH 后台工具超时整树杀）时收不到 Ctrl 事件，status 会永停 `running`——先跑 `aga --sweep-jobs [目录]`（缺省 `%LOCALAPPDATA%\AGA\jobs`）：running 且 pid 已死且 `updated_at` 陈旧超过 15 分钟的 job 会被补写 `terminated`（error=orphaned_supervisor）；活进程与新鲜状态不动。启动新 job 前 `aga_job_start` 会自动顺带清扫一次。想主动关停驻留 supervisor 用 `tools/send-ctrl-break.ps1`（发 CTRL_BREAK，写 terminated 并杀子进程树）。跑 supervisor 的 DSH 后台任务必须显式加长超时（默认 120 秒会被整树杀）。

### `aga_run_plan`
- CLI 等价命令：`aga run-plan <plan.json>`，输出同一份 JSON 结果。
- 从中间续跑：`--go-on <n>` 跳过 `start_steps` 前 n 步（0 起），`--go-on loop.steps:<n>` 跳过每轮 `loop.steps` 前 n 步；越界或格式错退出码 64。跳过只影响执行起点，不补前置状态（页面未识别、`capture_label` 的 label 为空、global 冷却未启动），失败信息里的 `start_steps[3]` 下标可直接复用。
- **断点续跑（2026-12-17）**：`--checkpoint <file>` 让 `run-plan` 每成功一步原子写断点（plan 原文 SHA256 `plan_hash`/`section`/`step_index`（下一步起点）/`iteration`/`page`（当前识别页面）），落在 `step_index` 之前的一步已完成；`--resume-from <file>` 从断点续跑。恢复只认 `plan_hash` 与 plan 原文一致的断点（plan 改过就忽略、从头跑并覆盖），且 `loop.steps` 断点要求恢复瞬间识别页面与断点 `page` 一致，否则退回重跑 `start_steps` 重新进页——防止场景漂移后硬续。断点由 supervisor 自动接线（见下），也可手动：`aga run-plan <plan> --checkpoint <file> --resume-from <file>`。`--go-on` 与断点并存时断点优先。失败 exit 69 保留断点，成功收尾清断点。
- **supervisor 自动续跑（2026-12-17）**：`aga_job_start`/`--supervise-plan` 每轮子进程固定用 `<jobDir>/checkpoint.json` 写断点；上一轮 exit 69（可重试失败）时下一轮自动带 `--resume-from` 从断点续，不从头重跑；exit 0 清断点从头开新一轮。永久性失败（64/65/66/70）或连续 5 轮失败交还 `needs_help`，断点保留，agent 修好后可用 `run-plan --resume-from <jobDir>/checkpoint.json` 手动续。
- **资源占用采样（2026-12-17）**：supervisor 每轮以 1s 间隔轮询子进程，采 CPU 累计处理器时间与峰值工作集内存，追加写入 `<jobDir>/perf.json`（原子替换）。结构：`rounds_samples[]` 每轮 `{cpu_seconds, peak_working_set_mb, wall_seconds, samples}`，聚合 `total_cpu_seconds`/`peak_working_set_mb`（取各轮最大）/`total_wall_seconds`。查历史资源占用直接读 perf.json；这是新增采集能力，此前 job 无此文件。
- **critic 自纠错闭环（2026-12-17，opt-in）**：失败后由外部 agent（不内嵌模型）读信息隔离现场包→单步补丁→重锚断点→从失败步续跑。开启条件：`--supervise-plan <plan> --job-dir <dir> --critic [--critic-max-attempts N]`（N 默认 3）。失败（exit 69/70）时子进程把现场包写到 `<jobDir>/critic-request.json`（字段 `attempt/plan_path/exit_code/error/path/step_index/iteration/page/ocr_lines[]/snapshot/snapshot_error/prior_steps[]/instruction`，只有指令+观察+动作轨迹+失败信号，不含 plan 全文）；supervisor 写 `status.json` 的 `state=needs_critic`、`error` 为现场包路径后退出交还 agent，累计补丁数 ≥ N 则写 `needs_help`。**agent 处理流程**：①读 `critic-request.json`（必要时看 `snapshot` 指向的 BMP）；②诊断，写补丁 `<patch.json>`（`--patch-file` 同格式，加 `diagnosis`/`failure_example` 两个说明字段）；③`aga --apply-critic <plan> --patch-file <patch.json> --checkpoint <jobDir>/checkpoint.json`——走 baseline=ok 门禁+编译+min_index+postcheck，通过后改 plan、把断点 `plan_hash` 重锚到新 plan（step/iteration/page 不变）、写 `<jobDir>/critic-audit.jsonl` 一行；④重启 supervisor（`aga_job_start`）从重锚断点续跑。需要回退时 `aga --restore-critic <plan> --checkpoint <cp>`：plan 回到 `.critic-bak` 并重锚断点。补丁仍只改单个 step、`min_index` 之前的步骤禁改、pages 全局段不可改。默认不开 `--critic` 时行为不变（失败直接 needs_help）。退出码与 `--patch-plan` 对齐：64 参数/结构、65 门禁与编译、66 文件不存在。
- 游戏窗口若是高完整性级别，普通 `aga_click` 会被 UIPI 拦截。此时**必须走 DSH 插件工具 `aga_run_elevated(plan=...)`**（提权跑 plan，底层用 `bin/aga-runner.exe`），不要用 MCP 的 `run_plan`。观察类工具仍可非提权使用，两者互不干扰。
- 通用页面动作协议：plan 含 `pages`、`start_steps`、`loop`；动作支持 `click`/`click_any`/`click_at`/`click_if`/`press`/`back`/`wait`/`stop_if`/`skip_iteration_if`，页面用锚点识别，循环按 `identity_pct` 区分列表项。`back` 相当于按 Esc（点"返回"失败时回退），保留为唯一按键语法糖；`next` 是旧按键语法糖（0 个 plan 在用），新 plan 统一用 `press` 写键名，`next` 仅作兼容别名。Asphalt 专用配置放 `config/`，不再放 build 临时目录。
- `pages`：页面 id → 锚点列表与可选 `identity_pct`；`start_steps` 是进入循环前的动作；`loop` 指定列表页、最大迭代与每项动作。`advance_steps` 非空时替代固定 `next_key`，用于点击箭头等自定义切项动作。
- 动作步骤：`click` 单锚点，`click_any` 多锚点，`click_at` 按 `at_pct` 坐标点击，`click_if` 锚点命中才点 `at_pct`（单次判定），`press` 按键（写键名，如 `Escape`/`Enter`/方向键），`back` 返回（相当于按 Esc，保留的语法糖），`wait` 等待，`close` 关窗口（可选 `at_pct` 指定关闭按钮），`mouse_move` 按 `dx`/`dy` 像素移动鼠标（至少一个非零，范围 ±4000），`walk_to` 小地图闭环走位（`nav_gain`/`nav_tol`/`nav_hold_ms` 等可调；用户未明确要求时不要启用，实时走位交还用户），`stop_if` 命中时正常终止 plan/loop，`skip_iteration_if` 命中时返回 `return_page` 并跳过本轮；`optional=true` 表示锚点不存在时跳过，`expect_any` 表示动作后必须确认的目标页集合。
- 单复数统一：锚点一律用 `anchors`（单数 `anchor` 是兼容别名，新 plan 不写）；页面等待一律用 `expect_any`（单数 `expect` 是兼容别名）；页面跳过一律用 `skip_if_pages`（单数 `skip_if_page` 是兼容别名）。现有 plan 的单数字段仍全部有效，不需要迁移。
- 双击：`double_press: true` 让动作在同一目标上执行两次（1s 内，保留的语法糖），支持 `press` 与点击类（`click`/`click_any`/`click_at`/`click_if`/`close`/`click_label`），间隔用 `press_gap_ms`（默认 80，双击时钳制在 1s 内）。点击类双击定位一次后同坐标连点，不在两次之间重新 OCR。`times: 2` 是旧的连点写法（1 个 plan 在用），新 plan 统一用 `double_press`，`times` 仅作兼容别名。`back` 与 `click_template` 不适用双击。
- 条件跳转：`goto_if` 动作按页面识别结果跳转，格式 `{"action":"goto_if","goto_if":{"page":"页面id","label":"标号"}}`；任意 step 用 `label` 声明为跳转目标。只支持同一列表（`start_steps`/`loop.steps`/`loop.advance_steps`）内向前跳，禁止重复 label 与向后跳，编译期校验目标合法性（非法退出码 65）。不命中则顺序执行下一步；不引入调用栈/状态机/运行期 AI，原有 plan 无需迁移。
- 呼叫 AI：`call_agent` 动作主动挂起并交付现场包，格式 `{"action":"call_agent","reason":"为何需要人工判定","prompt":"给接手AI的提示词","include_snapshot":true,"once":true}`；四个字段只用于该动作。`reason` 是给人看的挂起说明；`prompt` 是给接手 AI 的明确指令（写清任务、输入、期望返回格式，如"读snapshot与ocr_lines返回 {rank,first_tag_pct,note} 的JSON，只给决策不直接操作"）；`include_snapshot` 附带截帧 BMP 路径；`once:true` 让 loop 内只首轮挂起、后续轮次跳过（段位一局固定时必开，避免每辆车都停）。执行到此处停止（退出码 70），输出 JSON 含 `agent_request`：`reason`/`prompt`/`path`/`step_index`/`page`/`ocr_lines`/`snapshot`/`snapshot_error`/`prior_steps`。AGA 不内嵌 AI，现场包交给 harness 离线判定后续；抓帧失败也交付带 `snapshot_error` 的包，不阻塞挂起。
- **可用性（2026-12-15）**：`goto_if`/`call_agent` 已被执行器、CLI `--check-plan`/`run-plan` 与 MCP `aga_run_plan` 支持；MCP schema 三处 step（`start_steps`/`loop.steps`/`loop.advance_steps`）均列出这两个 action 及 `label`/`goto_if`/`reason`/`prompt`/`include_snapshot`/`once` 字段。
- **改 plan 用补丁（2026-12-15）**：agent 修改 plan 步骤必须走 `aga --patch-plan <plan> --patch-file <patch.json>`，不直接整文件重写。补丁描述 `{"op":"replace|insert|delete","section":"start_steps|loop.steps|loop.advance_steps","index":N,"step":{...},"min_index":M,"baseline":"pre|ok","dry_run":true}`，全部字段 snake_case；`step` 在 delete 时省略。约束：只允许单步 replace/insert/delete，`window`/`pages`/`label_map` 等全局段不在可改路径上；`min_index` 之后的步骤才可改（call_agent 现场包的 `step_index` 就是挂起点，挂起点之前的步骤禁改）；`baseline:"ok"` 要求 plan 与 `.ok` 快照逐字节一致才动手；`dry_run:true` 只校验不写盘。改完先 `dry_run`，再真写，然后用 `--go-on` 单步验证，跑通才同步 `.ok`。失败退出码：参数/结构 64，编译与范围 65，文件不存在 66。
- 等待与循环：
  - `wait` 有两种驱动方式，都带 `timeout_ms`（超时失败）：`expect_any` 按**页面 id** 等（取锚点命中数最高的页，平局时先定义的页胜出）；`anchors` 按**裸锚点文本**轮询，每 300ms 抓帧 OCR，绕开页面打分——`until_gone:true` 时等锚点全部消失，否则任一命中即停。等加载、等战斗结束优先用后者，别用固定 `wait_ms` 猜时间。
  - `click_at`/`press` 配 `interval_ms` + `expect_any` 可循环点击/按键直到目标页出现；`click_if` 不支持 `interval_ms`。
  - 等待期间 `global_clicks`/`global_keys` 照常生效（如“全部跳过”可自动点掉）。
- 全局条件反射：`global_clicks` 支持 `region_pct` 区域点击；`global_keys` 支持 `anchors`/`key`/`cooldown_ms`/`exclude_pages`/`region_pct`，用于连接失败、弹窗关闭等自动处置。
- 返回：`iterations`、`stopped`、`items[{iteration,title,status}]`；失败时带 `error`。`error` 末尾可选带 `@page:<id>`——只有失败帧识别到页面时才追加，识别不到就没有；用它判断失败发生在哪个页面，不要因为没有这截就当识别失败。
- 适用：固定卡片列表扫描与每日赛事领奖；遇到稀缺资源奖励仍需先问用户。

## 三、探索循环（编译期主流程）

```
需求 + 开工三问答案
   ↓
出初始 plan（语义步骤序列）
   ↓
┌→ 对每个未完成步骤：
│  1. aga_observe（带 snapshot）看当前画面
│  2. 判“上一步符合预期吗”（见三判据①）
│     - 符合 → 锁定这一步及其坐标，推进下一步
│     - 不符 → aga_press "Esc" 回退，最多 2 次，每次回退后重新 observe
│     - 2 次仍不符 → 带上当前截图问用户（手动操作或给指示）
│  3. 用户给了指示 → 只重写从失败步起的剩余 plan，已成功步骤和坐标锁死不动
└  直到所有步骤成功
   ↓
aga_compile 烘焙 IR → 产出 path
```

**每步都要 observe**，不要凭上一次的画面连点两次。界面是活的，锚点位置会变。

## 四、三个判据（闭环能不能收敛全靠这三条）

| 判据 | 怎么判 |
|---|---|
| ① 上一步符合预期 | 看 `snapshot` 截图：上一步预期的结果是否出现了——目标锚点文字重新可见、目标界面元素出现。**不是**看 AGA 给了什么 Success/Fail 信号，是你自己看图。 |
| ② 何时问用户 | 只有两种：Esc 回退 2 次仍不符；或碰到危险动作。除此以外自己往下走，不要频繁打扰。 |
| ③ 怎么改 plan | 只改从失败步起的剩余步骤。前面已经成功的步骤与坐标**锁定不动**——重跑整条会引入新的不确定性，还可能撞进不可逆操作。 |

## 五、危险动作黑名单（先问用户，不要试）

碰到以下任何一项，**停，先问用户**，哪怕它在 plan 里：

- 购买、支付、充值、消耗钻石/点券等任何真实货币或稀缺资源操作
- 删除角色、重置、清空存档、清除数据
- 退出挑战、放弃任务、离开队伍——进度可能丢弃
- 对话框 message 你还没读就点确认（先 observe 读文字）
- PVP 匹配 / 排位开始（耗时且不可逆）

“先问”的意思是不做实验、不 Esc 试探，直接把截图和用户需要知道的信息摆出来等指示。

## 六、预算上限（防止无限探索）

| 护栏 | 值 | 超限怎么办 |
|---|---|---|
| 单步 Esc 回退 | 最多 2 次 | 仍不符 → 问用户 |
| 总步数 | 40 步 | 报“探索不收敛”，停 |
| 连续无新发现 | 5 步 | 提前停，报当前卡在哪 |
| 问用户次数 | 3 次 | 报“此路径太脏，建议示教式演示”，转人工 |

探索要么收敛（烘焙 IR，你退出），要么明确失败（报给用户），**不存在无限接管**。

## 七、陷阱清单

| 陷阱 | 正确做法 |
|---|---|
| **锚点写成子串** | **锚点文字抄 OCR 行的完整文本，不要用子串**。全屏锚点是“文本包含即命中”，写“确定”会命中别人的“确定并退出”，导致假成功。写“确定并退出”完整原文。（ROI 锚点没这问题，但你不知道哪个是 ROI，一律抄完整。） |
| 锚点自己改写/翻译 | `anchor` 和 `when.text` 必须原样复制 OCR 行。空格、全角、生僻字都照抄，归一由框架做。 |
| 文本看着是乱码 | 别自作主张纠正。照抄，或换个更干净的步骤绕开它。 |
| 改了成功步骤 | 只改失败步起的剩余 plan，前面的锁死。 |
| 凭记忆连点 | 每步执行后重新 observe。 |
| 自己算坐标 | 坐标永不跨 MCP，你只给锚点文字。 |
| 把编译期当稳态 | 烘焙完就退出。稳态失败走框架 `failure_policy`，不归你。 |
| 环边界写错 | `loop` 只按**连续**段切环；要回到前面的环就把那段步骤重新排一次，不要指望同名环自动合并。 |

## 八、产出格式

编译完成后，给用户一份简报：

- `IR 路径`：compile 返回的 `path`
- `流程`：几条语义步骤，每步的 verb 与锚点
- `开工三问结论`：三答 + 哪些是假设
- `unresolved`：未命中锚点清单（若有），说明是文字没录全还是界面确实没有
- `待人工确认`：探索期问过用户的问题、标了 hypothesis 的步骤
- `验证建议`：让用户跑 `--check` 看能不能过、`--arm` 看真机能不能走完

## 九、识别层颜色阈值（配置化）

小地图识别用两个可配置的颜色阈值，换游戏只改配置、不改 core。刻度用 OCV 口径：H 0–179，S/V 0–255。

| 信号 | plan 字段 | HSV 默认值 |
|---|---|---|
| 角色箭头（米黄） | `spatial.arrow_band` | H 15–35 / S 60–160 / V 220–255 |
| 目标点（青色） | `spatial.target_band` | H 80–105 / S 90–255 / V 140–255 |

换游戏时用 `aga_pick` 取色，把区间写进上表字段。`spatial.roi` 是采样区像素坐标 `[x0,y0,x1,y1]`。目标点区间写窄会漏检，表现为 `bearing=null`。

## schema 知识

- IR / 游戏配置的字段含义、op 枚举、verb 表、断言写法：查 `config/template.json` 的 `_schema_notes`，那是唯一真相，本手册不抄写以免漂移。
- 页面动作 plan（`pages`/`start_steps`/`loop` 与 `wait`/`click_at`/`click_if` 等动作字段）：见上文 `aga_run_plan`；字段定义在 `src/Contracts/PageActionPlan.cs`，编译校验在 `src/Core/Config/PageActionCompiler.cs`，等待与文本匹配在 `src/Core/Mcp/PageActionExecutor.cs`。
