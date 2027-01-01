using System.Globalization;

namespace KotobaSenpai.Core.TargetWindow;

/// <summary>
/// Strongly typed wrapper around a process-local native window handle (HWND) so managed layers
/// cannot accidentally mix raw <see cref="nint"/> values with window handles. Convert explicitly at
/// native P/Invoke boundaries via <c>new WindowHandle(hwnd)</c> and <see cref="Value"/>.
/// </summary>
public readonly record struct WindowHandle(nint Value)
{
    /// <summary>The null/empty window handle.</summary>
    public static WindowHandle Zero => default;

    /// <summary>Whether the handle is non-zero.</summary>
    public bool IsValid => Value != nint.Zero;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
