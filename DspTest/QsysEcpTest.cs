using System.Net;
using AVCoders.Core;
using AVCoders.Core.Tests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace AVCoders.Dsp.Tests;

public class QsysEcpTest
{
    private readonly FakeTimeProvider _time = new();
    private readonly QsysEcp _dsp;
    private readonly Mock<VolumeLevelHandler> _volumeLevelHandler = new();
    private readonly Mock<VolumeLevelHandler> _monitorHandler = new();
    private readonly Mock<MuteStateHandler> _muteStateHandler = new();
    private readonly Mock<StringValueHandler> _stringValueHandler = new();
    private readonly Mock<CommunicationStateHandler> _communicationStateHandler = new();
    private readonly Mock<TcpClient> _mockClient = TestFactory.CreateTcpClient();
    private const string GainName = "Gain";
    private const string MuteName = "Mute";
    private const string StringName = "String";
    private const string MeterName = "Meter";
    private const string LevelOnlyName = "Level Only";
    private const string MuteOnlyName = "Mute Only";
    private const string LastConnectSend = "cgsna 4 1000\n";
    private const string StatusRequest = "sg\n";
    private const string DesignName = "Mecca_SC6_v1";
    private const string DesignId = "sNiFioZwAKI6";
    private const string RedeployedDesignId = "yq81K7SOhcDT";
    private const string CommunicationIssueKey = "communication";
    private const string DesignLabel = "Design";
    private const string DesignIdLabel = "Design ID";
    private const string CoreLabel = "Core";
    private const string MissingControlsLabel = "Missing Controls";
    private const int NeverPollMs = 3_600_000;
    private const int ControlStateAttempts = 3;
    private const string UnknownControl = "Nowhere";
    private const string BlankControlName = "";
    private const string BlankBadControlKey = "bad-control:";
    private const string ShownBlankControlName = "\"\"";
    private const string InventedReadOnlyReplyNamingNoControl = "control_read_only\r\n";
    private const string InventedReadOnlyReplyNamingAnEmptyControl = "control_read_only \"\"\r\n";
    private const string TipstaffMute = "master_tipstaff_mute";
    private const string AssociateMute = "master_associate_mute";
    private const string BlankNameBadIds =
        "bad_id \"\"\r\nbad_id \"\"\r\ncv \"master_tipstaff_mute\" \"muted\" 1 1\r\nbad_id \"\"\r\ncv \"master_associate_mute\" \"muted\" 1 1\r\n";
    private static readonly int[] ChangeGroupIds = [1, 2, 3, 4];
    private static readonly TimeSpan ChangeGroupSetupStep = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ControlGetGap = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ControlStatesRetryDelay = TimeSpan.FromSeconds(5);

    private const string CoreManagerHost = "core";
    private const string CoreInfoPath = "/api/v0/cores/self";
    private const string LogonPath = "/api/v0/logon";
    private const string FirmwareLabel = "Firmware";
    private const string SerialLabel = "Serial";
    private const string HardwareIdLabel = "Hardware ID";
    private const string Username = "tech";
    private const string Password = "s3cret-pw";
    private const string Token = "token-abc123";
    private const string HardwareId = "3-0123456789ABCDEF0123456789ABCDEF";
    private const string SerialNo = "14TW2305B12345";
    private const string UnauthorisedBody = "{\"error\":\"unauthorized\"}";
    private const string Core9Reply =
        $$$"""{"name":"Mecca-Core","model":"Core 110f","hardwareId":"{{{HardwareId}}}","firmware":"9.0.1-2104.002","status":{"name":"OK"}}""";
    private const string Core10Reply =
        $$$"""{"serial":"{{{HardwareId}}}","serialNo":"{{{SerialNo}}}","hardwareId":"{{{HardwareId}}}","naturalId":"Mecca-Core","firmware":{"name":"10.4.0","build":"2501.005","buildName":"10.4.0.2501.005","isRelease":true,"isSigned":true},"model":"Core 8 Flex","hostname":"Mecca-Core","status":{"code":0,"name":"OK"}}""";
    private const string TokenReply = $$"""{"token":"{{Token}}"}""";

    private static readonly string[] RegistrationSends =
    [
        $"cga 1 \"{GainName}\"\n", $"cg \"{GainName}\"\n",
        $"cga 2 \"{MuteName}\"\n", $"cg \"{MuteName}\"\n",
        $"cga 3 \"{StringName}\"\n", $"cg \"{StringName}\"\n",
        $"cga 4 \"{MeterName}\"\n", $"cg \"{MeterName}\"\n"
    ];

    public QsysEcpTest()
    {
        _dsp = Create(_mockClient.Object);

        _dsp.AddControl(_volumeLevelHandler.Object, GainName);
        _dsp.AddControl(_muteStateHandler.Object, MuteName);
        _dsp.AddControl(_stringValueHandler.Object, StringName);
        _dsp.CommunicationStateHandlers += _communicationStateHandler.Object;
    }

