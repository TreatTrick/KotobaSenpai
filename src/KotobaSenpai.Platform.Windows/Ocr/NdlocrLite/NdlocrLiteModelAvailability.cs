namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Singleton availability notifier for optional NDLOCR-Lite v2 vertical OCR weights.
/// Avoids capturing scoped recognizers inside singleton installers or view models.
/// </summary>
public sealed class NdlocrLiteModelAvailability
{
    private readonly string? _modelDirectory;
    private readonly object _gate = new();
    private NdlocrLiteModelStatus _status;

    public NdlocrLiteModelAvailability(string? modelDirectory = null)
    {
        _modelDirectory = modelDirectory;
        _status = NdlocrLiteModelAssets.CheckAvailability(_modelDirectory);
    }

    public event EventHandler? AvailabilityChanged;

    public bool IsAvailable => GetStatus().IsAvailable;

    public NdlocrLiteModelStatus GetStatus()
    {
        lock (_gate)
            return _status;
    }

    public NdlocrLiteModelStatus RefreshAvailability()
    {
        var updated = NdlocrLiteModelAssets.CheckAvailability(_modelDirectory);
        var changed = false;
        lock (_gate)
        {
            if (_status.IsAvailable != updated.IsAvailable
                || !string.Equals(_status.ModelDirectory, updated.ModelDirectory, StringComparison.Ordinal)
                || !_status.MissingFiles.SequenceEqual(updated.MissingFiles, StringComparer.Ordinal))
            {
                _status = updated;
                changed = true;
            }
        }

        if (changed)
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);

        return updated;
    }
}
