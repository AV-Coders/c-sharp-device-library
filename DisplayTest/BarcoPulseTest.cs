using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AVCoders.Core;
using AVCoders.Core.Tests;
using AVCoders.MediaPlayer;
using Microsoft.Extensions.Time.Testing;

namespace AVCoders.Display.Tests;

public class BarcoPulseTest
{
    // Carried from the old CHES test, source not recorded. The ids are the CHES driver's fixed ids; WithId substitutes this driver's.
    private const string CarriedSubscribeAck = """{"jsonrpc":"2.0","id":1,"result":true}""";
    private const string CarriedHdmiSeed = """{"jsonrpc":"2.0","id":11,"result":{"active":true,"name":"3840x2160@30 Hz","vertical_total":2250,"horizontal_total":4400,"vertical_resolution":2160,"horizontal_resolution":3840,"vertical_sync_width":10,"vertical_front_porch":8,"vertical_back_porch":72,"horizontal_sync_width":88,"horizontal_front_porch":176,"horizontal_back_porch":296,"horizontal_frequency":67512.827437213,"vertical_frequency":30.005701083,"pixel_rate":297056440,"scan":"Progressive","bits_per_component":8,"color_space":"RGB","signal_range":"16-235","chroma_sampling":"4:4:4","gamma_type":"POWER","color_primaries":"REC709","mastering_luminance":-1.0,"content_aspect_ratio":"16:9","content_type":"Unknown","is_stereo":false,"stereo_mode":"None"}}""";
    private const string CarriedSdiSeed = """{"jsonrpc":"2.0","id":12,"result":{"active":false,"name":"","vertical_total":0,"horizontal_total":0,"vertical_resolution":0,"horizontal_resolution":0,"vertical_sync_width":0,"vertical_front_porch":0,"vertical_back_porch":0,"horizontal_sync_width":0,"horizontal_front_porch":0,"horizontal_back_porch":0,"horizontal_frequency":0.0,"vertical_frequency":0.0,"pixel_rate":0,"scan":"Progressive","bits_per_component":0,"color_space":"RGB","signal_range":"0-255","chroma_sampling":"4:4:4","gamma_type":"POWER","color_primaries":"REC709","mastering_luminance":-1.0,"content_aspect_ratio":"Unknown","content_type":"Unknown","is_stereo":false,"stereo_mode":"None"}}""";
    private const string CarriedStateSeed = """{"jsonrpc":"2.0","id":13,"result":"on"}""";
    private const string CarriedSourceSeed = """{"jsonrpc":"2.0","id":14,"result":"HDMI"}""";
    private const string CarriedSourceBlank = """{"jsonrpc":"2.0","method":"property.changed","params":{"property":[{"image.window.main.source":""}]}}""";
    private const string CarriedSourceHdmi = """{"jsonrpc":"2.0","method":"property.changed","params":{"property":[{"image.window.main.source":"HDMI"}]}}""";
    private const string CarriedHdmiDrop = """{"jsonrpc":"2.0","method":"property.changed","params":{"property":[{"image.connector.hdmi.detectedsignal":{"active":false,"name":"","vertical_total":0,"horizontal_total":0,"vertical_resolution":0,"horizontal_resolution":0,"vertical_sync_width":0,"vertical_front_porch":0,"vertical_back_porch":0,"horizontal_sync_width":0,"horizontal_front_porch":0,"horizontal_back_porch":0,"horizontal_frequency":0.0,"vertical_frequency":0.0,"pixel_rate":0,"scan":"Progressive","bits_per_component":0,"color_space":"RGB","signal_range":"0-255","chroma_sampling":"4:4:4","gamma_type":"POWER","color_primaries":"REC709","mastering_luminance":-1.0,"content_aspect_ratio":"Unknown","content_type":"Unknown","is_stereo":false,"stereo_mode":"None"}}]}}""";

    // The user's captures from the Auditorium projector, as their logging tool showed them: the terminators weren't visible there.
    private const string CapturedAccessError = """{"jsonrpc":"2.0","id":2,"error":{"code":-32001,"message":"Access permission error"}}""";
    private const string CapturedStateOn = """{"jsonrpc":"2.0","id":22,"result":"on"}""";

    // From TDE9599_02, the F80 reference guide (authenticate p.6, property.set p.8, system.poweron p.20), compacted onto one line with the key
    // order kept: not captures.
    private const string GuidePassCodeAccepted = """{"jsonrpc":"2.0","result":true,"id":1}""";
    private const string GuideSetAccepted = """{"jsonrpc":"2.0","result":true,"id":3}""";
    private const string GuidePowerAccepted = """{"jsonrpc":"2.0","result":null,"id":3}""";

    // Invented: not captured from a projector. Check each against the device.
    private const string InventedPassCodeRefused = """{"jsonrpc":"2.0","id":1,"error":{"code":-32002,"message":"Authentication failed"}}""";
    private const string InventedPassCodeFalse = """{"jsonrpc":"2.0","result":false,"id":1}""";
    private const string InventedPassCodeNull = """{"jsonrpc":"2.0","result":null,"id":1}""";
    private const string InventedPassCodeNoResult = """{"jsonrpc":"2.0","id":1}""";
    private const string InventedInvalidParams = """{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"Invalid params"}}""";
    private const string InventedStateStandby = """{"jsonrpc":"2.0","id":1,"result":"standby"}""";
    private const string InventedNotJson = "garbage that is not json\r\n";

    private const int PassCode = 98765;
    private const string SourceSetAccessIssue = "access-permission-property.set image.window.main.source";
    private const string PowerOnAccessIssue = "access-permission-system.poweron";
    private const string PowerRejectedIssue = "rejected-command:power";
    private const string SubscribeRejectedIssue = "rejected-command:subscribe";
    private const string StateReadAccessIssue = "access-permission-property.get system.state";
    private const string SubscribeAccessIssue = "access-permission-property.subscribe";

    private static readonly string[] ConnectCommands =
    [
        """{"jsonrpc":"2.0","method":"property.subscribe","params":{"property":["image.connector.sdi.detectedsignal","image.connector.hdmi.detectedsignal","system.state","image.window.main.source"]},"id":1}""",
        """{"jsonrpc":"2.0","method":"property.get","params":{"property":"image.connector.sdi.detectedsignal"},"id":2}""",
        """{"jsonrpc":"2.0","method":"property.get","params":{"property":"image.connector.hdmi.detectedsignal"},"id":3}""",
        """{"jsonrpc":"2.0","method":"property.get","params":{"property":"system.state"},"id":4}""",
        """{"jsonrpc":"2.0","method":"property.get","params":{"property":"image.window.main.source"},"id":5}""",
        """{"jsonrpc":"2.0","method":"property.subscribe","params":{"property":["environment.alarmstate","illumination.state"]},"id":6}""",
        """{"jsonrpc":"2.0","method":"property.get","params":{"property":"environment.alarmstate"},"id":7}""",
        """{"jsonrpc":"2.0","method":"property.get","params":{"property":"illumination.state"},"id":8}"""
    ];

