using System.Reflection;
using AVCoders.CommunicationClients;
using AVCoders.Core;
using AVCoders.Core.Tests;

namespace AVCoders.MediaPlayer.Tests;

public class LumensLc300RejectionTest
{
    // The same bytes LumensLc300Test feeds the recorder.
    private static readonly byte[] BareNak = [0x15, 0x0d];
    // Invented: no capture from a unit exists. Shaped on RS182 LCB103 p.7 (NAK replaces the action and echoes the
    // command and parameters), p.8 (RC), p.9 (SP), p.10 (ST, set LO) and p.13 (get LO); check against a device.
    private static readonly byte[] RecordNak = [0x55, 0xF0, 0x04, 0x01, 0x15, 0x52, 0x43, 0x0D];
    private static readonly byte[] RecordAck = [0x55, 0xF0, 0x04, 0x01, 0x06, 0x52, 0x43, 0x0D];
    private static readonly byte[] StopAck = [0x55, 0xF0, 0x04, 0x01, 0x06, 0x53, 0x50, 0x0D];
    private static readonly byte[] LayoutOneNak = [0x55, 0xF0, 0x05, 0x01, 0x15, 0x4C, 0x4F, 0x01, 0x0D];
    private static readonly byte[] RecordStateNak = [0x55, 0xF0, 0x04, 0x01, 0x15, 0x53, 0x54, 0x0D];
    private static readonly byte[] LayoutPollNak = [0x55, 0xF0, 0x04, 0x01, 0x15, 0x4C, 0x4F, 0x0D];
    private static readonly byte[] LayoutOneAck = [0x55, 0xF0, 0x05, 0x01, 0x06, 0x4C, 0x4F, 0x1, 0x0D];
    private readonly Mock<TcpClient> _mockClient = TestFactory.CreateTcpClient();
    private readonly LumensLc300 _recorder;

    public LumensLc300RejectionTest()
    {
        _recorder = new LumensLc300("Main Rec", _mockClient.Object);
        StopPollWorker();
    }

    private void StopPollWorker()
    {
        var worker = (ThreadWorker)typeof(LumensLc300).GetField("_pollWorker", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(_recorder)!;
        Task.Run(worker.Stop).GetAwaiter().GetResult();
    }

    private void Reply(byte[] frame) => _mockClient.Object.ResponseByteHandlers!.Invoke(frame);

    private void RejectRecord()
    {
        _recorder.Record();
        Reply(RecordNak);
    }

    private void SetConnectionState(ConnectionState connectionState) =>
        typeof(CommunicationClient).GetProperty(nameof(CommunicationClient.ConnectionState))!
            .SetValue(_mockClient.Object, connectionState);

    private Task Poll()
    {
        SetConnectionState(ConnectionState.Connected);
        return (Task)typeof(LumensLc300).GetMethod("Poll", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(_recorder, [CancellationToken.None])!;
    }

    [Fact]
    public void RejectedRecord_RaisesOneMajorIssueAndShowsDegraded()
    {
        RejectRecord();
        RejectRecord();

        var issue = Assert.Single(_recorder.GetIssues());
        Assert.Equal(("rejected-command:record", IssueStatus.Ongoing, IssueSeverity.Major, "Main Rec rejected record with 55-F0-04-01-15-52-43-0D"),
            (issue.Key, issue.Status, issue.Severity, issue.Message));
        Assert.Equal(CommunicationState.Degraded, _recorder.CommunicationState);
    }

    [Fact]
    public void AcceptedStop_LeavesTheRecordIssueOpen()
    {
        RejectRecord();

        _recorder.Stop();
        Reply(StopAck);

        Assert.Equal("rejected-command:record", Assert.Single(_recorder.GetOngoingIssues()).Key);
    }

    [Fact]
    public void AcceptedRecord_ResolvesTheIssue()
    {
        RejectRecord();

        _recorder.Record();
        Reply(RecordAck);

        Assert.Empty(_recorder.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _recorder.CommunicationState);
    }

    [Fact]
    public async Task LayoutPollAnswer_LeavesTheRejectedLayoutOpen()
    {
        _recorder.SetLayout(1);
        Reply(LayoutOneNak);

        await Poll();
        Reply(LayoutOneAck);

        Assert.Equal("rejected-command:layout", Assert.Single(_recorder.GetOngoingIssues()).Key);
    }

    [Fact]
    public async Task LayoutPollAnswerAfterAReconnect_LeavesTheRejectedLayoutOpen()
    {
        _recorder.SetLayout(1);
        Reply(LayoutOneNak);
        _recorder.SetLayout(1);

        SetConnectionState(ConnectionState.Disconnected);
        SetConnectionState(ConnectionState.Connected);
        await Poll();
        Reply(LayoutOneAck);

        Assert.Equal("rejected-command:layout", Assert.Single(_recorder.GetOngoingIssues()).Key);
    }

    [Fact]
    public async Task BareNak_TakesTheOldestCommand_SoTheLayoutPollAnswerLeavesTheRejectedLayoutOpen()
    {
        _recorder.SetLayout(1);
        Reply(LayoutOneNak);
        _recorder.SetLayout(1);
        Reply(BareNak);

        await Poll();
        Reply(LayoutOneAck);

        Assert.Equal("rejected-command:layout", Assert.Single(_recorder.GetOngoingIssues()).Key);
        Assert.Contains(_recorder.GetIssues(), issue => issue is { Key: DeviceBase.RejectedCommandIssueKey, Status: IssueStatus.Momentary });
    }

    [Fact]
    public async Task LayoutPollNak_DoesNotTakeAnUnansweredLayoutSet()
    {
        _recorder.SetLayout(1);

        await Poll();
        Reply(LayoutPollNak);

        Assert.Empty(_recorder.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _recorder.CommunicationState);
    }

    [Fact]
    public async Task RejectedRecordStateRead_RaisesNothingAndSetsOkay()
    {
        await Poll();

        Reply(RecordStateNak);

        Assert.Empty(_recorder.GetIssues());
        Assert.Equal(CommunicationState.Okay, _recorder.CommunicationState);
    }
}
