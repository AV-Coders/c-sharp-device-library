using System.Reflection;
using AVCoders.Core;
using AVCoders.Core.Tests;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AVCoders.Display.Tests;

public class LgCommercialRejectionTest
{
    // The same bytes LgCommercialTest feeds the display.
    private const string PowerRejected = "a 00 NG01x";
    private const string PowerOnAccepted = "a 00 OK01x";
    private const string Hdmi2Accepted = "b 00 OK91x";
    private const string PowerPoll = "ka 00 FF\r";
    private static readonly TimeSpan CommandSpacing = TimeSpan.FromSeconds(1);
    private readonly FakeTimeProvider _time = new();
    private readonly Mock<TcpClient> _mockClient = TestFactory.CreateTcpClient();
    private readonly LGCommercial _display;

    public LgCommercialRejectionTest()
    {
        _display = new TestableLgCommercial(_mockClient.Object, _time);
    }

    private class TestableLgCommercial(TcpClient client, TimeProvider time) : LGCommercial(client, "Test display", null, null, 0, time)
    {
        protected override void RestartPolling() { }
    }

    private void Reply(string reply) => _mockClient.Object.ResponseHandlers!.Invoke(reply);

    private void RejectPowerOn()
    {
        _display.PowerOn();
        Reply(PowerRejected);
    }

    private async Task RunDoPoll()
    {
        typeof(CommunicationClient).GetField("_connectionState", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_mockClient.Object, ConnectionState.Connected);
        var poll = (Task)typeof(LGCommercial).GetMethod("DoPoll", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(_display, [CancellationToken.None])!;
        await Wait.UntilAsync(_time, CommandSpacing, () => poll.IsCompleted, "The poll never finished");
        await poll;
    }

    [Fact]
    public void RejectedPowerOn_RaisesOneMajorIssueAndShowsDegraded()
    {
        RejectPowerOn();
        RejectPowerOn();

        var issue = Assert.Single(_display.GetIssues());
        Assert.Equal(("rejected-command:power", IssueStatus.Ongoing, IssueSeverity.Major, "Test display rejected power with a 00 NG01x"),
            (issue.Key, issue.Status, issue.Severity, issue.Message));
        Assert.Equal(CommunicationState.Degraded, _display.CommunicationState);
    }

    [Fact]
    public void AcceptedInput_LeavesThePowerIssueOpen()
    {
        RejectPowerOn();

        _display.SetInput(Input.Hdmi2);
        Reply(Hdmi2Accepted);

        Assert.Equal("rejected-command:power", Assert.Single(_display.GetOngoingIssues()).Key);
        Assert.Equal(CommunicationState.Degraded, _display.CommunicationState);
    }

    [Fact]
    public async Task AnsweredPowerPoll_LeavesThePowerIssueOpen()
    {
        RejectPowerOn();
        _mockClient.Setup(x => x.Send(PowerPoll)).Callback(() => Reply(PowerOnAccepted));

        await RunDoPoll();

        Assert.Equal("rejected-command:power", Assert.Single(_display.GetOngoingIssues()).Key);
    }

    [Fact]
    public void AcceptedPowerOn_ResolvesTheIssue()
    {
        RejectPowerOn();

        _display.PowerOn();
        Reply(PowerOnAccepted);

        Assert.Empty(_display.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _display.CommunicationState);
    }

    [Fact]
    public async Task RejectionAfterAnAnsweredPoll_GoesToThePowerOnSentAfterThePoll()
    {
        _mockClient.Setup(x => x.Send(PowerPoll)).Callback(() =>
        {
            _display.PowerOn();
            Reply(PowerOnAccepted);
            Reply(PowerRejected);
        });

        await RunDoPoll();

        Assert.Equal("rejected-command:power", Assert.Single(_display.GetOngoingIssues()).Key);
    }

    [Fact]
    public async Task RejectedPowerPoll_RaisesNothingAndSetsOkay()
    {
        _mockClient.Setup(x => x.Send(PowerPoll)).Callback(() => Reply(PowerRejected));

        await RunDoPoll();

        Assert.Empty(_display.GetIssues());
        Assert.Equal(CommunicationState.Okay, _display.CommunicationState);
    }

    [Fact]
    public void RejectionWithNoCommandWaiting_StaysMomentary()
    {
        Reply(PowerRejected);

        Assert.Equal(IssueStatus.Momentary, Assert.Single(_display.GetIssues()).Status);
    }

    [Fact]
    public void RejectionSeverityOverride_KeepsTheDisplayOkay()
    {
        _display.SetRejectionSeverity(DeviceBase.PowerAction, IssueSeverity.Minor);

        RejectPowerOn();

        Assert.Equal(IssueSeverity.Minor, Assert.Single(_display.GetOngoingIssues()).Severity);
        Assert.Equal(CommunicationState.Okay, _display.CommunicationState);
    }
}
