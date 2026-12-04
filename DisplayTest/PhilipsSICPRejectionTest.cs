using AVCoders.Core;

namespace AVCoders.Display.Tests;

public class PhilipsSICPRejectionTest() : PhilipsPollBench(captureLogs: false)
{
    private const string Hdmi1Command = "AC0D000100";

    private void RejectPowerOff()
    {
        Answer(PowerOffCommand, ManualNack);
        _display.PowerOff();
    }

    [Fact]
    public void RejectedPowerOff_RaisesOneMajorIssueAndShowsDegraded()
    {
        RejectPowerOff();
        RejectPowerOff();

        var issue = Assert.Single(_display.GetIssues());
        Assert.Equal(("rejected-command:power", IssueStatus.Ongoing, IssueSeverity.Major,
                $"Test display rejected power with {Convert.ToHexString(ManualNack)}"),
            (issue.Key, issue.Status, issue.Severity, issue.Message));
        Assert.Equal(CommunicationState.Degraded, _display.CommunicationState);
    }

    [Fact]
    public void AcceptedInput_LeavesThePowerIssueOpen()
    {
        RejectPowerOff();
        Answer(Hdmi1Command, ManualAck);

        _display.SetInput(Input.Hdmi1);

        Assert.Equal("rejected-command:power", Assert.Single(_display.GetOngoingIssues()).Key);
    }

    [Fact]
    public void AcceptedPowerOff_ResolvesTheIssue()
    {
        RejectPowerOff();
        Answer(PowerOffCommand, ManualAck);

        _display.PowerOff();

        Assert.Empty(_display.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _display.CommunicationState);
    }

    [Fact]
    public async Task RejectedPowerPoll_RaisesNothingAndSetsOkay()
    {
        _powerReply = ManualNack;

        await UntilPowerPolled(2);

        Assert.Empty(_display.GetIssues());
        Assert.Equal(CommunicationState.Okay, _display.CommunicationState);
    }
}
