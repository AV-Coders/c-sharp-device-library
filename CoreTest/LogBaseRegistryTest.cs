using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace AVCoders.Core.Tests;

[Collection("LogBaseIssues")]
public class LogBaseRegistryTest : IDisposable
{
    private class TestLogBase(string name) : LogBase(name)
    {
        public void Momentary(string message, string? key = null) => RaiseMomentaryIssue(message, key);

        public void Ongoing(string key, string message) => RaiseOngoingIssue(key, message);

        public void Resolve(string key) => ResolveIssue(key);
    }

    private readonly TestLogBase _logBase = new("RegistryTest");

    public void Dispose() => LogBaseRegistry.Deregister(_logBase);

    [Fact]
    public void Constructor_AutoRegisters_InstanceAppearsInGetAll()
    {
        Assert.Contains(_logBase, LogBaseRegistry.GetAll());
    }

    [Fact]
    public void Deregister_RemovesInstance()
    {
        var instance = new TestLogBase("Transient");

        LogBaseRegistry.Deregister(instance);

        Assert.DoesNotContain(instance, LogBaseRegistry.GetAll());
    }

    [Fact]
    public void GetAll_DoesNotListTheNoneClient()
    {
        Assert.DoesNotContain(CommunicationClient.None, LogBaseRegistry.GetAll());
    }

    [Fact]
    public void GetOngoingIssues_AggregatesOngoingIssues_ExcludingResolvedAndMomentary()
    {
        _logBase.Ongoing("communication", "Comms error");
        _logBase.Ongoing("input", "Wrong input");
        _logBase.Resolve("input");
        _logBase.Momentary("Missed a poll", key: "poll");

        var mine = LogBaseRegistry.GetOngoingIssues().Where(s => s.Source == _logBase).ToList();

        var sourced = Assert.Single(mine);
        Assert.Equal("communication", sourced.Issue.Key);
        Assert.Equal(IssueStatus.Ongoing, sourced.Issue.Status);
    }

    [Fact]
    public void OngoingIssuesChanged_FiresWhenAnInstanceRaisesOngoing_WithAggregateArgs()
    {
        var firings = new ConcurrentQueue<(object? Sender, OngoingIssuesChangedEventArgs Args)>();
        EventHandler<OngoingIssuesChangedEventArgs> handler = (sender, e) => firings.Enqueue((sender, e));
        LogBaseRegistry.OngoingIssuesChanged += handler;
        try
        {
            _logBase.Ongoing("communication", "Comms error");
        }
        finally
        {
            LogBaseRegistry.OngoingIssuesChanged -= handler;
        }

        var firing = Assert.Single(firings, f => ReferenceEquals(f.Sender, _logBase));
        Assert.Contains(firing.Args.OngoingIssues,
            s => s.Source == _logBase && s.Issue.Key == "communication");
    }

    [Fact]
    public void OngoingIssuesChanged_DoesNotFireForMomentaryOnlyChanges()
    {
        var firings = new ConcurrentQueue<object?>();
        EventHandler<OngoingIssuesChangedEventArgs> handler = (sender, _) => firings.Enqueue(sender);
        LogBaseRegistry.OngoingIssuesChanged += handler;
        try
        {
            _logBase.Momentary("Missed a poll", key: "poll");
            _logBase.Momentary("Missed a poll", key: "poll");
        }
        finally
        {
            LogBaseRegistry.OngoingIssuesChanged -= handler;
        }

        Assert.DoesNotContain(firings, sender => ReferenceEquals(sender, _logBase));
    }

    [Fact]
    public void OngoingIssuesChanged_FiresOnResolve()
    {
        _logBase.Ongoing("communication", "Comms error");

        var firings = new ConcurrentQueue<object?>();
        EventHandler<OngoingIssuesChangedEventArgs> handler = (sender, _) => firings.Enqueue(sender);
        LogBaseRegistry.OngoingIssuesChanged += handler;
        try
        {
            _logBase.Resolve("communication");
        }
        finally
        {
            LogBaseRegistry.OngoingIssuesChanged -= handler;
        }

        Assert.Contains(firings, sender => ReferenceEquals(sender, _logBase));
        Assert.DoesNotContain(LogBaseRegistry.GetOngoingIssues(), s => s.Source == _logBase);
    }

    [Fact]
    public void Deregister_StopsEventForwarding()
    {
        var instance = new TestLogBase("Transient");
        LogBaseRegistry.Deregister(instance);

        var firings = new ConcurrentQueue<object?>();
        EventHandler<OngoingIssuesChangedEventArgs> handler = (sender, _) => firings.Enqueue(sender);
        LogBaseRegistry.OngoingIssuesChanged += handler;
        try
        {
            instance.Ongoing("communication", "Comms error");
        }
        finally
        {
            LogBaseRegistry.OngoingIssuesChanged -= handler;
        }

        Assert.DoesNotContain(firings, sender => ReferenceEquals(sender, instance));
    }

