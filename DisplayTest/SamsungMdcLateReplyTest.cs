using System.Globalization;
using System.Reflection;
using AVCoders.Core;
using AVCoders.Core.Tests;
using Microsoft.Extensions.Time.Testing;
using Moq;
using static AVCoders.Display.Tests.SamsungMdcCapture;
using static AVCoders.Display.Tests.SamsungPollBench;

namespace AVCoders.Display.Tests;

internal static class SamsungMdcCapture
{
    public static readonly byte[] PowerOffSet = [0xAA, 0x11, 0x00, 0x01, 0x00, 0x12];
    public static readonly byte[] Hdmi1Set = [0xAA, 0x14, 0x00, 0x01, 0x21, 0x36];
    public static readonly byte[] Hdmi1Reply = [0xAA, 0xFF, 0x00, 0x03, 0x41, 0x14, 0x21, 0x78];
    public static readonly byte[] Hdmi2Reply = [0xAA, 0xFF, 0x00, 0x03, 0x41, 0x14, 0x23, 0x7A];
    public static readonly byte[] InputNak = [0xAA, 0xFF, 0x00, 0x03, 0x4E, 0x14, 0x01, 0x65];
    public static readonly byte[] SerialNumberNak = [0xAA, 0xFF, 0x00, 0x03, 0x4E, 0x0B, 0x01, 0x5C];
    public static readonly byte[] SoftwareVersionNak = [0xAA, 0xFF, 0x00, 0x03, 0x4E, 0x0E, 0x01, 0x5F];
    public static readonly byte[] ModelNameReply = [0xAA, 0xFF, 0x00, 0x09, 0x41, 0x8A, 0x51, 0x4D, 0x38, 0x35, 0x52, 0x2D, 0x42, 0x9F];
}

public class SamsungMdcLateReplyTest
{
    private static readonly DateTimeOffset LogDay = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _time = new(LogTime("20:59:34.722"));
    private readonly Mock<TcpClient> _mockClient = TestFactory.CreateTcpClient();
    private readonly SamsungMdc _samsungMdc;

    public SamsungMdcLateReplyTest()
    {
        _samsungMdc = new SamsungMdc(_mockClient.Object, 0x00, "Test display", null, _time);
    }

    private static DateTimeOffset LogTime(string time) => LogDay + TimeSpan.Parse(time, CultureInfo.InvariantCulture);

    private void At(string time) => _time.SetUtcNow(LogTime(time));

    private void Receive(string time, byte[] frame)
    {
        At(time);
        _samsungMdc.HandleResponse(frame);
    }

    private void PowerOnWithHdmi1(string time)
    {
        At(time);
        _samsungMdc.PowerOn();
        _samsungMdc.SetInput(Input.Hdmi1);
    }

    private void ReplayTheFirstPowerOn()
    {
        Receive("20:59:34.722", CapturedPowerOffReply);
        PowerOnWithHdmi1("20:59:53.231");
        Receive("20:59:53.238", PowerOnReply);
        Receive("20:59:53.291", InputNak);
    }

    private void ReplayTheDropAndTheLateAcks()
    {
        PowerOnWithHdmi1("20:59:54.919");
        PowerOnWithHdmi1("20:59:55.675");
        At("21:00:02.046");
        _mockClient.Object.ConnectionStateHandlers!.Invoke(ConnectionState.Disconnected);
        At("21:00:03.939");
        _mockClient.Object.ConnectionStateHandlers!.Invoke(ConnectionState.Connected);
        PowerOnWithHdmi1("21:00:04.734");
        PowerOnWithHdmi1("21:00:05.602");
        At("21:00:06.576");
        _samsungMdc.PowerOff();
        Receive("21:00:07.270", PowerOnReply);
        Receive("21:00:07.846", Hdmi1Reply);
        Receive("21:00:07.886", PowerOnReply);
        Receive("21:00:08.225", Hdmi1Reply);
        Receive("21:00:08.266", CapturedPowerOffReply);
    }

    private void AssertNoRejection() =>
        Assert.DoesNotContain(_samsungMdc.GetIssues(), issue => issue.Key.StartsWith(DeviceBase.RejectedCommandIssueKey));

