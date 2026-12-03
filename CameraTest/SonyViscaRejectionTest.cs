using AVCoders.Core;
using AVCoders.Core.Tests;
using Microsoft.Extensions.Time.Testing;

namespace AVCoders.Camera.Tests;

public class SonyViscaRejectionTest
{
    private static readonly byte[] Ack = [0x90, 0x41, 0xFF];
    private static readonly byte[] AckAndCompletion = [0x90, 0x41, 0xFF, 0x90, 0x51, 0xFF];
    private static readonly byte[] NotExecutable = [0x90, 0x61, 0x41, 0xFF];
    private static readonly Dictionary<int, string> CountyPresets = new() { { 1, "Narrow" }, { 2, "Wide" } };
    private const int InquiriesPerPoll = 3;
    private readonly Mock<CommunicationClient> _mockClient = TestFactory.CreateCommunicationClient();
    private readonly SonyVisca _camera;

    public SonyViscaRejectionTest()
    {
        _camera = new SonyVisca(_mockClient.Object, false, "Test Cam", CountyPresets);
    }

    private void Reply(byte[] reply) => _mockClient.Object.ResponseByteHandlers!.Invoke(reply);

    private void RejectTheNarrowRecall()
    {
        _camera.RecallPreset(1);
        Reply(NotExecutable);
    }

    [Fact]
    public void RejectedRecallOfNarrow_RaisesOneMajorIssueAndShowsDegraded()
    {
        RejectTheNarrowRecall();
        RejectTheNarrowRecall();

        var issue = Assert.Single(_camera.GetIssues());
        Assert.Equal(("rejected-command:recall preset Narrow", IssueStatus.Ongoing, IssueSeverity.Major,
                "Test Cam rejected recall preset Narrow with Command not executable (90-61-41-FF)"),
            (issue.Key, issue.Status, issue.Severity, issue.Message));
        Assert.Equal(CommunicationState.Degraded, _camera.CommunicationState);
    }

    [Fact]
    public void SuccessfulRecallOfWide_LeavesTheNarrowIssueOpen()
    {
        RejectTheNarrowRecall();

        _camera.RecallPreset(2);
        Reply(AckAndCompletion);

        Assert.Equal(2, _camera.LastRecalledPreset);
        Assert.Equal("rejected-command:recall preset Narrow", Assert.Single(_camera.GetOngoingIssues()).Key);
        Assert.Equal(CommunicationState.Degraded, _camera.CommunicationState);
    }

    [Fact]
    public void RecallOfNarrow_ResolvesTheIssueOnTheCompletionNotTheAck()
    {
        RejectTheNarrowRecall();

        _camera.RecallPreset(1);
        Reply(Ack);
        Assert.Single(_camera.GetOngoingIssues());

        Reply([0x90, 0x51, 0xFF]);

        Assert.Empty(_camera.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _camera.CommunicationState);
    }

    [Fact]
    public void ErrorAfterTheAck_ForARecall_ClearsThePreset()
    {
        var recalled = new List<int>();
        var cleared = 0;
        _camera.OnPresetRecalled += recalled.Add;
        _camera.OnPresetCleared += () => cleared++;
        _camera.RecallPreset(1);
        Reply(Ack);
        Assert.Equal(1, _camera.LastRecalledPreset);

        Reply(NotExecutable);

        Assert.Equal(CameraBase.NoActivePreset, _camera.LastRecalledPreset);
        Assert.Equal(1, cleared);
        Assert.Equal([1], recalled);
        Assert.Equal("rejected-command:recall preset Narrow", Assert.Single(_camera.GetOngoingIssues()).Key);
    }

    [Fact]
    public void RejectedRecallWithoutAnAck_LeavesTheLastRecalledPreset()
    {
        _camera.RecallPreset(2);
        Reply(AckAndCompletion);

        RejectTheNarrowRecall();

        Assert.Equal(2, _camera.LastRecalledPreset);
    }

    [Fact]
    public void RecallOfTheActivePreset_RejectedWithoutAnAck_LeavesThePreset()
    {
        var cleared = 0;
        _camera.OnPresetCleared += () => cleared++;
        _camera.RecallPreset(1);
        Reply(AckAndCompletion);

        RejectTheNarrowRecall();

        Assert.Equal(1, _camera.LastRecalledPreset);
        Assert.Equal(0, cleared);
    }

