using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// Two-stage high-resolution cluster refinement rules: large-frame trigger, spatial clustering, eligibility guards,
/// coordinate merge and deduplication. No ONNX model is needed.
/// </summary>
public sealed class MeikiClusterRefinerTests
{
    [Fact]
    public void Small_frames_never_refine()
    {
        // 1280x720 is exactly the fullScale = 0.75 boundary, so refinement must not run.
        Assert.False(MeikiClusterRefiner.IsLargeFrame(1280, 720));
        Assert.Equal(0.75f, MeikiClusterRefiner.ComputeFullFrameScale(1280, 720), 4);

        MeikiBox[] boxes = [new(500, 600, 900, 624), new(500, 630, 900, 654)];
        Assert.Empty(MeikiClusterRefiner.SelectClusters(boxes, 1280, 720));
    }

    [Fact]
    public void Large_frame_groups_nearby_lines_into_one_padded_cluster()
    {
        // Two stacked dialogue lines of 24px text: the vertical gap (16px) is inside 2.5 x medianHeight and the
        // horizontal gap is zero, so both lines join one cluster padded by max(24, 1.5 * 24) = 36px.
        MeikiBox[] boxes = [new(500, 900, 1400, 924), new(500, 940, 1400, 964)];

        var clusters = MeikiClusterRefiner.SelectClusters(boxes, 1920, 1080);

        var cluster = Assert.Single(clusters);
        Assert.Equal(2, cluster.BoxCount);
        Assert.Equal(new MeikiBox(464, 864, 1436, 1000), cluster.Region);
        // Cluster scale (min(960/972, 544/136) ~ 0.99) must beat fullScale * 1.25 = 0.625.
        Assert.True(MeikiClusterRefiner.ComputeClusterScale(cluster.Region) >= 0.625f);
    }

    [Fact]
    public void Distant_boxes_become_separate_clusters_and_only_the_three_largest_are_refined()
    {
        // 4K frame: fullScale = 0.25, so any small local region is eligible. Four isolated 200x40 boxes with large
        // vertical and horizontal gaps form four single-box clusters; only the first three are returned.
        MeikiBox[] boxes =
        [
            new(100, 100, 300, 140),
            new(2000, 100, 2200, 140),
            new(100, 1500, 300, 1540),
            new(2000, 1500, 2200, 1540),
        ];

        var clusters = MeikiClusterRefiner.SelectClusters(boxes, 3840, 2160);

        Assert.Equal(MeikiClusterRefiner.MaxRefinedClusters, clusters.Count);
        Assert.Equal(3, clusters.Count);
        // Ties on box count fall back to top-to-bottom, then left-to-right ordering.
        Assert.Equal(new MeikiBox(40, 40, 360, 200), clusters[0].Region);
        Assert.Equal(new MeikiBox(1940, 40, 2260, 200), clusters[1].Region);
        Assert.Equal(new MeikiBox(40, 1440, 360, 1600), clusters[2].Region);
    }

    [Fact]
    public void Clusters_covering_half_the_frame_are_skipped()
    {
        // 1400x900 frame: fullScale ~ 0.604 and the region keeps scale >= 0.756, but 1150x600 covers 54.8% of the
        // frame, where re-detection cannot gain resolution, so the area guard must reject it.
        MeikiBox[] wide = [new(350, 300, 1050, 450)];
        Assert.Empty(MeikiClusterRefiner.SelectClusters(wide, 1400, 900));

        // The same line shortened to 400px leaves 40.5% coverage and becomes eligible.
        MeikiBox[] narrow = [new(350, 300, 750, 450)];
        var cluster = Assert.Single(MeikiClusterRefiner.SelectClusters(narrow, 1400, 900));
        Assert.Equal(new MeikiBox(125, 75, 975, 675), cluster.Region);
    }

    [Fact]
    public void Merge_replaces_clustered_boxes_and_sorts_top_to_bottom()
    {
        MeikiBox[] passOne =
        [
            new(500, 100, 800, 124),  // outside every cluster region: kept
            new(500, 900, 1400, 924), // inside the cluster region: replaced
            new(500, 940, 1400, 964), // inside the cluster region: replaced
        ];
        var region = new MeikiBox(464, 864, 1436, 1000);
        MeikiBox[] refined = [new(500, 940, 1400, 968), new(500, 900, 1400, 926)];

        var merged = MeikiClusterRefiner.Merge(passOne, [(region, refined)]);

        Assert.Equal(3, merged.Count);
        Assert.Equal(new MeikiBox(500, 100, 800, 124), merged[0]);
        Assert.Equal(new MeikiBox(500, 900, 1400, 926), merged[1]);
        Assert.Equal(new MeikiBox(500, 940, 1400, 968), merged[2]);
    }

