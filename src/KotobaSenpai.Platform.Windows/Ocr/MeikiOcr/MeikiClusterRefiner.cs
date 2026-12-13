namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Second-stage detection for large frames. Pass-1 detection letterboxes the whole frame into <c>960x544</c>, so text
/// on a <c>1080p</c>/<c>2K</c>/<c>4K</c> window is blurred before the detector sees it. This type groups pass-1
/// horizontal boxes into padded text clusters, keeps only the clusters whose crop raises the effective resolution, and
/// merges the refined pass-2 boxes back into frame coordinates. It owns no model and runs no inference, so every rule
/// below is unit-testable.
/// </summary>
internal static class MeikiClusterRefiner
{
    /// <summary>Upper bound on the number of clusters re-detected per frame (latency guard).</summary>
    internal const int MaxRefinedClusters = 3;

    /// <summary>Full-frame downscale below which a window is considered large (<c>min(960/w, 544/h) &lt; 0.75</c>).</summary>
    internal const float TriggerFullFrameScale = 0.75f;

    /// <summary>Vertical proximity, in units of the pass-1 median box height, for clustering.</summary>
    internal const float VerticalGapFactor = 2.5f;

    /// <summary>Horizontal proximity, in units of the pass-1 median box height, for clustering.</summary>
    internal const float HorizontalGapFactor = 4.0f;

    /// <summary>Cluster margin, in units of the pass-1 median box height.</summary>
    internal const float MarginFactor = 1.5f;

    /// <summary>Absolute lower bound of the cluster margin, so tiny text still gets breathing room.</summary>
    internal const int MinimumMarginPixels = 24;

    /// <summary>Clusters covering at least this share of the frame gain nothing from re-detection.</summary>
    internal const float MaximumClusterAreaRatio = 0.50f;

    /// <summary>Required effective-resolution gain relative to the full-frame pass.</summary>
    internal const float MinimumScaleGain = 1.25f;

    /// <summary>Overlapping boxes above this intersection-over-union are treated as one detection.</summary>
    internal const float DuplicateIouThreshold = 0.5f;

    /// <summary>A text cluster and the number of pass-1 boxes it contains.</summary>
    internal readonly record struct Cluster(MeikiBox Region, int BoxCount);

    /// <summary>Full-frame detection downscale factor: <c>min(960 / width, 544 / height)</c>.</summary>
    internal static float ComputeFullFrameScale(int frameWidth, int frameHeight)
        => frameWidth <= 0 || frameHeight <= 0
            ? 0f
            : MathF.Min(
                (float)MeikiOcrPreprocessor.InputDetWidth / frameWidth,
                (float)MeikiOcrPreprocessor.InputDetHeight / frameHeight);

    /// <summary>Effective resolution a crop of <paramref name="region"/> would be detected at.</summary>
    internal static float ComputeClusterScale(MeikiBox region)
        => region.X2 <= region.X1 || region.Y2 <= region.Y1
            ? 0f
            : MathF.Min(
                (float)MeikiOcrPreprocessor.InputDetWidth / (region.X2 - region.X1),
                (float)MeikiOcrPreprocessor.InputDetHeight / (region.Y2 - region.Y1));

    /// <summary>True when full-frame detection downscales the frame enough for refinement to pay off.</summary>
    internal static bool IsLargeFrame(int frameWidth, int frameHeight)
        => ComputeFullFrameScale(frameWidth, frameHeight) < TriggerFullFrameScale;

    /// <summary>
    /// Selects up to <see cref="MaxRefinedClusters"/> cluster regions worth re-detecting, ordered by box count
    /// descending (ties resolved top to bottom, then left to right). Returns empty when refinement cannot help.
    /// </summary>
    internal static IReadOnlyList<Cluster> SelectClusters(
        IReadOnlyList<MeikiBox> horizontalBoxes,
        int frameWidth,
        int frameHeight)
    {
        ArgumentNullException.ThrowIfNull(horizontalBoxes);
        if (horizontalBoxes.Count == 0 || !IsLargeFrame(frameWidth, frameHeight))
            return Array.Empty<Cluster>();

        var medianHeight = MedianBoxHeight(horizontalBoxes);
        if (medianHeight <= 0f)
            return Array.Empty<Cluster>();

        var margin = Math.Max(MinimumMarginPixels, (int)MathF.Ceiling(MarginFactor * medianHeight));
        var frameArea = (float)frameWidth * frameHeight;
        var minimumClusterScale = ComputeFullFrameScale(frameWidth, frameHeight) * MinimumScaleGain;

        var eligible = new List<Cluster>();
        foreach (var group in GroupNeighboringBoxes(horizontalBoxes, medianHeight))
        {
            var region = PaddedBounds(group, margin, frameWidth, frameHeight);
            if (region.X2 <= region.X1 || region.Y2 <= region.Y1)
                continue;

            var clusterArea = (float)(region.X2 - region.X1) * (region.Y2 - region.Y1);
            if (clusterArea >= MaximumClusterAreaRatio * frameArea)
                continue;

            if (ComputeClusterScale(region) < minimumClusterScale)
                continue;

            eligible.Add(new Cluster(region, group.Count));
        }

        if (eligible.Count == 0)
            return Array.Empty<Cluster>();

        return eligible
            .OrderByDescending(cluster => cluster.BoxCount)
            .ThenBy(cluster => cluster.Region.Y1)
            .ThenBy(cluster => cluster.Region.X1)
            .Take(MaxRefinedClusters)
            .ToArray();
    }