    [Fact]
    public void InputNak_RightAfterPowerOnFromOff_RaisesNothing()
    {
        ReplayTheFirstPowerOn();

        AssertNoRejection();
        Assert.Equal(CommunicationState.Okay, _samsungMdc.CommunicationState);
    }

    [Fact]
    public void LateAcks_ToPowerOnsThenAnOff_RaiseNoPowerIssue_AndSendNoExtraOff()
    {
        ReplayTheFirstPowerOn();
        ReplayTheDropAndTheLateAcks();

        Assert.DoesNotContain(_samsungMdc.GetIssues(), issue => issue.Key == "power-state");
        _mockClient.Verify(x => x.Send(PowerOffSet), Times.Once);
        Assert.Equal(PowerState.Off, _samsungMdc.PowerState);
    }

    [Fact]
    public void InputNak_RightAfterTheNextPowerOnFromOff_RaisesNothing()
    {
        ReplayTheFirstPowerOn();
        ReplayTheDropAndTheLateAcks();

        PowerOnWithHdmi1("21:00:22.817");
        Receive("21:00:22.820", PowerOnReply);
        Receive("21:00:22.844", InputNak);

        AssertNoRejection();
    }

    [Fact]
    public void LateInputAcks_ToHdmi2ThenHdmi1_RaiseNoInputIssue_AndSendHdmi1Once()
    {
        Receive("21:03:03.728", PowerOnReply);
        Receive("21:03:04.764", Hdmi1Reply);
        At("21:03:08.156");
        _samsungMdc.SetInput(Input.Hdmi2);
        At("21:03:09.052");
        _samsungMdc.SetInput(Input.Hdmi1);
        Receive("21:03:13.066", Hdmi2Reply);
        Receive("21:03:16.617", Hdmi1Reply);

        Assert.DoesNotContain(_samsungMdc.GetIssues(), issue => issue.Key == "input");
        _mockClient.Verify(x => x.Send(Hdmi1Set), Times.Once);
        Assert.Equal(Input.Hdmi1, _samsungMdc.Input);
    }
}

public class SamsungMdcVolumePollTest : SamsungPollBench
{
    [Fact]
    public async Task VolumePollLostInADrop_RaisesNoUnansweredVolume_OnTheNextPoll()
    {
        _powerReply = PowerOnReply;
        await Wait.UntilAsync(_time, PollStep, () => TimesSent(VolumePoll) == 1, "The volume poll was not sent");

        _mockClient.Object.ConnectionStateHandlers!.Invoke(ConnectionState.Disconnected);
        _mockClient.Object.ConnectionStateHandlers!.Invoke(ConnectionState.Connected);
        await Wait.UntilAsync(_time, PollStep, () => TimesSent(VolumePoll) == 2, "The volume poll was not sent again");

        Assert.DoesNotContain(_samsungMdc.GetIssues(), issue => issue.Key == "unanswered-volume");
    }
}

public class SamsungMdcPoweringOnTest : SamsungPollBench
{
    private const string RejectedInputIssueKey = "rejected-command:input";

    private void PowerOnFromOff()
    {
        _samsungMdc.HandleResponse(CapturedPowerOffReply);
        _powerReply = PowerOnReply;
        _samsungMdc.PowerOn();
    }

    private void RejectHdmi1()
    {
        _samsungMdc.SetInput(Input.Hdmi1);
        _samsungMdc.HandleResponse(InputNak);
    }

