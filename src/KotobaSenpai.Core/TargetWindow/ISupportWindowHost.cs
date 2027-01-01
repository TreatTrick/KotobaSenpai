namespace KotobaSenpai.Core.TargetWindow;

/// <summary>Host-level native window positioning and pointer queries for support UI surfaces.</summary>
public interface ISupportWindowHost
{
    (int X, int Y) GetCursorScreenPosition();
    bool IsForegroundFullScreen();
    void PositionNearOwner(WindowHandle windowHandle, WindowHandle ownerHandle, double logicalWidth, double logicalHeight, bool centerOnOwner);
}