    /// <summary>
    /// Merges pass-2 results back into frame coordinates: a pass-1 box is replaced when the union of its cluster's
    /// refined boxes covers at least half of it (so one coarse box split into two clean lines is replaced, not duplicated),
    /// overlaps above <see cref="DuplicateIouThreshold"/> are deduplicated (keeping the refined box), and the result is
    /// sorted top to bottom. Pass-1 boxes that pass 2 did not find are kept, so a partial second pass can never silently
    /// drop text. Only horizontal refined boxes participate: vertical text is out of scope for this pipeline and must not
    /// replace a horizontal box. <paramref name="refinements"/> must already carry frame-coordinate boxes.
    /// </summary>
    internal static IReadOnlyList<MeikiBox> Merge(
        IReadOnlyList<MeikiBox> passOneBoxes,
        IReadOnlyList<(MeikiBox Region, IReadOnlyList<MeikiBox> RefinedBoxes)> refinements)
    {
        ArgumentNullException.ThrowIfNull(passOneBoxes);
        ArgumentNullException.ThrowIfNull(refinements);

        // Only horizontal pass-2 boxes take part, and they go first so deduplication prefers the higher-resolution result.
        var candidates = new List<MeikiBox>(passOneBoxes.Count);
        foreach (var (_, refinedBoxes) in refinements)
        {
            foreach (var box in refinedBoxes)
            {
                if (IsHorizontal(box))
                    candidates.Add(box);
            }
        }

        foreach (var box in passOneBoxes)
        {
            if (refinements.Any(refinement => IsReplacedByRefinement(refinement, box)))
                continue;
            candidates.Add(box);
        }

        var deduplicated = new List<MeikiBox>(candidates.Count);
        foreach (var box in candidates)
        {
            var duplicate = false;
            foreach (var kept in deduplicated)
            {
                if (IntersectionOverUnion(kept, box) > DuplicateIouThreshold)
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
                deduplicated.Add(box);
        }

        deduplicated.Sort((left, right) => left.Y1 != right.Y1
            ? left.Y1.CompareTo(right.Y1)
            : left.X1.CompareTo(right.X1));
        return deduplicated;
    }

    /// <summary>Intersection-over-union of two boxes; zero when either box is degenerate.</summary>
    internal static float IntersectionOverUnion(MeikiBox left, MeikiBox right)
    {
        var intersectionWidth = Math.Min(left.X2, right.X2) - Math.Max(left.X1, right.X1);
        var intersectionHeight = Math.Min(left.Y2, right.Y2) - Math.Max(left.Y1, right.Y1);
        if (intersectionWidth <= 0 || intersectionHeight <= 0)
            return 0f;

        var intersection = (float)intersectionWidth * intersectionHeight;
        var union = Area(left) + Area(right) - intersection;
        return union <= 0f ? 0f : intersection / union;
    }

    /// <summary>Median height of the pass-1 boxes; the lower middle sample is used for an even count.</summary>
    internal static float MedianBoxHeight(IReadOnlyList<MeikiBox> boxes)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        if (boxes.Count == 0)
            return 0f;

        var heights = new int[boxes.Count];
        for (var index = 0; index < boxes.Count; index++)
            heights[index] = Math.Max(0, boxes[index].Y2 - boxes[index].Y1);
        Array.Sort(heights);
        return heights[(heights.Length - 1) / 2];
    }

    /// <summary>
    /// Groups boxes whose vertical gap is at most <c>2.5 x medianHeight</c> and whose horizontal gap is at most
    /// <c>4.0 x medianHeight</c>. Grouping is transitive, so a dialogue box with several wrapped lines becomes one
    /// cluster while distant UI text stays separate.
    /// </summary>
    private static List<List<MeikiBox>> GroupNeighboringBoxes(IReadOnlyList<MeikiBox> boxes, float medianHeight)
    {
        var parents = new int[boxes.Count];
        for (var index = 0; index < parents.Length; index++)
            parents[index] = index;

        int Find(int index)
        {
            while (parents[index] != index)
            {
                parents[index] = parents[parents[index]];
                index = parents[index];
            }

            return index;
        }

        var verticalLimit = VerticalGapFactor * medianHeight;
        var horizontalLimit = HorizontalGapFactor * medianHeight;
        for (var left = 0; left < boxes.Count; left++)
        {
            for (var right = left + 1; right < boxes.Count; right++)
            {
                if (Gap(boxes[left].Y1, boxes[left].Y2, boxes[right].Y1, boxes[right].Y2) > verticalLimit)
                    continue;
                if (Gap(boxes[left].X1, boxes[left].X2, boxes[right].X1, boxes[right].X2) > horizontalLimit)
                    continue;

                var leftRoot = Find(left);
                var rightRoot = Find(right);
                if (leftRoot != rightRoot)
                    parents[rightRoot] = leftRoot;
            }
        }

        var groupsByRoot = new Dictionary<int, List<MeikiBox>>();
        var groups = new List<List<MeikiBox>>();
        for (var index = 0; index < boxes.Count; index++)
        {
            var root = Find(index);
            if (!groupsByRoot.TryGetValue(root, out var group))
            {
                group = new List<MeikiBox>();
                groupsByRoot[root] = group;
                groups.Add(group);
            }

            group.Add(boxes[index]);
        }

        return groups;
    }

