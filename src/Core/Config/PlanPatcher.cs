using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

public enum PlanPatchError
{
    None,
    BadPatch,
    SectionMissing,
    IndexOutOfRange,
    MinIndexViolation,
    ElementNotObject,
    CommaScanFailed,
    CompileFailed,
    PostCheckFailed,
    InternalError
}

public sealed record PlanPatchResult(
    PlanPatchError Error,
    string Message,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    string OpSummary,
    bool DryRun,
    byte[]? Patched)
{
    public bool Success => Error == PlanPatchError.None;

    public static PlanPatchResult Fail(PlanPatchError error, string message) =>
        new(error, message, [message], [], "", false, null);
}

// 步骤级补丁闸门:文本外科手术只动声明的那一步，BOM/CRLF/缩进/注释全部保留，全局段不在可改路径上
// 元素定位走Utf8JsonReader字节区间，同名步骤文本重复也不会错位
public static class PlanPatcher
{
    private static readonly string[] Ops = ["replace", "insert", "delete"];
    private static readonly string[] Sections = ["start_steps", "loop.steps", "loop.advance_steps"];

    public static PlanPatchResult Apply(
        byte[] original, PlanPatch patch, Func<string, PageActionCompileResult>? compile = null)
    {
        string op = (patch.Op ?? "").Trim().ToLowerInvariant();
        if (!Ops.Contains(op))
        {
            return PlanPatchResult.Fail(PlanPatchError.BadPatch, $"op 必须是 replace/insert/delete: {patch.Op}");
        }

        string section = (patch.Section ?? "").Trim();
        if (!Sections.Contains(section))
        {
            return PlanPatchResult.Fail(
                PlanPatchError.BadPatch, $"section 必须是 start_steps/loop.steps/loop.advance_steps: {patch.Section}");
        }

        if (patch.Index < 0)
        {
            return PlanPatchResult.Fail(PlanPatchError.BadPatch, $"index 不能为负: {patch.Index}");
        }

        if (op != "delete" && patch.Step is null)
        {
            return PlanPatchResult.Fail(PlanPatchError.BadPatch, $"{op} 需要提供 step");
        }

        if (patch.Baseline is { } baseline
            && !baseline.Equals("pre", StringComparison.OrdinalIgnoreCase)
            && !baseline.Equals("ok", StringComparison.OrdinalIgnoreCase))
        {
            return PlanPatchResult.Fail(PlanPatchError.BadPatch, $"baseline 必须是 pre/ok: {baseline}");
        }

        if (patch.MinIndex is { } min && patch.Index < min)
        {
            return PlanPatchResult.Fail(
                PlanPatchError.MinIndexViolation, $"index {patch.Index} 在 min_index {min} 之前，挂起点之前的步骤禁改");
        }

        bool hasBom = original.Length >= 3
            && original[0] == 0xEF && original[1] == 0xBB && original[2] == 0xBF;
        byte[] body = hasBom ? original[3..] : original;
        string text = Encoding.UTF8.GetString(body);
        string nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        if (!LocateElements(body, section, out List<(int Start, int End)>? spans, out int arrStart, out int arrEnd, out PlanPatchError locError, out string locMessage))
        {
            return PlanPatchResult.Fail(locError, locMessage);
        }

        int count = spans!.Count;
        bool isInsert = op == "insert";
        if (isInsert ? patch.Index > count : patch.Index >= count)
        {
            return PlanPatchResult.Fail(
                PlanPatchError.IndexOutOfRange, $"index {patch.Index} 超出 {section} 长度 {count}");
        }

        if (count == 0 && !isInsert)
        {
            return PlanPatchResult.Fail(PlanPatchError.IndexOutOfRange, $"数组为空，不能{op}");
        }

        byte[] patched;
        string? stepJson = null;
        if (op == "delete")
        {
            int prevEnd = patch.Index > 0 ? spans[patch.Index - 1].End : arrStart + 1;
            int nextStart = patch.Index < count - 1 ? spans[patch.Index + 1].Start : arrEnd;
            if (!TryDeleteSpan(body, spans[patch.Index].Start, spans[patch.Index].End, prevEnd, nextStart, out int delStart, out int delEnd, out string delError))
            {
                return PlanPatchResult.Fail(PlanPatchError.CommaScanFailed, delError);
            }

            patched = Splice(body, body[..delStart], [], body[delEnd..]);
        }
        else
        {
            string indent = count == 0
                ? IndentBefore(body, arrStart) + "  "
                : isInsert && patch.Index == count
                    ? IndentBefore(body, spans[count - 1].Start)
                    : IndentBefore(body, spans[patch.Index].Start);
            stepJson = ReIndent(SerializeStep(patch.Step!), indent, nl);
            byte[] stepBytes = Encoding.UTF8.GetBytes(stepJson);
            byte[] nlBytes = Encoding.UTF8.GetBytes(nl);
            byte[] indentBytes = Encoding.UTF8.GetBytes(indent);
            patched = op switch
            {
                "replace" => Splice(body, body[..spans[patch.Index].Start], stepBytes, body[spans[patch.Index].End..]),
                "insert" when count == 0 => Splice(
                    body, body[..(arrStart + 1)], Concat(nlBytes, indentBytes, stepBytes), body[(arrStart + 1)..]),
                "insert" when patch.Index < count => Splice(
                    body, body[..spans[patch.Index].Start],
                    Concat(stepBytes, [(byte)','], nlBytes, indentBytes), body[spans[patch.Index].Start..]),
                _ => Splice(
                    body, body[..spans[count - 1].End],
                    Concat([(byte)','], nlBytes, indentBytes, stepBytes), body[spans[count - 1].End..])
            };
        }

        string patchedText = Encoding.UTF8.GetString(patched);
        compile ??= PageActionCompiler.Compile;
        PageActionCompileResult compiled = compile(patchedText);
        if (!compiled.Success)
        {
            return new PlanPatchResult(
                PlanPatchError.CompileFailed, "补丁后编译未通过，未写入",
                compiled.Errors, [], OpSummary(op, section, patch.Index), patch.DryRun == true, null);
        }

        if (!PostVerify(patchedText, section, op, patch.Index, count, stepJson))
        {
            return new PlanPatchResult(
                PlanPatchError.PostCheckFailed, "补丁后内容与描述不一致，未写入",
                ["post 校验失败"], [], OpSummary(op, section, patch.Index), patch.DryRun == true, null);
        }

        byte[] output = new byte[patched.Length + (hasBom ? 3 : 0)];
        if (hasBom)
        {
            output[0] = 0xEF;
            output[1] = 0xBB;
            output[2] = 0xBF;
        }
        patched.CopyTo(output, hasBom ? 3 : 0);
        return new PlanPatchResult(
            PlanPatchError.None, "ok", [], compiled.Warnings,
            OpSummary(op, section, patch.Index), patch.DryRun == true, output);
    }