    private readonly FakeTimeProvider _time = new();
    private readonly TestClient _client = new();
    private readonly BarcoPulse _projector;

    public BarcoPulseTest()
    {
        _projector = new BarcoPulse(_client, "Projector", Input.Hdmi1, null, null, _time);
    }

    private BarcoPulse WithPassCode(TestClient client) => new(client, "Projector", Input.Hdmi1, PassCode, null, _time);

    private static string WithId(string reply, int id) => Regex.Replace(reply, "\"id\":\\d+", $"\"id\":{id}");

    private static string Seed =>
        WithId(CarriedSubscribeAck, 1) + WithId(CarriedSdiSeed, 2) + WithId(CarriedHdmiSeed, 3) + WithId(CarriedStateSeed, 4) + WithId(CarriedSourceSeed, 5);

    private static List<JsonObject> RequestsOf(TestClient client)
    {
        lock (client.Sent)
            return [..client.Sent.Select(sent => (JsonObject)JsonNode.Parse(sent)!)];
    }

    private static readonly string[] ConnectMethods =
    [
        "property.subscribe", "property.get", "property.get", "property.get", "property.get", "property.subscribe", "property.get", "property.get"
    ];

    // Invented in the shapes of the Pulse API reference guide v1.7 (system.* p.121-125, environment.alarmstate p.44-45, illumination.state p.28 and
    // p.48, statistics.listcounters p.183, environment.getalarminfo p.138, keydispatcher.sendclickevent p.164): not captured. Check each against the device.
    private const string InventedModel = """{"jsonrpc":"2.0","id":1,"result":"F80-4K9"}""";
    private const string InventedSerial = """{"jsonrpc":"2.0","id":1,"result":"2590123456"}""";
    private const string InventedArticle = """{"jsonrpc":"2.0","id":1,"result":"R9008XXX"}""";
    private const string InventedFirmware = """{"jsonrpc":"2.0","id":1,"result":"1.9.12"}""";
    private const string InventedAlarmOk = """{"jsonrpc":"2.0","id":1,"result":"Ok"}""";
    private const string InventedAlarmWarning = """{"jsonrpc":"2.0","id":1,"result":"Warning"}""";
    private const string InventedIlluminationOff = """{"jsonrpc":"2.0","id":1,"result":"Off"}""";
    private const string InventedEmptyText = """{"jsonrpc":"2.0","id":1,"result":""}""";
    private const string InventedCounters =
        """{"jsonrpc":"2.0","id":1,"result":[{"name":"Projector runtime","value":1234,"unit":"hours"},{"name":"Power cycles","value":56,"unit":"number"}]}""";
    private const string InventedAlarmInfo =
        """{"jsonrpc":"2.0","id":1,"result":[{"severity":"Warning","timestamp":"2026-12-01T10:00:00","source":"Fan 3","description":"Speed below limit","custommessage":""},{"severity":"Alert","timestamp":"2026-12-01T10:01:00","source":"Laser bank 2","description":"Temperature high","custommessage":"Check the filter"}]}""";
    private const string InventedNoAlarms = """{"jsonrpc":"2.0","id":1,"result":[]}""";
    private const string InventedNoResult = """{"jsonrpc":"2.0","id":1}""";

    private const int AlarmStateReadId = 7;
    private const int FirstCommandId = 9;
    private const string NotReadYet = "Not read yet: read while the projector is off";
    private const string ModelRead = "property.get system.modelname";
    private const string SerialRead = "property.get system.serialnumber";
    private const string ArticleRead = "property.get system.articlenumber";
    private const string FirmwareRead = "property.get system.firmwareversion";
    private const string CountersRead = "statistics.listcounters";
    private static readonly TimeSpan PollStep = TimeSpan.FromSeconds(23);

    private static string LiveDetailReplies(int firstId) =>
        WithId(CarriedSubscribeAck, firstId) + WithId(InventedAlarmOk, firstId + 1) + WithId(InventedIlluminationOff, firstId + 2);

    private void AnswerEveryPolledRead()
    {
        _client.Replies[ModelRead] = InventedModel;
        _client.Replies[SerialRead] = InventedSerial;
        _client.Replies[ArticleRead] = InventedArticle;
        _client.Replies[FirmwareRead] = InventedFirmware;
        _client.Replies[CountersRead] = InventedCounters;
    }

    private void ConnectWhileOff()
    {
        _client.SetState(ConnectionState.Connected);
        _client.Receive(WithId(CarriedSubscribeAck, 1) + StateChanged("standby") + LiveDetailReplies(6));
        lock (_client.Sent)
            _client.Sent.Clear();
    }

    private static string SubjectOf(JsonObject request) =>
        request["params"]?["property"] is JsonValue property ? $"{request["method"]} {property}" : request["method"]!.ToString();

    private int TimesSent(string subject) => RequestsOf(_client).Count(request => SubjectOf(request) == subject);

    private Task UntilSent(string subject, int times) =>
        Wait.UntilAsync(_time, PollStep, () => TimesSent(subject) >= times, $"{subject} was sent fewer than {times} times");

    private async Task UntilTheFirstOffPollIsAnswered()
    {
        await UntilSent(CountersRead, 1);
        await Wait.UntilAsync(() => Detail("Power cycles") == "56", "The counters reply, the first Off poll's last, was not handled");
    }

    private int StateSubscribeId() =>
        (int)RequestsOf(_client).Last(request => request["method"]!.ToString() == "property.subscribe"
            && request["params"]!["property"]!.AsArray().Any(property => property!.ToString() == "system.state"))["id"]!;

    private static List<string> MethodsOf(TestClient client) => [..RequestsOf(client).Select(request => request["method"]!.ToString())];

    private static int IdOf(TestClient client, string method, string? property = null) =>
        (int)RequestsOf(client).Last(request => request["method"]!.ToString() == method
            && (property == null || request["params"]?["property"]?.ToString() == property))["id"]!;

    private int IdOf(string method, string? property = null) => IdOf(_client, method, property);

    // Invented: property.changed messages built in the shape of the carried ones, not captured.
    private static string Changed(string property, string value) =>
        $$$"""{"jsonrpc":"2.0","method":"property.changed","params":{"property":[{"{{{property}}}":{{{value}}}}]}}""";

