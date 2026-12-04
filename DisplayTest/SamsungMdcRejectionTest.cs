using AVCoders.Core;

namespace AVCoders.Display.Tests;

public class SamsungMdcRejectionTest : SamsungPollBench
{
    private const byte InputCommand = 0x14;
    private const byte VolumeCommand = 0x12;
    private const byte Hdmi2 = 0x23;

    private void RejectPowerOn()
    {
        _powerReply = Nak(PowerCommand);
        _samsungMdc.PowerOn();
    }

    [Fact]
    public void RejectedPowerOn_RaisesOneMajorIssueAndShowsDegraded()
    {
        RejectPowerOn();
        RejectPowerOn();

        var issue = Assert.Single(_samsungMdc.GetIssues());
        Assert.Equal(("rejected-command:power", IssueStatus.Ongoing, IssueSeverity.Major,
                $"Test display rejected power with {Convert.ToHexString(Nak(PowerCommand))}"),
            (issue.Key, issue.Status, issue.Severity, issue.Message));
        Assert.Equal(CommunicationState.Degraded, _samsungMdc.CommunicationState);
    }

    [Fact]
    public void AcceptedInput_LeavesThePowerIssueOpen()
    {
        RejectPowerOn();
        _replies[InputCommand] = Reply(InputCommand, Hdmi2);

        _samsungMdc.SetInput(Input.Hdmi2);

        Assert.Equal(Input.Hdmi2, _samsungMdc.Input);
        Assert.Equal("rejected-command:power", Assert.Single(_samsungMdc.GetOngoingIssues()).Key);
    }

    [Fact]
    public void AcceptedPowerOn_ResolvesTheIssue()
    {
        RejectPowerOn();
        _powerReply = PowerOnReply;

        _samsungMdc.PowerOn();

        Assert.Empty(_samsungMdc.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _samsungMdc.CommunicationState);
    }

    [Fact]
    public async Task RejectedVolumePoll_CountsAsAnswered_SoTheUnansweredVolumeIssueIsNeverRaised()
    {
        _powerReply = PowerOnReply;
        _replies[VolumeCommand] = Nak(VolumeCommand);

        await UntilPowerPolled(4);

        Assert.DoesNotContain(_samsungMdc.GetIssues(), issue => issue.Key == "unanswered-volume");
    }

    [Fact]
    public async Task RejectedPowerPoll_RaisesNothingAndSetsOkay()
    {
        _powerReply = Nak(PowerCommand);

        await UntilPowerPolled(2);

        Assert.Empty(_samsungMdc.GetIssues());
        Assert.Equal(CommunicationState.Okay, _samsungMdc.CommunicationState);
    }
}
