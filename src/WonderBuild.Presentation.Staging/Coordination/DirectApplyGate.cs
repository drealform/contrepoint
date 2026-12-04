using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// The optional limit on direct Apply (setting "Limit Direct Apply"). When it is on, changes of a Complex task are never
/// applied directly, and changes of a Moderate task are not applied directly once <see cref="ModerateTaskLimit"/> Moderate
/// tasks were applied within <see cref="Window"/>. Arm &amp; Locate, where each change is reviewed in the editor, stays
/// available. A task counts as applied when its first change is applied, by either route.
/// </summary>
public sealed class DirectApplyGate
{
    public const int ModerateTaskLimit = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    /// <summary>The gate the running app uses; applied Moderate tasks are counted across the whole session.</summary>
    public static DirectApplyGate Shared { get; } = new(() => DateTime.UtcNow);

    private const string Complex = "Complex";
    private const string Moderate = "Moderate";

    private readonly Func<DateTime> _utcNow;
    private readonly List<(object Task, DateTime AppliedUtc)> _moderateApplied = new();
    private readonly object _lock = new();

    public DirectApplyGate(Func<DateTime> utcNow) => _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));

    /// <summary>Counts <paramref name="task"/> (once) when it is a Moderate task.</summary>
    public void RecordApplied(object task, string? challengeLevel)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (!Is(challengeLevel, Moderate)) return;

        lock (_lock)
        {
            Prune();
            if (_moderateApplied.Any(e => ReferenceEquals(e.Task, task))) return;
            _moderateApplied.Add((task, _utcNow()));
        }
    }

    /// <summary>Why direct Apply is off for a task of <paramref name="challengeLevel"/>, or null when it is allowed.</summary>
    public string? BlockReason(string? challengeLevel, bool limitEnabled)
    {
        if (!limitEnabled) return null;

        if (Is(challengeLevel, Complex))
        {
            return "Direct Apply is off for Complex tasks. Use Arm & Locate to review each change in the editor.";
        }

        if (!Is(challengeLevel, Moderate)) return null;

        lock (_lock)
        {
            Prune();
            if (_moderateApplied.Count < ModerateTaskLimit) return null;

            DateTime reopensUtc = ReopensUnlocked();
            return $"Direct Apply is paused: {_moderateApplied.Count} Moderate tasks were applied in the last {Window.TotalMinutes:0} minutes. " +
                   $"It is back at {reopensUtc.ToLocalTime():HH:mm}; until then use Arm & Locate to review each change in the editor.";
        }
    }

    /// <summary>When a paused Moderate limit lifts, or null when nothing is paused.</summary>
    public DateTime? ReopensUtc
    {
        get
        {
            lock (_lock)
            {
                Prune();
                return _moderateApplied.Count >= ModerateTaskLimit ? ReopensUnlocked() : null;
            }
        }
    }

    /// <summary>The limit lifts once fewer than <see cref="ModerateTaskLimit"/> applies remain in the window.</summary>
    private DateTime ReopensUnlocked()
    {
        var times = _moderateApplied.Select(e => e.AppliedUtc).OrderBy(t => t).ToList();
        return times[times.Count - ModerateTaskLimit] + Window;
    }

    private void Prune()
    {
        DateTime cutoff = _utcNow() - Window;
        _moderateApplied.RemoveAll(e => e.AppliedUtc <= cutoff);
    }

    private static bool Is(string? level, string expected) =>
        string.Equals(level?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
}
