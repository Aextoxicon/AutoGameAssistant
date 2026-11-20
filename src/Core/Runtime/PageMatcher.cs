using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Exec.Ocr;

namespace AutoGameAssistant.Core.Runtime;

public enum PageMatchStatus
{
    Unknown,
    Unique,
    Ambiguous
}

public sealed record PageMatch(
    string PageId,
    int RequiredHits,
    int RequiredCount,
    int OptionalHits,
    int OptionalCount);

public sealed record PageRecognition(
    PageMatchStatus Status,
    string? PageId,
    IReadOnlyList<PageMatch> Candidates);

public static class PageMatcher
{
    public static PageRecognition Match(
        IReadOnlyList<OcrLine> lines,
        IReadOnlyList<PageDef> pages,
        CoordinateTable coordinates,
        int frameWidth,
        int frameHeight)
    {
        if (pages.Count == 0 || lines.Count == 0)
        {
            return new PageRecognition(PageMatchStatus.Unknown, null, []);
        }

        var evaluator = new PredicateEvaluator(coordinates, frameWidth, frameHeight);
        var evidence = new ObservationEvidence(lines, [], new HashSet<string>(StringComparer.Ordinal));
        List<PageMatch> candidates = [];
        foreach (PageDef page in pages)
        {
            int requiredHits = 0;
            int requiredCount = 0;
            int optionalHits = 0;
            int optionalCount = 0;
            foreach (PageAnchor anchor in page.Anchors)
            {
                bool hit = evaluator.Evaluate(new Predicate
                {
                    Op = PredicateOp.OcrContains,
                    Source = anchor.Source,
                    Text = anchor.Text
                }, evidence);
                if (anchor.Required)
                {
                    requiredCount++;
                    if (hit) { requiredHits++; }
                }
                else
                {
                    optionalCount++;
                    if (hit) { optionalHits++; }
                }
            }

            if (requiredCount > 0 && requiredHits == requiredCount)
            {
                candidates.Add(new PageMatch(page.Id, requiredHits, requiredCount, optionalHits, optionalCount));
            }
        }

        if (candidates.Count == 0)
        {
            return new PageRecognition(PageMatchStatus.Unknown, null, []);
        }

        int best = candidates.Max(x => x.OptionalHits);
        List<PageMatch> bestCandidates = [.. candidates.Where(x => x.OptionalHits == best)];
        if (bestCandidates.Count > 1)
        {
            return new PageRecognition(PageMatchStatus.Ambiguous, null, bestCandidates);
        }

        return new PageRecognition(PageMatchStatus.Unique, bestCandidates[0].PageId, bestCandidates);
    }
}
