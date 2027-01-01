namespace KotobaSenpai.App.Navigation;

/// <summary>
/// Sections exposed in the grouped middle navigation rail of <c>SettingsPage</c>.
/// </summary>
public enum SettingsNavSection
{
    Assets = 0,
    Llm = 1,
    Ocr = 2,
    Speech = 3,
    Shortcuts = 4,
    Appearance = 5,
    OverlayAppearance = 6,
    Anki = 7,
    Logging = 8,
}

/// <summary>
/// Vertical position of a settings section heading relative to the scroll content root.
/// </summary>
public readonly record struct SettingsSectionOffset(SettingsNavSection Section, double Top);

/// <summary>
/// Pure scrollspy resolver that determines the active settings navigation section from viewport geometry.
/// </summary>
public static class SettingsScrollSpy
{
    public const double TopSnapOffset = 1.0;
    public const double BottomSnapOffset = 4.0;
    public const double MaxActivationLead = 80.0;
    public const double ActivationViewportFraction = 0.2;

    public static SettingsNavSection ResolveActiveSection(
        IReadOnlyList<SettingsSectionOffset> sections,
        double verticalOffset,
        double viewportHeight,
        double scrollableHeight)
    {
        ArgumentNullException.ThrowIfNull(sections);
        if (sections.Count == 0)
            return SettingsNavSection.Assets;

        if (verticalOffset <= TopSnapOffset)
            return sections[0].Section;

        if (scrollableHeight > 0 && verticalOffset >= scrollableHeight - BottomSnapOffset)
            return sections[^1].Section;

        var safeViewport = Math.Max(0, viewportHeight);
        var threshold = verticalOffset + Math.Min(MaxActivationLead, safeViewport * ActivationViewportFraction);
        var active = sections[0].Section;
        foreach (var section in sections)
        {
            if (section.Top <= threshold)
                active = section.Section;
        }

        return active;
    }
}
