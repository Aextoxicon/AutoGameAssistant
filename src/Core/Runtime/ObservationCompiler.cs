using System.Security.Cryptography;
using System.Text;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;

namespace AutoGameAssistant.Core.Runtime;

// 元素的归一化矩形，pct表示跨分辨率稳定
public readonly record struct ElementBox(double X, double Y, double W, double H)
{
    // 位置比较统一量化到2%，1px抖动不该改变顺序或判定
    private const int BucketScale = 50;

    public static int Quantize(double value) => (int)Math.Round(value * BucketScale);

    public int BucketX => Quantize(X);

    public int BucketY => Quantize(Y);
}

// 命中配置的沿用配置id，未绑定的按内容派生id
public sealed record ObservedElement(
    string Id,
    SemanticKind Kind,
    string Text,
    ElementBox Box,
    string RoiId,
    string GroupId,
    State State,
    string Evidence)
{
    // 读数元素的数值，null表示本帧没读到数
    public double? Value { get; init; }
    // 哨兵质心按帧宽高归一到0~1，null表示本帧没有质心证据
    public double? CentroidX { get; init; }
    public double? CentroidY { get; init; }
}

// digest只对身份，状态，文本与分桶后的位置取哈希，坐标抖动不改变它
public sealed record ObservationFrame(
    IReadOnlyList<ObservedElement> Elements,
    string Digest);

// 把OCR行与哨兵命中翻译成稳定的元素表，输出只依赖输入，同一帧必得同一结果
public sealed class ObservationCompiler
{
    // 纵向间隙小于1.5倍行高，且横向有重叠
    private const double GroupGapRatio = 1.5;

    private readonly GameConfig _config;
    private readonly PredicateEvaluator _evaluator;
    private readonly int _width;
    private readonly int _height;
    private readonly Dictionary<string, PixelRect> _roiRects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _roiOrder = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sentinelRois = new(StringComparer.Ordinal);

    public ObservationCompiler(GameConfig config, int frameWidth, int frameHeight)
    {
        _config = config;
        _width = frameWidth;
        _height = frameHeight;
        _evaluator = new PredicateEvaluator(config.CoordinateTable, frameWidth, frameHeight);

        for (int i = 0; i < config.CoordinateTable.Rois.Count; i++)
        {
            RoiDef roi = config.CoordinateTable.Rois[i];
            _roiOrder[roi.Id] = i;
            if (roi.Pct.Length >= 4)
            {
                _roiRects[roi.Id] = PixelRect.FromPct(roi.Pct, frameWidth, frameHeight);
            }
        }

        foreach (SentinelDef sentinel in config.CoordinateTable.Sentinels)
        {
            _sentinelRois[sentinel.Id] = sentinel.RoiRef;
        }
    }

    public ObservationFrame Compile(ObservationEvidence evidence)
    {
        List<ObservedElement> elements = [];
        List<ObservedElement> absent = [];
        HashSet<OcrLine> consumed = [];

        IReadOnlyList<SemanticElement> table = _config.SemanticTable;

        // ROI绑定的元素先绑，全屏锚点后绑，同一文本多处出现时ROI优先
        IReadOnlyList<int> order =
        [
            .. Enumerable.Range(0, table.Count).OrderBy(i => IsWholeScreen(table[i].When) ? 1 : 0)
        ];

        IReadOnlyList<ObservedElement>?[] bound = new IReadOnlyList<ObservedElement>?[table.Count];

        foreach (int i in order)
        {
            SemanticElement element = table[i];
            if (element.When is null)
            {
                continue;
            }

            // 全屏锚点只吃没被ROI元素占走的行
            ObservationEvidence scoped = IsWholeScreen(element.When)
                ? evidence with { Lines = [.. evidence.Lines.Where(x => !consumed.Contains(x))] }
                : evidence;

            if (!_evaluator.Evaluate(element.When, scoped))
            {
                continue;
            }

            IReadOnlyList<ObservedElement> hits = Bind(element, scoped, consumed);
            if (hits.Count == 0)
            {
                continue;
            }

            bound[i] = hits;
        }

        // 按声明顺序还原，没命中的标Absent，下游才分不清不在这个界面和识别失败
        for (int i = 0; i < table.Count; i++)
        {
            SemanticElement element = table[i];
            if (bound[i] is not null)
            {
                elements.AddRange(bound[i]!);
                continue;
            }

            absent.Add(Absent(element, element.When is null ? "" : RoiHint(element.When)));
        }

        foreach (OcrLine line in evidence.Lines)
        {
            if (consumed.Contains(line)) { continue; }

            string text = TextNormalizer.Normalize(line.Text);
            if (text.Length == 0) { continue; }

            string roiId = RoiOf(line.Box);
            ElementBox box = ToPct(line.Box);
            elements.Add(new ObservedElement(
                ContentId(roiId, text, box.Y), SemanticKind.Text, text, box, roiId,
                "", State.Warn, "ocr"));
        }

        IReadOnlyList<ObservedElement> present = Readout.Bind(SortAndGroup(elements), _config);

        // 未命中的按声明顺序追加在末尾，避免它们挤进命中序列打乱下游按索引的消费
        return new ObservationFrame([.. present, .. absent], Digest(present, absent));
    }