    private static string StateChanged(string state) => Changed("system.state", $"\"{state}\"");

    private static string SourceChanged(string source) => Changed("image.window.main.source", $"\"{source}\"");

    private string? Detail(string label) => _projector.Details.SingleOrDefault(x => x.Label == label)?.Value;

    private void ConnectAndSeed()
    {
        _client.SetState(ConnectionState.Connected);
        _client.Receive(Seed);
        _client.Sent.Clear();
    }

    private string RejectPowerOn()
    {
        _projector.PowerOn();
        var rejection = WithId(InventedInvalidParams, IdOf("system.poweron"));
        _client.Receive(rejection);
        return rejection;
    }

    private static string AuditTarget() => $"BarcoPulse-{Guid.NewGuid()}";

    private static AuditOutcome OutcomeOn(string target) =>
        Assert.Single(Assert.Single(Audit.GetEntries(), entry => entry.Target == target).Outcomes);

    private static Issue? OngoingIssue(BarcoPulse projector, string key) =>
        projector.GetOngoingIssues().SingleOrDefault(issue => issue.Key == key);

    [Fact]
    public void ClientNotConnected_SendsNothing()
    {
        _client.SetState(ConnectionState.Connecting);
        _client.SetState(ConnectionState.Disconnected);

        Assert.Empty(_client.Sent);
    }

    [Fact]
    public void Connect_WithNoPassCode_SubscribesThenReadsEachProperty()
    {
        _client.SetState(ConnectionState.Connected);

        Assert.Equal(ConnectCommands, _client.Sent);
    }

    [Fact]
    public void Construct_ClientAlreadyConnected_SubscribesAndReads()
    {
        var client = new TestClient();
        client.SetState(ConnectionState.Connected);

        _ = new BarcoPulse(client, "Projector", Input.Hdmi1, null, null, _time);

        Assert.Equal(ConnectCommands, client.Sent);
    }

    [Fact]
    public void Reconnect_SubscribesAndReadsAgain_WithNewIds()
    {
        _client.SetState(ConnectionState.Connected);
        _client.SetState(ConnectionState.Disconnected);
        _client.Sent.Clear();

        _client.SetState(ConnectionState.Connected);

        Assert.Equal(ConnectMethods, MethodsOf(_client));
        Assert.Equal(Enumerable.Range(9, 8), RequestsOf(_client).Select(request => (int)request["id"]!));
    }

    [Fact]
    public void PassCode_IsSentFirstOnConnect_ThenTheSubscribeAndReads_MaskedInTheRequestLog()
    {
        var client = new TestClient();
        _ = WithPassCode(client);

        client.SetState(ConnectionState.Connected);

        Assert.Equal("""{"jsonrpc":"2.0","method":"authenticate","params":{"code":98765},"id":1}""", client.Sent[0]);
        Assert.Equal(["authenticate", ..ConnectMethods], MethodsOf(client));
        Assert.Equal("""{"jsonrpc":"2.0","method":"authenticate","params":{"code":"***"},"id":1}""", client.Logged[0]);
    }

    [Fact]
    public void PassCode_AnsweredTrue_RaisesNoIssue()
    {
        var client = new TestClient();
        var projector = WithPassCode(client);
        client.SetState(ConnectionState.Connected);

        client.Receive(GuidePassCodeAccepted);

        Assert.Empty(projector.GetIssues());
        Assert.Equal(CommunicationState.Okay, projector.CommunicationState);
    }

    [Theory]
    [InlineData(InventedPassCodeFalse)]
    [InlineData(InventedPassCodeNull)]
    [InlineData(InventedPassCodeNoResult)]
    public void PassCode_AnsweredWithAnythingButTrue_RaisesACriticalPassCodeIssue(string answer)
    {
        var client = new TestClient();
        var projector = WithPassCode(client);
        client.SetState(ConnectionState.Connected);

        client.Receive(answer);

        var issue = OngoingIssue(projector, BarcoPulse.PassCodeIssueKey);
        Assert.Equal((IssueSeverity.Critical, $"The projector refused the pass code: {answer}"), (issue?.Severity, issue?.Message));
    }

    [Fact]
    public void PassCode_AnsweredWithAnError_RaisesTheIssue_AndRecordsRejected()
    {
        var client = new TestClient();
        var projector = WithPassCode(client);
        var target = AuditTarget();
        Trigger.Start();
        Audit.Record(target, "Connect");
        client.SetState(ConnectionState.Connected);

        client.Receive(InventedPassCodeRefused);

        var issue = OngoingIssue(projector, BarcoPulse.PassCodeIssueKey);
        Assert.Equal((IssueSeverity.Critical, $"The projector refused the pass code: {InventedPassCodeRefused}"), (issue?.Severity, issue?.Message));
        Assert.Equal((AuditOutcomeKind.Rejected, $"authenticate answered {InventedPassCodeRefused}"), (OutcomeOn(target).Kind, OutcomeOn(target).Detail));
    }

    [Fact]
    public void PassCode_Unanswered_RaisesTheIssue_AndRecordsNoReply()
    {
        var client = new TestClient();
        var projector = WithPassCode(client);
        var target = AuditTarget();
        Trigger.Start();
        Audit.Record(target, "Connect");
        client.SetState(ConnectionState.Connected);
        client.Receive(WithId(CarriedSubscribeAck, 2) + WithId(CarriedSdiSeed, 3) + WithId(CarriedHdmiSeed, 4) + WithId(CarriedStateSeed, 5)
                       + WithId(CarriedSourceSeed, 6) + LiveDetailReplies(7));

        _time.Advance(BarcoPulse.ReplyTimeout);

        var issue = OngoingIssue(projector, BarcoPulse.PassCodeIssueKey);
        Assert.Equal((IssueSeverity.Critical, "The projector did not answer the pass code within 5 s"), (issue?.Severity, issue?.Message));
        Assert.Equal((AuditOutcomeKind.NoReply, "No reply to authenticate within 5 s"), (OutcomeOn(target).Kind, OutcomeOn(target).Detail));
    }

    [Theory]
    [InlineData(ConnectionState.Disconnected)]
    [InlineData(ConnectionState.Connecting)]
    public void PassCode_UnansweredBeforeAReconnect_RaisesNoIssue(ConnectionState between)
    {
        var client = new TestClient();
        var projector = WithPassCode(client);
        client.SetState(ConnectionState.Connected);
        client.SetState(between);
        _time.Advance(TimeSpan.FromSeconds(1));
        client.SetState(ConnectionState.Connected);
        client.Receive(WithId(GuidePassCodeAccepted, IdOf(client, "authenticate")));

        _time.Advance(BarcoPulse.ReplyTimeout);

        Assert.Null(OngoingIssue(projector, BarcoPulse.PassCodeIssueKey));
    }

