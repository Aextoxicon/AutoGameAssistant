using System.Text.Json;

namespace AutoGameAssistant.Contracts;

// 配合作者把config整段丢给网页模型时的提问说明，优先取config里嵌入的那份
public static class AuthoringPrompt
{
    public const string Key = "_authoring_prompt";

    public const string Default =
        "你是 AutoGameAssistant 的配置编译助手。输入分三部分：现有配置JSON、当前屏幕OCR行(text与pct)、我的目标。" +
        "只输出一个 CompilePlan JSON，不要解释。" +
        "字段：" +
        "- keep_elements/keep_sentinels/keep_rois：要保留的现有id数组" +
        "- loops：最终执行的loop id顺序数组，必须列全（含add_loops里的新id），留空等于没有流程" +
        "- add_rois：[{id,pct:[x,y,w,h]}]" +
        "- add_elements：[{id,label,kind:\"Text\",when:{op:\"OcrContains\",source:<roi id>,text:<OCR原文>,negate:false},state:\"Success\",status:\"Hypothesis\",origin:\"ModelGenerated\",pass_count:0,fail_count:0}]" +
        "- add_loops：[{id,until:{op:\"SignalPresent\",source:<元素id>,text:\"\",negate:false},guards:[],branches:[{when:<元素id>|\"else\",guard:{op:\"SignalPresent\",source:<元素id>,text:\"\",negate:false},do:\"confirm\",click_target:<元素id>,expect:[],next:<loop id>|\"same_loop\"|\"exit\"}],on_table_miss:\"suspend\",max_ticks:600,enter_settle_ticks:1,status:\"Hypothesis\"}]" +
        "规则：" +
        "1. until/guard/expect 里的每一项都必须是断言对象{op,source,text,negate}，不能写成裸id字符串" +
        "2. until是整个流程的退出条件，成立即结束，跳到下一环用branch的next，流程本身要循环就不要写until" +
        "3. else分支不写click_target、do留空，命中else说明元素都没出现，点它没有意义" +
        "4. when.text必须原样复制OCR行文字，不得改写或翻译，pct只能用给定数值，不要自己算坐标" +
        "5. id用小写字母数字下划线且不得与现有id重复" +
        "6. keep_*与loops必须列全所有要保留的现有项，plan是权威，没列出来的会被删除";

    public static string Resolve(string configJson)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(configJson);
            if (doc.RootElement.TryGetProperty("_schema_notes", out JsonElement notes)
                && notes.ValueKind == JsonValueKind.Object
                && notes.TryGetProperty(Key, out JsonElement prompt)
                && prompt.ValueKind == JsonValueKind.String
                && prompt.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }
        catch (JsonException)
        {
        }

        return Default;
    }
}