    // source为空表示全屏找锚点
    private static bool IsWholeScreen(Predicate? when) =>
        when is not null
        && when.Op == PredicateOp.OcrContains
        && string.IsNullOrWhiteSpace(when.Source);

    // 未命中时给出本该出现的ROI，框留空表示没有位置证据，不给下游假坐标
    private static ObservedElement Absent(SemanticElement element, string roiId) => new(
        element.Id, element.Kind, "", new ElementBox(0, 0, 0, 0), roiId, "", State.Absent, "absent");

    // OCR类看source指向的ROI，哨兵类看它挂的roi_ref
    private string RoiHint(Predicate when)
    {
        if (when.Op == PredicateOp.OcrContains) { return when.Source; }
        return _sentinelRois.TryGetValue(when.Source, out string? roi) ? roi : "";
    }

    // 只编码身份，状态，文本与2%分桶位置，1px抖动不参与
    private static string Digest(
        IReadOnlyList<ObservedElement> present, IReadOnlyList<ObservedElement> absent)
    {
        StringBuilder key = new();
        foreach (ObservedElement element in present)
        {
            key.Append(element.Id).Append('|')
                .Append(element.GroupId).Append('|')
                .Append(element.State).Append('|')
                .Append(element.Box.BucketY).Append('|')
                .Append(element.Box.BucketX).Append('|')
                .Append(element.Text).Append('\n');
        }

        foreach (ObservedElement element in absent)
        {
            key.Append(element.Id).Append('|').Append(element.State).Append('\n');
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString()));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    // OCR类按行拆实例，同一行的多段文字才合并，哨兵类取整个ROI
    private IReadOnlyList<ObservedElement> Bind(
        SemanticElement element, ObservationEvidence evidence, HashSet<OcrLine> consumed)
    {
        Predicate when = element.When!;

        if (when.Op == PredicateOp.OcrContains)
        {
            IReadOnlyList<OcrLine> hits = _evaluator.MatchLines(when, evidence);
            if (hits.Count == 0) { return []; }

            foreach (OcrLine line in hits) { consumed.Add(line); }

            List<ObservedElement> instances = [];
            int index = 0;
            foreach (List<OcrLine> group in GroupInstances(hits))
            {
                index++;
                string text = string.Join(" ", group.Select(x => TextNormalizer.Normalize(x.Text)));
                // 全屏锚点不指定区域，归属按行实际落点反推，落在哪个ROI就算哪个
                string roiId = string.IsNullOrWhiteSpace(when.Source)
                    ? RoiOf(Union(group))
                    : when.Source;
                instances.Add(new ObservedElement(
                    index == 1 ? element.Id : $"{element.Id}_{index}",
                    element.Kind, text, ToPct(Union(group)), roiId,
                    "", State.Success, "ocr"));
            }

            return instances;
        }

        if (when.Op is PredicateOp.Sentinel or PredicateOp.HsvRange)
        {
            if (!_sentinelRois.TryGetValue(when.Source, out string? roiId)) { return []; }
            if (!_roiRects.TryGetValue(roiId, out PixelRect roi)) { return []; }

            PixelHit? hit = evidence.Hits.FirstOrDefault(x => x.SignalId == when.Source);
            double? cx = null;
            double? cy = null;
            if (hit is { Matches: > 0 } found)
            {
                if (_width > 0) { cx = found.CentroidX / _width; }
                if (_height > 0) { cy = found.CentroidY / _height; }
            }

            return
            [
                new ObservedElement(
                    element.Id, element.Kind, "", ToPct(roi), roiId,
                    "", State.Success, "sentinel")
                {
                    CentroidX = cx, CentroidY = cy
                }
            ];
        }

        // 纯信号类元素没有视觉证据，只标存在，不给框
        return
        [
            new ObservedElement(
                element.Id, element.Kind, "", new ElementBox(0, 0, 0, 0), "",
                "", State.Success, "signal")
        ];
    }

