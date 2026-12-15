using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;
using AutoGameAssistant.Core.Runtime;
using AutoGameAssistant.Core.Spatial;

namespace AutoGameAssistant.Core.Mcp;

// MCP服务在stdio上跑按行分隔的JSON-RPC
public static class McpServer
{
    public const string ServerName = "aga-mcp";
    public const string Version = "0.1.0";
    public const string ProtocolVersion = "2024-11-05";

    public static int Run(TextReader input, TextWriter output)
    {
        while (input.ReadLine() is string line)
        {
            if (string.IsNullOrWhiteSpace(line)) { continue; }

            string response = Handle(line);
            if (response.Length > 0)
            {
                output.WriteLine(response);
                output.Flush();
            }
        }

        return 0;
    }

    internal static string Handle(string line)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return ErrResponse(default, -32700, "parse error");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("id", out JsonElement id))
            {
                return "";
            }

            string method = root.TryGetProperty("method", out JsonElement m) && m.ValueKind == JsonValueKind.String
                ? m.GetString() ?? ""
                : "";
            JsonElement? args = root.TryGetProperty("params", out JsonElement p) ? p : null;

            return method switch
            {
                "initialize" => OkResponse(id, w => WriteInitialize(w)),
                "tools/list" => OkResponse(id, w => WriteToolsList(w)),
                "tools/call" => CallTool(id, args),
                _ => ErrResponse(id, -32601, $"method not found: {method}")
            };
        }
    }

    private static void WriteInitialize(Utf8JsonWriter w)
    {
        w.WriteString("protocolVersion", ProtocolVersion);
        w.WriteStartObject("capabilities");
        w.WriteStartObject("tools");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartObject("serverInfo");
        w.WriteString("name", ServerName);
        w.WriteString("version", Version);
        w.WriteEndObject();
    }

    private static void WriteToolsList(Utf8JsonWriter w)
    {
        w.WriteStartArray("tools");
        WriteTool(w, "aga_observe", "抓当前窗口OCR行(text+pct),回signal帧特征(digest/diversity/kind)供lines为空时判加载页,可选存BMP原图,传config时识别当前页面", """
            {"type":"object","properties":{"window":{"type":"string","description":"窗口标题子串"},"lang":{"type":"string"},"snapshot":{"type":"string","description":"可选,把整帧原图存成BMP的路径"},"settle_ms":{"type":"integer","description":"抓帧前等待毫秒,0~10000"},"force_refresh":{"type":"boolean","description":"忽略OCR缓存,强制重新识别","default":false},"config":{"type":"string","description":"可选,含pages签名的配置文件路径,返回current_page"}},"required":["window"]}
            """);
        WriteTool(w, "aga_click", "按锚点文字点击(坐标由AGA按当前画面算)", """
            {"type":"object","properties":{"window":{"type":"string"},"anchor":{"type":"string","description":"本帧OCR行文字,原样复制"}},"required":["window","anchor"]}
            """);
        WriteTool(w, "aga_drag", "按住左键从A点拖到B点(from/to为客户区pct x,y),用于分页滑动等手势", """
            {"type":"object","properties":{"window":{"type":"string"},"from":{"type":"string","description":"起点pct x,y,如0.8,0.5"},"to":{"type":"string","description":"终点pct x,y,如0.3,0.5"},"ms":{"type":"integer","description":"拖动总时长,默认300","minimum":1,"maximum":10000,"default":300},"settle_ms":{"type":"integer","description":"拖动前等待毫秒,0~10000","minimum":0,"maximum":10000,"default":0}},"required":["window","from","to"]}
            """);
        WriteTool(w, "aga_press", "按动作键或滚轮(verb→key_map查表,WheelUp/WheelDown为滚轮一格),可返回按键后画面变化弱证据", """
            {"type":"object","properties":{"window":{"type":"string"},"verb":{"type":"string"},"times":{"type":"integer","description":"连按/滚轮格数,默认1","minimum":1},"config":{"type":"string","description":"配置文件路径,提供则以key_map映射verb"},"settle_ms":{"type":"integer","description":"按键前等待毫秒,0~10000","minimum":0,"maximum":10000,"default":0},"wait_ms":{"type":"integer","description":"按键后取画面变化回执的等待窗,0~10000,0表示关闭","minimum":0,"maximum":10000,"default":400}},"required":["window","verb"]}
            """);
        WriteTool(w, "aga_compile", "提名(锚点序列)→编译IR,坐标由AGA按当前画面算,默认增量合并", """
            {"type":"object","properties":{"window":{"type":"string","description":"窗口标题子串,内部抓帧算坐标"},"source":{"type":"string","description":"源配置路径(候选池)"},"nomination":{"type":"string","description":"NominationDraft JSON,含goal/steps"},"steps":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"anchor":{"type":"string"},"verb":{"type":"string","description":"动作verb,缺省confirm"},"loop":{"type":"string","description":"环id,相同值的连续步骤归为一环"}}},"description":"便捷形式:[{name,anchor,verb,loop}],与nomination二选一"},"goal":{"type":"string","description":"可选,目标描述,锚点优先匹配"},"output":{"type":"string","description":"输出IR路径,默认源同名.ir.json"},"force":{"type":"boolean","description":"覆盖已存在文件"},"mode":{"type":"string","enum":["merge","replace","loops"],"description":"merge保留已有内容并替换同名loop,replace全量重建,loops只替换本次指定的loop","default":"merge"}},"required":["window","source"]}
            """);
        WriteTool(w, "aga_pick", "在窗口当前画面里按点位取色,回ROI的pct与HSV哨兵区间(指认颜色锚点用)", """
            {"type":"object","properties":{"window":{"type":"string","description":"窗口标题子串"},"at":{"type":"string","description":"像素坐标 x,y,与pct二选一"},"pct":{"type":"string","description":"归一化坐标 x,y(0~1),与at二选一"},"radius":{"type":"integer","description":"取样半径像素,默认20"}},"required":["window"]}
            """);
        WriteTool(w, "aga_spatial", "小地图空间读数:箭头朝向+青色目标方位+沿朝向射线可走距离,直接给走/转(dx)/转向开阔", """
            {"type":"object","properties":{"window":{"type":"string","description":"窗口标题子串"},"gain":{"type":"number","description":"度/鼠标像素,第一人称约0.10,第三人称约0.45","default":0.1},"tol":{"type":"number","description":"直走允许的角度误差(度)","default":12},"settle_ms":{"type":"integer","description":"抓帧前等待毫秒,0~10000"}},"required":["window"]}
            """);
        WriteTool(w, "aga_job_start", "准备后台页面动作任务,返回job_id/status_path和启动命令;必须用DSH pwsh后台工具(run_in_background=true)执行launch_command后结束回合,成功静默,needs_help时由后台任务退出通知Agent", """
            {"type":"object","properties":{"plan":{"type":"string","description":"已存在的通用页面动作 plan JSON 路径"}},"required":["plan"]}
            """);
        WriteTool(w, "aga_validate_plan", "纯离线校验通用页面动作plan合法性:走与执行相同的编译器,返回全部errors与lint warnings及结构统计,不碰窗口不执行;改完plan先跑这个再run_plan", """
            {"type":"object","properties":{"path":{"type":"string","description":"plan JSON文件路径"},"plan_json":{"type":"string","description":"内联plan JSON文本,path与plan_json二选一"}}}
            """);
        WriteTool(w, "aga_run_plan", "执行通用页面动作plan,按pages识别页面并执行start_steps与loop,支持global_clicks全局自动点与global_keys全局自动按键", """
            {"type":"object","properties":{"plan":{"type":"object","properties":{"window":{"type":"string"},"max_consecutive_failures":{"type":"integer","minimum":0,"maximum":100,"description":"连续失败熔断阈值,0表示首败即停"},"global_pixels":{"type":"array","items":{"type":"object","properties":{"region_pct":{"type":"array","items":{"type":"number"},"minItems":4,"maxItems":4},"hsv_min":{"type":"array","items":{"type":"number"},"minItems":3,"maxItems":3},"hsv_max":{"type":"array","items":{"type":"number"},"minItems":3,"maxItems":3},"min_ratio":{"type":"number","minimum":0,"maximum":1},"cooldown_ms":{"type":"integer","minimum":0,"maximum":600000},"exclude_pages":{"type":"array","items":{"type":"string"}},"at_pct":{"type":"array","items":{"type":"number"},"minItems":2,"maxItems":2},"servo":{"type":"boolean","description":"按命中像素质心输出鼠标方向"},"gain":{"type":"number","minimum":0,"description":"伺服增益,默认1"},"deadzone_pct":{"type":"number","minimum":0,"maximum":1,"description":"中心死区比例,默认0.05"},"max_dx":{"type":"integer","minimum":1,"maximum":2000,"description":"伺服单拍最大像素位移,默认100"}},"required":["region_pct","hsv_min","hsv_max"]}},"global_clicks":{"type":"array","items":{"type":"object","properties":{"anchors":{"type":"array","items":{"type":"string"}},"region_pct":{"type":"array","items":{"type":"number"},"minItems":4,"maxItems":4},"cooldown_ms":{"type":"integer","minimum":0,"maximum":600000},"delay_ms":{"type":"integer","minimum":0,"maximum":600000},"exclude_pages":{"type":"array","items":{"type":"string"}}},"required":["anchors"]}},"global_keys":{"type":"array","items":{"type":"object","properties":{"anchors":{"type":"array","items":{"type":"string"}},"key":{"type":"string"},"cooldown_ms":{"type":"integer","minimum":0,"maximum":600000},"region_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":4,"maxItems":4},"exclude_pages":{"type":"array","items":{"type":"string"}}},"required":["anchors","key"]}},"label_map":{"type":"object","additionalProperties":{"type":"array","items":{"type":"number"},"minItems":2,"maxItems":2},"description":"标签文字到归一化坐标的映射,capture_label识别文字,click_label点对应坐标"},"pages":{"type":"object","additionalProperties":{"type":"object","properties":{"anchors":{"type":"array","items":{"type":"string"}},"identity_pct":{"type":"array","items":{"type":"number"},"minItems":4,"maxItems":4}},"required":["anchors"]}},"start_steps":{"type":"array","items":{"type":"object","properties":{"action":{"type":"string","enum":["click","click_any","click_at","click_if","press","back","next","wait","stop_if","skip_iteration_if","drag","close","mouse_move","walk_to","capture_label","click_label","click_template","turn_until_centered","tap_target","navigate_to","goto_if","call_agent"]},"anchor":{"type":"string"},"anchors":{"type":"array","items":{"type":"string"}},"at_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"key":{"type":"string"},"times":{"type":"integer","minimum":1},"double_press":{"type":"boolean"},"interval_ms":{"type":"integer","minimum":0,"maximum":10000},"timeout_ms":{"type":"integer","minimum":0,"maximum":600000},"optional":{"type":"boolean"},"expect":{"type":"string"},"expect_any":{"type":"array","items":{"type":"string"}},"timeout_expect_any":{"type":"array","items":{"type":"string"}},"skip_if_page":{"type":"string"},"skip_if_pages":{"type":"array","items":{"type":"string"}},"return_page":{"type":"string"},"selection":{"type":"string","enum":["unique","first","center"]},"wait_ms":{"type":"integer"},"unless":{"type":"boolean"},"back_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"from_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"to_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"drag_ms":{"type":"integer","minimum":1,"maximum":10000,"default":500},"dx":{"type":"integer","minimum":-4000,"maximum":4000,"description":"mouse_move水平像素,需非零"},"dy":{"type":"integer","minimum":-4000,"maximum":4000,"description":"mouse_move垂直像素,需非零"},"readout":{"type":"object","properties":{"pattern":{"type":"string"},"scale":{"type":"number"}},"description":"从OCR行抽数,默认第一个数"},"value_min":{"type":"number","description":"stop_if/click_if数值下界"},"value_max":{"type":"number","description":"stop_if/click_if数值上界"},"readout_roi":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":4,"maxItems":4,"description":"数字所在区域[x,y,w,h]pct,限定参与抽数的行,空则全屏扫"},"template_path":{"type":"string","description":"click_template灰度模板文件路径"},"template_size":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2,"description":"click_template模板宽高"},"template_min_score":{"type":"number","description":"click_template匹配阈值,默认0.7"},"template_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"click_template搜索区[x0,y0,x1,y1]"},"template_miss_limit":{"type":"integer","minimum":1,"maximum":10000,"description":"click_template连续未命中多少拍才判定目标消失,默认6"},"option_template_path":{"type":"string","description":"click_template选项UI模板路径,匹配到就按option_key选第一个,优先于主模板"},"option_template_size":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2},"option_template_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"选项UI搜索区[x0,y0,x1,y1]"},"option_min_score":{"type":"number","minimum":0,"maximum":1,"description":"选项模板匹配阈值,默认0.7"},"option_key":{"type":"string","description":"选项命中时按的键,默认F选第一个"},"center_band":{"type":"integer","minimum":2,"maximum":9,"description":"turn_until_centered中间列宽度分母,默认3即中间三分之一"},"turn_dx":{"type":"integer","description":"turn_until_centered每拍转向像素,默认300"},"turn_max_ticks":{"type":"integer","minimum":1,"maximum":1000,"description":"turn_until_centered最大转向拍数,默认40"},"turn_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"turn_until_centered青圈搜索区[x0,y0,x1,y1]"},"ring_band":{"type":"object","properties":{"h_min":{"type":"number"},"h_max":{"type":"number"},"s_min":{"type":"number"},"s_max":{"type":"number"},"v_min":{"type":"number"},"v_max":{"type":"number"}},"description":"turn_until_centered目标圈HSV颜色,空则用spatial.target_band"},"refresh_key":{"type":"string","description":"turn_until_centered转向前刷新追踪的键,空则不按"},"center_keys":{"type":"array","items":{"type":"string"},"description":"turn_until_centered对准后依次按的键"},"center_hold_ms":{"type":"integer","minimum":0,"maximum":10000,"description":"turn_until_centered对准后按键按住毫秒,0用默认20"},"tap_times":{"type":"integer","minimum":1,"maximum":20,"description":"tap_target识别视野目标圈后触屏连续点击次数,默认2"},"distance_roi":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":4,"maxItems":4,"description":"navigate_to数字区pct[x,y,w,h],裁剪OCR避开行首▼"},"far_threshold_m":{"type":"number","description":"navigate_to远距离阈值米,默认50,超过走黄线循线否则视野青圈"},"guide_band":{"type":"object","properties":{"h_min":{"type":"number"},"h_max":{"type":"number"},"s_min":{"type":"number"},"s_max":{"type":"number"},"v_min":{"type":"number"},"v_max":{"type":"number"}},"description":"navigate_to小地图黄线HSV颜色"},"guide_roi":{"type":"array","items":{"type":"integer","minimum":0},"minItems":4,"maxItems":4,"description":"navigate_to小地图黄线搜索区像素[x0,y0,x1,y1]"},"walk_key":{"type":"string","description":"navigate_to对准后前进键,默认W"},"walk_hold_ms":{"type":"integer","minimum":50,"maximum":5000,"description":"navigate_to每段前进按住时长,默认1200"},"steer_deadzone_deg":{"type":"number","minimum":0,"maximum":180,"description":"navigate_to循线转向死区角度,小于它不转,默认25"},"recognition_timeout_ms":{"type":"integer","minimum":0,"maximum":10000,"description":"navigate_to转向后等重新识别方向的超时毫秒,默认2000,0表示必须识别出来才走"},"nav_gain":{"type":"number","description":"walk_to转向增益度每像素,默认0.10"},"nav_tol":{"type":"number","minimum":1,"maximum":90,"description":"walk_to直走角度容差,默认15"},"nav_ticks":{"type":"integer","minimum":1,"maximum":3000,"description":"walk_to最大步数,默认120"},"nav_arrive_px":{"type":"number","minimum":0,"maximum":200,"description":"walk_to到达像素阈值,默认6"},"nav_stall_ticks":{"type":"integer","minimum":2,"maximum":200,"description":"walk_to停滞判定步数,默认10"},"nav_hold_ms":{"type":"integer","minimum":50,"maximum":5000,"description":"walk_to单步按住毫秒,默认800"},"nav_auto_gain":{"type":"boolean","description":"walk_to自动增益,默认true"},"nav_probe_dx":{"type":"integer","description":"walk_to探测像素,默认200"},"nav_turn_settle_ms":{"type":"integer","description":"walk_to转后稳定毫秒,默认500"},"nav_gap_ms":{"type":"integer","description":"walk_to步间隔毫秒,默认200"},"label":{"type":"string","description":"步骤标号,goto_if跳转目标"},"goto_if":{"type":"object","properties":{"page":{"type":"string","description":"页面id"},"label":{"type":"string","description":"同列表内更靠后的标号"}},"required":["page","label"]},"reason":{"type":"string","description":"call_agent挂起说明"},"prompt":{"type":"string","description":"给接手AI的指令"},"include_snapshot":{"type":"boolean","description":"附带截帧BMP路径"},"once":{"type":"boolean","description":"loop内只首轮挂起"}},"required":["action"]}},"loop":{"type":"object","properties":{"page":{"type":"string"},"max_iterations":{"type":"integer","minimum":1,"maximum":200},"next_key":{"type":"string"},"back_key":{"type":"string"},"return_to_start":{"type":"boolean"},"require_advance_change":{"type":"boolean","default":false},"steps":{"type":"array","items":{"type":"object","properties":{"action":{"type":"string","enum":["click","click_any","click_at","click_if","press","back","next","wait","stop_if","skip_iteration_if","drag","close","mouse_move","walk_to","capture_label","click_label","click_template","turn_until_centered","tap_target","navigate_to","goto_if","call_agent"]},"anchor":{"type":"string"},"anchors":{"type":"array","items":{"type":"string"}},"at_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"key":{"type":"string"},"times":{"type":"integer","minimum":1},"double_press":{"type":"boolean"},"interval_ms":{"type":"integer","minimum":0,"maximum":10000},"timeout_ms":{"type":"integer","minimum":0,"maximum":600000},"optional":{"type":"boolean"},"expect":{"type":"string"},"expect_any":{"type":"array","items":{"type":"string"}},"timeout_expect_any":{"type":"array","items":{"type":"string"}},"skip_if_page":{"type":"string"},"skip_if_pages":{"type":"array","items":{"type":"string"}},"return_page":{"type":"string"},"selection":{"type":"string","enum":["unique","first","center"]},"wait_ms":{"type":"integer"},"unless":{"type":"boolean"},"back_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"from_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"to_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"drag_ms":{"type":"integer","minimum":1,"maximum":10000,"default":500},"dx":{"type":"integer","minimum":-4000,"maximum":4000,"description":"mouse_move水平像素,需非零"},"dy":{"type":"integer","minimum":-4000,"maximum":4000,"description":"mouse_move垂直像素,需非零"},"readout":{"type":"object","properties":{"pattern":{"type":"string"},"scale":{"type":"number"}},"description":"从OCR行抽数,默认第一个数"},"value_min":{"type":"number","description":"stop_if/click_if数值下界"},"value_max":{"type":"number","description":"stop_if/click_if数值上界"},"readout_roi":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":4,"maxItems":4,"description":"数字所在区域[x,y,w,h]pct,限定参与抽数的行,空则全屏扫"},"template_path":{"type":"string","description":"click_template灰度模板文件路径"},"template_size":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2,"description":"click_template模板宽高"},"template_min_score":{"type":"number","description":"click_template匹配阈值,默认0.7"},"template_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"click_template搜索区[x0,y0,x1,y1]"},"template_miss_limit":{"type":"integer","minimum":1,"maximum":10000,"description":"click_template连续未命中多少拍才判定目标消失,默认6"},"option_template_path":{"type":"string","description":"click_template选项UI模板路径,匹配到就按option_key选第一个,优先于主模板"},"option_template_size":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2},"option_template_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"选项UI搜索区[x0,y0,x1,y1]"},"option_min_score":{"type":"number","minimum":0,"maximum":1,"description":"选项模板匹配阈值,默认0.7"},"option_key":{"type":"string","description":"选项命中时按的键,默认F选第一个"},"center_band":{"type":"integer","minimum":2,"maximum":9,"description":"turn_until_centered中间列宽度分母,默认3即中间三分之一"},"turn_dx":{"type":"integer","description":"turn_until_centered每拍转向像素,默认300"},"turn_max_ticks":{"type":"integer","minimum":1,"maximum":1000,"description":"turn_until_centered最大转向拍数,默认40"},"turn_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"turn_until_centered青圈搜索区[x0,y0,x1,y1]"},"ring_band":{"type":"object","properties":{"h_min":{"type":"number"},"h_max":{"type":"number"},"s_min":{"type":"number"},"s_max":{"type":"number"},"v_min":{"type":"number"},"v_max":{"type":"number"}},"description":"turn_until_centered目标圈HSV颜色,空则用spatial.target_band"},"refresh_key":{"type":"string","description":"turn_until_centered转向前刷新追踪的键,空则不按"},"center_keys":{"type":"array","items":{"type":"string"},"description":"turn_until_centered对准后依次按的键"},"center_hold_ms":{"type":"integer","minimum":0,"maximum":10000,"description":"turn_until_centered对准后按键按住毫秒,0用默认20"},"tap_times":{"type":"integer","minimum":1,"maximum":20,"description":"tap_target识别视野目标圈后触屏连续点击次数,默认2"},"distance_roi":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":4,"maxItems":4,"description":"navigate_to数字区pct[x,y,w,h],裁剪OCR避开行首▼"},"far_threshold_m":{"type":"number","description":"navigate_to远距离阈值米,默认50,超过走黄线循线否则视野青圈"},"guide_band":{"type":"object","properties":{"h_min":{"type":"number"},"h_max":{"type":"number"},"s_min":{"type":"number"},"s_max":{"type":"number"},"v_min":{"type":"number"},"v_max":{"type":"number"}},"description":"navigate_to小地图黄线HSV颜色"},"guide_roi":{"type":"array","items":{"type":"integer","minimum":0},"minItems":4,"maxItems":4,"description":"navigate_to小地图黄线搜索区像素[x0,y0,x1,y1]"},"walk_key":{"type":"string","description":"navigate_to对准后前进键,默认W"},"walk_hold_ms":{"type":"integer","minimum":50,"maximum":5000,"description":"navigate_to每段前进按住时长,默认1200"},"steer_deadzone_deg":{"type":"number","minimum":0,"maximum":180,"description":"navigate_to循线转向死区角度,小于它不转,默认25"},"recognition_timeout_ms":{"type":"integer","minimum":0,"maximum":10000,"description":"navigate_to转向后等重新识别方向的超时毫秒,默认2000,0表示必须识别出来才走"},"nav_gain":{"type":"number","description":"walk_to转向增益度每像素,默认0.10"},"nav_tol":{"type":"number","minimum":1,"maximum":90,"description":"walk_to直走角度容差,默认15"},"nav_ticks":{"type":"integer","minimum":1,"maximum":3000,"description":"walk_to最大步数,默认120"},"nav_arrive_px":{"type":"number","minimum":0,"maximum":200,"description":"walk_to到达像素阈值,默认6"},"nav_stall_ticks":{"type":"integer","minimum":2,"maximum":200,"description":"walk_to停滞判定步数,默认10"},"nav_hold_ms":{"type":"integer","minimum":50,"maximum":5000,"description":"walk_to单步按住毫秒,默认800"},"nav_auto_gain":{"type":"boolean","description":"walk_to自动增益,默认true"},"nav_probe_dx":{"type":"integer","description":"walk_to探测像素,默认200"},"nav_turn_settle_ms":{"type":"integer","description":"walk_to转后稳定毫秒,默认500"},"nav_gap_ms":{"type":"integer","description":"walk_to步间隔毫秒,默认200"},"label":{"type":"string","description":"步骤标号,goto_if跳转目标"},"goto_if":{"type":"object","properties":{"page":{"type":"string","description":"页面id"},"label":{"type":"string","description":"同列表内更靠后的标号"}},"required":["page","label"]},"reason":{"type":"string","description":"call_agent挂起说明"},"prompt":{"type":"string","description":"给接手AI的指令"},"include_snapshot":{"type":"boolean","description":"附带截帧BMP路径"},"once":{"type":"boolean","description":"loop内只首轮挂起"}},"required":["action"]}},"advance_steps":{"type":"array","items":{"type":"object","properties":{"action":{"type":"string","enum":["click","click_any","click_at","press","back","next","wait","drag","close","mouse_move","walk_to","capture_label","click_label","click_template","turn_until_centered","tap_target","navigate_to","goto_if","call_agent"]},"anchor":{"type":"string"},"anchors":{"type":"array","items":{"type":"string"}},"at_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"key":{"type":"string"},"times":{"type":"integer","minimum":1},"optional":{"type":"boolean"},"expect":{"type":"string"},"expect_any":{"type":"array","items":{"type":"string"}},"timeout_expect_any":{"type":"array","items":{"type":"string"}},"selection":{"type":"string","enum":["unique","first","center"]},"wait_ms":{"type":"integer"},"unless":{"type":"boolean"},"back_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"from_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"to_pct":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":2,"maxItems":2},"drag_ms":{"type":"integer","minimum":1,"maximum":10000,"default":500},"dx":{"type":"integer","minimum":-4000,"maximum":4000,"description":"mouse_move水平像素,需非零"},"dy":{"type":"integer","minimum":-4000,"maximum":4000,"description":"mouse_move垂直像素,需非零"},"readout":{"type":"object","properties":{"pattern":{"type":"string"},"scale":{"type":"number"}},"description":"从OCR行抽数,默认第一个数"},"value_min":{"type":"number","description":"stop_if/click_if数值下界"},"value_max":{"type":"number","description":"stop_if/click_if数值上界"},"readout_roi":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":4,"maxItems":4,"description":"数字所在区域[x,y,w,h]pct,限定参与抽数的行,空则全屏扫"},"template_path":{"type":"string","description":"click_template灰度模板文件路径"},"template_size":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2,"description":"click_template模板宽高"},"template_min_score":{"type":"number","description":"click_template匹配阈值,默认0.7"},"template_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"click_template搜索区[x0,y0,x1,y1]"},"template_miss_limit":{"type":"integer","minimum":1,"maximum":10000,"description":"click_template连续未命中多少拍才判定目标消失,默认6"},"option_template_path":{"type":"string","description":"click_template选项UI模板路径,匹配到就按option_key选第一个,优先于主模板"},"option_template_size":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2},"option_template_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"选项UI搜索区[x0,y0,x1,y1]"},"option_min_score":{"type":"number","minimum":0,"maximum":1,"description":"选项模板匹配阈值,默认0.7"},"option_key":{"type":"string","description":"选项命中时按的键,默认F选第一个"},"center_band":{"type":"integer","minimum":2,"maximum":9,"description":"turn_until_centered中间列宽度分母,默认3即中间三分之一"},"turn_dx":{"type":"integer","description":"turn_until_centered每拍转向像素,默认300"},"turn_max_ticks":{"type":"integer","minimum":1,"maximum":1000,"description":"turn_until_centered最大转向拍数,默认40"},"turn_roi":{"type":"array","items":{"type":"integer"},"minItems":4,"maxItems":4,"description":"turn_until_centered青圈搜索区[x0,y0,x1,y1]"},"ring_band":{"type":"object","properties":{"h_min":{"type":"number"},"h_max":{"type":"number"},"s_min":{"type":"number"},"s_max":{"type":"number"},"v_min":{"type":"number"},"v_max":{"type":"number"}},"description":"turn_until_centered目标圈HSV颜色,空则用spatial.target_band"},"refresh_key":{"type":"string","description":"turn_until_centered转向前刷新追踪的键,空则不按"},"center_keys":{"type":"array","items":{"type":"string"},"description":"turn_until_centered对准后依次按的键"},"center_hold_ms":{"type":"integer","minimum":0,"maximum":10000,"description":"turn_until_centered对准后按键按住毫秒,0用默认20"},"tap_times":{"type":"integer","minimum":1,"maximum":20,"description":"tap_target识别视野目标圈后触屏连续点击次数,默认2"},"distance_roi":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":4,"maxItems":4,"description":"navigate_to数字区pct[x,y,w,h],裁剪OCR避开行首▼"},"far_threshold_m":{"type":"number","description":"navigate_to远距离阈值米,默认50,超过走黄线循线否则视野青圈"},"guide_band":{"type":"object","properties":{"h_min":{"type":"number"},"h_max":{"type":"number"},"s_min":{"type":"number"},"s_max":{"type":"number"},"v_min":{"type":"number"},"v_max":{"type":"number"}},"description":"navigate_to小地图黄线HSV颜色"},"guide_roi":{"type":"array","items":{"type":"integer","minimum":0},"minItems":4,"maxItems":4,"description":"navigate_to小地图黄线搜索区像素[x0,y0,x1,y1]"},"walk_key":{"type":"string","description":"navigate_to对准后前进键,默认W"},"walk_hold_ms":{"type":"integer","minimum":50,"maximum":5000,"description":"navigate_to每段前进按住时长,默认1200"},"steer_deadzone_deg":{"type":"number","minimum":0,"maximum":180,"description":"navigate_to循线转向死区角度,小于它不转,默认25"},"recognition_timeout_ms":{"type":"integer","minimum":0,"maximum":10000,"description":"navigate_to转向后等重新识别方向的超时毫秒,默认2000,0表示必须识别出来才走"},"nav_gain":{"type":"number","description":"walk_to转向增益度每像素,默认0.10"},"nav_tol":{"type":"number","minimum":1,"maximum":90,"description":"walk_to直走角度容差,默认15"},"nav_ticks":{"type":"integer","minimum":1,"maximum":3000,"description":"walk_to最大步数,默认120"},"nav_arrive_px":{"type":"number","minimum":0,"maximum":200,"description":"walk_to到达像素阈值,默认6"},"nav_stall_ticks":{"type":"integer","minimum":2,"maximum":200,"description":"walk_to停滞判定步数,默认10"},"nav_hold_ms":{"type":"integer","minimum":50,"maximum":5000,"description":"walk_to单步按住毫秒,默认800"},"nav_auto_gain":{"type":"boolean","description":"walk_to自动增益,默认true"},"nav_probe_dx":{"type":"integer","description":"walk_to探测像素,默认200"},"nav_turn_settle_ms":{"type":"integer","description":"walk_to转后稳定毫秒,默认500"},"nav_gap_ms":{"type":"integer","description":"walk_to步间隔毫秒,默认200"},"label":{"type":"string","description":"步骤标号,goto_if跳转目标"},"goto_if":{"type":"object","properties":{"page":{"type":"string","description":"页面id"},"label":{"type":"string","description":"同列表内更靠后的标号"}},"required":["page","label"]},"reason":{"type":"string","description":"call_agent挂起说明"},"prompt":{"type":"string","description":"给接手AI的指令"},"include_snapshot":{"type":"boolean","description":"附带截帧BMP路径"},"once":{"type":"boolean","description":"loop内只首轮挂起"}},"required":["action"]}}},"required":["page","steps"]}},"required":["window","pages"]}},"required":["plan"]}
            """);
        w.WriteEndArray();
    }

    private static void WriteTool(Utf8JsonWriter w, string name, string description, string inputSchema)
    {
        w.WriteStartObject();
        w.WriteString("name", name);
        w.WriteString("description", description);
        using JsonDocument schema = JsonDocument.Parse(inputSchema);
        w.WritePropertyName("inputSchema");
        schema.RootElement.WriteTo(w);
        w.WriteEndObject();
    }

    private static string CallTool(JsonElement id, JsonElement? args)
    {
        if (args is not { } a || a.ValueKind != JsonValueKind.Object)
        {
            return ErrResponse(id, -32602, "invalid params");
        }

        string name = a.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String
            ? n.GetString() ?? ""
            : "";
        JsonElement? raw = a.TryGetProperty("arguments", out JsonElement r) ? r : null;

        (string text, bool isError) result;
        // 工具异常不能带崩整个server，harness那边只会看到断连
        try
        {
            result = name switch
            {
                "aga_observe" => Observe(raw),
                "aga_click" => Click(raw),
                "aga_drag" => Drag(raw),
                "aga_press" => Press(raw),
                "aga_compile" => Compile(raw),
                "aga_pick" => Pick(raw),
                "aga_spatial" => Spatial(raw),
                "aga_job_start" => JobStart(raw),
                "aga_run_plan" => RunPlan(raw),
                "aga_validate_plan" => ValidatePlan(raw),
                _ => ($"unknown tool: {name}", true)
            };
        }
        catch (Exception ex)
        {
            result = ($"工具执行异常: {ex.Message}", true);
        }

        return OkResponse(id, w =>
        {
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", result.text);
            w.WriteEndObject();
            w.WriteEndArray();
            if (result.isError) { w.WriteBoolean("isError", true); }
        });
    }

    private static (string, bool) Observe(JsonElement? args)
    {
        string? window = Str(args, "window");
        if (string.IsNullOrWhiteSpace(window))
        {
            return (ErrText("缺少 window"), true);
        }

        string? lang = Str(args, "lang");
        string? snapshot = Str(args, "snapshot");
        string? configPath = Str(args, "config");
        GameConfig? config = null;
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            LoadResult load = ConfigLoader.Load(configPath);
            if (!load.Success || load.Config is null)
            {
                return (ErrText(load.Errors.FirstOrDefault() ?? "配置加载失败"), true);
            }

            IReadOnlyList<string> errors = ConfigValidator.Validate(load.Config);
            if (errors.Count > 0)
            {
                return (ErrText(errors[0]), true);
            }

            config = load.Config;
        }

        Settle(IntArg(args, "settle_ms", 0));
        ObserveOutcome? obs = McpTools.ObserveWindow(window, lang, snapshot, config, Bool(args, "force_refresh"));
        if (obs is null)
        {
            string reason = WindowObservationService.LastOcrError is { } ocrError ? $"（OCR: {ocrError}）" : "";
            return (ErrText($"窗口未找到或捕获/OCR不可用{reason}"), true);
        }

        return (Json(obs.W, obs.H, obs.Lines, obs.Snapshot, obs.SnapshotError, obs.Signal, obs.Page), false);
    }

    // 过场帧靠等，不能让harness每步都自己睡
    private static void Settle(int settleMs)
    {
        if (settleMs > 0) { Thread.Sleep(Math.Min(settleMs, MaxSettleMs)); }
    }

    private const int MaxSettleMs = 10000;

    private static (string, bool) Click(JsonElement? args)
    {
        string? window = Str(args, "window");
        string? anchor = Str(args, "anchor");
        if (string.IsNullOrWhiteSpace(window) || string.IsNullOrWhiteSpace(anchor))
        {
            return (ErrText("缺少 window/anchor"), true);
        }

        // 先抢前台再重新观测，避免使用旧帧坐标或误点其他窗口
        if (FocusForInput(window) is { } focusError)
        {
            return (ErrText(focusError), true);
        }

        Settle(IntArg(args, "settle_ms", 0));
        ObserveOutcome? obs = McpTools.ObserveWindow(window, null);
        if (obs is null)
        {
            return (ErrText("窗口未找到或捕获/OCR不可用"), true);
        }

        ObserveOutcome o = obs;
        if (!McpTools.Click(window, anchor, o.W, o.H, o.Lines, new Win32FocusProbe(), new Win32KeyInjector(),
                out int sx, out int sy, out string error))
        {
            return (ErrText(error), true);
        }

        return ($"{{\"ok\":true,\"x\":{sx},\"y\":{sy}}}", false);
    }

    private static (string, bool) Drag(JsonElement? args)
    {
        string? window = Str(args, "window");
        if (string.IsNullOrWhiteSpace(window)) { return (ErrText("缺少 window"), true); }

        if (Str(args, "from") is not { } fromText || !TryPair(fromText, out double fx, out double fy))
        {
            return (ErrText("from 需写成 x,y 两个 0~1 的小数"), true);
        }
        if (Str(args, "to") is not { } toText || !TryPair(toText, out double tx, out double ty))
        {
            return (ErrText("to 需写成 x,y 两个 0~1 的小数"), true);
        }

        if (FocusForInput(window) is { } focusError)
        {
            return (ErrText(focusError), true);
        }

        Settle(IntArg(args, "settle_ms", 0));
        int ms = IntArg(args, "ms", 300);
        if (!McpTools.Drag(window, Math.Clamp(fx, 0, 1), Math.Clamp(fy, 0, 1),
                Math.Clamp(tx, 0, 1), Math.Clamp(ty, 0, 1), ms, new Win32KeyInjector(),
                out int sx1, out int sy1, out int sx2, out int sy2, out string error))
        {
            return (ErrText(error), true);
        }

        return ($"{{\"ok\":true,\"from\":[{sx1},{sy1}],\"to\":[{sx2},{sy2}]}}", false);
    }

    private static (string, bool) Press(JsonElement? args)
    {
        string? window = Str(args, "window");
        string? verb = Str(args, "verb");
        if (string.IsNullOrWhiteSpace(window) || string.IsNullOrWhiteSpace(verb))
        {
            return (ErrText("缺少 window/verb"), true);
        }

        IReadOnlyDictionary<string, string>? keyMap = null;
        string? config = Str(args, "config");
        if (!string.IsNullOrWhiteSpace(config))
        {
            LoadResult load = ConfigLoader.Load(config);
            if (!load.Success)
            {
                return (ErrText(load.Errors.FirstOrDefault() ?? "配置加载失败"), true);
            }
            keyMap = load.Config!.CoordinateTable.KeyMap;
        }

        if (FocusForInput(window) is { } focusError)
        {
            return (ErrText(focusError), true);
        }

        Settle(IntArg(args, "settle_ms", 0));
        int times = IntArg(args, "times", 1);
        if (!McpTools.Press(window, verb, keyMap, new Win32KeyInjector(), times, out string error))
        {
            return (ErrText(error), true);
        }

        // 按键是否进游戏本机无法直接确认，给一个短窗画面是否变化的弱证据
        int wait = IntArg(args, "wait_ms", PressReceiptMs);
        bool? changed = wait > 0 ? ScreenChanged(window, wait) : null;
        return ($"{{\"ok\":true,\"changed\":{(changed is null ? "null" : changed.Value ? "true" : "false")}}}", false);
    }

    private const int PressReceiptMs = 400;

    // 按键前后各取一帧比字节，画面变了说明至少有一次屏幕刷新被打动
    private static bool? ScreenChanged(string window, int waitMs)
    {
        RoiFrame before = McpTools.CaptureFrame(window);
        if (before.Bgra.Length == 0) { return null; }

        Thread.Sleep(Math.Clamp(waitMs, 50, MaxSettleMs));
        RoiFrame after = McpTools.CaptureFrame(window);
        if (after.Bgra.Length == 0) { return null; }
        if (before.Bgra.Length != after.Bgra.Length) { return true; }

        return !before.Bgra.Span.SequenceEqual(after.Bgra.Span);
    }

    // 后台进程的SendInput落到当前前台窗口，点/按键前先抢前台，抢不到就报错而不是打到别的窗口
    private static string? FocusForInput(string window)
    {
        IntPtr hwnd = WindowFinder.FindByTitleSubstring(window);
        if (hwnd == IntPtr.Zero) { return $"未找到窗口(标题含 '{window}')"; }
        if (!WindowFinder.TryActivate(hwnd)) { return "窗口切不到前台，已取消，避免输入落到别的窗口"; }

        return new Win32FocusProbe().IsForeground(hwnd)
            ? null
            : "窗口不在前台，已取消，避免输入落到别的窗口";
    }

    // 提名→抓帧补坐标→编译IR，nomination与steps二选一，坐标不跨MCP
    private static (string, bool) Compile(JsonElement? args)
    {
        string? window = Str(args, "window");
        string? source = Str(args, "source");
        if (string.IsNullOrWhiteSpace(window) || string.IsNullOrWhiteSpace(source))
        {
            return (ErrText("缺少 window/source"), true);
        }

        NominationDraft? draft;
        try
        {
            draft = BuildDraft(args);
        }
        catch (JsonException e)
        {
            return (ErrText($"nomination JSON 无法解析: {e.Message}"), true);
        }

        if (draft is null)
        {
            return (ErrText("缺少 nomination JSON 或 steps 数组"), true);
        }

        ObserveOutcome? obs = McpTools.ObserveWindow(window, null);
        if (obs is null)
        {
            return (ErrText("窗口未找到或捕获/OCR不可用"), true);
        }

        ObserveOutcome o = obs;
        CompileOutcome outcome = McpTools.CompileFromLines(
            source, draft, o.Lines, o.W, o.H, Str(args, "output"), Bool(args, "force"),
            Str(args, "mode") ?? "merge");
        return (CompileJson(outcome), !outcome.Success);
    }

    private static (string, bool) JobStart(JsonElement? args)
    {
        string? plan = Str(args, "plan");
        if (string.IsNullOrWhiteSpace(plan)) { return (ErrText("缺少 plan 路径"), true); }
        if (!File.Exists(plan)) { return (ErrText($"plan 文件不存在: {plan}"), true); }
        return (PlanJob.JobJson(PlanJob.Prepare(plan)), false);
    }

    private static (string, bool) RunPlan(JsonElement? args)
    {
        if (args is not { } a || !a.TryGetProperty("plan", out JsonElement plan)
            || plan.ValueKind != JsonValueKind.Object)
        {
            return (ErrText("缺少 plan 对象"), true);
        }

        if (plan.TryGetProperty("pages", out _))
        {
            PageActionCompileResult compiled = PageActionCompiler.Compile(plan.GetRawText());
            if (!compiled.Success || compiled.Plan is null)
            {
                return (ErrText(string.Join("; ", compiled.Errors)), true);
            }
            PageActionResult outcome = new PageActionExecutor().Run(compiled.Plan);
            return (PageActionJson(outcome, compiled.Warnings), !outcome.Success);
        }

        return (ErrText("plan 缺少 pages，通用页面动作协议必须包含 pages"), true);
    }

    // 纯离线校验:不碰窗口不执行，AI改完plan先自查
    internal static (string, bool) ValidatePlan(JsonElement? args)
    {
        string json;
        if (Str(args, "path") is { } path)
        {
            if (!File.Exists(path)) { return (ErrText($"plan 文件不存在: {path}"), true); }
            json = File.ReadAllText(path);
        }
        else if (Str(args, "plan_json") is { } inline)
        {
            json = inline;
        }
        else
        {
            return (ErrText("缺少 path 或 plan_json"), true);
        }

        PageActionCompileResult result = PageActionCompiler.Compile(json);
        using var stream = new MemoryStream();
        using (var writer = NewWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", result.Success);
            writer.WriteStartArray("errors");
            foreach (string e in result.Errors) { writer.WriteStringValue(e); }
            writer.WriteEndArray();
            writer.WriteStartArray("warnings");
            foreach (string warn in result.Warnings) { writer.WriteStringValue(warn); }
            writer.WriteEndArray();
            if (result.Plan is { } plan)
            {
                writer.WriteStartObject("stats");
                writer.WriteNumber("pages", plan.Pages.Count);
                writer.WriteNumber("start_steps", plan.StartSteps.Count);
                writer.WriteNumber("loop_steps", plan.Loop?.Steps.Count ?? 0);
                writer.WriteNumber("advance_steps", plan.Loop?.AdvanceSteps.Count ?? 0);
                writer.WriteNumber("max_iterations", plan.Loop?.MaxIterations ?? 0);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }
        return (Encoding.UTF8.GetString(stream.ToArray()), !result.Success);
    }

    internal static string PageActionJson(PageActionResult outcome, IReadOnlyList<string>? lintWarnings = null)
    {
        using var stream = new MemoryStream();
        using (var writer = NewWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", outcome.Success);
            writer.WriteNumber("iterations", outcome.Iterations);
            writer.WriteString("stopped", outcome.Stopped);
            if (outcome.Error is not null) { writer.WriteString("error", outcome.Error); }
            if (outcome.AgentRequest is { } req)
            {
                writer.WritePropertyName("agent_request");
                writer.WriteStartObject();
                writer.WriteString("status", "agent_requested");
                writer.WriteString("reason", req.Reason);
                writer.WriteString("prompt", req.Prompt);
                writer.WriteString("path", req.Path);
                writer.WriteNumber("step_index", req.StepIndex);
                if (req.Page is not null) { writer.WriteString("page", req.Page); }
                writer.WritePropertyName("ocr_lines");
                writer.WriteStartArray();
                foreach (AgentOcrLine line in req.OcrLines)
                {
                    writer.WriteStartObject();
                    writer.WriteString("text", line.Text);
                    writer.WriteNumber("confidence", line.Confidence);
                    writer.WriteNumber("x", line.X);
                    writer.WriteNumber("y", line.Y);
                    writer.WriteNumber("width", line.Width);
                    writer.WriteNumber("height", line.Height);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                if (req.Snapshot is not null) { writer.WriteString("snapshot", req.Snapshot); }
                if (req.SnapshotError is not null) { writer.WriteString("snapshot_error", req.SnapshotError); }
                writer.WritePropertyName("prior_steps");
                writer.WriteStartArray();
                foreach (string p in req.PriorSteps) { writer.WriteStringValue(p); }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            if (lintWarnings is { Count: > 0 })
            {
                writer.WriteStartArray("lint_warnings");
                foreach (string warn in lintWarnings) { writer.WriteStringValue(warn); }
                writer.WriteEndArray();
            }
            writer.WriteStartArray("items");
            foreach (PageActionItem item in outcome.Items)
            {
                writer.WriteStartObject();
                writer.WriteNumber("iteration", item.Iteration);
                writer.WriteString("title", item.Title);
                writer.WriteString("status", item.Status);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static (string, bool) Pick(JsonElement? args)
    {
        string? window = Str(args, "window");
        if (string.IsNullOrWhiteSpace(window)) { return (ErrText("缺少 window"), true); }

        RoiFrame frame = McpTools.CaptureFrame(window);
        if (frame.Bgra.Length == 0)
        {
            return (ErrText("窗口未找到或捕获不可用"), true);
        }

        if (!TryPoint(args, frame.Width, frame.Height, out int cx, out int cy, out string pointError))
        {
            return (ErrText(pointError), true);
        }

        PickOutcome? pick = McpTools.PickFromFrame(frame, cx, cy, IntArg(args, "radius", 20));
        if (pick is null)
        {
            return (ErrText("这块区域没有稳定的彩色像素（太暗或太灰），换个位置或放大半径"), true);
        }

        return (PickJson(pick), false);
    }

    // 小地图空间读数:给朝向/目标方位/可走距离，并按误差直接给走或转的dx
    private static (string, bool) Spatial(JsonElement? args)
    {
        string? window = Str(args, "window");
        if (string.IsNullOrWhiteSpace(window)) { return (ErrText("缺少 window"), true); }

        Settle(IntArg(args, "settle_ms", 0));
        RoiFrame frame = McpTools.CaptureFrame(window);
        if (frame.Bgra.Length == 0)
        {
            return (ErrText("窗口未找到或捕获不可用"), true);
        }

        var options = new SpatialOptions(
            GainDegPerPx: DoubleArg(args, "gain", 0.10),
            TolDeg: DoubleArg(args, "tol", 12));
        SpatialReading? reading = MinimapSpatial.Measure(frame, options);
        if (reading is null)
        {
            return (ErrText("小地图箭头未识别，可能不在游玩画面或小地图被遮挡"), true);
        }

        string action = MinimapSpatial.Decide(reading, options);
        double turnSource = action == "turn_to_open" ? reading.OpenDirDeg : reading.Err ?? 0;
        int dx = action == "walk" ? 0 : MinimapSpatial.TurnDx(turnSource, options.GainDegPerPx);

        return (MinimapSpatial.ToJson(reading, action, dx), false);
    }

    private static string PickJson(PickOutcome pick)
    {        using var stream = new MemoryStream();
        using (var writer = NewWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", true);
            writer.WriteNumber("width", pick.W);
            writer.WriteNumber("height", pick.H);
            writer.WriteStartObject("rect");
            writer.WriteNumber("x", pick.RectX);
            writer.WriteNumber("y", pick.RectY);
            writer.WriteNumber("w", pick.RectW);
            writer.WriteNumber("h", pick.RectH);
            writer.WriteEndObject();
            WriteNumbers(writer, "pct", pick.Pct);
            WriteNumbers(writer, "hsv_min", pick.Sample.HsvMin);
            WriteNumbers(writer, "hsv_max", pick.Sample.HsvMax);
            writer.WriteNumber("min_ratio", Math.Round(pick.Sample.Ratio, 2));
            writer.WriteNumber("ratio", Math.Round(pick.Sample.Ratio, 4));
            writer.WriteNumber("samples", pick.Sample.Samples);
            writer.WriteBoolean("wide", pick.Sample.IsTooWide);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteNumbers(Utf8JsonWriter writer, string name, IReadOnlyList<double> values)
    {
        writer.WriteStartArray(name);
        foreach (double value in values) { writer.WriteNumberValue(Math.Round(value, 4)); }
        writer.WriteEndArray();
    }

    private static int IntArg(JsonElement? args, string key, int fallback)
    {
        if (args is not { } a || !a.TryGetProperty(key, out JsonElement v)) { return fallback; }
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt32(out int number) => number,
            JsonValueKind.String when int.TryParse(v.GetString(), out int parsed) => parsed,
            _ => fallback
        };
    }

    private static double DoubleArg(JsonElement? args, string key, double fallback)
    {
        if (args is not { } a || !a.TryGetProperty(key, out JsonElement v)) { return fallback; }
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetDouble(out double number) => number,
            JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => fallback
        };
    }

    private static bool TryPoint(JsonElement? args, int w, int h, out int cx, out int cy, out string error)
    {
        cx = 0;
        cy = 0;
        error = "";

        if (Str(args, "pct") is { } pctText)
        {
            if (!TryPair(pctText, out double px, out double py))
            {
                error = "pct 需写成 x,y 两个 0~1 的小数";
                return false;
            }

            cx = (int)Math.Round(Math.Clamp(px, 0, 1) * w);
            cy = (int)Math.Round(Math.Clamp(py, 0, 1) * h);
            return true;
        }

        if (Str(args, "at") is { } atText)
        {
            if (!TryPair(atText, out double ax, out double ay))
            {
                error = "at 需写成 x,y 像素坐标";
                return false;
            }

            cx = (int)Math.Round(ax);
            cy = (int)Math.Round(ay);
            return true;
        }

        error = "缺少 at（像素 x,y）或 pct（0~1 的 x,y）";
        return false;
    }

    private static bool TryPair(string text, out double x, out double y)
    {
        x = 0;
        y = 0;
        string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y);
    }

    // 提名JSON字符串优先，否则从steps便捷构造，goal可选
    private static NominationDraft? BuildDraft(JsonElement? args)
    {
        string? nomination = Str(args, "nomination");
        if (!string.IsNullOrWhiteSpace(nomination))
        {
            return AgaJson.ParseNomination(nomination);
        }

        if (args is not { } a || !a.TryGetProperty("steps", out JsonElement steps) || steps.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        NominationDraft draft = new()
        {
            Goal = Str(args, "goal") ?? "",
            Steps = []
        };
        int order = 1;
        foreach (JsonElement step in steps.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object) { continue; }
            string name = step.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
            string anchor = step.TryGetProperty("anchor", out JsonElement an) ? an.GetString() ?? "" : "";
            string verb = step.TryGetProperty("verb", out JsonElement v) ? v.GetString() ?? "" : "";
            string loop = step.TryGetProperty("loop", out JsonElement l) ? l.GetString() ?? "" : "";
            if (name.Length == 0 && anchor.Length == 0) { continue; }
            draft.Steps.Add(new NominationStep
            {
                Order = order++,
                Name = name.Length > 0 ? name : anchor,
                AnchorText = anchor,
                Verb = verb,
                Loop = loop,
                Confidence = NominationConfidence.High
            });
        }

        return draft.Steps.Count > 0 ? draft : null;
    }

    private static string CompileJson(CompileOutcome outcome)
    {
        using var stream = new MemoryStream();
        using (var writer = NewWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", outcome.Success);
            if (outcome.Success)
            {
                writer.WriteString("path", outcome.Path ?? "");
                GameConfig? config = outcome.Config;
                writer.WriteNumber("elements", config?.SemanticTable.Count ?? 0);
                writer.WriteNumber("sentinels", config?.CoordinateTable.Sentinels.Count ?? 0);
                writer.WriteNumber("rois", config?.CoordinateTable.Rois.Count ?? 0);
                writer.WriteNumber("loops", config?.Loop.Count ?? 0);
            }
            else
            {
                writer.WriteString("error", outcome.Errors.FirstOrDefault() ?? "编译失败");
                if (outcome.Errors.Count > 1)
                {
                    writer.WriteStartArray("errors");
                    foreach (string e in outcome.Errors) { writer.WriteStringValue(e); }
                    writer.WriteEndArray();
                }
            }

            writer.WriteStartArray("unresolved");
            foreach (UnresolvedAnchor u in outcome.Unresolved)
            {
                writer.WriteStartObject();
                writer.WriteNumber("order", u.Order);
                writer.WriteString("name", u.Name);
                writer.WriteString("anchor", u.AnchorText);
                writer.WriteString("confidence", u.Confidence.ToString());
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Json(
        int w,
        int h,
        List<OcrLine> lines,
        string? snapshot,
        string? snapshotError,
        FrameSignal? signal,
        PageRecognition? page)
    {
        using var stream = new MemoryStream();
        using (var writer = NewWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("width", w);
            writer.WriteNumber("height", h);
            if (snapshot is not null) { writer.WriteString("snapshot", snapshot); }
            if (snapshotError is not null) { writer.WriteString("snapshot_error", snapshotError); }
            if (signal is not null)
            {
                writer.WriteStartObject("signal");
                writer.WriteString("digest", signal.Digest);
                writer.WriteNumber("distinct_colors", signal.DistinctColors);
                writer.WriteNumber("diversity", signal.Diversity);
                writer.WriteString("kind", FrameSignals.Classify(lines.Count, signal));
                writer.WriteEndObject();
            }
            if (page is not null)
            {
                writer.WriteStartObject("page");
                writer.WriteString("status", page.Status.ToString().ToLowerInvariant());
                if (page.PageId is not null) { writer.WriteString("current_page", page.PageId); }
                writer.WriteStartArray("candidates");
                foreach (PageMatch candidate in page.Candidates)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", candidate.PageId);
                    writer.WriteNumber("required_hits", candidate.RequiredHits);
                    writer.WriteNumber("required_count", candidate.RequiredCount);
                    writer.WriteNumber("optional_hits", candidate.OptionalHits);
                    writer.WriteNumber("optional_count", candidate.OptionalCount);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteStartArray("lines");
            foreach (OcrLine line in lines)
            {
                writer.WriteStartObject();
                writer.WriteString("text", line.Text);
                writer.WriteStartArray("pct");
                writer.WriteNumberValue(Math.Round(line.Box.X / w, 4));
                writer.WriteNumberValue(Math.Round(line.Box.Y / h, 4));
                writer.WriteNumberValue(Math.Round(line.Box.Width / w, 4));
                writer.WriteNumberValue(Math.Round(line.Box.Height / h, 4));
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string? Str(JsonElement? args, string key)
    {
        if (args is not { } a || !a.TryGetProperty(key, out JsonElement v) || v.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        return v.GetString();
    }

    // JSON布尔或字符串都认，缺省false
    private static bool Bool(JsonElement? args, string key)
    {
        if (args is not { } a || !a.TryGetProperty(key, out JsonElement v)) { return false; }
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(v.GetString(), out bool b) && b,
            _ => false
        };
    }

    private static string ErrText(string message)
    {
        using var stream = new MemoryStream();
        using (var writer = NewWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("error", message);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // 中文不转义，工具text保持可读
    private static Utf8JsonWriter NewWriter(Stream s) =>
        new(s, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static string OkResponse(JsonElement id, Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = NewWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WritePropertyName("id");
            id.WriteTo(writer);
            writer.WritePropertyName("result");
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string ErrResponse(JsonElement id, int code, string message)
    {
        using var stream = new MemoryStream();
        using (var writer = NewWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WritePropertyName("id");
            if (id.ValueKind == JsonValueKind.Undefined) { writer.WriteNullValue(); } else { id.WriteTo(writer); }
            writer.WritePropertyName("error");
            writer.WriteStartObject();
            writer.WriteNumber("code", code);
            writer.WriteString("message", message);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
