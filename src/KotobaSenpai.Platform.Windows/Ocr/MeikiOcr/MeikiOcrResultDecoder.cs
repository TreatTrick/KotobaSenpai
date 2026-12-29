using System.Globalization;
using System.Text;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Decodes recognition output into lines: maps character boxes back to frame pixels, applies the punctuation
/// confidence factor, resolves overlaps with per-character NMS, orders characters left to right and fixes the
/// kanji pairs the model reads with swapped halves. A faithful port of the postprocessing in <c>ocr.py</c>.
/// </summary>
internal static class MeikiOcrResultDecoder
{
    private const float XOverlapThreshold = 0.3f;
    private const float Epsilon = 1e-6f;

    // Corresponds to SWAPPED_PAIRS in ocr.py (common kanji pairs the model reads with left/right parts swapped).
    private static readonly IReadOnlyDictionary<string, string> SwappedPairs = new Dictionary<string, string>
    {
        ["儡傀"] = "傀儡", ["談冗"] = "冗談", ["汰淘"] = "淘汰", ["沱滂"] = "滂沱",
        ["攣痙"] = "痙攣", ["酊酩"] = "酩酊", ["麭麺"] = "麺麭", ["哭慟"] = "慟哭",
    };

    /// <summary>Returns one line per detection box that produced accepted characters, in detection order.</summary>
    internal static IReadOnlyList<MeikiLine> Decode(
        IReadOnlyList<Tensor<int>> labelsChunks,
        IReadOnlyList<Tensor<float>> boxesChunks,
        IReadOnlyList<Tensor<float>> scoresChunks,
        IReadOnlyList<int> validIndices,
        IReadOnlyList<CropMeta> metadata,
        int lineCount,
        float recognitionThreshold,
        float punctuationConfFactor)
    {
        var candidatesByIndex = new Dictionary<int, List<Candidate>>();

        int chunkOffset = 0;
        for (int c = 0; c < labelsChunks.Count; c++)
        {
            var labels = labelsChunks[c];
            var boxes = boxesChunks[c];
            var scores = scoresChunks[c];
            int batchLength = labels.Dimensions[0];

            for (int i = 0; i < batchLength; i++)
            {
                int originalIndex = validIndices[chunkOffset + i];
                var meta = metadata[chunkOffset + i];
                int cropWidth = meta.X2 - meta.X1, cropHeight = meta.Y2 - meta.Y1;
                int characters = labels.Dimensions[1];

                if (!candidatesByIndex.TryGetValue(originalIndex, out var candidates))
                {
                    candidates = new List<Candidate>();
                    candidatesByIndex[originalIndex] = candidates;
                }

                for (int j = 0; j < characters; j++)
                {
                    float score = scores[i, j];
                    if (score < recognitionThreshold)
                        continue;

                    if (!Rune.TryCreate(labels[i, j], out var rune))
                        continue;
                    var character = rune.ToString();
                    float rx1 = boxes[i, j, 0], ry1 = boxes[i, j, 1], rx2 = boxes[i, j, 2], ry2 = boxes[i, j, 3];

                    // Horizontal mapping (corresponding to the non-vertical branch in ocr.py).
                    int effectiveWidth = meta.EffectiveW;
                    if (rx1 >= effectiveWidth)
                        continue;
                    rx1 = MathF.Min(rx1, effectiveWidth);
                    rx2 = MathF.Min(rx2, effectiveWidth);

                    float cx1 = rx1 / effectiveWidth * cropWidth;
                    float cx2 = rx2 / effectiveWidth * cropWidth;
                    float cy1 = ry1 / MeikiOcrPreprocessor.InputRecHeight * cropHeight;
                    float cy2 = ry2 / MeikiOcrPreprocessor.InputRecHeight * cropHeight;

                    int gx1 = meta.X1 + (int)cx1;
                    int gy1 = meta.Y1 + (int)cy1;
                    int gx2 = meta.X1 + (int)cx2;
                    int gy2 = meta.Y1 + (int)cy2;

                    candidates.Add(new Candidate(character, gx1, gy1, gx2, gy2, score, (gx1, gx2)));
                }
            }
            chunkOffset += batchLength;
        }

        var results = new MeikiLine?[lineCount];
        foreach (var (originalIndex, candidates) in candidatesByIndex)
        {
            if (punctuationConfFactor != 1.0f)
                foreach (var candidate in candidates)
                    if (IsPunctuation(candidate.Text))
                        candidate.NmsScore *= punctuationConfFactor;

            candidates.Sort((a, b) => b.NmsScore.CompareTo(a.NmsScore));

            var accepted = new List<Candidate>();
            var acceptedIntervals = new List<(int Start, int End)>();

            foreach (var candidate in candidates)
            {
                int length = candidate.Interval.End - candidate.Interval.Start + (int)Epsilon;
                bool overlaps = false;
                foreach (var (start, end) in acceptedIntervals)
                {
                    if (candidate.Interval.Start >= end || start >= candidate.Interval.End)
                        continue;
                    int intersectionStart = Math.Max(candidate.Interval.Start, start);
                    int intersectionEnd = Math.Min(candidate.Interval.End, end);
                    int intersectionLength = Math.Max(0, intersectionEnd - intersectionStart);
                    int acceptedLength = end - start + (int)Epsilon;
                    int shortest = Math.Min(length, acceptedLength);
                    if (intersectionLength / (float)shortest > XOverlapThreshold)
                    {
                        overlaps = true;
                        break;
                    }
                }
                if (!overlaps)
                {
                    accepted.Add(candidate);
                    acceptedIntervals.Add(candidate.Interval);
                }
            }

            accepted.Sort((a, b) => a.Interval.Start.CompareTo(b.Interval.Start));
            var text = FixSwappedPairs(string.Concat(accepted.Select(c => c.Text)), accepted);
            results[originalIndex] = new MeikiLine(text,
                accepted.Select(c => new MeikiChar(c.Text, c.X1, c.Y1, c.X2, c.Y2, c.RawConf)).ToArray());
        }

        return results.Where(line => line is not null).Cast<MeikiLine>().ToArray();
    }