    // 先按行高的一半分行，再按字高的1.5倍拆横向排列的独立项
    private static List<List<OcrLine>> GroupInstances(IReadOnlyList<OcrLine> hits)
    {
        List<OcrLine> sorted = [.. hits.OrderBy(x => x.Box.Y).ThenBy(x => x.Box.X)];
        List<List<OcrLine>> rows = [];
        foreach (OcrLine line in sorted)
        {
            double center = line.Box.Y + (line.Box.Height / 2);
            if (rows.Count > 0)
            {
                List<OcrLine> last = rows[rows.Count - 1];
                double lastCenter = last[0].Box.Y + (last[0].Box.Height / 2);
                double tolerance = Math.Max(last[0].Box.Height, line.Box.Height) * 0.5;
                if (Math.Abs(center - lastCenter) <= tolerance)
                {
                    last.Add(line);
                    continue;
                }
            }

            rows.Add([line]);
        }

        List<List<OcrLine>> instances = [];
        foreach (List<OcrLine> row in rows)
        {
            List<OcrLine> current = [row[0]];
            for (int i = 1; i < row.Count; i++)
            {
                OcrLine prev = row[i - 1];
                OcrLine line = row[i];
                double gap = line.Box.X - (prev.Box.X + prev.Box.Width);
                double tolerance = Math.Max(prev.Box.Height, line.Box.Height) * 1.5;
                if (gap <= tolerance)
                {
                    current.Add(line);
                    continue;
                }

                instances.Add(current);
                current = [line];
            }

            instances.Add(current);
        }

        return instances;
    }

    private IReadOnlyList<ObservedElement> SortAndGroup(List<ObservedElement> elements)
    {
        elements.Sort((a, b) =>
        {
            int cmp = RoiIndex(a.RoiId).CompareTo(RoiIndex(b.RoiId));
            if (cmp != 0) { return cmp; }
            cmp = a.Box.BucketY.CompareTo(b.Box.BucketY);
            return cmp != 0 ? cmp : a.Box.BucketX.CompareTo(b.Box.BucketX);
        });

        List<ObservedElement> grouped = [];
        Dictionary<string, int> counters = new(StringComparer.Ordinal);
        string currentRoi = "\0";
        int groupNo = 0;
        ElementBox merged = default;

        foreach (ObservedElement element in elements)
        {
            bool sameRoi = element.RoiId.Equals(currentRoi, StringComparison.Ordinal);
            bool adjacent = sameRoi
                && element.Box.Y <= merged.Y + merged.H + (GroupGapRatio * merged.H)
                && OverlapsX(merged, element.Box);

            if (adjacent)
            {
                merged = Union(merged, element.Box);
            }
            else
            {
                currentRoi = element.RoiId;
                groupNo = counters.GetValueOrDefault(element.RoiId) + 1;
                counters[element.RoiId] = groupNo;
                merged = element.Box;
            }

            grouped.Add(element with { GroupId = $"{element.RoiId}#{groupNo}" });
        }

        return grouped;
    }

    private int RoiIndex(string roiId) => _roiOrder.TryGetValue(roiId, out int index) ? index : int.MaxValue;

    private string RoiOf(OcrBox box)
    {
        foreach ((string id, PixelRect rect) in _roiRects)
        {
            if (rect.ContainsCenter(box.CenterX, box.CenterY)) { return id; }
        }

        return "";
    }

    private static bool OverlapsX(ElementBox a, ElementBox b) =>
        a.X < b.X + b.W && b.X < a.X + a.W;

    private static ElementBox Union(ElementBox a, ElementBox b)
    {
        double x0 = Math.Min(a.X, b.X);
        double y0 = Math.Min(a.Y, b.Y);
        double x1 = Math.Max(a.X + a.W, b.X + b.W);
        double y1 = Math.Max(a.Y + a.H, b.Y + b.H);
        return new ElementBox(x0, y0, x1 - x0, y1 - y0);
    }

    private static OcrBox Union(IReadOnlyList<OcrLine> lines)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = 0, y1 = 0;
        foreach (OcrLine line in lines)
        {
            x0 = Math.Min(x0, line.Box.X);
            y0 = Math.Min(y0, line.Box.Y);
            x1 = Math.Max(x1, line.Box.X + line.Box.Width);
            y1 = Math.Max(y1, line.Box.Y + line.Box.Height);
        }

        return new OcrBox("", x0, y0, x1 - x0, y1 - y0);
    }

    // 内容派生id只用roi，文本与纵向分桶，坐标抖动不会改变身份
    private static string ContentId(string roi, string text, double y)
    {
        string key = $"{roi}|{text}|{ElementBox.Quantize(y)}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return "t_" + Convert.ToHexString(hash)[..6].ToLowerInvariant();
    }

    private ElementBox ToPct(OcrBox box)
    {
        double[] pct = box.ToPct(_width, _height);
        return new ElementBox(pct[0], pct[1], pct[2], pct[3]);
    }

    private ElementBox ToPct(PixelRect rect)
    {
        double[] pct = rect.ToPct(_width, _height);
        return new ElementBox(pct[0], pct[1], pct[2], pct[3]);
    }
}
