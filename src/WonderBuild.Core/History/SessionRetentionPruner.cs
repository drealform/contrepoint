using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace WonderBuild.Core.History;

/// <summary>
/// Deletes whole sessions that fall outside the retention limits: older than <c>retentionDays</c> since their last
/// activity, then the oldest beyond <c>maxSessions</c>. A limit of 0 turns that rule off. The protected session
/// (the current one) is never deleted and counts toward <c>maxSessions</c>.
/// </summary>
public sealed class SessionRetentionPruner
{
    private readonly ISessionRepository _repository;
    private readonly IPlanRepository? _plans;
    private readonly int _maxSessions;
    private readonly int _retentionDays;

    public SessionRetentionPruner(ISessionRepository repository, IPlanRepository? plans, int maxSessions, int retentionDays)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        ArgumentOutOfRangeException.ThrowIfNegative(maxSessions);
        ArgumentOutOfRangeException.ThrowIfNegative(retentionDays);
        _plans = plans;
        _maxSessions = maxSessions;
        _retentionDays = retentionDays;
    }

    public bool IsEnabled => _maxSessions > 0 || _retentionDays > 0;

    /// <summary>Returns the ids of the deleted sessions.</summary>
    public async Task<IReadOnlyList<Guid>> PruneAsync(Guid? protectedSessionId, DateTime nowUtc, CancellationToken ct = default)
    {
        if (!IsEnabled) return Array.Empty<Guid>();

        var sessions = await _repository.ListSessionsAsync(null, ct);
        var byActivity = new List<(SessionRecord Session, DateTime LastActivityUtc)>(sessions.Count);
        foreach (var session in sessions)
        {
            byActivity.Add((session, await GetLastActivityUtcAsync(session, ct)));
        }

        byActivity.Sort((a, b) => b.LastActivityUtc.CompareTo(a.LastActivityUtc));

        var doomed = SelectSessionsToDelete(byActivity, protectedSessionId, nowUtc);
        foreach (var session in doomed)
        {
            ct.ThrowIfCancellationRequested();
            Log.Information("[History] Retention: deleting session {SessionId} ('{Title}', last active {LastActivity:u}).",
                session.Id, session.Title, session.UpdatedAtUtc);
            await _repository.DeleteSessionAsync(session.Id, ct);
        }

        return doomed.Select(s => s.Id).ToList();
    }

    private List<SessionRecord> SelectSessionsToDelete(
        List<(SessionRecord Session, DateTime LastActivityUtc)> newestFirst, Guid? protectedSessionId, DateTime nowUtc)
    {
        var doomed = new List<SessionRecord>();
        var cutoffUtc = _retentionDays > 0 ? nowUtc.AddDays(-_retentionDays) : DateTime.MinValue;
        int kept = newestFirst.Exists(s => s.Session.Id == protectedSessionId) ? 1 : 0;

        foreach (var (session, lastActivityUtc) in newestFirst)
        {
            if (session.Id == protectedSessionId) continue;

            bool expired = _retentionDays > 0 && lastActivityUtc < cutoffUtc;
            bool overLimit = _maxSessions > 0 && kept >= _maxSessions;
            if (expired || overLimit)
            {
                doomed.Add(session);
            }
            else
            {
                kept++;
            }
        }

        return doomed;
    }

    // A plan edited after the session's last task (drafting, re-planning) still counts as activity.
    private async Task<DateTime> GetLastActivityUtcAsync(SessionRecord session, CancellationToken ct)
    {
        if (_plans == null) return session.UpdatedAtUtc;

        var plans = await _plans.ListPlansAsync(session.Id, ct);
        var latest = session.UpdatedAtUtc;
        foreach (var plan in plans)
        {
            if (plan.UpdatedAtUtc > latest) latest = plan.UpdatedAtUtc;
        }

        return latest;
    }
}
