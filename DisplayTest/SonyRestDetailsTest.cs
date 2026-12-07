using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.Json;
using AVCoders.Core;
using AVCoders.Core.Tests;
using AVCoders.MediaPlayer;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AVCoders.Display.Tests;

public abstract class SonyRestBench
{
    protected static readonly TimeSpan PollStep = TimeSpan.FromSeconds(23);
    protected const string SystemInformationQuery = """{"method": "getSystemInformation","id": 1001,"params": [],"version": "1.0"}""";
    protected const string FirmwareQuery = """{"method": "getSystemInformation","id": 1002,"params": [],"version": "1.7"}""";
    protected const string NetworkQuery = """{"method": "getNetworkSettings","id": 1003,"params": [{"netif": ""}],"version": "1.0"}""";
    protected const string PowerSavingQuery = """{"method": "getPowerSavingMode","id": 1004,"params": [],"version": "1.0"}""";
    protected const string WakeOnLanQuery = """{"method": "getWolMode","id": 1005,"params": [],"version": "1.0"}""";
    protected const string InputStatusQuery = """{"method": "getCurrentExternalInputsStatus","id": 1006,"params": [],"version": "1.1"}""";

    // The JSON examples in Sony's REST API reference (getSystemInformation v1.0 and v1.7, getNetworkSettings, getPowerSavingMode, getWolMode,
    // getCurrentExternalInputsStatus v1.1), compacted onto one line with the example's id swapped for the driver's: not captures.
    protected const string ReferenceSystemInformation =
        """{"result": [{"generation": "5.0.1","product": "TV","serial": "1000001","name": "BRAVIA","language": "eng","model": "FW-55BZ35F","macAddr": "04:5D:4B:AD:6D:E1"}],"id": 1001}""";
    protected const string ReferenceFirmware =
        """{"result": [{"generation": "5.6.0","product": "TV","serial": "xxxxxxx","name": "BRAVIA","language": "eng","model": "FW-43BZ35J","macAddr": "xx:xx:xx:xx:xx:xx","fwVersion": "PKG0.6.0.81.00.1.00.0951BBA","androidOs": "12","webAppRuntimeVersion": "4.0.0+7","mode": "Normal"}],"id": 1002}""";
    protected const string ReferenceNetwork =
        """{"result": [[{"hwAddr": "FF-FF-FF-FF-FF-FF","netmask": "255.255.255.0","ipAddrV4": "0.0.0.0","netif": "eth0","ipAddrV6": "ffff::ffff:ffff:fffd%7","dns": ["0.0.0.0","1.1.1.1"],"gateway": "0.0.0.0"},{"hwAddr": "00-00-00-00-00-00","netmask": "255.255.255.0","ipAddrV4": "0.0.0.1","netif": "wlan0","ipAddrV6": "ffff::ffff:ffff:fffd%8","dns": ["0.0.0.0","fec0:0:0:ffff::1%1"],"gateway": "0.0.0.0"}]],"id": 1003}""";
    protected const string ReferencePowerSaving = """{"result": [{"mode": "high"}],"id": 1004}""";
    protected const string ReferenceWakeOnLan = """{"result": [{"enabled": true}],"id": 1005}""";
    protected const string ReferenceInputStatus =
        """{"result": [[{"icon": "meta:game","connection": false,"label": "GAME","title": "Component1","uri": "extInput:component?port=1","status": "false"},{"icon": "meta:component","connection": true,"label": "","title": "Component2","uri": "extInput:component?port=2","status": "false"},{"icon": "meta:hdmi","connection": true,"label": "","title": "HDMI1","uri": "extInput:hdmi?port=1","status": "true"},{"icon": "meta:recordingdevice","connection": true,"label": "BDPlayer","title": "Player1","uri": "extInputs:cec?type=player&port=1","status": "false"}]],"id": 1006}""";

    // Invented in the error format of Sony's REST API structure page ({"error": [code, message], "id": N}): not captured.
    protected static string Error(int code, string message, int id) => $$"""{"error": [{{code}}, "{{message}}"], "id": {{id}}}""";

