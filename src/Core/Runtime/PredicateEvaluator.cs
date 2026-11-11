using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Capture;
using AutoGameAssistant.Core.Exec.Ocr;
using AutoGameAssistant.Core.Exec.Pixel;

namespace AutoGameAssistant.Core.Runtime;

// 一帧的观测证据，求值器只读它，不碰捕获与OCR
public sealed record ObservationEvidence(
    IReadOnlyList<OcrLine> Lines,
    IReadOnlyList<PixelHit> Hits,
    IReadOnlySet<string> Signals)
{
    public static ObservationEvidence Empty => new([], [], new HashSet<string>(StringComparer.Ordinal));
}

// 把配置里的识别规则求值成布尔，ROI在这里换算成帧内像素矩形
public sealed class PredicateEvaluator
{
    private readonly Dictionary<string, PixelRect> _rois;
    private readonly Dictionary<string, SentinelDef> _sentinels;

    public PredicateEvaluator(CoordinateTable table, int frameWidth, int frameHeight)
    {
        _rois = table.Rois
            .Where(x => x.Pct.Length >= 4)
            .ToDictionary(
                x => x.Id,
                x => PixelRect.FromPct(x.Pct, frameWidth, frameHeight),
                StringComparer.Ordinal);
        _sentinels = table.Sentinels.ToDictionary(x => x.Id, StringComparer.Ordinal);
    }

    public bool Evaluate(Predicate predicate, ObservationEvidence evidence)
    {
        bool result = EvaluateCore(predicate, evidence);
        return predicate.Negate ? !result : result;
    }

    // 数值类判定依赖跨tick状态，交给TickLoop，这里只答单帧能答的
    private bool EvaluateCore(Predicate predicate, ObservationEvidence evidence) => predicate.Op switch
    {
        PredicateOp.OcrContains => OcrContains(predicate, evidence),
        PredicateOp.Sentinel or PredicateOp.HsvRange => SentinelHit(predicate.Source, evidence),
        PredicateOp.SignalPresent => evidence.Signals.Contains(predicate.Source),
        PredicateOp.SignalAbsent => !evidence.Signals.Contains(predicate.Source),
        _ => false
    };

    // ROI内命中目标子串的行，求值与定位共用同一份判定
    public IReadOnlyList<OcrLine> MatchLines(Predicate predicate, ObservationEvidence evidence)
    {
        if (!_rois.TryGetValue(predicate.Source, out PixelRect roi)) { return []; }

        string target = TextNormalizer.Fold(predicate.Text);
        if (target.Length == 0) { return []; }

        List<OcrLine> hits = [];
        foreach (OcrLine line in evidence.Lines)
        {
            if (!Contains(roi, line.Box)) { continue; }
            if (TextNormalizer.Fold(line.Text).Contains(target, StringComparison.Ordinal)) { hits.Add(line); }
        }

        return hits;
    }

    private bool OcrContains(Predicate predicate, ObservationEvidence evidence) =>
        MatchLines(predicate, evidence).Count > 0;

    // 命中判据取哨兵自己的min_ratio，调用方不再另传阈值
    private bool SentinelHit(string id, ObservationEvidence evidence)
    {
        double threshold = _sentinels.TryGetValue(id, out SentinelDef? def) ? def.MinRatio : 0.0;
        foreach (PixelHit hit in evidence.Hits)
        {
            if (hit.SignalId.Equals(id, StringComparison.Ordinal)
                && hit.Matches > 0
                && hit.Ratio >= threshold)
            {
                return true;
            }
        }

        return false;
    }

    // 行框中心落在ROI内即算该ROI的行，边界取左闭右开
    private static bool Contains(PixelRect roi, OcrBox box)
    {
        double cx = box.X + box.Width / 2;
        double cy = box.Y + box.Height / 2;
        return cx >= roi.X && cx < roi.X + roi.W && cy >= roi.Y && cy < roi.Y + roi.H;
    }
}
