using System;
using WonderBuild.Presentation.Common.Interop;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class WindowsWindowFocusTests
{
    [Fact]
    public void IsWindowValid_ZeroHandle_ReturnsFalse()
    {
        Assert.False(WindowsWindowFocus.IsWindowValid(IntPtr.Zero));
    }

    [Fact]
    public void BringToFrontAndFocus_ZeroHandle_ReturnsFalse()
    {
        Assert.False(WindowsWindowFocus.BringToFrontAndFocus(IntPtr.Zero));
    }

    [Fact]
    public void FocusHostWindow_ZeroHandle_ReturnsFalse()
    {
        Assert.False(WindowsWindowFocus.FocusHostWindow(IntPtr.Zero));
    }
}