    private void StartAPoll() =>
        _ = (Task)typeof(SamsungMdc).GetMethod("DoPoll", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(_samsungMdc, [CancellationToken.None])!;

    private void KeepThePollWorkerFromPolling() =>
        typeof(CommunicationClient).GetField("_connectionState", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_mockClient.Object, ConnectionState.Disconnected);

    private void AssertNoRejection() =>
        Assert.DoesNotContain(_samsungMdc.GetIssues(), issue => issue.Key.StartsWith(DeviceBase.RejectedCommandIssueKey));

    private void AssertInputRejected()
    {
        var issue = Assert.Single(_samsungMdc.GetOngoingIssues());
        Assert.Equal((RejectedInputIssueKey, IssueSeverity.Major, $"Test display rejected input with {Convert.ToHexString(InputNak)}"),
            (issue.Key, issue.Severity, issue.Message));
        Assert.Equal(CommunicationState.Degraded, _samsungMdc.CommunicationState);
    }

    [Fact]
    public void InputNak_BeforeAnyOtherReply_RaisesNothing_AndSetsOkay()
    {
        RejectHdmi1();

        AssertNoRejection();
        Assert.Equal(CommunicationState.Okay, _samsungMdc.CommunicationState);
    }

    [Fact]
    public void InputNak_WhileOff_RaisesNothing()
    {
        _samsungMdc.HandleResponse(CapturedPowerOffReply);

        RejectHdmi1();

        AssertNoRejection();
    }

    [Fact]
    public void InputNak_AfterOnlyThePowerOnAck_RaisesNothing_AndLeavesTheStateOkay()
    {
        PowerOnFromOff();

        RejectHdmi1();

        AssertNoRejection();
        Assert.Equal(CommunicationState.Okay, _samsungMdc.CommunicationState);
    }

    [Fact]
    public void InputNak_WhilePoweringOn_StillRecordsTheRejectionOnTheSetsAuditEntry()
    {
        PowerOnFromOff();
        var target = $"SamsungMdc-{Guid.NewGuid()}";
        Trigger.Start();
        Audit.Record(target, "Set input");
        _samsungMdc.SetInput(Input.Hdmi1);
        Trigger.Start();

        _samsungMdc.HandleResponse(InputNak);

        var outcome = Assert.Single(Assert.Single(Audit.GetEntries(), entry => entry.Target == target).Outcomes);
        Assert.Equal((AuditOutcomeKind.Rejected, $"input answered {Convert.ToHexString(InputNak)}"), (outcome.Kind, outcome.Detail));
    }

    [Fact]
    public void ReplyToAPollSentBeforeThePowerOn_DoesNotEndPoweringOn()
    {
        _samsungMdc.HandleResponse(CapturedPowerOffReply);
        _powerReply = [];
        StartAPoll();
        _samsungMdc.PowerOn();
        _samsungMdc.SetInput(Input.Hdmi1);

        _samsungMdc.HandleResponse(CapturedPowerOffReply);
        _samsungMdc.HandleResponse(PowerOnReply);
        _samsungMdc.HandleResponse(InputNak);

        AssertNoRejection();
    }

    [Fact]
    public void InputNak_AfterAPowerPollReply_RaisesRejectedInput()
    {
        PowerOnFromOff();
        StartAPoll();

        RejectHdmi1();

        Assert.Equal(1, TimesSent(PowerPoll));
        AssertInputRejected();
    }

    [Fact]
    public async Task InputNak_AfterAReadReply_RaisesRejectedInput()
    {
        _replies[0x0B] = SerialNumberNak;
        _replies[0x0E] = SoftwareVersionNak;
        _replies[0x8A] = ModelNameReply;
        StartAPoll();
        KeepThePollWorkerFromPolling();
        _powerReply = PowerOnReply;
        _samsungMdc.PowerOn();

        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(1), () => Detail("Model") == "QM85R-B", "The model name read was not answered");
        RejectHdmi1();

        AssertInputRejected();
    }

    [Fact]
    public void InputNak_AfterAnAcceptedInputSet_RaisesRejectedInput()
    {
        PowerOnFromOff();
        _replies[Key(0x14, 0x23)] = Hdmi2Reply;
        _samsungMdc.SetInput(Input.Hdmi2);

        RejectHdmi1();

        AssertInputRejected();
    }

    [Fact]
    public void InputNak_WhileTheDisplayIsUp_RaisesRejectedInput()
    {
        _samsungMdc.HandleResponse(PowerOnReply);

        RejectHdmi1();

        AssertInputRejected();
    }

    [Fact]
    public void AcceptedHdmi1Set_ResolvesTheRejectedInput()
    {
        _samsungMdc.HandleResponse(PowerOnReply);
        RejectHdmi1();
        _replies[Key(0x14, 0x21)] = Hdmi1Reply;

        _samsungMdc.SetInput(Input.Hdmi1);

        Assert.Empty(_samsungMdc.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _samsungMdc.CommunicationState);
    }
}