    [Fact]
    public void SetIssueLimits_FansOutToInstances()
    {
        _logBase.Momentary("first", key: "first");
        _logBase.Momentary("second", key: "second");

        LogBaseRegistry.SetIssueLimits(1);
        try
        {
            Assert.Single(_logBase.GetIssues());
        }
        finally
        {
            LogBaseRegistry.SetIssueLimits(50);
        }
    }

    [Fact]
    public void RegisteredAndDeregistered_FireForInstanceLifecycle()
    {
        var registered = new ConcurrentQueue<LogBase>();
        var deregistered = new ConcurrentQueue<LogBase>();
        EventHandler<LogBase> onReg = (_, inst) => registered.Enqueue(inst);
        EventHandler<LogBase> onDereg = (_, inst) => deregistered.Enqueue(inst);
        LogBaseRegistry.Registered += onReg;
        LogBaseRegistry.Deregistered += onDereg;
        TestLogBase instance;
        try
        {
            instance = new TestLogBase("LifecycleTest");
            LogBaseRegistry.Deregister(instance);
            LogBaseRegistry.Deregister(instance);
        }
        finally
        {
            LogBaseRegistry.Registered -= onReg;
            LogBaseRegistry.Deregistered -= onDereg;
        }

        Assert.Contains(registered, x => ReferenceEquals(x, instance));
        Assert.Single(deregistered, x => ReferenceEquals(x, instance));
    }
}

[Collection(LoggerFactoryCollection.Name)]
public class LogBaseRegistryLogTest
{
    private class TestLogBase(string name) : LogBase(name)
    {
        public void Ongoing(string key, string message) => RaiseOngoingIssue(key, message);
    }

    [Fact]
    public void Registered_ASubscriberThatThrows_IsLoggedAndTheConstructorAndOtherSubscribersCarryOn()
    {
        var logs = new ScopeCapturingLoggerFactory();
        var original = LogBase.LoggerFactory;
        var registered = new ConcurrentQueue<LogBase>();
        EventHandler<LogBase> onRegThrows = (_, _) => throw new InvalidOperationException("Subscriber failed");
        EventHandler<LogBase> onReg = (_, inst) => registered.Enqueue(inst);
        LogBase.LoggerFactory = logs;
        LogBaseRegistry.Registered += onRegThrows;
        LogBaseRegistry.Registered += onReg;
        TestLogBase instance;
        try
        {
            instance = new TestLogBase("ThrowingSubscriberTest");
        }
        finally
        {
            LogBaseRegistry.Registered -= onRegThrows;
            LogBaseRegistry.Registered -= onReg;
            LogBase.LoggerFactory = original;
        }
        LogBaseRegistry.Deregister(instance);

        Assert.Contains(registered, x => ReferenceEquals(x, instance));
        Assert.Contains(logs.Logs, log => log.Level == LogLevel.Error
            && log.Message == "A LogBaseRegistry.Registered handler threw an exception for ThrowingSubscriberTest");
    }

    [Fact]
    public void OngoingIssuesChanged_ASubscriberThatThrows_IsLoggedAndTheOthersStillRun()
    {
        var instance = new TestLogBase("ThrowingIssuesSubscriberTest");
        var logs = new ScopeCapturingLoggerFactory();
        var original = LogBase.LoggerFactory;
        var firings = new ConcurrentQueue<object?>();
        EventHandler<OngoingIssuesChangedEventArgs> throws = (_, _) => throw new InvalidOperationException("Subscriber failed");
        EventHandler<OngoingIssuesChangedEventArgs> handler = (sender, _) => firings.Enqueue(sender);
        LogBase.LoggerFactory = logs;
        LogBaseRegistry.OngoingIssuesChanged += throws;
        LogBaseRegistry.OngoingIssuesChanged += handler;
        try
        {
            instance.Ongoing("communication", "Comms error");
        }
        finally
        {
            LogBaseRegistry.OngoingIssuesChanged -= throws;
            LogBaseRegistry.OngoingIssuesChanged -= handler;
            LogBase.LoggerFactory = original;
        }
        LogBaseRegistry.Deregister(instance);

        Assert.Contains(firings, sender => ReferenceEquals(sender, instance));
        Assert.Contains(logs.Logs, log => log.Level == LogLevel.Error
            && log.Message == "A LogBaseRegistry.OngoingIssuesChanged handler threw an exception for ThrowingIssuesSubscriberTest");
    }
}
