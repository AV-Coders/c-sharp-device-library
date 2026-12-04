using System.Text.RegularExpressions;
using AVCoders.Core;

namespace AVCoders.Matrix;

public abstract partial class ExtronSisMatrix : VideoMatrix
{
    public const string RouteAction = "route";
    public const string SetSettingAction = "set";
    private const int MaxMissedReplies = 3;
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);
    private protected readonly TimeProvider TimeProvider;
    private readonly SentCommandTracker<ExtronSisCommand> _sent;
    private readonly object _sendLock = new();
    private readonly object _readsLock = new();
    private readonly HashSet<ExtronSisQuery> _unread = [];
    private readonly HashSet<ExtronSisQuery> _notSupported = [];
    private readonly Dictionary<ExtronSisQuery, int> _missedReplies = new();
    private readonly object _spacedSendsLock = new();
    private Task _spacedSends = Task.CompletedTask;

    private protected ExtronSisMatrix(int numberOfOutputs, CommunicationClient communicationClient, string name, TimeProvider? timeProvider)
        : base(numberOfOutputs, communicationClient, name)
    {
        TimeProvider = timeProvider ?? TimeProvider.System;
        _sent = new SentCommandTracker<ExtronSisCommand>(ReplyTimeout, TimeProvider);
    }

    [GeneratedRegex(@"^E\d\d$")]
    private static partial Regex ErrorRegex();

    private protected static bool IsError(string line) => ErrorRegex().IsMatch(line);

    private protected void Send(ExtronSisCommand command)
    {
        try
        {
            lock (_sendLock)
            {
                if (_sent.Add(command) is { } dropped)
                    LogWarning("Dropped {Command}: more than {Max} commands awaiting a reply",
                        dropped.Command.Name, SentCommandTracker<ExtronSisCommand>.MaxCommands);
                CommunicationClient.Send(command.Text);
            }
        }
        catch (Exception e)
        {
            LogException(e);
            ReportCommunicationError($"A send failed: {e.Message}");
        }
    }

    private protected void SendSpaced(Func<Task> sends, string failure)
    {
        lock (_spacedSendsLock)
            _spacedSends = _spacedSends.ContinueWith(async _ =>
            {
                try
                {
                    await sends();
                }
                catch (Exception e)
                {
                    LogException(e, failure);
                }
            }, TaskScheduler.Default).Unwrap();
    }

    private protected IDisposable TakeReply(string line)
    {
        var tie = ExtronSisTie.Parse(line);
        var sent = _sent.TakeReply(command => command.IsAnsweredBy(line, tie));
        if (sent?.Command.Control is { } control)
        {
            using (Trigger.Resume(sent.TriggerId))
            using (PushProperties())
                ReportCommandAccepted(control);
        }
        else if (!IsError(line))
            CommunicationState = CommunicationState.Okay;
        return Trigger.Resume(sent?.TriggerId);
    }

    private protected void Read(ExtronSisQuery[] queries)
    {
        lock (_readsLock)
            _unread.UnionWith(queries);
        foreach (var query in queries)
            Send(new ExtronSisCommand(query));
    }

    private protected void ReadAgainIfUnanswered(ExtronSisQuery[] queries)
    {
        List<ExtronSisQuery> unread;
        lock (_readsLock)
            unread = queries.Where(_unread.Contains).ToList();
        foreach (var query in unread.Where(query => !_sent.IsAwaitingReply(command => command.Query == query)))
            Send(new ExtronSisCommand(query));
    }

    private protected void ReadUnlessNotSupported(ExtronSisQuery query)
    {
        bool notSupported;
        lock (_readsLock)
            notSupported = _notSupported.Contains(query);
        if (!notSupported)
            Send(new ExtronSisCommand(query));
    }

    private protected void ShowRead(ExtronSisQuery query, string reply)
    {
        MarkRead(query);
        var value = reply.Length > query.ReplyTag.Length ? reply[query.ReplyTag.Length..].Trim() : string.Empty;
        SetDetail(query.Label, value.Length > 0 ? value : reply);
    }

    private protected void MarkRead(ExtronSisQuery query)
    {
        lock (_readsLock)
        {
            _unread.Remove(query);
            _notSupported.Remove(query);
            _missedReplies.Remove(query);
        }
        ResolveIssue(query.IssueKey);
    }

    private protected void HandleError(string error)
    {
        if (_sent.TakeError() is not { } rejected)
        {
            CommunicationState = CommunicationState.Okay;
            LogWarning("The switcher sent {Error} with no command awaiting a reply", error);
            return;
        }
        if (rejected.Command.Control is { } control)
        {
            using (Trigger.Resume(rejected.TriggerId))
            using (PushProperties())
                ReportCommandRejected(rejected.TriggerId, control, error);
            return;
        }
        using (Trigger.Resume(rejected.TriggerId))
        using (PushProperties())
        {
            if (rejected.Command.Query is not { } query)
            {
                HandleReadRejection(rejected, error);
                return;
            }
            CommunicationState = CommunicationState.Okay;
            Audit.RecordOutcome(rejected.TriggerId, AuditOutcomeKind.Rejected, Name, $"{rejected.Command.Name} answered {error}");
            if (ExtronSis.MeansNotSupported(error))
                ShowNotSupported(query, error);
            else
                CountMissedReply(query, error);
        }
    }

    private protected virtual void HandleReadRejection(SentCommand<ExtronSisCommand> rejected, string error) =>
        ReportReadRejected(rejected.TriggerId, rejected.Command.Name, error);

    private void ShowNotSupported(ExtronSisQuery query, string error)
    {
        lock (_readsLock)
        {
            _unread.Remove(query);
            _notSupported.Add(query);
            _missedReplies.Remove(query);
        }
        LogInformation("The switcher does not support {Query} ({Label}): {Error}", query.Name, query.Label, error);
        SetDetail(query.Label, $"Not supported: {error}", DetailTone.Normal);
        ResolveIssue(query.IssueKey);
    }

    private protected void ReportMissedReplies()
    {
        foreach (var missed in _sent.TakeMissed())
            using (Trigger.Resume(missed.TriggerId))
            using (PushProperties())
            {
                Audit.RecordOutcome(missed.TriggerId, AuditOutcomeKind.NoReply, Name, $"No reply to {missed.Command.Name} within {ReplyTimeout.TotalSeconds} s");
                if (missed.Command.Query is { } query)
                    CountMissedReply(query, $"no {query.ReplyTag.Trim()} reply within {ReplyTimeout.TotalSeconds} s");
                else
                    LogDebug("The switcher didn't answer {Command} within {Timeout} s", missed.Command.Name, ReplyTimeout.TotalSeconds);
            }
    }

    private void CountMissedReply(ExtronSisQuery query, string result)
    {
        int missed;
        lock (_readsLock)
        {
            missed = _missedReplies.GetValueOrDefault(query) + 1;
            _missedReplies[query] = missed;
        }
        if (missed < MaxMissedReplies)
        {
            LogInformation("The switcher gave {Result} to {Query} ({Label}), asking again at the next poll ({Missed} of {MaxMissedReplies})",
                result, query.Name, query.Label, missed, MaxMissedReplies);
            return;
        }
        RaiseOngoingIssue(query.IssueKey,
            $"The switcher did not answer {query.Name} ({query.Label}) {MaxMissedReplies} times in a row, the last was {result}",
            IssueSeverity.Minor);
    }

    private protected void ForgetCommands()
    {
        lock (_sendLock)
            _sent.Clear();
        lock (_readsLock)
        {
            _unread.Clear();
            _notSupported.Clear();
            _missedReplies.Clear();
        }
    }
}
