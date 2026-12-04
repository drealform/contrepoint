using System;
using System.Threading;

namespace WonderBuild.Architecture;

/// <summary>
/// The mapping knobs the Architecture tab sets from user settings (one value for the whole app, like the settings):
/// <see cref="MapTokenBudget"/> (<c>UserSettings.ArchitectureMapTokenBudget</c>),
/// <see cref="RoomTokenBudget"/> (<c>UserSettings.ArchitectureRoomTokenBudget</c>) and
/// <see cref="ReferenceRankedOutline"/> (<c>UserSettings.ArchitectureReferenceRankedOutline</c>).
/// </summary>
public static class ArchMapTuning
{
    public const int DefaultMapTokenBudget = 15_000, MinMapTokenBudget = 5_000, MaxMapTokenBudget = 40_000;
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
    private static int _referenceRanked;

    /// <summary>The outline budget of one room call (Expand into a room, Remap this room), in tokens.</summary>
    public static int RoomTokenBudget
    {
        get => Volatile.Read(ref _roomTokenBudget);
        set => Volatile.Write(ref _roomTokenBudget, Math.Clamp(value, MinRoomTokenBudget, MaxRoomTokenBudget));
    }

    /// <summary>
    /// True: a trimmed outline ranks files by their references too (files used by many that use little drop toward
    /// path only; files that use much and are used by few rise). Off by default until compared on real projects.
    /// </summary>
    public static bool ReferenceRankedOutline
    {
        get => Volatile.Read(ref _referenceRanked) != 0;
        set => Volatile.Write(ref _referenceRanked, value ? 1 : 0);
    }
}