    protected readonly FakeTimeProvider _time = new();
    protected readonly Mock<RestComms> _restComms = new("host", (ushort)80, "test");
    private readonly List<Post> _posts = [];
    protected readonly ConcurrentDictionary<int, string> _replies = new();
    protected readonly ConcurrentDictionary<int, HttpStatusCode> _statuses = new();
    private readonly ConcurrentDictionary<int, ConcurrentQueue<string?>> _repliesInTurn = new();
    protected int? _failConnectionOn;
    protected readonly SonyRest _display;

    protected sealed record Post(string Path, string Payload, string ContentType, IReadOnlyDictionary<string, string>? Headers);

    protected SonyRestBench()
    {
        _restComms.Setup(x => x.Post(It.IsAny<Uri?>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns<Uri?, string, string>((uri, payload, contentType) => Respond(new Post(uri!.OriginalString, payload, contentType, null)));
        _restComms.Setup(x => x.Post(It.IsAny<Uri?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
            .Returns<Uri?, string, string, IReadOnlyDictionary<string, string>>((uri, payload, contentType, headers) =>
                Respond(new Post(uri!.OriginalString, payload, contentType, headers)));
        SetConnectionState(ConnectionState.Connected);
        _display = new SonyRest("Test display", Input.Hdmi1, _restComms.Object, "secret", 23, _time);
    }

    private Task Respond(Post post)
    {
        if (post.ContentType == "application/json")
            Answer(post, JsonDocument.Parse(post.Payload).RootElement.GetProperty("id").GetInt32());
        lock (_posts)
            _posts.Add(post);
        return Task.CompletedTask;
    }

    private void Answer(Post post, int id)
    {
        if (id == _failConnectionOn)
        {
            SetConnectionState(ConnectionState.Error);
            _restComms.Object.ConnectionStateHandlers?.Invoke(ConnectionState.Error);
            return;
        }
        if (_statuses.TryGetValue(id, out var status))
        {
            _restComms.Object.HttpResponseHandlers?.Invoke(new HttpResponseMessage(status)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Post, post.Path) { Content = new StringContent(post.Payload) }
            });
            return;
        }
        var reply = _repliesInTurn.TryGetValue(id, out var turns) && turns.TryDequeue(out var turn) ? turn : _replies.GetValueOrDefault(id);
        if (reply != null)
            _restComms.Object.ResponseHandlers?.Invoke(reply);
    }

    protected int Polls() => (int)typeof(SonyRest).GetField("_polls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_display)!;

    protected void SetConnectionState(ConnectionState state) =>
        typeof(CommunicationClient).GetField("_connectionState", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(_restComms.Object, state);

    protected List<Post> Posts()
    {
        lock (_posts)
            return _posts.ToList();
    }

    protected List<string> Queries() => Posts().Where(post => post.ContentType == "application/json").Select(post => post.Payload).ToList();

    protected int TimesSent(string query) => Queries().Count(sent => sent == query);

    protected Task UntilSent(string query, int times) =>
        Wait.UntilAsync(_time, PollStep, () => TimesSent(query) >= times, $"{query} was sent fewer than {times} times");

    protected void AnswerInTurn(int id, params string?[] turns) => _repliesInTurn[id] = new ConcurrentQueue<string?>(turns);

    protected void AnswerEveryRead()
    {
        _replies[1001] = ReferenceSystemInformation;
        _replies[1002] = ReferenceFirmware;
        _replies[1003] = ReferenceNetwork;
        _replies[1004] = ReferencePowerSaving;
        _replies[1005] = ReferenceWakeOnLan;
        _replies[1006] = ReferenceInputStatus;
    }

    protected string? Detail(string label) => _display.Details.SingleOrDefault(d => d.Label == label)?.Value;
}

public class SonyRestDetailsTest : SonyRestBench
{
    [Fact]
    public async Task Poll_SendsTheConnectionReadsThenTheInputStatus_AsJsonToTheirEndpoints()
    {
        AnswerEveryRead();

        await UntilSent(InputStatusQuery, 1);

        Assert.Equal(
        [
            new Post("/sony/system", SystemInformationQuery, "application/json", null),
            new Post("/sony/system", FirmwareQuery, "application/json", null),
            new Post("/sony/system", NetworkQuery, "application/json", null),
            new Post("/sony/system", PowerSavingQuery, "application/json", null),
            new Post("/sony/system", WakeOnLanQuery, "application/json", null),
            new Post("/sony/avContent", InputStatusQuery, "application/json", null),
        ], Posts());
    }

    [Fact]
    public async Task Poll_ShowsTheValuesRead()
    {
        AnswerEveryRead();

        await UntilSent(InputStatusQuery, 1);

        Assert.Equal(
        [
            new DeviceDetail("Model", "FW-55BZ35F"),
            new DeviceDetail("Serial Number", "1000001"),
            new DeviceDetail("MAC Address", "04:5D:4B:AD:6D:E1"),
            new DeviceDetail("Product Name", "BRAVIA"),
            new DeviceDetail("Generation", "5.0.1"),
            new DeviceDetail("Firmware", "PKG0.6.0.81.00.1.00.0951BBA"),
            new DeviceDetail("Network",
                "eth0: 0.0.0.0, mask 255.255.255.0, gateway 0.0.0.0, DNS 0.0.0.0, 1.1.1.1; wlan0: 0.0.0.1, mask 255.255.255.0, gateway 0.0.0.0, DNS 0.0.0.0, fec0:0:0:ffff::1%1"),
            new DeviceDetail("Power Saving", "High"),
            new DeviceDetail("Wake-on-LAN", "On"),
            new DeviceDetail("Input Signals", "Component1 not connected; Component2 no signal; HDMI1 signal; Player1 no signal"),
        ], _display.Details);
        Assert.Empty(_display.GetIssues());
    }

    [Fact]
    public async Task Poll_AsksTheConnectionReadsOnce_AndTheInputStatusEveryFifthPoll()
    {
        AnswerEveryRead();

        await UntilSent(InputStatusQuery, 2);

        Assert.Equal([SystemInformationQuery, FirmwareQuery, NetworkQuery, PowerSavingQuery, WakeOnLanQuery, InputStatusQuery, InputStatusQuery],
            Queries());
    }

    [Theory]
    [InlineData(12, "No Such Method")]
    [InlineData(14, "Unsupported Version")]
    [InlineData(15, "Unsupported Operation")]
    [InlineData(404, "Not Found")]
    [InlineData(501, "Not Implemented")]
    public async Task Poll_GivenARejectedRead_ShowsItIsNotSupportedWithNoIssue_AndStopsAsking(int code, string message)
    {
        AnswerEveryRead();
        var rejection = Error(code, message, 1002);
        _replies[1002] = rejection;

        await UntilSent(InputStatusQuery, 2);

        Assert.Equal(1, TimesSent(FirmwareQuery));
        Assert.Equal(new DeviceDetail("Firmware", $"Not supported: {rejection}", DetailTone.Normal), _display.Details.Single(d => d.Label == "Firmware"));
        Assert.Empty(_display.GetIssues());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Not supported: HTTP 404 Not Found")]
    [InlineData(HttpStatusCode.NotImplemented, "Not supported: HTTP 501 Not Implemented")]
    public async Task Poll_GivenAnHttpRejection_ShowsItIsNotSupported(HttpStatusCode status, string shown)
    {
        AnswerEveryRead();
        _statuses[1002] = status;

        await UntilSent(InputStatusQuery, 2);

        Assert.Equal(1, TimesSent(FirmwareQuery));
        Assert.Equal(shown, Detail("Firmware"));
        Assert.Empty(_display.GetIssues());
    }

    [Fact]
    public async Task Poll_GivenARejectedInputStatus_StopsAskingForIt()
    {
        AnswerEveryRead();
        _replies[1006] = Error(12, "No Such Method", 1006);

        await Wait.UntilAsync(_time, PollStep, () => Polls() >= 7, "The display was polled fewer than 7 times");

        Assert.Equal(1, TimesSent(InputStatusQuery));
        Assert.Equal($"Not supported: {Error(12, "No Such Method", 1006)}", Detail("Input Signals"));
    }

    [Fact]
    public async Task Poll_GivenNoReplyThreeTimesInARow_RaisesTheReadIssue_KeepsAsking_AndAReplyResolvesIt()
    {
        AnswerEveryRead();
        AnswerInTurn(1003, null, null, null, ReferenceNetwork);

        await UntilSent(NetworkQuery, 3);
        await UntilSent(NetworkQuery, 4);

        var issue = Assert.Single(_display.GetIssues());
        Assert.Equal("network-read", issue.Key);
        Assert.Equal(IssueSeverity.Minor, issue.Severity);
        Assert.Equal("The display did not give a real reply to the network settings read getNetworkSettings v1.0 3 times in a row, the last was no reply",
            issue.Message);
        Assert.Empty(_display.GetOngoingIssues());
        Assert.StartsWith("eth0: 0.0.0.0", Detail("Network"));
    }

    [Fact]
    public async Task Poll_GivenAnErrorThatIsNotARejectionThreeTimesInARow_RaisesTheReadIssueWithTheReply()
    {
        AnswerEveryRead();
        var illegalState = Error(7, "Illegal State", 1004);
        _replies[1004] = illegalState;

        await UntilSent(PowerSavingQuery, 3);

        var issue = Assert.Single(_display.GetOngoingIssues());
        Assert.Equal("power-saving-read", issue.Key);
        Assert.EndsWith(illegalState, issue.Message);
    }

    [Fact]
    public async Task Poll_GivenAServerErrorThreeTimesInARow_RaisesTheReadIssue()
    {
        AnswerEveryRead();
        _statuses[1005] = HttpStatusCode.InternalServerError;

        await UntilSent(WakeOnLanQuery, 3);

        Assert.EndsWith("HTTP 500 Internal Server Error", Assert.Single(_display.GetOngoingIssues()).Message);
    }

    [Fact]
    public async Task Poll_GivenRejectedCredentials_CountsNoMiss()
    {
        AnswerEveryRead();
        _statuses[1005] = HttpStatusCode.Unauthorized;

        await UntilSent(WakeOnLanQuery, 4);

        Assert.Empty(_display.GetIssues());
    }

    [Fact]
    public async Task Poll_GivenAnUnreadableResult_CountsAMiss()
    {
        AnswerEveryRead();
        const string unreadable = """{"result": [{"enabled": "yes"}],"id": 1005}""";
        _replies[1005] = unreadable;

        await UntilSent(WakeOnLanQuery, 3);

        Assert.EndsWith(unreadable, Assert.Single(_display.GetOngoingIssues()).Message);
    }

    [Fact]
    public async Task Poll_GivenAnEmptyValue_ShowsTheRawReply()
    {
        AnswerEveryRead();
        var reply = ReferenceSystemInformation.Replace("\"serial\": \"1000001\"", "\"serial\": \"\"");
        _replies[1001] = reply;

        await UntilSent(InputStatusQuery, 1);

        Assert.Equal(reply, Detail("Serial Number"));
        Assert.Equal("FW-55BZ35F", Detail("Model"));
    }

    [Fact]
    public async Task Poll_WhenTheConnectionFails_StopsThatPollsReads_CountsNoMiss_AndAsksEveryReadAgainAfterwards()
    {
        AnswerEveryRead();
        await UntilSent(InputStatusQuery, 1);
        _restComms.Object.ConnectionStateHandlers?.Invoke(ConnectionState.Error);
        _failConnectionOn = 1001;

        await UntilSent(SystemInformationQuery, 4);

        Assert.Equal(1, TimesSent(FirmwareQuery));
        Assert.Empty(_display.GetIssues());

        _failConnectionOn = null;
        SetConnectionState(ConnectionState.Connected);
        await UntilSent(FirmwareQuery, 2);
        await UntilSent(WakeOnLanQuery, 2);
    }

    [Fact]
    public void ResponseHandler_GivenAControlReplyOrAnIrccReply_ShowsNothing()
    {
        _restComms.Object.ResponseHandlers?.Invoke("""{"result": [], "id": 55}""");
        _restComms.Object.ResponseHandlers?.Invoke("<s:Envelope/>");

        Assert.Empty(_display.Details);
        Assert.Empty(_display.GetIssues());
    }
}

public class SonyRestRemoteTest : SonyRestBench
{
    private const string Envelope =
        """<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:X_SendIRCC xmlns:u="urn:schemas-sony-com:service:IRCC:1"><IRCCCode>{0}</IRCCCode></u:X_SendIRCC></s:Body></s:Envelope>""";

    private List<Post> Keys() => Posts().Where(post => post.Path == "/sony/ircc").ToList();

    private static string Code(Post post) => post.Payload.Split("<IRCCCode>")[1].Split("</IRCCCode>")[0];

    [Fact]
    public void SendIRCode_PostsTheSoapEnvelopeAsXml_WithTheSoapActionHeader()
    {
        _display.SendIRCode(RemoteButton.Enter);

        var key = Assert.Single(Keys());
        Assert.Equal(string.Format(Envelope, "AAAAAQAAAAEAAABlAw=="), key.Payload);
        Assert.Equal("text/xml", key.ContentType);
        Assert.Equal(new Dictionary<string, string> { { "SOAPACTION", "\"urn:schemas-sony-com:service:IRCC:1#X_SendIRCC\"" } }, key.Headers);
    }

    [Theory]
    [InlineData(RemoteButton.Button1, "AAAAAQAAAAEAAAAAAw==")]
    [InlineData(RemoteButton.Button0, "AAAAAQAAAAEAAAAJAw==")]
    [InlineData(RemoteButton.Subtitle, "AAAAAgAAAJcAAAAoAw==")]
    [InlineData(RemoteButton.Back, "AAAAAgAAAJcAAAAjAw==")]
    [InlineData(RemoteButton.Menu, "AAAAAgAAAJcAAAA2Aw==")]
    [InlineData(RemoteButton.FastForward, "AAAAAgAAAJcAAAAcAw==")]
    [InlineData(RemoteButton.Blue, "AAAAAgAAAJcAAAAkAw==")]
    [InlineData(RemoteButton.PowerOff, "AAAAAQAAAAEAAAAvAw==")]
    public void SendIRCode_SendsTheButtonsCode(RemoteButton button, string code)
    {
        _display.SendIRCode(button);

        Assert.Equal(code, Code(Assert.Single(Keys())));
    }

    [Fact]
    public void SupportedButtons_LeaveOutTheKeysSonyHasNoCodeFor()
    {
        Assert.DoesNotContain(_display.SupportedButtons,
            button => button is RemoteButton.Guide or RemoteButton.Eject or RemoteButton.TopMenu or RemoteButton.PopupMenu or RemoteButton.PowerOn);
        Assert.Contains(RemoteButton.ChannelUp, _display.SupportedButtons);
    }

    [Fact]
    public void SendIRCode_GivenAnUnsupportedButton_SendsNothing_AndAddsAnErrorEvent()
    {
        _display.SendIRCode(RemoteButton.Guide);

        Assert.Empty(Keys());
        Assert.Contains(_display.Events, e => e.Type == EventType.Error && e.Info == "Unsupported button - Guide");
    }

    [Theory]
    [InlineData(RemoteButton.Power)]
    [InlineData(RemoteButton.PowerOff)]
    public void SendIRCode_GivenAPowerKey_LeavesTheDesiredPowerStateUnknown(RemoteButton button)
    {
        _display.PowerOn();

        _display.SendIRCode(button);

        Assert.Equal(PowerState.Unknown, _display.DesiredPowerState);
    }

    [Fact]
    public void ChannelUpDownAndSubtitles_SendTheirKeys()
    {
        _display.ChannelUp();
        _display.ChannelDown();
        _display.ToggleSubtitles();

        Assert.Equal(["AAAAAQAAAAEAAAAQAw==", "AAAAAQAAAAEAAAARAw==", "AAAAAgAAAJcAAAAoAw=="], Keys().Select(Code));
    }

    [Fact]
    public async Task SetChannel_SendsEachDigitKey_250msApart()
    {
        _display.SetChannel(709);

        Assert.Equal(["AAAAAQAAAAEAAAAGAw=="], Keys().Select(Code));
        await Wait.UntilAsync(_time, TimeSpan.FromMilliseconds(250), () => Keys().Count == 3, "Not every digit was sent");
        Assert.Equal(["AAAAAQAAAAEAAAAGAw==", "AAAAAQAAAAEAAAAJAw==", "AAAAAQAAAAEAAAAIAw=="], Keys().Select(Code));
    }

    [Fact]
    public void SetChannel_GivenANegativeChannel_SendsNothing_AndAddsAnErrorEvent()
    {
        _display.SetChannel(-3);

        Assert.Empty(Keys());
        Assert.Contains(_display.Events, e => e.Type == EventType.Error);
    }
}