    [Fact]
    public void Merge_replaces_a_coarse_box_split_into_two_lines_by_the_second_pass()
    {
        // Pass 1 merged two stacked lines into one 60px-tall box; pass 2 recovered them separately at ~47% coverage each,
        // so only the union coverage may decide the replacement.
        MeikiBox[] passOne = [new(500, 900, 1400, 960)];
        var region = new MeikiBox(464, 864, 1436, 996);
        MeikiBox[] refined = [new(500, 900, 1400, 928), new(500, 932, 1400, 960)];

        var merged = MeikiClusterRefiner.Merge(passOne, [(region, refined)]);

        Assert.Equal(2, merged.Count);
        Assert.Equal(new MeikiBox(500, 900, 1400, 928), merged[0]);
        Assert.Equal(new MeikiBox(500, 932, 1400, 960), merged[1]);
    }

    [Fact]
    public void Merge_ignores_vertical_second_pass_boxes()
    {
        // Vertical text is out of scope: a tall pass-2 box must neither replace the horizontal pass-1 box nor be emitted.
        MeikiBox[] passOne = [new(500, 900, 1400, 940)];
        var region = new MeikiBox(464, 864, 1436, 996);
        MeikiBox[] refined = [new(600, 860, 660, 1000)];

        var merged = MeikiClusterRefiner.Merge(passOne, [(region, refined)]);

        var kept = Assert.Single(merged);
        Assert.Equal(new MeikiBox(500, 900, 1400, 940), kept);
    }

    [Fact]
    public void Merge_keeps_pass_one_boxes_that_the_second_pass_did_not_find()
    {
        MeikiBox[] passOne = [new(500, 900, 1400, 924), new(500, 1040, 1400, 1064)];
        var region = new MeikiBox(464, 864, 1436, 1128);
        // Pass 2 only recovered the first line, so the second one must survive as its pass-1 box instead of vanishing.
        MeikiBox[] refined = [new(500, 900, 1400, 926)];

        var merged = MeikiClusterRefiner.Merge(passOne, [(region, refined)]);

        Assert.Equal(2, merged.Count);
        Assert.Equal(new MeikiBox(500, 900, 1400, 926), merged[0]);
        Assert.Equal(new MeikiBox(500, 1040, 1400, 1064), merged[1]);
    }

    [Fact]
    public void Merge_deduplicates_overlapping_boxes_keeping_the_refined_one()
    {
        MeikiBox[] passOne = [new(100, 100, 300, 140)];
        var region = new MeikiBox(0, 0, 50, 50);
        // A refined box with IoU 1.0 against the pass-1 box must win, leaving a single box.
        MeikiBox[] refined = [new(100, 100, 300, 140)];

        var merged = MeikiClusterRefiner.Merge(passOne, [(region, refined)]);

        Assert.Single(merged);
        Assert.Equal(new MeikiBox(100, 100, 300, 140), merged[0]);
    }

    [Fact]
    public void Intersection_over_union_matches_expected_overlaps()
    {
        var box = new MeikiBox(0, 0, 100, 100);
        Assert.Equal(1f, MeikiClusterRefiner.IntersectionOverUnion(box, box), 4);
        Assert.Equal(0f, MeikiClusterRefiner.IntersectionOverUnion(box, new MeikiBox(200, 200, 300, 300)), 4);
        // Half-overlap: intersection 5000, union 15000.
        Assert.Equal(1f / 3f, MeikiClusterRefiner.IntersectionOverUnion(box, new MeikiBox(50, 0, 150, 100)), 4);
        Assert.Equal(0f, MeikiClusterRefiner.IntersectionOverUnion(new MeikiBox(5, 5, 5, 5), box), 4);
    }

    [Fact]
    public void Median_box_height_uses_the_lower_middle_sample()
    {
        MeikiBox[] boxes = [new(0, 0, 100, 20), new(0, 40, 100, 60), new(0, 80, 100, 220)];
        Assert.Equal(20f, MeikiClusterRefiner.MedianBoxHeight(boxes), 4);
        Assert.Equal(0f, MeikiClusterRefiner.MedianBoxHeight([]), 4);
    }
}
