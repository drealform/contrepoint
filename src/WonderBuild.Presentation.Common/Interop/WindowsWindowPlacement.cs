using System.Runtime.InteropServices;
using System.Text.Json;
using Serilog;

namespace WonderBuild.Presentation.Common.Interop;

/// <summary>A saved window placement: the window's outer bounds in screen pixels (the normal bounds when maximized).</summary>
public readonly record struct SavedWindowPlacement(int Left, int Top, int Width, int Height, bool Maximized);

public sealed class WindowsWindowPlacement : IDisposable
{
    private const uint WindowPositionChanged = 0x0047;
    private const uint ExitSizeMove = 0x0232;
    private const uint TimerMessage = 0x0113;
    private const uint NonClientDestroy = 0x0082;
    private const uint MonitorDefaultToNearest = 2;
    private const uint NoZOrderOrActivation = 0x0014;
    private const uint ShowMaximized = 3;
    private const uint SaveDelayMilliseconds = 250;
    private const nuint PlacementId = 0x5742504C;

    private readonly IntPtr _window;
    private readonly string _path;
    private readonly SubclassProcedure _subclass;
    private readonly Action<SavedWindowPlacement>? _onSaved;
    private bool _attached;
    private Placement? _current;
    private Placement? _saved;

    private WindowsWindowPlacement(IntPtr window, string path, Action<SavedWindowPlacement>? onSaved)
    {
        _window = window;
        _path = path;
        _onSaved = onSaved;
        _subclass = HandleWindowMessage;
    }

    /// <param name="onSaved">Called with the placement once it is restored and after each one written to
    /// <paramref name="path"/>, such as for a copy the app's next start reads before it can run any code (Godot's
    /// start-up window settings).</param>
    public static WindowsWindowPlacement Attach(IntPtr window, string path, Action maximize, Action<SavedWindowPlacement>? onSaved = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (window == IntPtr.Zero) throw new ArgumentException("A native window is required.", nameof(window));
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(maximize);

        var placement = new WindowsWindowPlacement(window, path, onSaved);
        placement.Restore(maximize);
        placement._attached = SetWindowSubclass(window, placement._subclass, PlacementId, 0);
        if (!placement._attached)
        {
            Log.Warning("Could not monitor window placement changes for {Path}.", path);
        }

        placement.TrackPlacement();
        placement.CapturePlacement();
        if (placement._current is { } restored) placement.NotifySaved(restored);
        return placement;
    }

    public void Save()
    {
        CapturePlacement();
        WritePlacement();
    }

    public void Dispose()
    {
        if (!_attached) return;
        KillTimer(_window, PlacementId);
        RemoveWindowSubclass(_window, _subclass, PlacementId);
        _attached = false;
        WritePlacement();
    }

    private void Restore(Action maximize)
    {
        try
        {
            _saved = JsonSerializer.Deserialize<Placement>(File.ReadAllText(_path));
            if (_saved is not { } saved || !saved.Bounds.IsValid || !saved.WorkArea.IsValid)
                throw new InvalidDataException("Invalid window placement bounds.");

            Bounds bounds = saved.Bounds;
            IntPtr monitor = MonitorFromRect(in bounds, MonitorDefaultToNearest);
            if (!TryGetMonitor(monitor, out MonitorInfo info))
                throw new InvalidOperationException("Could not find a display for the saved window placement.");

            if (info.WorkArea != saved.WorkArea || !bounds.Intersects(info.WorkArea))
                bounds = bounds.FitInside(info.WorkArea);
            if (saved.Maximized && IsZoomed(_window))
            {
                // Opened maximized already (Godot's start-up window settings): only the normal bounds are set, since
                // moving a maximized window shows it at those bounds while it still counts as maximized.
                var placement = new NativePlacement { Length = (uint)Marshal.SizeOf<NativePlacement>() };
                if (!GetWindowPlacement(_window, ref placement))
                    throw new InvalidOperationException("Could not read the window placement.");
                placement.NormalPosition = bounds.Offset(info.Screen.Left - info.WorkArea.Left, info.Screen.Top - info.WorkArea.Top);
                placement.ShowCommand = ShowMaximized;
                if (!SetWindowPlacement(_window, in placement))
                    throw new InvalidOperationException("Could not restore the window bounds.");
                return;
            }

            if (!SetWindowPos(_window, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, NoZOrderOrActivation))
                throw new InvalidOperationException("Could not restore the window bounds.");

            if (saved.Maximized) maximize();
        }
        catch (FileNotFoundException)
        {
            // First launch for this host and profile.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Log.Warning(ex, "Could not restore window placement from {Path}.", _path);
        }
    }

