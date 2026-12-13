namespace KotobaSenpai.Core.Diagnostics;

public sealed record DiagnosticBundleFile(string SourcePath, string EntryName);

/// <summary>Collects allowed log and diagnostic files and writes a local ZIP bundle.</summary>
public interface IDiagnosticBundleExporter
{
    IReadOnlyList<DiagnosticBundleFile> Collect();
    void Create(IReadOnlyList<DiagnosticBundleFile> files, string destinationPath);
}