    private static MeikiBox PaddedBounds(List<MeikiBox> boxes, int margin, int frameWidth, int frameHeight)
    {
        var x1 = int.MaxValue;
        var y1 = int.MaxValue;
        var x2 = int.MinValue;
        var y2 = int.MinValue;
        foreach (var box in boxes)
        {
            x1 = Math.Min(x1, box.X1);
            y1 = Math.Min(y1, box.Y1);
            x2 = Math.Max(x2, box.X2);
            y2 = Math.Max(y2, box.Y2);
        }

        return new MeikiBox(
            Math.Max(0, x1 - margin),
            Math.Max(0, y1 - margin),
            Math.Min(frameWidth, x2 + margin),
            Math.Min(frameHeight, y2 + margin));
    }

    private static bool ContainsCenter(MeikiBox region, MeikiBox box)
    {
        var centerX = (box.X1 + box.X2) / 2;
        var centerY = (box.Y1 + box.Y2) / 2;
        return centerX >= region.X1 && centerX <= region.X2
            && centerY >= region.Y1 && centerY <= region.Y2;
    }

    /// <summary>True when one of the cluster's refined boxes covers at least half of the pass-1 box.</summary>
    private static bool IsReplacedByRefinement(
        (MeikiBox Region, IReadOnlyList<MeikiBox> RefinedBoxes) refinement,
        MeikiBox passOneBox)
    {
        if (!ContainsCenter(refinement.Region, passOneBox))
            return false;

        var horizontal = refinement.RefinedBoxes.Where(IsHorizontal).ToArray();
        return horizontal.Length > 0 && CoveredArea(passOneBox, horizontal) > 0.5f;
    }

    /// <summary>Phase one only handles horizontal text (width &gt;= height); vertical boxes are skipped.</summary>
    internal static bool IsHorizontal(MeikiBox box)
        => box.X2 > box.X1 && box.Y2 > box.Y1 && box.Y2 - box.Y1 <= box.X2 - box.X1;

    /// <summary>
    /// Share of <paramref name="target"/> covered by the union of <paramref name="boxes"/>. The union is measured exactly
    /// by sweeping the horizontal bands cut by the boxes, so two refined boxes covering half each count as full coverage
    /// instead of 50% each.
    /// </summary>
    private static float CoveredArea(MeikiBox target, IReadOnlyList<MeikiBox> boxes)
    {
        var area = Area(target);
        if (area <= 0f)
            return 0f;

        var bandEdges = new SortedSet<int>();
        foreach (var box in boxes)
        {
            if (box.Y2 <= target.Y1 || box.Y1 >= target.Y2)
                continue;
            bandEdges.Add(Math.Max(box.Y1, target.Y1));
            bandEdges.Add(Math.Min(box.Y2, target.Y2));
        }

        if (bandEdges.Count < 2)
            return 0f;

        var edges = bandEdges.ToArray();
        var covered = 0f;
        for (var band = 0; band + 1 < edges.Length; band++)
        {
            var y1 = edges[band];
            var y2 = edges[band + 1];
            if (y2 <= y1)
                continue;

            var intervals = new List<(int Start, int End)>();
            foreach (var box in boxes)
            {
                if (box.Y1 > y1 || box.Y2 < y2)
                    continue;
                var start = Math.Max(box.X1, target.X1);
                var end = Math.Min(box.X2, target.X2);
                if (end > start)
                    intervals.Add((start, end));
            }

            intervals.Sort();
            var mergedWidth = 0;
            var currentStart = 0;
            var currentEnd = -1;
            foreach (var (start, end) in intervals)
            {
                if (start > currentEnd)
                {
                    if (currentEnd > currentStart)
                        mergedWidth += currentEnd - currentStart;
                    currentStart = start;
                    currentEnd = end;
                }
                else if (end > currentEnd)
                {
                    currentEnd = end;
                }
            }

            if (currentEnd > currentStart)
                mergedWidth += currentEnd - currentStart;
            covered += mergedWidth * (float)(y2 - y1);
        }

        return covered / area;
    }

    private static int Gap(int firstStart, int firstEnd, int secondStart, int secondEnd)
        => Math.Max(0, Math.Max(firstStart, secondStart) - Math.Min(firstEnd, secondEnd));

    private static float Area(MeikiBox box)
        => Math.Max(0, box.X2 - box.X1) * (float)Math.Max(0, box.Y2 - box.Y1);
}