    private IntPtr HandleWindowMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data)
    {
        if (message == NonClientDestroy) Dispose();
        if (message == TimerMessage && (nuint)wParam == PlacementId)
        {
            KillTimer(window, PlacementId);
            WritePlacement();
            return IntPtr.Zero;
        }

        IntPtr result = DefSubclassProc(window, message, wParam, lParam);
        if (message == WindowPositionChanged) TrackPlacement();
        if (message == ExitSizeMove) Save();
        return result;
    }

    private void TrackPlacement()
    {
        if (!_attached) return;
        Placement? previous = _current;
        CapturePlacement();
        if (previous != _current && _saved != _current && SetTimer(_window, PlacementId, SaveDelayMilliseconds, IntPtr.Zero) == 0)
            WritePlacement();
    }

    private void CapturePlacement()
    {
        if (!IsWindowVisible(_window) || IsIconic(_window)) return;
        bool maximized = IsZoomed(_window);
        if (!TryGetMonitor(MonitorFromWindow(_window, MonitorDefaultToNearest), out MonitorInfo monitor)) return;

        // The normal bounds in WINDOWPLACEMENT describe the unsnapped window. Use the actual bounds while snapped.
        if (!GetWindowRect(_window, out Bounds bounds)) return;
        if (maximized)
        {
            var placement = new NativePlacement { Length = (uint)Marshal.SizeOf<NativePlacement>() };
            if (!GetWindowPlacement(_window, ref placement)) return;
            bounds = placement.NormalPosition.Offset(monitor.WorkArea.Left - monitor.Screen.Left, monitor.WorkArea.Top - monitor.Screen.Top);
        }

        if (bounds.IsValid) _current = new Placement(bounds, monitor.WorkArea, maximized);
    }

    private void WritePlacement()
    {
        if (_current is not { } current || current == _saved) return;

        string temporaryPath = _path + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(current));
            File.Move(temporaryPath, _path, overwrite: true);
            _saved = current;
            NotifySaved(current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not save window placement to {Path}.", _path);
        }
    }

    private void NotifySaved(Placement placement) =>
        _onSaved?.Invoke(new SavedWindowPlacement(
            placement.Bounds.Left, placement.Bounds.Top, placement.Bounds.Width, placement.Bounds.Height, placement.Maximized));

    private static bool TryGetMonitor(IntPtr monitor, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) && info.WorkArea.IsValid;
    }

    private readonly record struct Placement(Bounds Bounds, Bounds WorkArea, bool Maximized);

    [StructLayout(LayoutKind.Sequential)]
    private record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public readonly int Width => Right - Left;
        [System.Text.Json.Serialization.JsonIgnore]
        public readonly int Height => Bottom - Top;
        [System.Text.Json.Serialization.JsonIgnore]
        public readonly bool IsValid => (long)Right - Left is > 0 and <= int.MaxValue && (long)Bottom - Top is > 0 and <= int.MaxValue;

        public readonly Bounds Offset(int x, int y) => new(Left + x, Top + y, Right + x, Bottom + y);

        public readonly bool Intersects(Bounds area) =>
            Left < area.Right && Right > area.Left && Top < area.Bottom && Bottom > area.Top;

        public readonly Bounds FitInside(Bounds area)
        {
            int width = Math.Min(Width, area.Width);
            int height = Math.Min(Height, area.Height);
            int left = Math.Clamp(Left, area.Left, area.Right - width);
            int top = Math.Clamp(Top, area.Top, area.Bottom - height);
            return new Bounds(left, top, left + width, top + height);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Bounds Screen;
        public Bounds WorkArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePlacement
    {
        public uint Length;
        public uint Flags;
        public uint ShowCommand;
        public int MinX, MinY, MaxX, MaxY;
        public Bounds NormalPosition;
    }

    private delegate IntPtr SubclassProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr window, SubclassProcedure procedure, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProcedure procedure, nuint id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern nuint SetTimer(IntPtr window, nuint id, uint milliseconds, IntPtr callback);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(IntPtr window, nuint id);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Bounds bounds);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr window, ref NativePlacement placement);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(IntPtr window, in NativePlacement placement);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(in Bounds bounds, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
