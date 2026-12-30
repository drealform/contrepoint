using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using WonderBuild.Presentation.Common.Notifications;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class TrayMessageWindowTests
{
    private const int NotificationClosed = 0x0404; // NIN_BALLOONTIMEOUT: its close button, or it timed out

    [Fact]
    public void OnlyAClickOnTheNotification_IsReported()
    {
        if (!OperatingSystem.IsWindows()) return;

        int clicks = 0;
        using var window = new TrayMessageWindow(() => clicks++);
        Assert.NotEqual(IntPtr.Zero, window.Handle);

        // SendMessage returns once the window has handled the message.
        SendMessage(window.Handle, TrayMessageWindow.CallbackMessage, IntPtr.Zero, new IntPtr(NotificationClosed));
        Assert.Equal(0, clicks);

        SendMessage(window.Handle, TrayMessageWindow.CallbackMessage, IntPtr.Zero, new IntPtr(TrayMessageWindow.NotificationClicked));
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void AClickThatFails_IsReportedAndTheNextOneStillWorks()
    {
        if (!OperatingSystem.IsWindows()) return;

        var errors = new List<Exception>();
        using var window = new TrayMessageWindow(() => throw new InvalidOperationException("no window"), errors.Add);

        for (int i = 0; i < 2; i++)
        {
            SendMessage(window.Handle, TrayMessageWindow.CallbackMessage, IntPtr.Zero, new IntPtr(TrayMessageWindow.NotificationClicked));
        }

        Assert.Equal(2, errors.Count);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