    [Fact]
    public void PassCode_AcceptedOnALaterConnection_ClearsTheIssue()
    {
        var client = new TestClient();
        var projector = WithPassCode(client);
        client.SetState(ConnectionState.Connected);
        client.Receive(InventedPassCodeRefused);
        client.SetState(ConnectionState.Disconnected);
        client.SetState(ConnectionState.Connected);

        client.Receive(WithId(GuidePassCodeAccepted, IdOf(client, "authenticate")));

        Assert.Null(OngoingIssue(projector, BarcoPulse.PassCodeIssueKey));
    }

    [Fact]
    public void Commands_AreSentByteForByte_EachWithItsOwnId()
    {
        ConnectAndSeed();

        _projector.PowerOn();
        _projector.PowerOff();
        _projector.SetInput(Input.Hdmi1);
        _projector.SetInput(Input.Sdi);

        Assert.Equal(
        [
            """{"jsonrpc":"2.0","method":"system.poweron","id":9}""",
            """{"jsonrpc":"2.0","method":"system.poweroff","id":10}""",
            """{"jsonrpc":"2.0","method":"property.set","params":{"property":"image.window.main.source","value":"HDMI"},"id":11}""",
            """{"jsonrpc":"2.0","method":"property.set","params":{"property":"image.window.main.source","value":"SDI"},"id":12}"""
        ], _client.Sent);
    }

    [Fact]
    public void CapturedAccessError_RecordsRejected_AndRaisesACriticalAccessIssue()
    {
        ConnectAndSeed();
        var target = AuditTarget();
        Trigger.Start();
        Audit.Record(target, "Set input", "Sdi");
        _projector.SetInput(Input.Sdi);

        var refusal = WithId(CapturedAccessError, IdOf("property.set"));
        _client.Receive(refusal);

        var outcome = OutcomeOn(target);
        Assert.Equal((AuditOutcomeKind.Rejected, "Projector", $"property.set image.window.main.source answered {refusal}"),
            (outcome.Kind, outcome.Source, outcome.Detail));
        var issue = OngoingIssue(_projector, SourceSetAccessIssue);
        Assert.Equal((IssueSeverity.Critical, $"The projector refused property.set image.window.main.source (no pass code is set): {refusal}"),
            (issue?.Severity, issue?.Message));
    }

    [Fact]
    public void AnotherErrorCode_RaisesOneMajorIssueForTheCommand_AndRecordsRejected()
    {
        ConnectAndSeed();
        RejectPowerOn();
        var target = AuditTarget();
        Trigger.Start();
        Audit.Record(target, "Power", "On");

        var rejection = RejectPowerOn();

        var issue = Assert.Single(_projector.GetOngoingIssues());
        Assert.Equal((PowerRejectedIssue, IssueSeverity.Major, $"Projector rejected power with {rejection}"), (issue.Key, issue.Severity, issue.Message));
        Assert.Equal(CommunicationState.Degraded, _projector.CommunicationState);
        Assert.Equal((AuditOutcomeKind.Rejected, $"power answered {rejection}"), (OutcomeOn(target).Kind, OutcomeOn(target).Detail));
    }

    [Fact]
    public void ARejectedCommand_StaysOpenWhenAnotherCommandIsAccepted()
    {
        ConnectAndSeed();
        RejectPowerOn();

        _projector.SetInput(Input.Sdi);
        _client.Receive(WithId(GuideSetAccepted, IdOf("property.set")));

        Assert.NotNull(OngoingIssue(_projector, PowerRejectedIssue));
    }

    [Fact]
    public void ARejectedCommand_ClearsWhenTheSameCommandIsAccepted()
    {
        ConnectAndSeed();
        RejectPowerOn();

        _projector.PowerOn();
        _client.Receive(WithId(GuidePowerAccepted, IdOf("system.poweron")));

        Assert.Null(OngoingIssue(_projector, PowerRejectedIssue));
        Assert.Equal(CommunicationState.Okay, _projector.CommunicationState);
    }

    [Fact]
    public void ARejectedSubscribe_RaisesItsIssue_UntilASubscribeIsAccepted()
    {
        _client.SetState(ConnectionState.Connected);
        _client.Receive(WithId(InventedInvalidParams, StateSubscribeId()));

        Assert.NotNull(OngoingIssue(_projector, SubscribeRejectedIssue));

        _client.SetState(ConnectionState.Disconnected);
        _client.SetState(ConnectionState.Connected);
        _client.Receive(WithId(CarriedSubscribeAck, StateSubscribeId()));

        Assert.Null(OngoingIssue(_projector, SubscribeRejectedIssue));
    }

    [Fact]
    public void TheAccessIssue_ClearsWhenTheSameCommandIsAccepted()
    {
        ConnectAndSeed();
        _projector.SetInput(Input.Sdi);
        _client.Receive(WithId(CapturedAccessError, IdOf("property.set")));

        _projector.SetInput(Input.Sdi);
        _client.Receive(WithId(GuideSetAccepted, IdOf("property.set")));

        Assert.Null(OngoingIssue(_projector, SourceSetAccessIssue));
    }

    [Fact]
    public void AnAcceptedPowerCommand_LeavesTheAccessIssueOfARefusedSourceChange()
    {
        ConnectAndSeed();
        _projector.SetInput(Input.Sdi);
        _client.Receive(WithId(CapturedAccessError, IdOf("property.set")));

        _projector.PowerOn();
        _client.Receive(WithId(GuidePowerAccepted, IdOf("system.poweron")));

        Assert.NotNull(OngoingIssue(_projector, SourceSetAccessIssue));
    }

    [Fact]
    public void AnAcceptedPassCode_ClearsEveryAccessIssue()
    {
        var client = new TestClient();
        var projector = WithPassCode(client);
        client.SetState(ConnectionState.Connected);
        projector.SetInput(Input.Sdi);
        client.Receive(WithId(CapturedAccessError, IdOf(client, "property.set")));
        projector.PowerOn();
        client.Receive(WithId(CapturedAccessError, IdOf(client, "system.poweron")));

        Assert.NotNull(OngoingIssue(projector, SourceSetAccessIssue));
        Assert.NotNull(OngoingIssue(projector, PowerOnAccessIssue));

        client.Receive(WithId(GuidePassCodeAccepted, IdOf(client, "authenticate")));

        Assert.Null(OngoingIssue(projector, SourceSetAccessIssue));
        Assert.Null(OngoingIssue(projector, PowerOnAccessIssue));
    }