    [Fact]
    public async Task RejectedRecallFromNotResponding_AnnouncesOnlyDegraded()
    {
        var client = new ConnectedClient();
        var time = new FakeTimeProvider();
        var camera = new SonyVisca(client, false, "Test Cam", CountyPresets, 1, 30, time);
        for (var poll = 0; poll <= DeviceBase.MaxSilentPolls; poll++)
        {
            await SonyViscaPolling.InvokePoll(camera);
            SonyViscaPolling.ExpireInquiries(time, InquiriesPerPoll);
        }
        Assert.Equal(CommunicationState.NotResponding, camera.CommunicationState);
        var announced = new List<CommunicationState>();
        camera.CommunicationStateHandlers += announced.Add;

        camera.RecallPreset(1);
        client.ResponseByteHandlers!.Invoke(NotExecutable);

        Assert.Equal([CommunicationState.Degraded], announced);
        Assert.Equal("rejected-command:recall preset Narrow", Assert.Single(camera.GetOngoingIssues()).Key);
    }

    [Fact]
    public void RejectedZoom_IsResolvedByAnyCompletedZoom()
    {
        _camera.ZoomIn();
        Reply(NotExecutable);
        Assert.Equal("rejected-command:zoom", Assert.Single(_camera.GetOngoingIssues()).Key);

        _camera.ZoomStop();
        Reply(AckAndCompletion);

        Assert.Empty(_camera.GetOngoingIssues());
    }

    [Fact]
    public void SetRejectionSeverityToMinor_ForRecallPreset_RaisesAMinorIssueAndLeavesOkay()
    {
        _camera.SetRejectionSeverity(SonyVisca.RecallPresetAction, IssueSeverity.Minor);

        RejectTheNarrowRecall();

        Assert.Equal(IssueSeverity.Minor, Assert.Single(_camera.GetOngoingIssues()).Severity);
        Assert.Equal(CommunicationState.Okay, _camera.CommunicationState);
    }

    [Fact]
    public async Task RejectedPowerInquiry_RaisesNothingAndSetsOkay()
    {
        var client = new ConnectedClient();
        var camera = new SonyVisca(client, false, "Test Cam", CountyPresets);
        await SonyViscaPolling.InvokePoll(camera);

        client.ResponseByteHandlers!.Invoke([0x90, 0x60, 0x41, 0xFF]);

        Assert.Empty(camera.GetIssues());
        Assert.Equal(CommunicationState.Okay, camera.CommunicationState);
        Assert.Contains(camera.Events,
            e => e.Type == EventType.Error && e.Info == "Unable to query the power state: Command not executable");
    }
}

public class SonyViscaIpRejectionTest
{
    private readonly Mock<CommunicationClient> _mockClient = TestFactory.CreateCommunicationClient();
    private readonly SonyVisca _camera;

    public SonyViscaIpRejectionTest()
    {
        _camera = new SonyVisca(_mockClient.Object, true, "Test Camera", new Dictionary<int, string> { { 1, "Narrow" }, { 2, "Wide" } });
    }

    private void Reply(byte[] reply) => _mockClient.Object.ResponseByteHandlers!.Invoke(reply);

    [Fact]
    public void RejectedRecall_RaisesTheIssueForThatPreset_UntilItsSequenceNumberCompletes()
    {
        _camera.RecallPreset(1);
        Reply([0x01, 0x11, 0x00, 0x04, 0xFF, 0xFF, 0xFF, 0x00, 0x90, 0x62, 0x41, 0xFF]);
        var issue = Assert.Single(_camera.GetOngoingIssues());
        Assert.Equal(("rejected-command:recall preset Narrow", IssueSeverity.Major), (issue.Key, issue.Severity));

        _camera.RecallPreset(1);
        Reply([0x01, 0x11, 0x00, 0x03, 0xFF, 0xFF, 0xFF, 0x01, 0x90, 0x51, 0xFF]);

        Assert.Empty(_camera.GetOngoingIssues());
        Assert.Equal(1, _camera.LastRecalledPreset);
        Assert.Equal(CommunicationState.Okay, _camera.CommunicationState);
    }

    [Fact]
    public void ErrorAfterTheAck_ForARecall_SetsNoActivePreset()
    {
        _camera.RecallPreset(1);
        Reply([0x01, 0x11, 0x00, 0x03, 0xFF, 0xFF, 0xFF, 0x00, 0x90, 0x41, 0xFF]);
        Assert.Equal(1, _camera.LastRecalledPreset);

        Reply([0x01, 0x11, 0x00, 0x04, 0xFF, 0xFF, 0xFF, 0x00, 0x90, 0x62, 0x41, 0xFF]);

        Assert.Equal(CameraBase.NoActivePreset, _camera.LastRecalledPreset);
        Assert.Equal("rejected-command:recall preset Narrow", Assert.Single(_camera.GetOngoingIssues()).Key);
    }

    [Fact]
    public void RejectedPower_RaisesThePowerIssue()
    {
        _camera.PowerOn();

        Reply([0x01, 0x11, 0x00, 0x04, 0xFF, 0xFF, 0xFF, 0x00, 0x90, 0x61, 0x41, 0xFF]);

        Assert.Equal("rejected-command:power", Assert.Single(_camera.GetOngoingIssues()).Key);
    }
}
