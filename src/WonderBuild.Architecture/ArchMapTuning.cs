using System;
using System.Threading;

namespace WonderBuild.Architecture;

/// <summary>
/// The mapping knobs the Architecture tab sets from user settings (one value for the whole app, like the settings):
/// <see cref="MapTokenBudget"/> (<c>UserSettings.ArchitectureMapTokenBudget</c>) and
/// <see cref="RoomTokenBudget"/> (<c>UserSettings.ArchitectureRoomTokenBudget</c>).
/// </summary>
public static class ArchMapTuning
{
    public const int DefaultMapTokenBudget = 20_000, MinMapTokenBudget = 5_000, MaxMapTokenBudget = 50_000;
    public const int DefaultRoomTokenBudget = 8_000, MinRoomTokenBudget = 2_000, MaxRoomTokenBudget = 15_000;

    private static int _mapTokenBudget = DefaultMapTokenBudget;
    private static int _roomTokenBudget = DefaultRoomTokenBudget;

    /// <summary>
    /// The outline budget of one Map flow, Map the rest / Map called files or Update call, in tokens. A larger outline
    /// is cut deterministically and the prompt says so.
    /// </summary>
    public static int MapTokenBudget
    {
        get => Volatile.Read(ref _mapTokenBudget);
        set => Volatile.Write(ref _mapTokenBudget, Math.Clamp(value, MinMapTokenBudget, MaxMapTokenBudget));
    }

    /// <summary>The outline budget of one room call (Expand into a room, Remap this room), in tokens.</summary>
    public static int RoomTokenBudget
    {
        get => Volatile.Read(ref _roomTokenBudget);
        set => Volatile.Write(ref _roomTokenBudget, Math.Clamp(value, MinRoomTokenBudget, MaxRoomTokenBudget));
    }
}