    [Fact]
    public void AnAcceptedRead_ClearsThatReadsAccessIssue()
    {
        _client.SetState(ConnectionState.Connected);
        _client.Receive(WithId(CapturedAccessError, IdOf("property.get", "system.state")));

        Assert.NotNull(OngoingIssue(_projector, StateReadAccessIssue));

        _client.SetState(ConnectionState.Disconnected);
        _client.SetState(ConnectionState.Connected);
        _client.Receive(WithId(CapturedStateOn, IdOf("property.get", "system.state")));

        Assert.Null(OngoingIssue(_projector, StateReadAccessIssue));
    }

    [Fact]
    public void AnAcceptedReread_ClearsThatReadsAccessIssue()
    {
        ConnectAndSeed();
        RejectPowerOn();
        _client.Receive(WithId(CapturedAccessError, IdOf("property.get", "system.state")));

        Assert.NotNull(OngoingIssue(_projector, StateReadAccessIssue));

        RejectPowerOn();
        _client.Receive(WithId(InventedStateStandby, IdOf("property.get", "system.state")));

        Assert.Null(OngoingIssue(_projector, StateReadAccessIssue));
    }

    [Fact]
    public void ARejectedRead_RaisesNothing_AndSetsOkay()
    {
        _client.SetState(ConnectionState.Connected);

        _client.Receive(WithId(InventedInvalidParams, IdOf("property.get", "system.state")));

        Assert.Equal(CommunicationState.Okay, _projector.CommunicationState);
        Assert.Empty(_projector.GetIssues());
    }

    [Fact]
    public void AnAcceptedSubscribe_ClearsItsAccessIssue()
    {
        _client.SetState(ConnectionState.Connected);
        _client.Receive(WithId(CapturedAccessError, StateSubscribeId()));

        Assert.NotNull(OngoingIssue(_projector, SubscribeAccessIssue));

        _client.SetState(ConnectionState.Disconnected);
        _client.SetState(ConnectionState.Connected);
        _client.Receive(WithId(CarriedSubscribeAck, StateSubscribeId()));

        Assert.Null(OngoingIssue(_projector, SubscribeAccessIssue));
    }

    [Fact]
    public void AnUnansweredCommand_RecordsNoReply()
    {
        ConnectAndSeed();
        var target = AuditTarget();
        Trigger.Start();
        Audit.Record(target, "Power", "On");
        _projector.PowerOn();

        _time.Advance(BarcoPulse.ReplyTimeout);

        Assert.Equal((AuditOutcomeKind.NoReply, "No reply to system.poweron within 5 s"), (OutcomeOn(target).Kind, OutcomeOn(target).Detail));
    }

    [Fact]
    public void AnErrorReply_DoesNotSetTheCommunicationStateOkay()
    {
        _client.SetState(ConnectionState.Connected);
        _projector.SetInput(Input.Sdi);

        _client.Receive(WithId(CapturedAccessError, IdOf("property.set")));

        Assert.Equal(CommunicationState.Unknown, _projector.CommunicationState);
    }

    [Fact]
    public void ARefusedSourceChange_ReadsTheSourceAgain_AndShowsItWithoutSendingTheChangeAgain()
    {
        ConnectAndSeed();
        _projector.SetInput(Input.Sdi);
        _client.Receive(WithId(CapturedAccessError, IdOf("property.set")));

        Assert.Equal("""{"jsonrpc":"2.0","method":"property.get","params":{"property":"image.window.main.source"},"id":10}""", _client.Sent[^1]);

        _client.Receive(WithId(CarriedSourceSeed, 10));

        Assert.Equal(Input.Hdmi1, _projector.Input);
        Assert.Equal(Input.Sdi, _projector.DesiredInput);
        Assert.Single(_client.Sent, sent => sent.Contains("property.set"));
    }

    [Fact]
    public void ARefusedPowerOn_ReadsTheStateAgain_AndShowsItWithoutSendingThePowerAgain()
    {
        ConnectAndSeed();
        _client.Receive(StateChanged("standby"));
        _projector.PowerOn();
        _client.Receive(WithId(CapturedAccessError, IdOf("system.poweron")));

        _client.Receive(WithId(InventedStateStandby, IdOf("property.get", "system.state")));

        Assert.Equal(PowerState.Off, _projector.PowerState);
        Assert.Equal(PowerState.On, _projector.DesiredPowerState);
        Assert.Single(_client.Sent, sent => sent.Contains("system.poweron"));
    }

    [Fact]
    public void ACommandMadeBeforeTheConnection_RefusedAfterIt_RaisesOnlyAMinorMomentaryIssue_ThatNeverEscalates()
    {
        var client = new TestClient();
        var projector = WithPassCode(client);
        projector.SetInput(Input.Sdi);
        client.SetState(ConnectionState.Connected);
        var refusal = WithId(CapturedAccessError, IdOf(client, "property.set"));

        for (var attempt = 0; attempt < 3; attempt++)
            client.Receive(refusal);

        var issue = Assert.Single(projector.GetIssues());
        Assert.Equal((BarcoPulse.UnmatchedErrorIssueKey, IssueStatus.Momentary, IssueSeverity.Minor, 3), (issue.Key, issue.Status, issue.Severity, issue.OccurrenceCount));
        Assert.Equal($"The projector rejected a request no longer awaiting a reply: {refusal}", issue.Message);
        Assert.Empty(projector.GetOngoingIssues());
    }

