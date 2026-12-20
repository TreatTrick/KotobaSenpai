namespace KotobaSenpai.Core.Japanese;

/// <summary>One surface slice inside a multi-token span with its intra-span connected pitch contour, or unknown pitch when <see cref="Pitch"/> is null.</summary>
public sealed record AccentualPhraseSegment(
    string Surface,
    int SurfaceOffset,
    string Reading,
    AccentualPhrasePitch? Pitch);
