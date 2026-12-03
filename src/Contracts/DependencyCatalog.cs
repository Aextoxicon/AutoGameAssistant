namespace AutoGameAssistant.Contracts;

public sealed record DependencyDescriptor(
    string Id,
    string Process,
    string Phase,
    string Kind,
    string Status,
    bool P0,
    string Install,
    string Note);

public static class DependencyCatalog
{
    public static readonly IReadOnlyList<DependencyDescriptor> Items =
    [
        new("wgc_capture", "core", "runtime", "native_dll", "real", false, "dev_sdk",
            "C++/WinRT 薄 DLL(C ABI: wgc_create/wgc_read_bgra/wgc_release) 已编译并接入 WgcCaptureBackend + WindowFinder，--capture/--read/--observe 已在真实窗口实测"),
        new("win_media_ocr", "core", "runtime", "os_api", "real", false, "os_builtin",
            "Windows.Media.Ocr zh-Hans，经薄 DLL 绕 COM，需系统中文 OCR 语言包，--read 与 --observe 已实测"),
        new("pixel_sentinel", "core", "runtime", "pure_code", "real", false, "none",
            "ROI 像素哨兵，颜色占比阈值，零模型权重，HsvPixelSentinel 与 native wgc_probe 均已接入运行期"),
        new("embedding_index", "core", "runtime", "offline_index", "stub", false, "model_weights",
            "视觉 encoder 离线建索引，运行期只算近邻距离，图标与纹理模糊匹配"),
        new("send_input", "core", "runtime", "os_api", "real", false, "os_builtin",
            "纯键鼠 SendInput：--arm 下按 key_map 发单键/滚轮(WheelUp/Down±120)/左键单击，发前校验急停(F12)与目标前台，复合键(WASD)未做，IL/UIPI 边界未实测"),
        new("recording", "core", "runtime", "pure_code", "real", false, "none",
            "开发期录制 sink，仅记录 Emit 不真正驱动游戏，外层套 ThrottledActionSink 做出口节流"),
        new("jsonl_trace", "core", "runtime", "bcl_file", "real", true, "os_builtin",
            "追加写 JSONL，trace 不是裁决依据，normal(归一化) JSON 由 --normal 单独输出"),
        new("config_source", "core", "build", "bcl_json", "real", true, "none",
            "ConfigLoader 直读文件，AgaJson source-gen 零反射"),
        new("validator", "core", "build", "pure_code", "real", true, "none",
            "纯函数静态校验，枚举/引用/ROI/分支可达/assert 指向已定义观测源"),
        new("compiler", "core", "build", "pure_code", "real", true, "none",
            "候选池裁剪成 IR，status hypothesis 不进产物，manifest 带 content_hash"),
        new("text_replay", "core", "build", "pure_code", "real", true, "none",
            "文本回放与 golden 回归，同一 trace 必须同一决策"),
        new("guide_source", "tooling", "build", "retrieval", "stub", false, "none",
            "攻略检索 BM25 + 网页快照 + SHA256，模型只整理检索结果"),
        new("text_llm", "tooling", "build", "llm_api", "stub", false, "optional_api",
            "OpenAI-compatible 纯文本模型，编译期用，稳态运行期零调用"),
        new("local_text_llm", "tooling", "build", "native_binary", "stub", false, "optional_binary",
            "Qwen3-0.6B Q4_K_M GGUF + action.gbnf 薄提名约束，exe 由 winget llama.cpp 提供并自动探测，ctx2048/ngl0 纯CPU，编译期短命子进程用完 kill"),
        new("vlm_gap", "tooling", "review", "vlm", "stub", false, "model_weights",
            "Qwen3-VL-2B-Instruct Q4_K_M + mmproj，gap_report.gbnf 约束 observation_only，按需拉起用完 kill"),
        new("model_server", "core", "runtime", "process", "real", false, "optional_binary",
            "LocalModelServer：spawn→health 轮询→generate→kill 编排外部模型进程（llama-server），运行期/编制期共用，AOT 不链入模型权重"),
        new("review_gate", "tooling", "build", "pure_code", "stub", false, "none",
            "提名经 validator 与文本回放才能晋升 verified，模型只有提名权"),
        new("fixture_calibration", "tooling", "build", "offline", "stub", false, "none",
            "图例 fixture 离线标定阈值，只存 hash 引用不进运行期"),
        new("trace_tail", "observer", "runtime", "bcl_file", "real", false, "none",
            "JSONL 只读 tail，半行缓存，有界队列丢帧，不 backpressure 到 tick"),
        new("dashboard", "observer", "runtime", "ui_process", "stub", false, "ui_framework",
            "Core 的只读玻璃，通用渲染器，运行期只对经验数据只读并保留 5 个会话动词"),
        new("bridge_http", "observer", "runtime", "optional_port", "planned", false, "none",
            "端口归 bridge 不归 daemon，仅浏览器壳或跨机器时启用，SSE 与 Host/Origin/token 护栏")
    ];
}