    // Corresponds to _fix_swapped_pairs in ocr.py. Maps UTF-16 offsets to candidate indices so non-BMP characters
    // earlier in the line never shift swapped-pair boxes.
    private static string FixSwappedPairs(string text, List<Candidate> characters)
    {
        foreach (var (wrong, correct) in SwappedPairs)
        {
            var utf16Index = text.IndexOf(wrong, StringComparison.Ordinal);
            if (utf16Index == -1)
                continue;
            var candidateIndex = FindCandidateIndexAtUtf16Offset(characters, utf16Index);
            if (candidateIndex >= 0 && candidateIndex + 1 < characters.Count)
            {
                text = text[..utf16Index] + correct + text[(utf16Index + wrong.Length)..];
                (characters[candidateIndex], characters[candidateIndex + 1]) = (characters[candidateIndex + 1], characters[candidateIndex]);
            }
        }
        return text;
    }

    private static int FindCandidateIndexAtUtf16Offset(List<Candidate> characters, int utf16Offset)
    {
        var cursor = 0;
        for (var i = 0; i < characters.Count; i++)
        {
            if (cursor == utf16Offset)
                return i;
            cursor += characters[i].Text.Length;
            if (cursor > utf16Offset)
                return -1;
        }
        return -1;
    }

    internal static bool IsPunctuation(string text)
        => Rune.DecodeFromUtf16(text, out var rune, out _) == System.Buffers.OperationStatus.Done
            && Rune.GetUnicodeCategory(rune) switch
            {
                UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
                    or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
                    or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
                    or UnicodeCategory.OtherPunctuation => true,
                _ => false,
            };

    private sealed class Candidate
    {
        public Candidate(string text, int x1, int y1, int x2, int y2, float conf, (int Start, int End) interval)
        {
            Text = text;
            X1 = x1;
            Y1 = y1;
            X2 = x2;
            Y2 = y2;
            RawConf = conf;
            NmsScore = conf;
            Interval = interval;
        }

        public string Text { get; set; }
        public int X1 { get; }
        public int Y1 { get; }
        public int X2 { get; }
        public int Y2 { get; }
        public float RawConf { get; }
        public float NmsScore { get; set; }
        public (int Start, int End) Interval { get; }
    }
}