    [Fact]
    public void ControlNames_CanHaveSpaces()
    {
        var gainName = "Gain With Space";
        var muteName = "Mute with Space";
        var stringName = "String with Space";
        _dsp.AddControl(_volumeLevelHandler.Object, gainName);
        _dsp.AddControl(_muteStateHandler.Object, muteName);
        _dsp.AddControl(_stringValueHandler.Object, stringName);

        _dsp.SetLevel(gainName, 50);
        _mockClient.Verify(x => x.Send($"csp \"{gainName}\" 0.5\n"));

        _dsp.SetAudioMute(muteName, MuteState.On);
        _mockClient.Verify(x => x.Send($"css \"{muteName}\" muted\n"));

        _dsp.SetValue(stringName, "hello");
        _mockClient.Verify(x => x.Send($"css \"{stringName}\" hello\n"));

        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{gainName}\" \"-6.40dB\" -6.4 0.989744");
        _volumeLevelHandler.Verify(x => x.Invoke(98));
        Assert.Equal(98, _dsp.GetLevel(gainName));

        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{muteName}\" \"unmuted\" 1 1");
        _muteStateHandler.Verify(x => x.Invoke(MuteState.Off));
        Assert.Equal(MuteState.Off, _dsp.GetAudioMute(muteName));

        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{stringName}\" \"This is a string\" 5 0.571429");

        Assert.Equal("This is a string", _dsp.GetValue(stringName));
    }

    [Fact]
    public void SetLevel_SendsTheCommand()
    {
        _dsp.SetLevel(GainName, 34);

        _mockClient.Verify(x => x.Send($"csp \"{GainName}\" 0.34\n"));
    }

    [Fact]
    public void LevelUp_IncrementsTheLevel()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.919744");

        _dsp.LevelUp(GainName);

        _mockClient.Verify(x => x.Send($"csp \"{GainName}\" 0.92\n"));
    }

    [Fact]
    public void LevelUp_ObservesTheSpecifiedAmount()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.919744");

        _dsp.LevelUp(GainName, 2);

        _mockClient.Verify(x => x.Send($"csp \"{GainName}\" 0.93\n"));
    }

    [Fact]
    public void LevelDown_DecrementsTheLevel()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.919744");

        _dsp.LevelDown(GainName);

        _mockClient.Verify(x => x.Send($"csp \"{GainName}\" 0.9\n"));
    }

    [Fact]
    public void LevelDown_ObservesTheSpecifiedAmount()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.919744");

        _dsp.LevelDown(GainName, 3);

        _mockClient.Verify(x => x.Send($"csp \"{GainName}\" 0.88\n"));
    }

    [Fact]
    public void GetLevel_ReturnsTheVolumePercentage()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.919744");
        Assert.Equal(91, _dsp.GetLevel(GainName));
    }

    [Fact]
    public void SetAudioMute_SendsTheCommand()
    {
        _dsp.SetAudioMute(MuteName, MuteState.On);
        _mockClient.Verify(x => x.Send($"css \"{MuteName}\" muted\n"));
    }

    [Fact]
    public void GetAudioMute_ReturnsTheMuteState()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{MuteName}\" \"muted\" 1 1");

        Assert.Equal(MuteState.On, _dsp.GetAudioMute(MuteName));
    }

    [Fact]
    public void ToggleAudioMute_SendsTheCommand()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{MuteName}\" \"unmuted\" 1 1");

        _dsp.ToggleAudioMute(MuteName);

        _mockClient.Verify(x => x.Send($"css \"{MuteName}\" muted\n"));
    }

    [Fact]
    public void SetValue_SendsTheCommand()
    {
        _dsp.SetValue(StringName, "hello");
        _mockClient.Verify(x => x.Send($"css \"{StringName}\" hello\n"));
    }

    [Fact]
    public void GetValue_ReturnsTheValue()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{StringName}\" \"5\" 5 0.571429");

        Assert.Equal("5", _dsp.GetValue(StringName));
    }

    [Fact]
    public void HandleResponse_GivenAFaderValue_UpdatesTheFaderLevelAndCallsTheDelegate()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.989744");

        Assert.Equal(98, _dsp.GetLevel(GainName));
        _volumeLevelHandler.Verify(x => x.Invoke(98));
    }

    [Theory]
    [InlineData("unmuted", MuteState.Off)]
    [InlineData("false", MuteState.Off)]
    [InlineData("muted", MuteState.On)]
    [InlineData("true", MuteState.On)]
    public void HandleResponse_GivenAMuteValue_UpdatesTheMuteStateAndCallsTheDelegate(string muteState, MuteState expected)
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{MuteName}\" \"{muteState}\" 1 1");

        Assert.Equal(expected, _dsp.GetAudioMute(MuteName));
        _muteStateHandler.Verify(x => x.Invoke(expected));
    }

    [Fact]
    public void HandleResponse_GivenAStringValue_UpdatesTheValueAndCallsTheDelegate()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{StringName}\" \"This is a string\" 5 0.571429");

        Assert.Equal("This is a string", _dsp.GetValue(StringName));
        _stringValueHandler.Verify(x => x.Invoke("This is a string"));
    }

    [Theory]
    [InlineData("cvv \"rec_meter\" 2 \"-45.3dB\" \"-11.8dB\" 2 -45.2769 -11.759 2 0.0736156 0.764821", 7)]
    [InlineData("cvv \"rec_meter\" 2 \"-52.0dB\" \"-38.0dB\" 2 -51.9812 -38.039 2 0.0400942 0.11961", 4)]
    [InlineData("cvv \"rec_meter\" 2 \"-2.17dB\" \"2.81dB\" 2 -2.17039 2.80927 2 0.878296 0.914046", 87)]
    [InlineData("cvv \"rec_meter\" 2 \"-31.1dB\" \"1.21dB\" 2 -31.1223 1.20927 2 0.188777 0.906046", 18)]
    public void HandleResponse_GivenAMeterResponse_UpdatesTheLevel(string response, int expectedLevel)
    {
        _dsp.AddMonitor(_monitorHandler.Object, "rec_meter");
        _mockClient.Object.ResponseHandlers!.Invoke(response);

        _monitorHandler.Verify(x => x.Invoke(expectedLevel));
    }

    [Theory]
    [InlineData("cvv \"Rec Meter L\" 2 \"-45.3dB\" \"-11.8dB\" 2 -45.2769 -11.759 2 0.0736156 0.764821", "Rec Meter L", 7)]
    [InlineData("cvv \"Mono\" 1 \"-2.17 dB\" 1 -2.17039 1 0.878296", "Mono", 87)]
    public void HandleResponse_GivenAMeterResponse_FindsThePositionByItsCounts(string response, string meterName, int expectedLevel)
    {
        _dsp.AddMonitor(_monitorHandler.Object, meterName);
        _mockClient.Object.ResponseHandlers!.Invoke(response);

        _monitorHandler.Verify(x => x.Invoke(expectedLevel));
    }

    [Fact]
    public void AddControl_ToAnExistingControl_CallsTheNewHandlerWithTheCurrentValue()
    {
        _dsp.AddMonitor(_monitorHandler.Object, MeterName);
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.989744\ncv \"{MuteName}\" \"muted\" 1 1\ncv \"{StringName}\" \"5\" 5 0.571429\n");
        _mockClient.Object.ResponseHandlers!.Invoke($"cvv \"{MeterName}\" 2 \"-45.3dB\" \"-11.8dB\" 2 -45.2769 -11.759 2 0.0736156 0.764821");
        var volumeLevelHandler = new Mock<VolumeLevelHandler>();
        var muteStateHandler = new Mock<MuteStateHandler>();
        var stringValueHandler = new Mock<StringValueHandler>();
        var monitorHandler = new Mock<VolumeLevelHandler>();

        _dsp.AddControl(volumeLevelHandler.Object, GainName);
        _dsp.AddControl(muteStateHandler.Object, MuteName);
        _dsp.AddControl(stringValueHandler.Object, StringName);
        _dsp.AddMonitor(monitorHandler.Object, MeterName);

        volumeLevelHandler.Verify(x => x.Invoke(98), Times.Once);
        muteStateHandler.Verify(x => x.Invoke(MuteState.On), Times.Once);
        stringValueHandler.Verify(x => x.Invoke("5"), Times.Once);
        monitorHandler.Verify(x => x.Invoke(7), Times.Once);
    }

    [Fact]
    public async Task GetAllControlStates_WhileAControlIsAdded_GetsTheControlsItStartedWith()
    {
        var client = new TestTcpClient();
        var dsp = Create(client);
        dsp.AddControl(_volumeLevelHandler.Object, "Gain 1");
        dsp.AddControl(_volumeLevelHandler.Object, "Gain 2");
        dsp.AddControl(_volumeLevelHandler.Object, "Gain 3");

        dsp.GetAllControlStates();
        await Wait.UntilAsync(() => client.Sent.Contains("cg \"Gain 1\"\n"), "the first control was never read");
        dsp.AddControl(_volumeLevelHandler.Object, "Gain 4");
        await Wait.UntilAsync(_time, ControlGetGap, () => client.Sent.Contains("cg \"Gain 3\"\n"), "the last control was never read");

        Assert.Empty(dsp.Errors);
    }

    [Fact]
    public void HandleResponse_GivenABadId_DoesNotReportACommunicationError()
    {
        _mockClient.Object.ResponseHandlers!.Invoke("cv \"Zone33BGMMute\"");
        _mockClient.Object.ResponseHandlers!.Invoke("bad_id \"Zone33BGMMute\"");

        Assert.NotEqual(CommunicationState.Error, _dsp.CommunicationState);
        _communicationStateHandler.Verify(x => x.Invoke(CommunicationState.Error), Times.Never);
        Assert.DoesNotContain(_dsp.GetOngoingIssues(), i => i.Key == CommunicationIssueKey);
    }

    [Theory]
    [InlineData("bad_command \"CG\"")]
    [InlineData("bad_change_group_handle 2")]
    public void HandleResponse_GivenARejectedRead_SetsOkay(string reply)
    {
        _mockClient.Object.ResponseHandlers!.Invoke(reply);

        Assert.Equal(CommunicationState.Okay, _dsp.CommunicationState);
    }

    [Fact]
    public void HandleResponse_GivenABadId_ShowsDegradedForTheBadControl()
    {
        _mockClient.Object.ResponseHandlers!.Invoke("bad_id \"Zone33BGMMute\"");

        Assert.Equal(CommunicationState.Degraded, _dsp.CommunicationState);
    }

    [Fact]
    public void HandleResponse_GivenTooManyChangeGroups_ShowsDegraded()
    {
        _mockClient.Object.ResponseHandlers!.Invoke("too_many_change_groups\r\n");

        Assert.Equal(CommunicationState.Degraded, _dsp.CommunicationState);
    }

    [Fact]
    public void HandleResponse_GivenBadIds_ListsTheMissingControlsUntilEachResponds()
    {
        _mockClient.Object.ResponseHandlers!.Invoke("bad_id \"Zone2\"\r\nbad_id \"Zone1\"\r\n");

        Assert.Equal(new DeviceDetail(MissingControlsLabel, "Zone1, Zone2", DetailTone.Warning), Detail(_dsp, MissingControlsLabel));

        _mockClient.Object.ResponseHandlers!.Invoke("cv \"Zone1\" \"unmuted\" 1 1\r\n");
        Assert.Equal(new DeviceDetail(MissingControlsLabel, "Zone2", DetailTone.Warning), Detail(_dsp, MissingControlsLabel));

        _mockClient.Object.ResponseHandlers!.Invoke("cv \"Zone2\" \"unmuted\" 1 1\r\n");
        Assert.Null(Detail(_dsp, MissingControlsLabel));
    }

    [Fact]
    public void HandleResponse_GivenBadIdsForABlankName_ShowsTheBadControlAndHandlesTheRestOfTheReply()
    {
        var tipstaff = new Mock<MuteStateHandler>();
        var associate = new Mock<MuteStateHandler>();
        _dsp.AddControl(tipstaff.Object, TipstaffMute);
        _dsp.AddControl(associate.Object, AssociateMute);

        _mockClient.Object.ResponseHandlers!.Invoke(BlankNameBadIds);

        var issue = Assert.Single(_dsp.GetIssues(), i => i.Key == BlankBadControlKey);
        Assert.Equal(IssueStatus.Ongoing, issue.Status);
        Assert.Contains("bad_id \"\"", issue.Message);
        Assert.DoesNotContain(_dsp.GetIssues(), i => i.Status == IssueStatus.Momentary);
        Assert.Equal(new DeviceDetail(MissingControlsLabel, ShownBlankControlName, DetailTone.Warning), Detail(_dsp, MissingControlsLabel));
        tipstaff.Verify(x => x.Invoke(MuteState.On));
        associate.Verify(x => x.Invoke(MuteState.On));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void AddControl_GivenABlankName_SendsNoChangeGroupAddOrGetAndShowsABadControl(string blankName)
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = Create(client);

        dsp.AddControl(_volumeLevelHandler.Object, blankName);
        dsp.AddControl(_muteStateHandler.Object, blankName);
        dsp.AddControl(_stringValueHandler.Object, blankName);
        dsp.AddMonitor(_monitorHandler.Object, blankName);

        Assert.DoesNotContain(client.Sent, IsChangeGroupAddOrGet);
        Assert.Equal(
            new[]
            {
                ($"{BlankBadControlKey}\"{blankName}\" level 1", $"The level control name \"{blankName}\" is blank, so it is not sent to the Core (blank control 1)"),
                ($"{BlankBadControlKey}\"{blankName}\" mute 2", $"The mute control name \"{blankName}\" is blank, so it is not sent to the Core (blank control 2)"),
                ($"{BlankBadControlKey}\"{blankName}\" string 3", $"The string control name \"{blankName}\" is blank, so it is not sent to the Core (blank control 3)"),
                ($"{BlankBadControlKey}\"{blankName}\" meter 4", $"The meter control name \"{blankName}\" is blank, so it is not sent to the Core (blank control 4)")
            },
            dsp.GetOngoingIssues().Select(i => (i.Key, i.Message)));
        Assert.Equal(new DeviceDetail(MissingControlsLabel, $"\"{blankName}\"", DetailTone.Warning), Detail(dsp, MissingControlsLabel));
    }

    [Fact]
    public void QsysVolumeControl_GivenABlankLevelName_AddsAndGetsOnlyTheMute()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = Create(client);

        _ = new QsysVolumeControl(new QscAudioBlockInfo("Tipstaff", BlankControlName, TipstaffMute), VolumeType.Microphone, dsp);
        _ = new QsysVolumeControl(new QscAudioBlockInfo("Associate", BlankControlName, AssociateMute), VolumeType.Microphone, dsp);

        Assert.All(new[] { $"cga 2 \"{TipstaffMute}\"\n", $"cg \"{TipstaffMute}\"\n", $"cga 2 \"{AssociateMute}\"\n", $"cg \"{AssociateMute}\"\n" },
            message => Assert.Contains(message, client.Sent));
        Assert.DoesNotContain(client.Sent, message => message.Contains(ShownBlankControlName));
        Assert.Equal(new[] { $"{BlankBadControlKey}\"\" level 1", $"{BlankBadControlKey}\"\" level 2" },
            dsp.GetOngoingIssues().Select(i => i.Key));
        Assert.Equal(new DeviceDetail(MissingControlsLabel, ShownBlankControlName, DetailTone.Warning), Detail(dsp, MissingControlsLabel));
    }

    [Fact]
    public async Task Connecting_GivenABlankControlName_AddsAndGetsOnlyTheNamedControls()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var dsp = Create(client);
        dsp.AddControl(_volumeLevelHandler.Object, BlankControlName);
        dsp.AddControl(_muteStateHandler.Object, BlankControlName);
        dsp.AddControl(_stringValueHandler.Object, BlankControlName);
        dsp.AddMonitor(_monitorHandler.Object, BlankControlName);
        RegisterOneOfEachControl(dsp);

        client.SetConnectionState(ConnectionState.Connected);
        await Wait.UntilAsync(_time, ChangeGroupSetupStep, () => client.Sent.Contains(LastConnectSend) && RegistrationSends.All(client.Sent.Contains),
            "the controls were never added and read after connecting");

        Assert.Equal(RegistrationSends.Order(), client.Sent.Where(IsChangeGroupAddOrGet).Order());
    }

    [Fact]
    public void HandleResponse_GivenAnEmptyString_PassesItOn()
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{StringName}\" \"abc\" 0 0\r\n");
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{StringName}\" \"\" 0 0\r\n");

        _stringValueHandler.Verify(x => x.Invoke(""));
        Assert.Equal("", _dsp.GetValue(StringName));
    }

    [Fact]
    public void HandleResponse_GivenAStatusReply_ShowsTheDesignAndCore()
    {
        _mockClient.Object.ResponseHandlers!.Invoke(Status(DesignId));

        Assert.Equal(new DeviceDetail(DesignLabel, DesignName), Detail(_dsp, DesignLabel));
        Assert.Equal(new DeviceDetail(DesignIdLabel, DesignId), Detail(_dsp, DesignIdLabel));
        Assert.Equal(new DeviceDetail(CoreLabel, "Primary, active"), Detail(_dsp, CoreLabel));
        Assert.Equal(CommunicationState.Okay, _dsp.CommunicationState);
    }

    [Fact]
    public void HandleResponse_GivenAStandbyStatus_RaisesAStandbyIssueUntilTheCoreIsActive()
    {
        string standby = Status(DesignId, isPrimary: 0, isActive: 0);
        _mockClient.Object.ResponseHandlers!.Invoke(standby);

        Assert.Equal(new DeviceDetail(CoreLabel, "Backup, standby", DetailTone.Error), Detail(_dsp, CoreLabel));
        var issue = Assert.Single(_dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreStandbyIssueKey);
        Assert.Equal(IssueSeverity.Critical, issue.Severity);
        Assert.Contains(standby.TrimEnd(), issue.Message);

        _mockClient.Object.ResponseHandlers!.Invoke(Status(DesignId));

        Assert.DoesNotContain(_dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreStandbyIssueKey);
        Assert.Equal(new DeviceDetail(CoreLabel, "Primary, active"), Detail(_dsp, CoreLabel));
    }

    [Fact]
    public void HandleResponse_GivenAnUnrecognisedStatus_RaisesAMomentaryIssueWithTheRawLine()
    {
        const string reply = "sr Mecca 1 1";
        _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n");

        var issue = Assert.Single(_dsp.GetIssues(), i => i.Key == QsysEcp.StatusParseIssueKey);
        Assert.Equal(IssueStatus.Momentary, issue.Status);
        Assert.Contains(reply, issue.Message);
        Assert.Equal(CommunicationState.Okay, _dsp.CommunicationState);
    }

    [Theory]
    [InlineData("core_not_active", QsysEcp.CoreStandbyIssueKey, IssueSeverity.Critical)]
    [InlineData("too_many_change_groups", QsysEcp.ChangeGroupsIssueKey, IssueSeverity.Major)]
    [InlineData("login_required", QsysEcp.LoginIssueKey, IssueSeverity.Critical)]
    [InlineData("login_failed", QsysEcp.LoginIssueKey, IssueSeverity.Critical)]
    public void HandleResponse_GivenAnErrorReply_RaisesAnOngoingIssueWithTheRawLine(string reply, string key, IssueSeverity severity)
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n");

        var issue = Assert.Single(_dsp.GetOngoingIssues(), i => i.Key == key);
        Assert.Equal(severity, issue.Severity);
        Assert.Contains(reply, issue.Message);
    }

    [Theory]
    [InlineData("bad_command \"CG\"", QsysEcp.BadCommandIssueKey, IssueSeverity.Minor)]
    [InlineData("bad_change_group_handle 2", QsysEcp.BadChangeGroupIssueKey, IssueSeverity.Minor)]
    [InlineData("rc", QsysEcp.ConnectionClosedIssueKey, IssueSeverity.Major)]
    public void HandleResponse_GivenAnIncidentReply_RaisesAMomentaryIssueWithTheRawLine(string reply, string key, IssueSeverity severity)
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n");

        var issue = Assert.Single(_dsp.GetIssues(), i => i.Key == key);
        Assert.Equal(IssueStatus.Momentary, issue.Status);
        Assert.Equal(severity, issue.Severity);
        Assert.Contains(reply, issue.Message);
        Assert.Empty(_dsp.GetOngoingIssues());
    }

    [Fact]
    public void HandleResponse_GivenRc_AddsAConnectionEvent()
    {
        _mockClient.Object.ResponseHandlers!.Invoke("rc\r\n");

        Assert.Contains(_dsp.Events, e => e.Type == EventType.Connection && e.Info.Contains("rc"));
    }

    [Theory]
    [InlineData("login_required")]
    [InlineData("login_failed")]
    public void HandleResponse_GivenALoginReply_RaisesOneCriticalIssue(string reply)
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n");

        var issue = Assert.Single(_dsp.GetOngoingIssues());
        Assert.Equal((QsysEcp.LoginIssueKey, IssueSeverity.Critical), (issue.Key, issue.Severity));
    }

    [Theory]
    [InlineData("login_required")]
    [InlineData("login_failed")]
    public void HandleResponse_GivenALoginReply_ReportsAnErrorUntilTheCoreAnswersAStatus(string reply)
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n");

        Assert.Equal(CommunicationState.Error, _dsp.CommunicationState);

        _mockClient.Object.ResponseHandlers!.Invoke(Status(DesignId));

        Assert.Equal(CommunicationState.Okay, _dsp.CommunicationState);
        Assert.DoesNotContain(_dsp.GetOngoingIssues(), i => i.Key == QsysEcp.LoginIssueKey);
    }

    [Fact]
    public void HandleResponse_GivenLoginSuccess_ReportsOkay()
    {
        _mockClient.Object.ResponseHandlers!.Invoke("login_success\r\n");

        Assert.Equal(CommunicationState.Okay, _dsp.CommunicationState);
    }

    [Fact]
    public void HandleResponse_GivenAnUnknownReply_RaisesNothing()
    {
        _mockClient.Object.ResponseHandlers!.Invoke("cgpa\r\nsomething else\r\n");

        Assert.Empty(_dsp.GetIssues());
        Assert.Equal(CommunicationState.Unknown, _dsp.CommunicationState);
    }

    [Theory]
    [InlineData("bad_command \"CG\"", QsysEcp.BadCommandIssueKey)]
    public void HandleResponse_GivenARejectionThreeTimesInARow_EscalatesUntilAControlValueArrives(string reply, string key)
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n{reply}\r\n{reply}\r\n");

        var issue = Assert.Single(_dsp.GetOngoingIssues(), i => i.Key == key);
        Assert.Equal(IssueSeverity.Major, issue.Severity);

        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.989744\r\n");

        Assert.DoesNotContain(_dsp.GetOngoingIssues(), i => i.Key == key);
    }

    [Theory]
    [InlineData("bad_command \"CG\"", QsysEcp.BadCommandIssueKey)]
    public void HandleResponse_GivenAControlValueBetweenRejections_DoesNotEscalate(string reply, string key)
    {
        _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n{reply}\r\n");
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.989744\r\n");
        _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n");

        Assert.DoesNotContain(_dsp.GetOngoingIssues(), i => i.Key == key);
    }

    [Theory]
    [InlineData("control_read_only \"Gain\"")]
    [InlineData("core_read_only \"Gain\"")]
    public void HandleResponse_GivenAReadOnlyReplyToASet_RaisesOneMajorIssueForThatControlsSet(string reply)
    {
        for (int i = 0; i < 2; i++)
        {
            _dsp.SetLevel(GainName, 50);
            _mockClient.Object.ResponseHandlers!.Invoke($"{reply}\r\n");
        }

        var issue = Assert.Single(_dsp.GetOngoingIssues());
        Assert.Equal(("rejected-command:set Gain", IssueSeverity.Major, $"Test rejected set Gain with {reply}"), (issue.Key, issue.Severity, issue.Message));
        Assert.Equal(CommunicationState.Degraded, _dsp.CommunicationState);
    }

    [Fact]
    public void HandleResponse_GivenAReadOnlyReply_StaysOpenThroughOtherControlValuesAndPushes()
    {
        _dsp.SetLevel(GainName, 50);
        _mockClient.Object.ResponseHandlers!.Invoke("control_read_only \"Gain\"\r\n");

        _dsp.SetAudioMute(MuteName, MuteState.Off);
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{MuteName}\" \"unmuted\" 1 1\r\n");
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.989744\r\n");

        Assert.Single(_dsp.GetOngoingIssues(), i => i.Key == "rejected-command:set Gain");
    }

    [Fact]
    public void HandleResponse_GivenTheControlValueAnsweringTheNextSet_ResolvesTheReadOnlyIssue()
    {
        _dsp.SetLevel(GainName, 50);
        _mockClient.Object.ResponseHandlers!.Invoke("control_read_only \"Gain\"\r\n");

        _dsp.SetLevel(GainName, 50);
        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.989744\r\n");

        Assert.Empty(_dsp.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _dsp.CommunicationState);
    }

    [Fact]
    public void HandleResponse_GivenAReadOnlyReplyNamingNoControl_RaisesTheMomentaryRejectedCommandIssue()
    {
        _mockClient.Object.ResponseHandlers!.Invoke(InventedReadOnlyReplyNamingNoControl);

        var issue = Assert.Single(_dsp.GetIssues());
        Assert.Equal((DeviceBase.RejectedCommandIssueKey, IssueStatus.Momentary), (issue.Key, issue.Status));
    }

    [Fact]
    public void HandleResponse_GivenAReadOnlyReplyNamingAnEmptyControl_RaisesTheMomentaryRejectedCommandIssue()
    {
        _mockClient.Object.ResponseHandlers!.Invoke(InventedReadOnlyReplyNamingAnEmptyControl);

        var issue = Assert.Single(_dsp.GetIssues());
        Assert.Equal((DeviceBase.RejectedCommandIssueKey, IssueStatus.Momentary), (issue.Key, issue.Status));
    }

    [Fact]
    public void HandleResponse_GivenABadIdToASet_ForgetsTheSetSoALaterValueLeavesItsRejectionOpen()
    {
        _dsp.SetLevel(GainName, 50);
        _mockClient.Object.ResponseHandlers!.Invoke("control_read_only \"Gain\"\r\n");
        _dsp.SetLevel(GainName, 50);
        _mockClient.Object.ResponseHandlers!.Invoke("bad_id \"Gain\"\r\n");

        _mockClient.Object.ResponseHandlers!.Invoke($"cv \"{GainName}\" \"-6.40dB\" -6.4 0.989744\r\n");

        Assert.Single(_dsp.GetOngoingIssues(), i => i.Key == "rejected-command:set Gain");
    }

    [Fact]
    public void Constructor_BeforeTheFirstConnect_ReportsNotConnectedNotError()
    {
        var client = new TestTcpClient();
        var dsp = Create(client);

        client.SetConnectionState(ConnectionState.Disconnected);

        Assert.Equal(CommunicationState.NotConnected, dsp.CommunicationState);
        Assert.DoesNotContain(dsp.GetOngoingIssues(), i => i.Key == CommunicationIssueKey);
    }

    [Fact]
    public void HandleConnectionState_GivenADisconnect_ReportsNotConnected()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = Create(client);
        client.ResponseHandlers!.Invoke(Status(DesignId));
        Assert.Equal(CommunicationState.Okay, dsp.CommunicationState);

        client.SetConnectionState(ConnectionState.Disconnected);

        Assert.Equal(CommunicationState.NotConnected, dsp.CommunicationState);
    }

    [Fact]
    public async Task Poll_GivenAnUnansweredStatusRequest_RaisesAMomentaryIssueAtTheNextPoll()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = new TestableQsysEcp(client, _time);

        await dsp.PollNow();
        Assert.Equal(1, Count(client, StatusRequest));
        Assert.DoesNotContain(dsp.GetIssues(), i => i.Key == QsysEcp.UnansweredStatusIssueKey);

        await dsp.PollNow();

        var issue = Assert.Single(dsp.GetIssues(), i => i.Key == QsysEcp.UnansweredStatusIssueKey);
        Assert.Equal(IssueStatus.Momentary, issue.Status);
        Assert.Equal(IssueSeverity.Minor, issue.Severity);
        Assert.Equal(0, client.Reconnects);
    }

    [Fact]
    public async Task Poll_GivenAnsweredStatusRequests_RaisesNothing()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = new TestableQsysEcp(client, _time);

        for (int i = 0; i < QsysEcp.MaxUnansweredStatusRequests + 1; i++)
        {
            await dsp.PollNow();
            client.ResponseHandlers!.Invoke(Status(DesignId));
        }

        Assert.Equal(QsysEcp.MaxUnansweredStatusRequests + 1, Count(client, StatusRequest));
        Assert.DoesNotContain(dsp.GetIssues(), i => i.Key == QsysEcp.UnansweredStatusIssueKey);
        Assert.Equal(0, client.Reconnects);
    }

    [Fact]
    public async Task Poll_GivenThreeMissedStatusReplies_ReportsNotRespondingAndReconnectsUntilTheCoreAnswers()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = new TestableQsysEcp(client, _time);

        for (int i = 0; i < QsysEcp.MaxUnansweredStatusRequests; i++)
            await dsp.PollNow();
        Assert.Equal(0, client.Reconnects);
        Assert.NotEqual(CommunicationState.NotResponding, dsp.CommunicationState);

        await dsp.PollNow();

        Assert.Equal(1, client.Reconnects);
        Assert.Equal(CommunicationState.NotResponding, dsp.CommunicationState);
        var issue = Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.UnansweredStatusIssueKey);
        Assert.Equal(IssueSeverity.Major, issue.Severity);

        await dsp.PollNow();
        client.ResponseHandlers!.Invoke(Status(DesignId));

        Assert.Equal(CommunicationState.Okay, dsp.CommunicationState);
        Assert.DoesNotContain(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.UnansweredStatusIssueKey);
        Assert.DoesNotContain(dsp.GetOngoingIssues(), i => i.Key == CommunicationIssueKey);
    }

    [Fact]
    public async Task Poll_GivenLoginRequiredReplies_DoesNotReconnect()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = new TestableQsysEcp(client, _time);

        for (int i = 0; i < QsysEcp.MaxUnansweredStatusRequests + 1; i++)
        {
            await dsp.PollNow();
            client.ResponseHandlers!.Invoke("login_required\r\n");
        }

        Assert.Equal(0, client.Reconnects);
        Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.LoginIssueKey);
    }

    [Fact]
    public async Task HandleResponse_GivenANewDesignId_RebuildsTheChangeGroups()
    {
        var (client, dsp) = await CreateConnectedDsp();
        await dsp.PollNow();
        client.ResponseHandlers!.Invoke(Status(DesignId));
        await dsp.PollNow();
        client.ResponseHandlers!.Invoke(Status(DesignId));
        Assert.Equal(1, Count(client, "cgc 1\n"));

        await dsp.PollNow();
        client.ResponseHandlers!.Invoke(Status(RedeployedDesignId));
        await UntilTheChangeGroupsAreBuiltTwice(client);

        Assert.Contains(dsp.Events, e => e.Info == $"Design redeployed: {DesignName} ({RedeployedDesignId})");
        Assert.All(ChangeGroupIds, id => Assert.Equal(2, Count(client, $"cgc {id}\n")));
        Assert.All(ChangeGroupIds, id => Assert.Equal(2, Count(client, $"cgclr {id}\n")));
        Assert.All(RegistrationSends.Where(s => s.StartsWith("cga ")), s => Assert.Equal(2, Count(client, s)));
        Assert.DoesNotContain(client.Sent, s => s.StartsWith("cgd "));
    }

    [Fact]
    public async Task HandleConnectionState_GivenAReconnect_DoesNotTreatTheNextDesignIdAsARedeploy()
    {
        var (client, dsp) = await CreateConnectedDsp();
        client.ResponseHandlers!.Invoke(Status(DesignId));

        client.SetConnectionState(ConnectionState.Disconnected);
        client.SetConnectionState(ConnectionState.Connected);
        await UntilTheChangeGroupsAreBuiltTwice(client);
        await dsp.PollNow();
        client.ResponseHandlers!.Invoke(Status(RedeployedDesignId));

        Assert.DoesNotContain(dsp.Events, e => e.Info.StartsWith("Design redeployed"));
        Assert.Equal(new DeviceDetail(DesignIdLabel, RedeployedDesignId), Detail(dsp, DesignIdLabel));
    }

    [Fact]
    public async Task HandleResponse_GivenBadChangeGroupHandles_RebuildsAtMostOncePerPollCycle()
    {
        var (client, dsp) = await CreateConnectedDsp();

        client.ResponseHandlers!.Invoke("bad_change_group_handle 2\r\n");
        Assert.Equal(1, Count(client, "cgc 1\n"));

        await dsp.PollNow();
        client.ResponseHandlers!.Invoke("bad_change_group_handle 2\r\nbad_change_group_handle 3\r\n");
        await UntilTheChangeGroupsAreBuiltTwice(client);

        Assert.Equal(2, Count(client, "cgc 1\n"));
        Assert.DoesNotContain(client.Sent, s => s.StartsWith("cgd "));
    }

    [Fact]
    public async Task HandleResponse_GivenTooManyChangeGroups_KeepsTheIssueUntilAStatusFollowsASuccessfulBuild()
    {
        var (client, dsp) = await CreateConnectedDsp();
        client.ResponseHandlers!.Invoke("too_many_change_groups\r\n");
        client.ResponseHandlers!.Invoke(Status(DesignId));

        Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.ChangeGroupsIssueKey);

        client.SetConnectionState(ConnectionState.Disconnected);
        client.SetConnectionState(ConnectionState.Connected);
        await UntilTheChangeGroupsAreBuiltTwice(client);
        client.ResponseHandlers!.Invoke(Status(DesignId));

        Assert.DoesNotContain(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.ChangeGroupsIssueKey);
    }

    [Fact]
    public void HandleResponse_GivenABadId_RaisesAnOngoingIssueCarryingTheRawLine_ResolvedWhenTheControlResponds()
    {
        const string reply = "bad_id \"Zone33BGMMute\"";
        _mockClient.Object.ResponseHandlers!.Invoke(reply);

        var issue = Assert.Single(_dsp.GetOngoingIssues(), i => i.Key == "bad-control:Zone33BGMMute");
        Assert.Equal(IssueStatus.Ongoing, issue.Status);
        Assert.Equal(IssueSeverity.Major, issue.Severity);
        Assert.Contains(reply, issue.Message);

        _mockClient.Object.ResponseHandlers!.Invoke("cv \"Zone33BGMMute\" \"unmuted\" 1 1");

        Assert.DoesNotContain(_dsp.GetOngoingIssues(), i => i.Key == "bad-control:Zone33BGMMute");
        Assert.Contains(_dsp.GetIssues(),
            i => i.Key == "bad-control:Zone33BGMMute" && i.Status == IssueStatus.Resolved);
    }

    [Fact]
    public void HandleResponse_GivenABatchResponse_ParsesEverythingCorrectly()
    {
        _dsp.AddControl(_stringValueHandler.Object, "Zone30BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone10BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone17BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone18BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone1BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone2BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone3BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone4BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone5BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone6BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone7BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone9BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone11BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone12BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone13BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone14BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone15BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone19BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone20BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone21BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone22BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone23BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone24BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone25BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone26BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone27BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone28BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone29BGMSelect");
        _dsp.AddControl(_stringValueHandler.Object, "Zone31BGMSelect");
        var response =
            "cv \"Zone30BGMSelect\" \"7\" 7 0.857143\ncv \"Zone10BGMSelect\" \"3\" 3 0.285714\ncv \"Zone17BGMSelect\" \"4\" 4 0.428571\ncv \"Zone18BGMSelect\" \"1\" 1 0\ncv \"Zone1BGMSelect\" \"1\" 1 0\ncv \"Zone2BGMSelect\" \"2\" 2 0.142857\ncv \"Zone3BGMSelect\" \"3\" 3 0.285714\ncv \"Zone4BGMSelect\" \"4\" 4 0.428571\ncv \"Zone5BGMSelect\" \"6\" 6 0.714286\ncv \"Zone6BGMSelect\" \"4\" 4 0.428571\ncv \"Zone7BGMSelect\" \"4\" 4 0.428571\ncv \"Zone9BGMSelect\" \"2\" 2 0.142857\ncv \"Zone11BGMSelect\" \"1\" 1 0\ncv \"Zone12BGMSelect\" \"2\" 2 0.142857\ncv \"Zone13BGMSelect\" \"1\" 1 0\ncv \"Zone14BGMSelect\" \"2\" 2 0.142857\ncv \"Zone15BGMSelect\" \"3\" 3 0.285714\ncv \"Zone19BGMSelect\" \"6\" 6 0.714286\ncv \"Zone20BGMSelect\" \"4\" 4 0.428571\ncv \"Zone21BGMSelect\" \"3\" 3 0.285714\ncv \"Zone22BGMSelect\" \"2\" 2 0.142857\ncv \"Zone23BGMSelect\" \"1\" 1 0\ncv \"Zone24BGMSelect\" \"6\" 6 0.714286\ncv \"Zone25BGMSelect\" \"4\" 4 0.428571\ncv \"Zone26BGMSelect\" \"4\" 4 0.428571\ncv \"Zone27BGMSelect\" \"4\" 4 0.428571\ncv \"Zone28BGMSelect\" \"4\" 4 0.428571\ncv \"Zone29BGMSelect\" \"4\" 4 0.428571\ncv \"Zone31BGMSelect\" \"6\" 6 0.71428\n";
        _mockClient.Object.ResponseHandlers!.Invoke(response);

        _stringValueHandler.Verify(x => x.Invoke("7"), Times.Once);
        _stringValueHandler.Verify(x => x.Invoke("3"), Times.Exactly(4));
        _stringValueHandler.Verify(x => x.Invoke("1"), Times.Exactly(5));
    }

    [Fact]
    public void AddControl_WhileDisconnected_SendsNoChangeGroupAddOrGet()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var dsp = Create(client);

        RegisterOneOfEachControl(dsp);

        Assert.DoesNotContain(client.Sent, IsChangeGroupAddOrGet);
    }

    [Fact]
    public async Task Connecting_AddsEachRegisteredControlToItsChangeGroupAndGetsItOnce()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var dsp = Create(client);
        RegisterOneOfEachControl(dsp);

        client.SetConnectionState(ConnectionState.Connected);
        await Wait.UntilAsync(_time, ChangeGroupSetupStep, () => client.Sent.Contains(LastConnectSend) && RegistrationSends.All(client.Sent.Contains),
            "the controls were never added and read after connecting");

        Assert.Equal(RegistrationSends.Order(), client.Sent.Where(IsChangeGroupAddOrGet).Order());
    }

    [Fact]
    public void AddControl_WhileConnected_SendsTheChangeGroupAddAndGetStraightAway()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = Create(client);

        RegisterOneOfEachControl(dsp);

        Assert.All(RegistrationSends, message => Assert.Contains(message, client.Sent));
    }

    [Fact]
    public void QsysVolumeOnlyControl_AddsOnlyTheLevelToAChangeGroup()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = Create(client);

        _ = new QsysVolumeOnlyControl("Program", LevelOnlyName, VolumeType.Speaker, dsp);

        Assert.Contains($"cga 1 \"{LevelOnlyName}\"\n", client.Sent);
        Assert.DoesNotContain(client.Sent, message => message.StartsWith("cga 2 "));
    }

    [Fact]
    public void QsysVolumeOnlyControl_UpdatesTheVolumeFromTheLevel()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var control = new QsysVolumeOnlyControl("Program", LevelOnlyName, VolumeType.Speaker, Create(client));

        client.ResponseHandlers!.Invoke($"cv \"{LevelOnlyName}\" \"-6.40dB\" -6.4 0.989744");

        Assert.Equal(98, control.Volume);
    }

    [Fact]
    public void QsysVolumeOnlyControl_SetLevel_SendsTheCommand()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var control = new QsysVolumeOnlyControl("Program", LevelOnlyName, VolumeType.Speaker, Create(client));

        control.SetLevel(34);

        Assert.Equal([$"csp \"{LevelOnlyName}\" 0.34\n"], client.Sent);
    }

    [Fact]
    public void QsysVolumeOnlyControl_MuteMethods_SendNothing()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var control = new QsysVolumeOnlyControl("Program", LevelOnlyName, VolumeType.Speaker, Create(client));

        control.SetAudioMute(MuteState.On);
        control.ToggleAudioMute();

        Assert.Empty(client.Sent);
    }

    [Fact]
    public void QsysMuteOnlyControl_AddsOnlyTheMuteToAChangeGroup()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Connected);
        var dsp = Create(client);

        _ = new QsysMuteOnlyControl("Privacy", MuteOnlyName, VolumeType.Microphone, dsp);

        Assert.Contains($"cga 2 \"{MuteOnlyName}\"\n", client.Sent);
        Assert.DoesNotContain(client.Sent, message => message.StartsWith("cga 1 "));
    }

    [Fact]
    public void QsysMuteOnlyControl_UpdatesTheMuteStateFromTheMute()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var control = new QsysMuteOnlyControl("Privacy", MuteOnlyName, VolumeType.Microphone, Create(client));

        client.ResponseHandlers!.Invoke($"cv \"{MuteOnlyName}\" \"muted\" 1 1");

        Assert.Equal(MuteState.On, control.MuteState);
    }

    [Fact]
    public void QsysMuteOnlyControl_SetAudioMute_SendsTheCommand()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var control = new QsysMuteOnlyControl("Privacy", MuteOnlyName, VolumeType.Microphone, Create(client));

        control.SetAudioMute(MuteState.On);

        Assert.Equal([$"css \"{MuteOnlyName}\" muted\n"], client.Sent);
    }

    [Fact]
    public void QsysMuteOnlyControl_LevelMethods_SendNothing()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var control = new QsysMuteOnlyControl("Privacy", MuteOnlyName, VolumeType.Microphone, Create(client));

        control.LevelUp(1);
        control.LevelDown(1);
        control.SetLevel(50);

        Assert.Empty(client.Sent);
    }

    [Fact]
    public void ClientDisconnectedOnRequest_ReportsNotAttempted_AndKeepsTheBadControlIssue()
    {
        var client = new TestTcpClient();
        var dsp = Create(client);
        client.ResponseHandlers?.Invoke("bad_id \"Zone33BGMMute\"");

        client.Disconnect();

        Assert.Equal(CommunicationState.NotAttempted, dsp.CommunicationState);
        var issue = Assert.Single(dsp.GetOngoingIssues());
        Assert.Equal("bad-control:Zone33BGMMute", issue.Key);
    }

    [Fact]
    public void CoreManager_Given10xObjectFirmware_ShowsTheNameAndBuild()
    {
        var coreManager = new TestRestClient();
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);

        var dsp = ConnectWithCoreManager(_time, coreManager);

        Assert.Equal(new DeviceDetail(FirmwareLabel, "10.4.0-2501.005"), Detail(dsp, FirmwareLabel));
        Assert.Equal(new DeviceDetail(SerialLabel, SerialNo), Detail(dsp, SerialLabel));
        Assert.Equal(new DeviceDetail(HardwareIdLabel, HardwareId), Detail(dsp, HardwareIdLabel));
    }

    [Fact]
    public void CoreManager_WithoutAUsername_ReadsTheCoreWithoutALogon()
    {
        var coreManager = new TestRestClient();
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);

        var dsp = ConnectWithCoreManager(_time, coreManager);

        var request = Assert.Single(coreManager.Requests);
        Assert.Equal(("GET", CoreInfoPath), (request.Method, request.Path));
        Assert.False(request.Headers.ContainsKey("Authorization"));
        Assert.Equal(new DeviceDetail(SerialLabel, SerialNo), Detail(dsp, SerialLabel));
    }

    [Fact]
    public void CoreManager_WithCredentials_LogsOnFirstThenReadsWithTheToken()
    {
        var coreManager = new TestRestClient();
        coreManager.Reply(LogonPath, HttpStatusCode.OK, TokenReply);
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);

        var dsp = ConnectWithCoreManager(_time, coreManager, Username, Password);

        Assert.Equal([("POST", LogonPath), ("GET", CoreInfoPath)],
            coreManager.Requests.Select(r => (r.Method, r.Path)));
        Assert.Equal($$"""{"username":"{{Username}}","password":"{{Password}}"}""", coreManager.Requests[0].Body);
        Assert.Equal("application/json", coreManager.Requests[0].Headers["Accept"]);
        Assert.False(coreManager.Requests[0].Headers.ContainsKey("Authorization"));
        Assert.Equal($"Bearer {Token}", coreManager.Requests[1].Headers["Authorization"]);
        Assert.Equal(new DeviceDetail(SerialLabel, SerialNo), Detail(dsp, SerialLabel));
        Assert.DoesNotContain(dsp.GetIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
    }

    [Fact]
    public void CoreManager_WithCredentials_ConnectsWithNoConnectionIssueOnTheRestClient()
    {
        var coreManager = new TestRestClient { RequiresAToken = true };
        coreManager.Reply(LogonPath, HttpStatusCode.OK, TokenReply);
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);

        _ = ConnectWithCoreManager(_time, coreManager, Username, Password);

        Assert.Empty(coreManager.GetIssues());
        Assert.Null(coreManager.ConnectionReason);
    }

    [Fact]
    public void CoreManager_GivenAWrongPassword_RaisesTheCredentialsRejectedConnectionIssue()
    {
        const string rejection = "{\"error\":\"invalid credentials\"}";
        var coreManager = new TestRestClient();
        coreManager.Reply(LogonPath, HttpStatusCode.Unauthorized, rejection);

        var dsp = ConnectWithCoreManager(_time, coreManager, Username, Password);

        Assert.Equal(ConnectionReasonCategory.CredentialsRejected, coreManager.ConnectionReason?.Category);
        Assert.Contains(coreManager.GetIssues(), i => i.Key == CommunicationClient.ConnectionIssueKey);
        Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
    }

    [Fact]
    public void CoreManager_OnTheNextConnect_ReadsWithTheSameToken()
    {
        var client = new TestTcpClient();
        var coreManager = new TestRestClient();
        coreManager.Reply(LogonPath, HttpStatusCode.OK, TokenReply);
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);
        _ = new QsysEcp(client, "Test", NeverPollMs, coreManager, Username, Password, _time);
        client.SetConnectionState(ConnectionState.Connected);

        client.SetConnectionState(ConnectionState.Disconnected);
        client.SetConnectionState(ConnectionState.Connected);

        Assert.Equal([("POST", LogonPath), ("GET", CoreInfoPath), ("GET", CoreInfoPath)],
            coreManager.Requests.Select(r => (r.Method, r.Path)));
        Assert.Equal($"Bearer {Token}", coreManager.Requests[2].Headers["Authorization"]);
    }

    [Fact]
    public void CoreManager_GivenTheKeptTokenRefused_LogsOnAgainAndReadsWithTheNewToken()
    {
        const string newToken = "token-def456";
        var client = new TestTcpClient();
        var coreManager = new TestRestClient();
        coreManager.Reply(LogonPath, HttpStatusCode.OK, TokenReply);
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);
        coreManager.Reply(CoreInfoPath, HttpStatusCode.Unauthorized, UnauthorisedBody);
        coreManager.Reply(LogonPath, HttpStatusCode.OK, $$"""{"token":"{{newToken}}"}""");
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);
        var dsp = new QsysEcp(client, "Test", NeverPollMs, coreManager, Username, Password, _time);
        client.SetConnectionState(ConnectionState.Connected);

        client.SetConnectionState(ConnectionState.Disconnected);
        client.SetConnectionState(ConnectionState.Connected);

        Assert.Equal([("POST", LogonPath), ("GET", CoreInfoPath), ("GET", CoreInfoPath), ("POST", LogonPath), ("GET", CoreInfoPath)],
            coreManager.Requests.Select(r => (r.Method, r.Path)));
        Assert.False(coreManager.Requests[3].Headers.ContainsKey("Authorization"));
        Assert.Equal($"Bearer {newToken}", coreManager.Requests[4].Headers["Authorization"]);
        Assert.DoesNotContain(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
    }

    [Fact]
    public void CoreManager_GivenA401WithoutCredentials_RaisesAnIssueWithTheRawReply()
    {
        var coreManager = new TestRestClient();
        coreManager.Reply(CoreInfoPath, HttpStatusCode.Unauthorized, UnauthorisedBody);

        var dsp = ConnectWithCoreManager(_time, coreManager);

        Assert.Single(coreManager.Requests);
        var issue = Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        Assert.Equal(
            $"Core Manager needs a login to give the firmware and serial number, and no username is set: GET https://{CoreManagerHost}{CoreInfoPath} answered HTTP 401 Unauthorized, body: {UnauthorisedBody}",
            issue.Message);
        Assert.Null(Detail(dsp, FirmwareLabel));
    }

    [Fact]
    public void CoreManager_GivenA404_ShowsItIsNotSupportedWithNoIssue()
    {
        const string body = "<html>Not Found</html>";
        var coreManager = new TestRestClient();
        coreManager.Reply(CoreInfoPath, HttpStatusCode.NotFound, body);

        var dsp = ConnectWithCoreManager(_time, coreManager);

        var notSupported = $"Not supported: GET https://{CoreManagerHost}{CoreInfoPath} answered HTTP 404 Not Found, body: {body}";
        Assert.Equal(new DeviceDetail(FirmwareLabel, notSupported, DetailTone.Normal), Detail(dsp, FirmwareLabel));
        Assert.Equal(new DeviceDetail(SerialLabel, notSupported, DetailTone.Normal), Detail(dsp, SerialLabel));
        Assert.Equal(new DeviceDetail(HardwareIdLabel, notSupported, DetailTone.Normal), Detail(dsp, HardwareIdLabel));
        Assert.Empty(dsp.GetIssues());
        Assert.NotEqual(CommunicationState.Error, dsp.CommunicationState);
    }

    [Fact]
    public void CoreManager_GivenA401AfterTheLogon_RaisesAnIssueAndStops()
    {
        var coreManager = new TestRestClient();
        coreManager.Reply(LogonPath, HttpStatusCode.OK, TokenReply);
        coreManager.Reply(CoreInfoPath, HttpStatusCode.Unauthorized, UnauthorisedBody);
        coreManager.Reply(LogonPath, HttpStatusCode.OK, TokenReply);
        coreManager.Reply(CoreInfoPath, HttpStatusCode.Unauthorized, UnauthorisedBody);

        var dsp = ConnectWithCoreManager(_time, coreManager, Username, Password);

        Assert.Equal([("POST", LogonPath), ("GET", CoreInfoPath)],
            coreManager.Requests.Select(r => (r.Method, r.Path)));
        var issue = Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        Assert.Equal(
            $"Core Manager refused the token from the logon as {Username}: GET https://{CoreManagerHost}{CoreInfoPath} answered HTTP 401 Unauthorized, body: {UnauthorisedBody}",
            issue.Message);
    }

    [Fact]
    public void CoreManager_GivenALogonReplyWithoutAToken_RaisesAnIssueWithTheRawReply()
    {
        const string reply = "{\"result\":\"ok\"}";
        var coreManager = new TestRestClient();
        coreManager.Reply(LogonPath, HttpStatusCode.OK, reply);

        var dsp = ConnectWithCoreManager(_time, coreManager, Username, Password);

        Assert.Single(coreManager.Requests);
        var issue = Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        Assert.Contains($"as {Username} has no token", issue.Message);
        Assert.Contains($"HTTP 200 OK, body: {reply}", issue.Message);
    }

    [Fact]
    public void CoreManager_GivenAServerError_RaisesAnIssueWithTheStatusAndBody()
    {
        const string body = "<html>Internal Server Error</html>";
        var coreManager = new TestRestClient();
        coreManager.Reply(CoreInfoPath, HttpStatusCode.InternalServerError, body);

        var dsp = ConnectWithCoreManager(_time, coreManager);

        Assert.Single(coreManager.Requests);
        var issue = Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        Assert.Equal(IssueSeverity.Minor, issue.Severity);
        Assert.Equal(
            $"Core Manager did not give the firmware and serial number: GET https://{CoreManagerHost}{CoreInfoPath} answered HTTP 500 Internal Server Error, body: {body}",
            issue.Message);
    }

    [Theory]
    [InlineData("<html>Core Manager</html>")]
    [InlineData("[\"9.0.1-2104.002\"]")]
    [InlineData("")]
    public void CoreManager_GivenAReplyThatIsNotAJsonObject_RaisesAnIssueWithTheRawBody(string body)
    {
        var coreManager = new TestRestClient();
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, body);

        var dsp = ConnectWithCoreManager(_time, coreManager);

        var issue = Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        Assert.Equal(
            $"Core Manager's reply is not a JSON object: GET https://{CoreManagerHost}{CoreInfoPath} answered HTTP 200 OK, body: {body}",
            issue.Message);
        Assert.Null(Detail(dsp, FirmwareLabel));
    }

    [Theory]
    [InlineData("10", "10")]
    [InlineData("[\"9.0.1\",\"2104\"]", "[\"9.0.1\",\"2104\"]")]
    [InlineData("{\"name\":\"10.4.0\"}", "{\"name\":\"10.4.0\"}")]
    [InlineData("{\"name\":\"10.4.0\",\"build\":2501}", "10.4.0-2501")]
    [InlineData("\"\"", "")]
    public void CoreManager_GivenAnUnknownFirmwareShape_ShowsTheRawValue(string firmware, string expected)
    {
        var coreManager = new TestRestClient();
        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, $$"""{"firmware":{{firmware}},"serialNo":12345,"serial":"{{HardwareId}}"}""");

        var dsp = ConnectWithCoreManager(_time, coreManager);

        Assert.Equal(new DeviceDetail(FirmwareLabel, expected), Detail(dsp, FirmwareLabel));
        Assert.Equal(new DeviceDetail(SerialLabel, "12345"), Detail(dsp, SerialLabel));
        Assert.Equal(new DeviceDetail(HardwareIdLabel, HardwareId), Detail(dsp, HardwareIdLabel));
    }

    [Fact]
    public void CoreManager_OnADesignRedeploy_ReadsTheCoreAgainAndClearsTheIssue()
    {
        var coreManager = new TestRestClient();
        coreManager.Reply(CoreInfoPath, HttpStatusCode.ServiceUnavailable, "starting");
        var client = new TestTcpClient();
        var dsp = new QsysEcp(client, "Test", NeverPollMs, coreManager, null, "", _time);
        client.SetConnectionState(ConnectionState.Connected);
        client.ResponseHandlers!.Invoke(Status(DesignId));
        Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);

        coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core10Reply);
        client.ResponseHandlers!.Invoke(Status(DesignId));
        Assert.Single(coreManager.Requests);
        client.ResponseHandlers!.Invoke(Status(RedeployedDesignId));

        Assert.Equal(2, coreManager.Requests.Count);
        Assert.DoesNotContain(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        Assert.Contains(dsp.GetIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey && i.Status == IssueStatus.Resolved);
        Assert.Equal(new DeviceDetail(SerialLabel, SerialNo), Detail(dsp, SerialLabel));
    }

    [Fact]
    public void CoreManager_WithoutARestClient_RaisesNothingAndShowsNothing()
    {
        var client = new TestTcpClient();
        var dsp = Create(client);

        client.SetConnectionState(ConnectionState.Connected);
        client.ResponseHandlers!.Invoke(Status(DesignId));
        client.ResponseHandlers!.Invoke(Status(RedeployedDesignId));

        Assert.DoesNotContain(dsp.GetIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        Assert.Null(Detail(dsp, FirmwareLabel));
        Assert.Null(Detail(dsp, SerialLabel));
        Assert.Null(Detail(dsp, HardwareIdLabel));
        Assert.Empty(dsp.Errors);
    }

    [Fact]
    public void RecallSnapshot_ThroughQsysDsp_LoadsTheSnapshotWithNoRamp()
    {
        var client = new TestTcpClient();
        QsysDsp dsp = Create(client);

        dsp.RecallSnapshot("RoomModes", 3);

        Assert.Equal(["ssl \"RoomModes\" 3 0\n"], client.Sent);
    }

    [Fact]
    public void RecallSnapshot_WithARampTime_LoadsTheSnapshotOverThatRamp()
    {
        var client = new TestTcpClient();
        var dsp = Create(client);

        dsp.RecallSnapshot("RoomModes", 3, 2);

        Assert.Equal(["ssl \"RoomModes\" 3 2\n"], client.Sent);
    }

    private QsysEcp Create(TcpClient client) => new(client, "Test", NeverPollMs, null, null, "", _time);

    private static QsysEcp ConnectWithCoreManager(TimeProvider time, TestRestClient coreManager, string? username = null, string password = "")
    {
        var client = new TestTcpClient();
        var dsp = new QsysEcp(client, "Test", NeverPollMs, coreManager, username, password, time);
        client.SetConnectionState(ConnectionState.Connected);
        return dsp;
    }

    private sealed record RestRequest(string Method, string Path, string Body, Dictionary<string, string> Headers);

    private class TestRestClient() : RestComms(CoreManagerHost, QsysEcp.CoreManagerPort, "Test")
    {
        private readonly Uri _baseUri = new($"{QsysEcp.CoreManagerProtocol}://{CoreManagerHost}:{QsysEcp.CoreManagerPort}");
        private readonly Dictionary<string, string> _headers = new();
        private readonly Dictionary<string, Queue<(HttpStatusCode Status, string Body)>> _replies = new();
        public readonly List<RestRequest> Requests = [];
        public bool RequiresAToken { get; init; }

        public void Reply(string path, HttpStatusCode status, string body)
        {
            if (!_replies.TryGetValue(path, out var replies))
                _replies[path] = replies = new Queue<(HttpStatusCode Status, string Body)>();
            replies.Enqueue((status, body));
        }

        public override void AddDefaultHeader(string key, string value) => _headers[key] = value;
        public override void RemoveDefaultHeader(string key) => _headers.Remove(key);
        public override Task Get(Uri? endpoint) => Respond(HttpMethod.Get, endpoint!, string.Empty);
        public override Task Get() => Task.CompletedTask;
        public override Task Post(Uri? endpoint, string payload, string contentType) => Respond(HttpMethod.Post, endpoint!, payload);
        public override Task Post(string payload, string contentType) => Task.CompletedTask;
        public override Task Put(Uri? endpoint, string content, string contentType) => Task.CompletedTask;
        public override Task Put(string content, string contentType) => Task.CompletedTask;
        public override void Send(string message) { }
        public override void Send(byte[] bytes) { }

        private Task Respond(HttpMethod method, Uri endpoint, string payload)
        {
            var request = new HttpRequestMessage(method, new Uri(_baseUri, endpoint));
            foreach (var (key, value) in _headers)
                request.Headers.TryAddWithoutValidation(key, value);
            Requests.Add(new RestRequest(method.Method, endpoint.OriginalString, payload, new Dictionary<string, string>(_headers)));
            if (RequiresAToken && endpoint.OriginalString == CoreInfoPath && !_headers.ContainsKey("Authorization"))
                return Answer(request, endpoint, HttpStatusCode.Unauthorized, UnauthorisedBody);
            if (!_replies.TryGetValue(endpoint.OriginalString, out var replies) || replies.Count == 0)
                return Task.CompletedTask;

            var (status, body) = replies.Dequeue();
            return Answer(request, endpoint, status, body);
        }

        private Task Answer(HttpRequestMessage request, Uri endpoint, HttpStatusCode status, string body)
        {
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                ReportConnectionFailure(ConnectionReasonCategory.CredentialsRejected,
                    $"{CoreManagerHost} rejected the credentials for {endpoint.OriginalString}: {(int)status}");
            else if ((int)status is >= 200 and < 300)
                ClearConnectionFailures();
            HttpResponseHandlers?.Invoke(new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent(body) });
            return Task.CompletedTask;
        }
    }

    private void RegisterOneOfEachControl(QsysEcp dsp)
    {
        dsp.AddControl(_volumeLevelHandler.Object, GainName);
        dsp.AddControl(_muteStateHandler.Object, MuteName);
        dsp.AddControl(_stringValueHandler.Object, StringName);
        dsp.AddMonitor(_monitorHandler.Object, MeterName);
    }

    private async Task<(TestTcpClient Client, TestableQsysEcp Dsp)> CreateConnectedDsp()
    {
        var client = new TestTcpClient();
        client.SetConnectionState(ConnectionState.Disconnected);
        var dsp = new TestableQsysEcp(client, _time);
        RegisterOneOfEachControl(dsp);
        client.SetConnectionState(ConnectionState.Connected);
        await Wait.UntilAsync(_time, ChangeGroupSetupStep, () => client.Sent.Contains(LastConnectSend), "the change groups were never built");
        return (client, dsp);
    }

    private Task UntilTheChangeGroupsAreBuiltTwice(TestTcpClient client) =>
        Wait.UntilAsync(_time, ChangeGroupSetupStep, () => Count(client, LastConnectSend) == 2, "the change groups were never rebuilt");

    private class TestableQsysEcp(TcpClient client, TimeProvider time) : QsysEcp(client, "Test", NeverPollMs, null, null, "", time)
    {
        public Task PollNow() => Poll(CancellationToken.None);
    }

    private static string Status(string designId, int isPrimary = 1, int isActive = 1) =>
        $"sr \"{DesignName}\" \"{designId}\" {isPrimary} {isActive}\r\n";

    private static DeviceDetail? Detail(QsysEcp dsp, string label) => dsp.Details.SingleOrDefault(d => d.Label == label);

    private static int Count(TestTcpClient client, string message) => client.Sent.Count(s => s == message);

    private static bool IsChangeGroupAddOrGet(string message) => message.StartsWith("cga ") || message.StartsWith("cg ");

    private class GetFailingTcpClient : TestTcpClient
    {
        public override void Send(string message)
        {
            base.Send(message);
            if (message.StartsWith("cg "))
                throw new IOException("Oh No!");
        }
    }

    [Collection(LoggerFactoryCollection.Name)]
    public class LogTest
    {
        private readonly FakeTimeProvider _time = new();
        private readonly Mock<VolumeLevelHandler> _volumeLevelHandler = new();

        [Fact]
        public void HandleResponse_GivenAnUnparsedControlValue_LogsItAndHandlesTheNextLine()
        {
            var logs = new ScopeCapturingLoggerFactory();
            var client = new TestTcpClient();
            var dsp = Logged.Create(logs, () => new QsysEcp(client, "Test", NeverPollMs, null, null, "", _time));
            dsp.AddControl(_volumeLevelHandler.Object, GainName);

            client.ResponseHandlers!.Invoke($"cv \"gai \ncv \"{GainName}\" \"-6.40dB\" -6.4 0.989744\n");

            Assert.Equal(98, dsp.GetLevel(GainName));
            Assert.Contains(logs.Logs, x => x.Message == "Unparsed control value: cv \"gai ");
            Assert.Empty(dsp.Errors);
        }

        [Fact]
        public void Commands_GivenAnUnknownControl_SendNothingAndLogTheValues()
        {
            var logs = new ScopeCapturingLoggerFactory();
            var client = new TestTcpClient();
            var dsp = Logged.Create(logs, () => new QsysEcp(client, "Test", NeverPollMs, null, null, "", _time));

            dsp.LevelUp(UnknownControl, 3);
            dsp.LevelDown(UnknownControl, 2);
            dsp.ToggleAudioMute(UnknownControl);

            Assert.Empty(client.Sent);
            Assert.Contains(logs.Logs, x => x.Message == $"Unknown level {UnknownControl}, not raising it by 3");
            Assert.Contains(logs.Logs, x => x.Message == $"Unknown level {UnknownControl}, not lowering it by 2");
            Assert.Contains(logs.Logs, x => x.Message == $"Unknown mute {UnknownControl}, not toggling it");
        }

        [Fact]
        public void AddControl_GivenABlankName_LogsTheRawName()
        {
            var logs = new ScopeCapturingLoggerFactory();
            var dsp = Logged.Create(logs, () => new QsysEcp(new TestTcpClient(), "Test", NeverPollMs, null, null, "", _time));

            dsp.AddControl(_volumeLevelHandler.Object, BlankControlName);

            Assert.Contains(logs.Logs, x => x.Level == LogLevel.Warning
                                            && x.Message == "The level control name \"\" is blank, so it is not sent to the Core (blank control 1)");
        }

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        public void Sets_GivenABlankName_SendNothingAndLogTheRawName(string blankName)
        {
            var logs = new ScopeCapturingLoggerFactory();
            var client = new TestTcpClient();
            var dsp = Logged.Create(logs, () => new QsysEcp(client, "Test", NeverPollMs, null, null, "", _time));

            dsp.SetLevel(blankName, 40);
            dsp.SetAudioMute(blankName, MuteState.On);
            dsp.SetValue(blankName, "3");

            Assert.Empty(client.Sent);
            Assert.Contains(logs.Logs, x => x.Level == LogLevel.Warning && x.Message == $"Not setting the blank level control name \"{blankName}\" to 40");
            Assert.Contains(logs.Logs, x => x.Level == LogLevel.Warning && x.Message == $"Not setting the blank mute control name \"{blankName}\" to On");
            Assert.Contains(logs.Logs, x => x.Level == LogLevel.Warning && x.Message == $"Not setting the blank string control name \"{blankName}\" to 3");
            Assert.Empty(dsp.GetIssues());
        }

        [Fact]
        public void Gets_GivenAnUnknownControl_ReturnTheDefaultAndLog()
        {
            var logs = new ScopeCapturingLoggerFactory();
            var dsp = Logged.Create(logs, () => new QsysEcp(new TestTcpClient(), "Test", NeverPollMs, null, null, "", _time));

            Assert.Equal(0, dsp.GetLevel(UnknownControl));
            Assert.Equal(MuteState.Unknown, dsp.GetAudioMute(UnknownControl));
            Assert.Equal("", dsp.GetValue(UnknownControl));
            Assert.Contains(logs.Logs, x => x.Message == $"Unknown level {UnknownControl}, returning 0");
            Assert.Contains(logs.Logs, x => x.Message == $"Unknown mute {UnknownControl}, returning Unknown");
            Assert.Contains(logs.Logs, x => x.Message == $"Unknown string {UnknownControl}, returning an empty value");
        }

        [Fact]
        public async Task GetAllControlStates_GivenAFailingSend_GivesUpAfterThreeAttempts()
        {
            var logs = new ScopeCapturingLoggerFactory();
            var client = new GetFailingTcpClient();
            var dsp = Logged.Create(logs, () => new QsysEcp(client, "Test", NeverPollMs, null, null, "", _time));
            dsp.AddControl(_volumeLevelHandler.Object, GainName);

            dsp.GetAllControlStates();
            await Wait.UntilAsync(_time, ControlStatesRetryDelay,
                () => logs.Logs.Any(x => x.Message == $"Gave up getting the control states after {ControlStateAttempts} attempts"),
                "the control state reads never gave up");

            Assert.Equal(ControlStateAttempts, Count(client, $"cg \"{GainName}\"\n"));
            Assert.Equal(ControlStateAttempts, dsp.Errors.Count);
        }

        [Fact]
        public void CoreManager_Given9xStringFirmware_ShowsItAsReceived()
        {
            var logs = new ScopeCapturingLoggerFactory();
            var coreManager = new TestRestClient();
            coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, Core9Reply);

            var dsp = Logged.Create(logs, () => ConnectWithCoreManager(_time, coreManager));

            Assert.Equal(new DeviceDetail(FirmwareLabel, "9.0.1-2104.002"), Detail(dsp, FirmwareLabel));
            Assert.Equal(new DeviceDetail(HardwareIdLabel, HardwareId), Detail(dsp, HardwareIdLabel));
            Assert.Null(Detail(dsp, SerialLabel));
            Assert.Contains(logs.Logs, x => x.Level == LogLevel.Warning && x.Message == $"Core Manager's reply has no serialNo: {Core9Reply}");
            Assert.DoesNotContain(dsp.GetIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        }

        [Fact]
        public void CoreManager_GivenARejectedLogon_RaisesAnIssueWithTheUsernameButNotThePassword()
        {
            const string rejection = "{\"error\":\"invalid credentials\"}";
            var logs = new ScopeCapturingLoggerFactory();
            var coreManager = new TestRestClient();
            coreManager.Reply(LogonPath, HttpStatusCode.Unauthorized, rejection);

            var dsp = Logged.Create(logs, () => ConnectWithCoreManager(_time, coreManager, Username, Password));

            Assert.Equal([("POST", LogonPath)], coreManager.Requests.Select(r => (r.Method, r.Path)));
            var issue = Assert.Single(dsp.GetOngoingIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
            Assert.Equal(
                $"Core Manager rejected the logon as {Username}: POST https://{CoreManagerHost}{LogonPath} answered HTTP 401 Unauthorized, body: {rejection}",
                issue.Message);
            Assert.Contains(logs.Logs, x => x.Message == issue.Message);
            Assert.DoesNotContain(logs.Logs, x => x.Message.Contains(Password));
            Assert.DoesNotContain(Password, issue.Message);
        }

        [Fact]
        public void CoreManager_GivenAReplyWithNoKnownFields_WarnsWithTheRawBodyAndShowsNothing()
        {
            const string body = "{\"status\":{\"name\":\"OK\"}}";
            var logs = new ScopeCapturingLoggerFactory();
            var coreManager = new TestRestClient();
            coreManager.Reply(CoreInfoPath, HttpStatusCode.OK, body);

            var dsp = Logged.Create(logs, () => ConnectWithCoreManager(_time, coreManager));

            Assert.Null(Detail(dsp, FirmwareLabel));
            Assert.Null(Detail(dsp, SerialLabel));
            Assert.Null(Detail(dsp, HardwareIdLabel));
            Assert.Contains(logs.Logs, x => x.Level == LogLevel.Warning && x.Message == $"Core Manager's reply has no firmware: {body}");
            Assert.Contains(logs.Logs, x => x.Level == LogLevel.Warning && x.Message == $"Core Manager's reply has no serialNo: {body}");
            Assert.Contains(logs.Logs, x => x.Level == LogLevel.Warning && x.Message == $"Core Manager's reply has no hardwareId or serial: {body}");
            Assert.DoesNotContain(dsp.GetIssues(), i => i.Key == QsysEcp.CoreManagerIssueKey);
        }
    }
}