    [Fact]
    public void CarriedSeed_SetsTheSignalsPowerAndInput()
    {
        _client.SetState(ConnectionState.Connected);

        _client.Receive(Seed);

        var hdmi = _projector.Connectors[Input.Hdmi1];
        var sdi = _projector.Connectors[Input.Sdi];
        Assert.Equal(ConnectionState.Connected, hdmi.InputConnectionStatus);
        Assert.Equal("3840x2160@30 Hz", hdmi.InputResolution);
        Assert.Equal(ConnectionState.Disconnected, sdi.InputConnectionStatus);
        Assert.Equal(string.Empty, sdi.InputResolution);
        Assert.Equal(PowerState.On, _projector.PowerState);
        Assert.Equal(Input.Hdmi1, _projector.Input);
        Assert.Equal("3840x2160@30 Hz", Detail("HDMI"));
        Assert.Equal("No signal", Detail("SDI"));
        Assert.Equal(CommunicationState.Okay, _projector.CommunicationState);
        Assert.Equal(ConnectCommands, _client.Sent);
        Assert.Empty(_projector.GetIssues());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64)]
    public void CarriedSeed_ReadInChunks_SetsTheSameState(int chunk)
    {
        _client.SetState(ConnectionState.Connected);

        foreach (var read in Seed.Chunk(chunk))
            _client.Receive(new string(read));

        Assert.Equal(ConnectionState.Connected, _projector.Connectors[Input.Hdmi1].InputConnectionStatus);
        Assert.Equal("3840x2160@30 Hz", _projector.Connectors[Input.Hdmi1].InputResolution);
        Assert.Equal(ConnectionState.Disconnected, _projector.Connectors[Input.Sdi].InputConnectionStatus);
        Assert.Equal(PowerState.On, _projector.PowerState);
        Assert.Equal(Input.Hdmi1, _projector.Input);
    }

    [Fact]
    public void CapturedStateReply_ToTheStartupRead_SetsThePowerState()
    {
        _client.SetState(ConnectionState.Connected);

        _client.Receive(WithId(CapturedStateOn, IdOf("property.get", "system.state")));

        Assert.Equal(PowerState.On, _projector.PowerState);
    }

    [Fact]
    public void CarriedHdmiDrop_ClearsTheHdmiSignal()
    {
        ConnectAndSeed();

        _client.Receive(CarriedHdmiDrop);

        Assert.Equal(ConnectionState.Disconnected, _projector.Connectors[Input.Hdmi1].InputConnectionStatus);
        Assert.Equal(string.Empty, _projector.Connectors[Input.Hdmi1].InputResolution);
        Assert.Equal("No signal", Detail("HDMI"));
        Assert.Equal(ConnectionState.Disconnected, _projector.Connectors[Input.Sdi].InputConnectionStatus);
    }

    [Fact]
    public void CarriedSourceChange_IgnoresTheBlankThenSetsHdmi()
    {
        _client.SetState(ConnectionState.Connected);
        _client.Receive(SourceChanged("SDI"));

        _client.Receive(CarriedSourceBlank);

        Assert.Equal(Input.Sdi, _projector.Input);

        _client.Receive(CarriedSourceHdmi);

        Assert.Equal(Input.Hdmi1, _projector.Input);
    }

    [Theory]
    [InlineData("HDMI", Input.Hdmi1)]
    [InlineData("SDI", Input.Sdi)]
    [InlineData("DisplayPort 1", Input.Unknown)]
    public void SourcePush_SetsTheInput(string source, Input expected)
    {
        ConnectAndSeed();

        _client.Receive(SourceChanged(source));

        Assert.Equal(expected, _projector.Input);
    }

    [Theory]
    [InlineData("on", PowerState.On)]
    [InlineData("conditioning", PowerState.Warming)]
    [InlineData("deconditioning", PowerState.Cooling)]
    [InlineData("standby", PowerState.Off)]
    [InlineData("eco", PowerState.Off)]
    [InlineData("ready", PowerState.Off)]
    [InlineData("boot", PowerState.Unknown)]
    public void SystemStatePush_SetsThePowerState(string state, PowerState expected)
    {
        ConnectAndSeed();

        _client.Receive(StateChanged(state));

        Assert.Equal(expected, _projector.PowerState);
    }

    [Fact]
    public void Disconnect_ResetsBothConnectorsAndRemovesTheirDetails()
    {
        ConnectAndSeed();

        _client.SetState(ConnectionState.Disconnected);

        Assert.Equal(ConnectionState.Unknown, _projector.Connectors[Input.Hdmi1].InputConnectionStatus);
        Assert.Equal(string.Empty, _projector.Connectors[Input.Hdmi1].InputResolution);
        Assert.Equal(ConnectionState.Unknown, _projector.Connectors[Input.Sdi].InputConnectionStatus);
        Assert.Equal(string.Empty, _projector.Connectors[Input.Sdi].InputResolution);
        Assert.Null(Detail("HDMI"));
        Assert.Null(Detail("SDI"));
    }

    [Fact]
    public void Disconnect_DropsAHalfReceivedReply()
    {
        _client.SetState(ConnectionState.Connected);
        var sdi = WithId(CarriedSdiSeed, 2);
        _client.Receive(sdi[..sdi.IndexOf("result", StringComparison.Ordinal)]);
        _client.SetState(ConnectionState.Disconnected);
        _client.SetState(ConnectionState.Connected);

        _client.Receive(WithId(CarriedHdmiSeed, IdOf("property.get", "image.connector.hdmi.detectedsignal")));

        Assert.Equal(ConnectionState.Connected, _projector.Connectors[Input.Hdmi1].InputConnectionStatus);
    }

    [Fact]
    public void NotJson_RaisesAnUnreadableReplyIssue_AndTheNextReplyParses()
    {
        _client.SetState(ConnectionState.Connected);

        _client.Receive(InventedNotJson);
        _client.Receive(WithId(CarriedHdmiSeed, 3));

        Assert.Equal(ConnectionState.Connected, _projector.Connectors[Input.Hdmi1].InputConnectionStatus);
        Assert.Contains(_projector.GetIssues(), issue => issue.Key == BarcoPulse.UnreadableReplyIssueKey);
    }

    [Fact]
    public void ASourceMap_SetsTheSupportedInputs_TheirConnectorsAndTheSourceNamesSent()
    {
        var client = new TestClient();
        var projector = new BarcoPulse(client, "Projector", null, null,
            new Dictionary<Input, string> { { Input.DisplayPort, "DisplayPort 1" }, { Input.HdBaseT, "HDBaseT" } }, _time);

        client.SetState(ConnectionState.Connected);
        projector.SetInput(Input.DisplayPort);

        Assert.Equal([Input.DisplayPort, Input.HdBaseT], projector.SupportedInputs);
        Assert.Equal("DisplayPort 1", projector.Connectors[Input.DisplayPort].Name);
        Assert.Equal(
            """{"jsonrpc":"2.0","method":"property.subscribe","params":{"property":["image.connector.displayport1.detectedsignal","image.connector.hdbaset.detectedsignal","system.state","image.window.main.source"]},"id":1}""",
            client.Sent[0]);
        Assert.Equal("""{"jsonrpc":"2.0","method":"property.set","params":{"property":"image.window.main.source","value":"DisplayPort 1"},"id":9}""",
            client.Sent[^1]);
    }

    [Fact]
    public void Construct_ShowsTheIdentityAsNotReadYet()
    {
        Assert.Equal([("Model", NotReadYet), ("Serial Number", NotReadYet), ("Article Number", NotReadYet), ("Firmware", NotReadYet)],
            _projector.Details.Select(detail => (detail.Label, detail.Value)));
    }

    [Fact]
    public void LiveDetailReplies_ShowTheAlarmStateAndIllumination_AndAskNoAlarmInfoWhenOk()
    {
        ConnectAndSeed();

        _client.Receive(LiveDetailReplies(6));

        Assert.Equal("Ok", Detail("Alarm State"));
        Assert.Equal("Off", Detail("Illumination"));
        Assert.DoesNotContain(_client.Sent, sent => sent.Contains("environment.getalarminfo"));
        Assert.Empty(_projector.GetIssues());
    }

    [Fact]
    public async Task Poll_WhileOn_SendsNoReads()
    {
        AnswerEveryPolledRead();
        ConnectAndSeed();
        var start = _time.GetUtcNow();

        await Wait.UntilAsync(_time, PollStep, () => _time.GetUtcNow() - start >= 3 * PollStep, "Three polls did not pass");

        Assert.Empty(RequestsOf(_client));
        Assert.Equal(NotReadYet, Detail("Model"));
    }

    [Fact]
    public async Task Poll_WhileOff_ReadsTheIdentityOnce_AndTheCountersOnTheFirstPollAndEveryFifth()
    {
        AnswerEveryPolledRead();
        ConnectWhileOff();

        await UntilSent(CountersRead, 1);
        var first = _time.GetUtcNow();
        await UntilSent(CountersRead, 2);

        Assert.Equal(5 * PollStep, _time.GetUtcNow() - first);
        Assert.All([ModelRead, SerialRead, ArticleRead, FirmwareRead], read => Assert.Equal(1, TimesSent(read)));
        Assert.Equal(
        [
            ("Model", "F80-4K9"), ("Serial Number", "2590123456"), ("Article Number", "R9008XXX"), ("Firmware", "1.9.12"), ("Alarm State", "Ok"),
            ("Illumination", "Off"), ("Projector runtime", "1234 hours"), ("Power cycles", "56")
        ], _projector.Details.Select(detail => (detail.Label, detail.Value)));
        Assert.Empty(_projector.GetIssues());
    }

    [Fact]
    public async Task Poll_WhileOff_AsksAgainAfterAMiss_RaisesAMinorReadIssueOnTheThirdInARow_AndAGoodReplyResolvesIt()
    {
        AnswerEveryPolledRead();
        _client.Replies.TryRemove(ModelRead, out _);
        ConnectWhileOff();

        await Wait.UntilAsync(_time, PollStep, () => OngoingIssue(_projector, "model-read") != null, "The model read raised no issue");

        var issue = OngoingIssue(_projector, "model-read")!;
        Assert.Equal((IssueSeverity.Minor, "The projector did not answer the model name read property.get system.modelname 3 times in a row, the last was no reply within 5 s"),
            (issue.Severity, issue.Message));

        _client.Replies[ModelRead] = InventedModel;
        await Wait.UntilAsync(_time, PollStep, () => OngoingIssue(_projector, "model-read") == null, "The model read issue was not resolved");

        Assert.Equal("F80-4K9", Detail("Model"));
    }

    [Fact]
    public async Task Poll_WhileOff_GivenAReplyWithNoResult_CountsItAsAMiss()
    {
        AnswerEveryPolledRead();
        _client.Replies[SerialRead] = InventedNoResult;
        ConnectWhileOff();

        await Wait.UntilAsync(_time, PollStep, () => OngoingIssue(_projector, "serial-read") != null, "The serial read raised no issue");

        Assert.StartsWith("The projector did not answer the serial number read property.get system.serialnumber 3 times in a row, the last was ",
            OngoingIssue(_projector, "serial-read")!.Message);
        Assert.Equal(NotReadYet, Detail("Serial Number"));
    }

    [Fact]
    public void AnAlarmStateOtherThanOk_ShowsItsTone_AndAsksForTheAlarmInfo()
    {
        ConnectAndSeed();

        _client.Receive(WithId(InventedAlarmWarning, AlarmStateReadId));

        Assert.Equal(new DeviceDetail("Alarm State", "Warning", DetailTone.Warning), _projector.Details.Single(d => d.Label == "Alarm State"));
        Assert.Equal($$"""{"jsonrpc":"2.0","method":"environment.getalarminfo","id":{{FirstCommandId}}}""", _client.Sent[^1]);

        _client.Receive(WithId(InventedAlarmInfo, FirstCommandId));

        Assert.Equal("Warning: Fan 3: Speed below limit; Alert: Laser bank 2: Temperature high (Check the filter)", Detail("Alarms"));
        Assert.Empty(_projector.GetIssues());
    }

    [Fact]
    public void AnAlarmStatePush_UpdatesTheState_AndOkRemovesTheAlarms()
    {
        ConnectAndSeed();
        _client.Receive(Changed("environment.alarmstate", "\"Fatal\""));
        _client.Receive(WithId(InventedNoAlarms, IdOf("environment.getalarminfo")));

        Assert.Equal(new DeviceDetail("Alarm State", "Fatal", DetailTone.Error), _projector.Details.Single(d => d.Label == "Alarm State"));
        Assert.Equal("None", Detail("Alarms"));

        _client.Receive(Changed("environment.alarmstate", "\"Ok\""));

        Assert.Equal("Ok", Detail("Alarm State"));
        Assert.Null(Detail("Alarms"));
    }

    [Fact]
    public void AnIlluminationPush_UpdatesTheIllumination()
    {
        ConnectAndSeed();

        _client.Receive(Changed("illumination.state", "\"On\""));

        Assert.Equal("On", Detail("Illumination"));
    }

    [Theory]
    [InlineData(InventedInvalidParams)]
    [InlineData(CapturedAccessError)]
    public async Task ARejectedIdentityRead_ShowsItIsNotSupported_WithNoIssue_AndIsNotAskedAgain(string error)
    {
        AnswerEveryPolledRead();
        _client.Replies[ArticleRead] = error;
        ConnectWhileOff();

        await UntilSent(CountersRead, 2);

        var rejection = WithId(error, IdOf("property.get", "system.articlenumber"));
        Assert.Equal(new DeviceDetail("Article Number", $"Not supported: {rejection}", DetailTone.Normal),
            _projector.Details.Single(d => d.Label == "Article Number"));
        Assert.Equal(1, TimesSent(ArticleRead));
        Assert.Empty(_projector.GetIssues());
        Assert.Equal(CommunicationState.Okay, _projector.CommunicationState);
    }

    [Fact]
    public async Task ARejectedCountersRead_ShowsTheCountersAreNotSupported_AndIsNotAskedAgain()
    {
        AnswerEveryPolledRead();
        _client.Replies[CountersRead] = InventedInvalidParams;
        ConnectWhileOff();

        await UntilSent(CountersRead, 1);
        var rejection = WithId(InventedInvalidParams, IdOf(CountersRead));
        var start = _time.GetUtcNow();
        await Wait.UntilAsync(_time, PollStep, () => _time.GetUtcNow() - start >= 6 * PollStep, "Six polls did not pass");

        Assert.Equal($"Not supported: {rejection}", Detail("Counters"));
        Assert.Equal(1, TimesSent(CountersRead));
        Assert.Empty(_projector.GetIssues());
    }

    [Fact]
    public void ARejectedDetailSubscribe_RaisesNoIssue()
    {
        ConnectAndSeed();

        _client.Receive(WithId(CapturedAccessError, 6));

        Assert.Empty(_projector.GetIssues());
    }

    [Fact]
    public async Task AnEmptyIdentityValue_ShowsTheRawReply_AndCountsAsAnswered()
    {
        AnswerEveryPolledRead();
        _client.Replies[SerialRead] = InventedEmptyText;
        ConnectWhileOff();

        await UntilSent(CountersRead, 2);

        Assert.Equal(WithId(InventedEmptyText, IdOf("property.get", "system.serialnumber")), Detail("Serial Number"));
        Assert.Equal(1, TimesSent(SerialRead));
    }

    [Fact]
    public async Task Reconnect_AsksForTheIdentityAgain()
    {
        AnswerEveryPolledRead();
        ConnectWhileOff();
        await UntilTheFirstOffPollIsAnswered();

        _client.SetState(ConnectionState.Disconnected);
        ConnectWhileOff();
        await UntilSent(ModelRead, 1);

        Assert.Equal(1, TimesSent(ModelRead));
    }

    [Fact]
    public async Task AReplyToAReadSentBeforeAReconnect_DoesNotAnswerTheReadOnTheNewConnection()
    {
        AnswerEveryPolledRead();
        _client.Replies.TryRemove(ModelRead, out _);
        ConnectWhileOff();
        await UntilTheFirstOffPollIsAnswered();
        var earlierModelRead = IdOf("property.get", "system.modelname");

        _client.SetState(ConnectionState.Disconnected);
        ConnectWhileOff();
        _client.Receive(WithId(InventedModel, earlierModelRead));
        await UntilSent(ModelRead, 1);

        Assert.Equal(NotReadYet, Detail("Model"));
    }

    [Fact]
    public async Task Disconnect_RemovesTheAlarmAndIlluminationDetails_AndKeepsTheIdentity()
    {
        AnswerEveryPolledRead();
        ConnectWhileOff();
        await UntilTheFirstOffPollIsAnswered();
        _client.Receive(Changed("environment.alarmstate", "\"Error\""));
        _client.Receive(WithId(InventedAlarmInfo, IdOf("environment.getalarminfo")));

        _client.SetState(ConnectionState.Disconnected);

        Assert.Null(Detail("Alarm State"));
        Assert.Null(Detail("Illumination"));
        Assert.Null(Detail("Alarms"));
        Assert.Equal("F80-4K9", Detail("Model"));
    }

    [Theory]
    [InlineData(RemoteButton.Enter, "RC_OK")]
    [InlineData(RemoteButton.Button7, "RC_7")]
    [InlineData(RemoteButton.Back, "RC_BACK")]
    [InlineData(RemoteButton.Menu, "RC_MENU")]
    public void SendIRCode_SendsTheClickEvent(RemoteButton button, string key)
    {
        ConnectAndSeed();

        _projector.SendIRCode(button);

        Assert.Equal([$$"""{"jsonrpc":"2.0","method":"keydispatcher.sendclickevent","params":{"key":"{{key}}"},"id":{{FirstCommandId}}}"""], _client.Sent);
    }

    [Theory]
    [InlineData(RemoteButton.PowerOn)]
    [InlineData(RemoteButton.PowerOff)]
    public void SendIRCode_GivenAPowerKey_LeavesTheDesiredPowerStateUnknown(RemoteButton button)
    {
        ConnectAndSeed();
        _projector.PowerOn();

        _projector.SendIRCode(button);

        Assert.Equal(PowerState.Unknown, _projector.DesiredPowerState);
    }

    [Fact]
    public void SupportedButtons_HaveNoChannelSubtitleOrTransportKeys()
    {
        Assert.DoesNotContain(_projector.SupportedButtons, button => button is RemoteButton.ChannelUp or RemoteButton.ChannelDown or RemoteButton.Subtitle
            or RemoteButton.Play or RemoteButton.VolumeUp or RemoteButton.Power);
        Assert.Contains(RemoteButton.Enter, _projector.SupportedButtons);
    }

    [Fact]
    public void AnUnsupportedButtonOrChannelOrSubtitle_SendsNothing_AndAddsAnErrorEvent()
    {
        ConnectAndSeed();

        _projector.SendIRCode(RemoteButton.Play);
        _projector.ChannelUp();
        _projector.ChannelDown();
        _projector.SetChannel(5);
        _projector.ToggleSubtitles();

        Assert.Empty(_client.Sent);
        Assert.Equal(5, _projector.Events.Count(e => e.Type == EventType.Error));
    }

    [Fact]
    public void ARejectedKey_RaisesTheRejectedCommandIssue_AndAnAcceptedKeyClearsIt()
    {
        ConnectAndSeed();
        _projector.SendIRCode(RemoteButton.Menu);

        _client.Receive(WithId(InventedInvalidParams, IdOf("keydispatcher.sendclickevent")));

        Assert.NotNull(OngoingIssue(_projector, "rejected-command:remote button Menu"));
        Assert.Single(_client.Sent);

        _projector.SendIRCode(RemoteButton.Menu);
        _client.Receive(WithId(GuidePowerAccepted, IdOf("keydispatcher.sendclickevent")));

        Assert.Null(OngoingIssue(_projector, "rejected-command:remote button Menu"));
    }

    private sealed class TestClient : CommunicationClient
    {
        public readonly List<string> Sent = [];
        public readonly List<string> Logged = [];
        public readonly ConcurrentDictionary<string, string> Replies = new();

        public TestClient() : base("Test", "host", BarcoPulse.DefaultPort, CommandStringFormat.Ascii)
        {
            RequestHandlers += Logged.Add;
        }

        public override void Send(string message)
        {
            lock (Sent)
                Sent.Add(message);
            InvokeRequestHandlers(message);
            var request = (JsonObject)JsonNode.Parse(message)!;
            if (Replies.TryGetValue(SubjectOf(request), out var reply))
                Receive(WithId(reply, (int)request["id"]!));
        }

        public override void Send(byte[] bytes) => throw new NotSupportedException();

        public void SetState(ConnectionState state) => ConnectionState = state;

        public void Receive(string response) => InvokeResponseHandlers(response);
    }
}