    private static byte[] Splice(byte[] body, byte[] head, byte[] middle, byte[] tail)
    {
        byte[] output = new byte[head.Length + middle.Length + tail.Length];
        head.CopyTo(output, 0);
        middle.CopyTo(output, head.Length);
        tail.CopyTo(output, head.Length + middle.Length);
        return output;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        int total = parts.Sum(p => p.Length);
        byte[] output = new byte[total];
        int offset = 0;
        foreach (byte[] part in parts)
        {
            part.CopyTo(output, offset);
            offset += part.Length;
        }
        return output;
    }

    // 沿属性路径下降到目标数组，逐元素记录字节区间
    private static bool LocateElements(
        byte[] utf8, string section, out List<(int Start, int End)>? spans,
        out int arrStart, out int arrEnd, out PlanPatchError error, out string message)
    {
        spans = null;
        arrStart = -1;
        arrEnd = -1;
        message = "";
        var list = new List<(int, int)>();
        var reader = new Utf8JsonReader(
            utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            error = PlanPatchError.BadPatch;
            message = "plan 根不是对象";
            return false;
        }

        string[] path = section switch
        {
            "start_steps" => ["start_steps"],
            "loop.steps" => ["loop", "steps"],
            _ => ["loop", "advance_steps"]
        };

        for (int i = 0; i < path.Length; i++)
        {
            bool matched = false;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Comment) { continue; }
                if (reader.TokenType == JsonTokenType.EndObject) { break; }
                if (reader.TokenType != JsonTokenType.PropertyName) { continue; }
                if (reader.GetString() != path[i])
                {
                    reader.Skip();
                    continue;
                }

                reader.Read();
                if (i == path.Length - 1)
                {
                    if (reader.TokenType != JsonTokenType.StartArray)
                    {
                        error = PlanPatchError.BadPatch;
                        message = $"section 不是数组: {section}";
                        return false;
                    }
                    arrStart = (int)reader.TokenStartIndex;
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.Comment) { continue; }
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            arrEnd = (int)reader.TokenStartIndex;
                            spans = list;
                            error = PlanPatchError.None;
                            return true;
                        }
                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            error = PlanPatchError.ElementNotObject;
                            message = $"{section}[{list.Count}] 不是对象";
                            return false;
                        }
                        int start = (int)reader.TokenStartIndex;
                        reader.Skip();
                        list.Add((start, (int)reader.BytesConsumed));
                    }

                    error = PlanPatchError.InternalError;
                    message = "数组未正常结束";
                    return false;
                }

                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    error = PlanPatchError.BadPatch;
                    message = $"路径 {path[i]} 不是对象";
                    return false;
                }
                matched = true;
                break;
            }

            if (!matched)
            {
                error = PlanPatchError.SectionMissing;
                message = i == 0 ? $"{path[0]} 不存在" : $"{section} 不存在";
                return false;
            }
        }

        error = PlanPatchError.InternalError;
        message = "未到达目标数组";
        return false;
    }

    private static bool TryGetSection(JsonElement root, string section, out JsonElement array, out string error)
    {
        switch (section)
        {
            case "start_steps":
                if (root.TryGetProperty("start_steps", out array))
                {
                    error = "";
                    return true;
                }
                error = "start_steps 不存在";
                return false;
            default:
                if (!root.TryGetProperty("loop", out JsonElement loop))
                {
                    array = default;
                    error = "loop 不存在";
                    return false;
                }
                string prop = section == "loop.steps" ? "steps" : "advance_steps";
                if (loop.TryGetProperty(prop, out array))
                {
                    error = "";
                    return true;
                }
                error = $"{section} 不存在";
                return false;
        }
    }

    // 补丁后复核:数量与目标位内容必须与描述一致
    private static bool PostVerify(
        string patchedText, string section, string op, int index, int oldCount, string? stepJson)
    {
        JsonDocumentOptions docOptions = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        using JsonDocument doc = JsonDocument.Parse(patchedText, docOptions);
        if (!TryGetSection(doc.RootElement, section, out JsonElement array, out _))
        {
            return false;
        }

        int expected = op switch
        {
            "insert" => oldCount + 1,
            "delete" => oldCount - 1,
            _ => oldCount
        };
        if (CountElements(array) != expected)
        {
            return false;
        }

        if (op is "replace" or "insert")
        {
            JsonElement target = ElementAt(array, index);
            if (!JsonNode.DeepEquals(
                    JsonNode.Parse(target.GetRawText(), default, docOptions),
                    JsonNode.Parse(stepJson!, default, docOptions)))
            {
                return false;
            }
        }

        return true;
    }

    private static int CountElements(JsonElement array)
    {
        int count = 0;
        foreach (JsonElement _ in array.EnumerateArray()) { count++; }
        return count;
    }

    private static JsonElement ElementAt(JsonElement array, int index)
    {
        int i = 0;
        foreach (JsonElement element in array.EnumerateArray())
        {
            if (i == index) { return element; }
            i++;
        }

        throw new ArgumentOutOfRangeException(nameof(index));
    }

    // 删除要连着一个相邻逗号一起拿掉；间隙里出现注释说明手写的格式复杂，交给人处理
    private static bool TryDeleteSpan(byte[] body, int start, int end, int prevEnd, int nextStart,
        out int delStart, out int delEnd, out string error)
    {
        delStart = start;
        delEnd = end;
        error = "";
        int p = end;
        while (p < nextStart && IsWsByte(body[p])) { p++; }
        if (p < nextStart && body[p] == (byte)',')
        {
            delEnd = p + 1;
            return true;
        }
        if (p < nextStart && body[p] == (byte)'/')
        {
            error = "目标步骤后有注释，delete 请手动编辑";
            return false;
        }

        for (int i = prevEnd; i < start; i++)
        {
            if (body[i] == (byte)'/')
            {
                error = "目标步骤前有注释，delete 请手动编辑";
                return false;
            }
        }

        int q = start - 1;
        while (q >= prevEnd && IsWsByte(body[q])) { q--; }
        if (q >= prevEnd && body[q] == (byte)',')
        {
            delStart = q;
        }

        return true;
    }

    private static bool IsWsByte(byte b) => b is 0x20 or 0x09 or 0x0D or 0x0A;

    private static string IndentBefore(byte[] body, int start)
    {
        int i = start - 1;
        while (i >= 0 && (body[i] == 0x20 || body[i] == 0x09)) { i--; }
        return Encoding.ASCII.GetString(body[(i + 1)..start]);
    }

    // 序列化出的缩进按目标位的缩进整体前移，与文件现有风格对齐
    private static string ReIndent(string stepJson, string indent, string nl)
    {
        string[] lines = stepJson.Replace("\r\n", "\n").Split('\n');
        return string.Join(nl, lines.Select((line, i) => i == 0 ? line : indent + line));
    }

    // 剔除与默认值相同的属性，保持手写plan的精简风格；action永远保留
    private static string SerializeStep(PageActionStep step)
    {
        JsonObject full = JsonSerializer.SerializeToNode(step, AgaJsonIndentContext.Default.PageActionStep)!.AsObject();
        JsonObject defaults = JsonSerializer.SerializeToNode(new PageActionStep(), AgaJsonIndentContext.Default.PageActionStep)!.AsObject();
        var redundant = new List<string>();
        foreach ((string key, JsonNode? value) in full)
        {
            if (key != "action"
                && defaults.TryGetPropertyValue(key, out JsonNode? defaultValue)
                && JsonNode.DeepEquals(value, defaultValue))
            {
                redundant.Add(key);
            }
        }
        foreach (string key in redundant) { full.Remove(key); }
        return full.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string OpSummary(string op, string section, int index) =>
        $"op={op} section={section} index={index}";
}
