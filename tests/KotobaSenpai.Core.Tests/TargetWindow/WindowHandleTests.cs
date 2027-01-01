using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Core.Tests.TargetWindow;

public sealed class WindowHandleTests
{
    [Fact]
    public void Zero_is_invalid_and_formats_as_zero()
    {
        Assert.Equal(WindowHandle.Zero, default);
        Assert.Equal(nint.Zero, WindowHandle.Zero.Value);
        Assert.False(WindowHandle.Zero.IsValid);
        Assert.Equal("0", WindowHandle.Zero.ToString());
    }

    [Fact]
    public void Non_zero_handle_is_valid_and_preserves_invariant_numeric_string()
    {
        var handle = new WindowHandle(new nint(12345));

        Assert.True(handle.IsValid);
        Assert.Equal(new nint(12345), handle.Value);
        Assert.Equal("12345", handle.ToString());
        Assert.Equal(new WindowHandle(new nint(12345)), handle);
        Assert.NotEqual(new WindowHandle(new nint(54321)), handle);
    }

    [Fact]
    public void Window_handle_has_no_implicit_conversions_from_or_to_nint()
    {
        var operators = typeof(WindowHandle)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(method => method.Name is "op_Implicit" or "op_Explicit")
            .ToArray();

        Assert.Empty(operators);
    }
}
