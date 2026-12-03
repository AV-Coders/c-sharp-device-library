using System.Net;
using System.Text.Json;
using AVCoders.Core;
using AVCoders.Core.Tests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using static AVCoders.Lighting.Tests.CasambiDocumentation;

namespace AVCoders.Lighting.Tests;

public abstract class CasambiTestBase
{
    protected const string ApiKey = "8aSdFG678M8nPL63FNe5fjrey42loASFWg64v29Se23GAm67576werQtyz1";
    protected const string NetworkId = "VcrTwqLZJ26UYMXxTClmpfZxELcrPUAa";
    protected const string SessionId = "KDRmwOqerOsTyrr0x9HLrGFe1nknEk3oRoT-Kz3DJ.wx97MTXQXC.ZbWwqt9ze0KwC6h3GCTlPsUemX8uvK5Ow__";
    protected const string Email = "name@address.com";
    protected const string Password = "p\"a\\ss";
    protected const string SessionPath = "/v1/networks/VcrTwqLZJ26UYMXxTClmpfZxELcrPUAa/session";
    protected const string NetworkPath = "/v1/networks/VcrTwqLZJ26UYMXxTClmpfZxELcrPUAa";
    protected const string Ping = "{\"method\":\"ping\",\"wire\":1}";
    protected const string InvalidValueTypeAsDocumented = "{ \"wireStatus\":\"invalidValueType\" }";

    protected const string OpenWireSucceedInvented = "{\"wireStatus\":\"openWireSucceed\",\"ref\":\"reference\"}";
    protected const string InvalidSessionInvented = "{\"wireStatus\":\"invalidSession\"}";
    protected const string KeyAuthenticateFailedInvented = "{\"wireStatus\":\"keyAuthenticateFailed\"}";
    protected const string KeyAuthorizeFailedInvented = "{\"wireStatus\":\"keyAuthorizeFailed\"}";
    protected const string TooManyWiresInvented = "{\"wireStatus\":\"tooManyWires\"}";
    protected const string OneWirePerNetworkInvented = "{\"wireStatus\":\"Only one wire allowed per network!\"}";
    protected const string TooManyWiresOpenedInvented = "{\"wireStatus\":\"Too many wires opened!\"}";
    protected const string InvalidDataInvented = "{\"wireStatus\":\"invalidData\"}";
    protected const string UnknownWireStatusInvented = "{\"wireStatus\":\"somethingNew\"}";
    protected const string PeerOnlineInvented = "{\"method\":\"peerChanged\",\"wire\":1,\"online\":true}";
    protected const string PeerOfflineInvented = "{\"method\":\"peerChanged\",\"wire\":1,\"online\":false}";
    protected const string UnitChangedWithoutAnIdInvented = "{\"method\":\"unitChanged\",\"wire\":1,\"name\":\"Nameless\"}";
    protected const string NetworkUpdatedInvented = "{\"method\":\"networkUpdated\",\"wire\":1}";
    protected const string UnauthorizedBodyInvented = "Api authorization failed.";
    protected const string ForbiddenBodyInvented = "Forbidden";
    protected const string GoneBodyInvented = "Invalid session.";
    protected const string NotFoundBodyInvented = "no such network";
    protected const string ServerErrorBodyInvented = "try later";
    protected const string SessionForAnotherNetworkInvented = "{\"other\":{\"sessionId\":\"abc\"}}";
    protected const string ReplacedSessionInvented = "replaced-session";

    protected static readonly string UnitChangedValid = UnitChangedAsDocumented
        .Replace("\"type\": \"Color\"\n", "\"type\": \"Color\",\n")
        .Replace("\"status\": \"ok\",\n}", "\"status\": \"ok\"\n}");

    protected static readonly string UnitStateAsAnEvent = UnitStateAsDocumented
        .Replace("{\n    \"id\": 18,", "{\n    \"method\": \"unitChanged\",\n    \"id\": 18,");

    protected readonly FakeTimeProvider Time = new();
    protected readonly Mock<RestComms> Rest = new("door.casambi.com", (ushort)443, "Casambi REST");
    protected readonly Mock<WebSocketClient> Socket = new("door.casambi.com", (ushort)443, "Casambi WebSocket", CommandStringFormat.Ascii);
    protected readonly List<string> Sent = [];

    protected CasambiTestBase()
    {
        Socket.Setup(x => x.Send(It.IsAny<string>())).Callback<string>(Sent.Add);
        Socket.Setup(x => x.Disconnect()).Callback(() =>
        {
            SetDesiredConnection(ConnectionState.Disconnected);
            SetConnection(ConnectionState.Disconnected);
        });
        Socket.Setup(x => x.Connect()).Callback(() => SetDesiredConnection(ConnectionState.Connected));
    }

    protected CasambiNetwork CreateNetwork() =>
        new("Casambi", Rest.Object, Socket.Object, ApiKey, NetworkId, Email, Password, Time);

    protected static string UnitChangedInvented(int unitId, string properties) =>
        $"{{\"method\":\"unitChanged\",\"wire\":1,\"id\":{unitId},{properties}}}";

    protected void Reply(string path, HttpStatusCode status, string body, string sentSession = SessionId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://door.casambi.com" + path));
        request.Headers.TryAddWithoutValidation("X-Casambi-Session", sentSession);
        Rest.Object.HttpResponseHandlers!.Invoke(new HttpResponseMessage(status) { Content = new StringContent(body), RequestMessage = request });
    }

    protected void SetConnection(ConnectionState state) => typeof(CommunicationClient)
        .GetProperty(nameof(CommunicationClient.ConnectionState))!.SetValue(Socket.Object, state);

    protected void SetDesiredConnection(ConnectionState state) => typeof(CommunicationClient)
        .GetProperty(nameof(CommunicationClient.DesiredConnectionState))!.SetValue(Socket.Object, state);

    protected void Receive(string message) => Socket.Object.ResponseHandlers!.Invoke(message);

    protected void OpenTheWire()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);
        Receive(PeerOnlineInvented);
    }

    protected void LogInAndOpenTheWire()
    {
        OpenTheWire();
        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);
    }

    protected int LoginPosts() => Rest.Invocations.Count(invocation =>
        invocation.Method.Name == nameof(RestComms.Post) && invocation.Arguments.Count == 3 &&
        (invocation.Arguments[0] as Uri)?.OriginalString == SessionPath);

    protected int NetworkReads() => Rest.Invocations.Count(invocation =>
        invocation.Method.Name == nameof(RestComms.Get) && invocation.Arguments.Count == 1 &&
        (invocation.Arguments[0] as Uri)?.OriginalString == NetworkPath);

    protected int Opens() => Sent.Count(message => message.StartsWith("{\"method\":\"open\""));
}

public class CasambiNetworkTest : CasambiTestBase
{
    private readonly CasambiNetwork _network;

    public CasambiNetworkTest()
    {
        _network = CreateNetwork();
    }

    private Issue? Ongoing(string key) => _network.GetOngoingIssues().SingleOrDefault(issue => issue.Key == key);

    private string? Detail(string label) => _network.Details.SingleOrDefault(detail => detail.Label == label)?.Value;

    [Fact]
    public void Constructor_SetsTheApiKeyOnBothClients_WithTheSocketDisconnectedFirst()
    {
        Rest.Verify(x => x.AddDefaultHeader("X-Casambi-Key", ApiKey), Times.Once);
        Socket.Verify(x => x.AddSubProtocol(ApiKey), Times.Once);
        Assert.Equal([nameof(WebSocketClient.Disconnect), nameof(WebSocketClient.AddSubProtocol)],
            Socket.Invocations.Select(invocation => invocation.Method.Name));
    }

    [Fact]
    public void Constructor_PostsTheEmailAndPasswordToTheNetworkSession()
    {
        var post = Assert.Single(Rest.Invocations, invocation => invocation.Method.Name == nameof(RestComms.Post));

        Assert.Equal(SessionPath, ((Uri)post.Arguments[0]).OriginalString);
        Assert.Equal("application/json", post.Arguments[2]);
        using var body = JsonDocument.Parse((string)post.Arguments[1]);
        Assert.Equal(["email", "password"], body.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(Email, body.RootElement.GetProperty("email").GetString());
        Assert.Equal(Password, body.RootElement.GetProperty("password").GetString());
    }

    [Fact]
    public void SessionReply_SetsTheSessionHeaderReadsTheNetworkAndConnectsTheSocket()
    {
        Socket.Verify(x => x.Connect(), Times.Never);

        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Rest.Verify(x => x.AddDefaultHeader("X-Casambi-Session", SessionId), Times.Once);
        Assert.Equal(1, NetworkReads());
        Socket.Verify(x => x.Connect(), Times.Once);
        Assert.Empty(Sent);
    }

    [Fact]
    public void EachConnect_SendsTheOpenMessage()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        SetConnection(ConnectionState.Connected);
        SetConnection(ConnectionState.Disconnected);
        SetConnection(ConnectionState.Connecting);
        SetConnection(ConnectionState.Connected);

        var open = $"{{\"method\":\"open\",\"id\":\"{NetworkId}\",\"session\":\"{SessionId}\",\"ref\":\"{_network.InstanceUid}\",\"wire\":1,\"type\":1}}";
        Assert.Equal([open, open], Sent);
    }

    [Fact]
    public void Ping_IsSentEveryFourMinutesWhileTheWireIsOpen()
    {
        OpenTheWire();
        Sent.Clear();

        Time.Advance(TimeSpan.FromMinutes(4) - TimeSpan.FromSeconds(1));
        Assert.Empty(Sent);

        Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([Ping], Sent);

        Receive(PongAsDocumented);
        Time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal([Ping, Ping], Sent);
    }

    [Fact]
    public void Ping_Unanswered_ReconnectsAndRaisesAMomentaryIssue()
    {
        OpenTheWire();
        Time.Advance(TimeSpan.FromMinutes(4));

        Time.Advance(TimeSpan.FromMinutes(4));

        Socket.Verify(x => x.Reconnect(), Times.Once);
        Assert.Contains(_network.GetIssues(), issue => issue.Key == "unanswered-ping" && issue.Status == IssueStatus.Momentary);
        Assert.Null(Ongoing("unanswered-ping"));
    }

    [Fact]
    public void Ping_UnansweredThreeTimesInARow_RaisesAnOngoingIssueUntilAPong()
    {
        OpenTheWire();

        Time.Advance(TimeSpan.FromMinutes(24));

        Socket.Verify(x => x.Reconnect(), Times.Exactly(3));
        Assert.NotNull(Ongoing("unanswered-ping"));

        Time.Advance(TimeSpan.FromMinutes(4));
        Receive(PongAsDocumented);

        Assert.Null(Ongoing("unanswered-ping"));
    }

    [Fact]
    public void PingTimer_WhileTheWireIsNotOpen_SendsTheOpenMessageAgain()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(TooManyWiresInvented);

        Time.Advance(TimeSpan.FromMinutes(4));

        Assert.Equal(2, Opens());
        Assert.DoesNotContain(Ping, Sent);
    }

    [Fact]
    public void RecallScene_SendsControlScene()
    {
        OpenTheWire();
        Sent.Clear();

        _network.RecallScene(1, 50);
        _network.RecallScene(2);

        Assert.Equal([
            "{\"wire\":1,\"method\":\"controlScene\",\"id\":1,\"level\":0.5}",
            "{\"wire\":1,\"method\":\"controlScene\",\"id\":2,\"level\":1}"
        ], Sent);
        Assert.Contains(_network.Events, entry => entry.Info == "Recalled scene 1 at 50%");
    }

    [Fact]
    public void SetGroupLevel_SendsControlGroup()
    {
        OpenTheWire();
        Sent.Clear();

        _network.SetGroupLevel(3, 25);

        Assert.Equal(["{\"wire\":1,\"method\":\"controlGroup\",\"id\":3,\"level\":0.25}"], Sent);
    }

    [Fact]
    public void SetNetworkLevel_SendsControlNetwork()
    {
        OpenTheWire();
        Sent.Clear();

        _network.SetNetworkLevel(0);

        Assert.Equal(["{\"wire\":1,\"method\":\"controlNetwork\",\"level\":0}"], Sent);
    }

    [Fact]
    public void SetUnitsLevel_SendsControlUnits()
    {
        OpenTheWire();
        Sent.Clear();

        _network.SetUnitsLevel([10, 77], 50);

        Assert.Equal(["{\"wire\":1,\"method\":\"controlUnits\",\"targetControls\":{\"Dimmer\":{\"value\":0.5}},\"ids\":[10,77]}"], Sent);
    }

    [Fact]
    public void SetUnitsLevel_WithNoUnitIds_SendsNothing()
    {
        OpenTheWire();
        Sent.Clear();

        _network.SetUnitsLevel([], 50);

        Assert.Empty(Sent);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void NetworkLevels_OutOfRange_SendNothing(int level)
    {
        OpenTheWire();
        Sent.Clear();

        _network.RecallScene(1, level);
        _network.SetGroupLevel(3, level);
        _network.SetNetworkLevel(level);
        _network.SetUnitsLevel([10], level);

        Assert.Empty(Sent);
    }

    [Fact]
    public void Commands_WhileTheWireIsNotOpen_AreNotSentAndRecordNoEvent()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Sent.Clear();
        var light = new CasambiLight("Luminaire", _network, 45);

        _network.RecallScene(1);
        _network.SetGroupLevel(3, 50);
        _network.SetNetworkLevel(50);
        _network.SetUnitsLevel([12], 50);
        light.SetLevel(50);
        light.SetColourTemperature(3000);
        light.SetRgb(1, 2, 3);
        light.SetOnOff(true);

        Assert.Empty(Sent);
        Assert.DoesNotContain(_network.Events, entry => entry.Info.StartsWith("Recalled") || entry.Info.StartsWith("Set "));
        Assert.DoesNotContain(light.Events, entry => entry.Info.StartsWith("Set "));
    }

    [Fact]
    public void Reconnect_AfterARefusedCommand_SendsTheOpenMessageFirst()
    {
        OpenTheWire();
        SetConnection(ConnectionState.Disconnected);
        Sent.Clear();
        _network.SetNetworkLevel(50);

        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);
        _network.SetNetworkLevel(50);

        Assert.Equal(2, Sent.Count);
        Assert.StartsWith("{\"method\":\"open\"", Sent[0]);
        Assert.Equal("{\"wire\":1,\"method\":\"controlNetwork\",\"level\":0.5}", Sent[1]);
    }

    [Fact]
    public void NetworkReply_ShowsTheScenesGroupsUnitsAndDetails()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);

        Assert.Equal([("Timer", 1), ("Presence", 2)], _network.Scenes.Select(scene => (scene.Name, scene.Id)));
        Assert.Equal([12], _network.Scenes[0].UnitIds);
        Assert.Equal([("Demo Group", 3)], _network.Groups.Select(group => (group.Name, group.Id)));
        Assert.Equal([12], _network.Groups[0].UnitIds);
        Assert.Equal([12, 15, 18], _network.Units.Select(unit => unit.Id));
        Assert.Equal(new CasambiUnit("CBM #5656", 12, "Luminaire", 3, "80dfc3a5e41d", "32.10", "5656"), _network.Units[0]);
        Assert.Equal("Demo Room", Detail("Network Name"));
        Assert.Equal("Demo iPad", Detail("Gateway"));
        Assert.Equal("125", Detail("Revision"));
        Assert.Equal(NetworkId, Detail("Network ID"));
        Assert.Empty(_network.GetOngoingIssues());
    }

    [Fact]
    public void NetworkReply_WithGroupUnitsAsTheGroupsExampleGivesThem_ReadsTheUnitIds()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented.Replace("\"0\": 12", "\"id\": 12"));

        Assert.Equal([12], _network.Groups[0].UnitIds);
    }

    [Fact]
    public void NetworkReply_WithoutAGateway_RemovesTheGatewayDetail()
    {
        var withoutGateway = NetworkAsDocumented.Replace("    \"gateway\": {\n        \"name\": \"Demo iPad\"\n    },\n", "");
        Assert.DoesNotContain("gateway", withoutGateway);
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);

        Reply(NetworkPath, HttpStatusCode.OK, withoutGateway);

        Assert.Null(Detail("Gateway"));
    }

    [Fact]
    public void NetworkReply_FiresEachListHandlerOncePerChange()
    {
        var scenes = 0;
        var groups = 0;
        var units = 0;
        _network.ScenesChangeHandlers += _ => scenes++;
        _network.GroupsChangeHandlers += _ => groups++;
        _network.UnitsChangeHandlers += _ => units++;
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);
        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);

        Assert.Equal((1, 1, 1), (scenes, groups, units));

        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented.Replace("\"name\": \"Timer\"", "\"name\": \"Evening\""));

        Assert.Equal((2, 1, 1), (scenes, groups, units));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, NotFoundBodyInvented)]
    [InlineData(HttpStatusCode.InternalServerError, ServerErrorBodyInvented)]
    public void NetworkReply_ThatFails_RaisesAnIssueWithTheStatusAndBodyAndReadsAgainAfterThirtySeconds(HttpStatusCode status, string body)
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Reply(NetworkPath, status, body);

        var issue = Ongoing("inventory");
        Assert.Contains(((int)status).ToString(), issue?.Message);
        Assert.Contains(body, issue?.Message);

        Time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(1, NetworkReads());

        Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, NetworkReads());
        Assert.Contains(body, Ongoing("inventory")?.Message);

        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);
        Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Null(Ongoing("inventory"));
        Assert.Equal(2, NetworkReads());
    }

    [Fact]
    public void NetworkRead_WithNoReply_RaisesAnIssueAndReadsAgainEveryThirtySeconds()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Contains("no reply", Ongoing("inventory")?.Message);
        Assert.Equal(2, NetworkReads());

        Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(3, NetworkReads());
    }

    [Fact]
    public void NetworkReply_ThatIsMalformed_RaisesAnIssueWithTheBodyAndReadsAgain()
    {
        var malformed = NetworkAsDocumented.Replace("\"id\": 12,", "\"id\": \"twelve\",");
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Reply(NetworkPath, HttpStatusCode.OK, malformed);

        Assert.Contains("\"id\": \"twelve\"", Ongoing("inventory")?.Message);
        Assert.Empty(_network.Units);

        Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(2, NetworkReads());
    }

    [Fact]
    public void InvalidSession_MoreThanThirtySecondsAfterTheLogin_DisconnectsTheSocketAndLogsInAgainAtOnce()
    {
        LogInAndOpenTheWire();
        Time.Advance(TimeSpan.FromSeconds(31));

        Receive(InvalidSessionInvented);

        Assert.Equal(2, LoginPosts());
        Assert.Null(Ongoing("session"));
        Socket.Verify(x => x.Disconnect(), Times.Exactly(2));

        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Socket.Verify(x => x.Connect(), Times.Exactly(2));
    }

    [Fact]
    public void InvalidSession_WithinThirtySecondsOfTheLogin_WaitsFiveMinutesEvenAfterTheNetworkWasRead()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);
        SetConnection(ConnectionState.Connected);
        Time.Advance(TimeSpan.FromSeconds(30));

        Receive(InvalidSessionInvented);
        Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));

        Assert.Equal(1, LoginPosts());
        Assert.Contains(InvalidSessionInvented, Ongoing("session")?.Message);
        Assert.Equal(CommunicationState.Error, _network.CommunicationState);
        Socket.Verify(x => x.Disconnect(), Times.Exactly(2));
        Socket.Verify(x => x.Connect(), Times.Once);

        Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(2, LoginPosts());
    }

    [Fact]
    public void Gone_MoreThanThirtySecondsAfterTheLogin_LogsInAgainAtOnce()
    {
        LogInAndOpenTheWire();
        Time.Advance(TimeSpan.FromSeconds(31));

        Reply(NetworkPath, HttpStatusCode.Gone, GoneBodyInvented);

        Assert.Equal(2, LoginPosts());
        Assert.Null(Ongoing("session"));
    }

    [Fact]
    public void Gone_WithinThirtySecondsOfTheLogin_WaitsFiveMinutes()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Reply(NetworkPath, HttpStatusCode.Gone, GoneBodyInvented);
        Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));

        Assert.Equal(1, LoginPosts());
        Assert.Equal(1, NetworkReads());
        Assert.Contains(GoneBodyInvented, Ongoing("session")?.Message);

        Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(2, LoginPosts());
    }

    [Fact]
    public void Gone_ForAReadSentWithAReplacedSession_IsIgnored()
    {
        LogInAndOpenTheWire();
        Time.Advance(TimeSpan.FromSeconds(31));

        Reply(NetworkPath, HttpStatusCode.Gone, GoneBodyInvented, ReplacedSessionInvented);

        Assert.Equal(1, LoginPosts());
        Socket.Verify(x => x.Disconnect(), Times.Once);
        Assert.Empty(_network.GetOngoingIssues());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, UnauthorizedBodyInvented)]
    [InlineData(HttpStatusCode.Forbidden, ForbiddenBodyInvented)]
    public void RejectedLogin_IsTriedAgainOnlyEveryFiveMinutes(HttpStatusCode status, string body)
    {
        Reply(SessionPath, status, body);

        var issue = Ongoing("login");
        Assert.Equal(IssueSeverity.Critical, issue?.Severity);
        Assert.Contains(((int)status).ToString(), issue?.Message);
        Assert.Contains(body, issue?.Message);
        Assert.Contains(Email, issue?.Message);
        Assert.Equal(CommunicationState.Error, _network.CommunicationState);
        Socket.Verify(x => x.Connect(), Times.Never);

        Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(1, LoginPosts());

        Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, LoginPosts());

        Reply(SessionPath, status, body);
        Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(2, LoginPosts());

        Time.Advance(TimeSpan.FromSeconds(1));
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        Assert.Equal(3, LoginPosts());
        Assert.Null(Ongoing("login"));
        Assert.NotEqual(CommunicationState.Error, _network.CommunicationState);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public void FailedLogin_ThatIsNotARejection_IsTriedAgainAfterThirtySeconds(HttpStatusCode status)
    {
        Reply(SessionPath, status, ServerErrorBodyInvented);

        Assert.Contains(ServerErrorBodyInvented, Ongoing("login")?.Message);

        Time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(1, LoginPosts());

        Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, LoginPosts());
    }

    [Fact]
    public void Login_WithNoReply_IsTriedAgainAfterThirtySeconds()
    {
        Time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(1, LoginPosts());

        Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, LoginPosts());
    }

    [Fact]
    public void Login_WhileALoginIsInFlight_DiscardsItsReplyAndThenLogsIn()
    {
        _network.Login();

        Assert.Equal(1, LoginPosts());

        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Assert.Equal(2, LoginPosts());
        Rest.Verify(x => x.AddDefaultHeader("X-Casambi-Session", It.IsAny<string>()), Times.Never);

        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Assert.Equal(2, LoginPosts());
        Rest.Verify(x => x.AddDefaultHeader("X-Casambi-Session", SessionId), Times.Once);
    }

    [Fact]
    public void SetCredentials_WhileALoginIsInFlight_DiscardsTheRejectionAndLogsInWithTheNewCredentials()
    {
        _network.SetCredentials("other@address.com", "secret");

        Assert.Equal(1, LoginPosts());

        Reply(SessionPath, HttpStatusCode.Unauthorized, UnauthorizedBodyInvented);

        Assert.Null(Ongoing("login"));
        Assert.Equal(2, LoginPosts());
        Rest.Verify(x => x.Post(It.IsAny<Uri>(), "{\"email\":\"other@address.com\",\"password\":\"secret\"}", "application/json"), Times.Once);

        Reply(SessionPath, HttpStatusCode.Unauthorized, UnauthorizedBodyInvented);

        Assert.Contains("other@address.com", Ongoing("login")?.Message);
        Assert.DoesNotContain(Email, Ongoing("login")?.Message);
    }

    [Fact]
    public void LoginReply_WhenNoLoginIsInFlight_IsIgnored()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Reply(SessionPath, HttpStatusCode.Unauthorized, UnauthorizedBodyInvented);

        Assert.Null(Ongoing("login"));
        Assert.Equal(1, LoginPosts());
    }

    [Fact]
    public void SessionReply_WithoutTheNetwork_RaisesAnIssueWithTheBody()
    {
        Reply(SessionPath, HttpStatusCode.OK, SessionForAnotherNetworkInvented);

        Assert.Contains(SessionForAnotherNetworkInvented, Ongoing("login")?.Message);
        Rest.Verify(x => x.AddDefaultHeader("X-Casambi-Session", It.IsAny<string>()), Times.Never);
        Socket.Verify(x => x.Connect(), Times.Never);
    }

    [Fact]
    public void SetCredentials_AfterARejectedLogin_LogsInAtOnceWithTheNewCredentials()
    {
        Reply(SessionPath, HttpStatusCode.Unauthorized, UnauthorizedBodyInvented);

        _network.SetCredentials("other@address.com", "secret");

        Assert.Equal(2, LoginPosts());
        Rest.Verify(x => x.Post(It.IsAny<Uri>(), "{\"email\":\"other@address.com\",\"password\":\"secret\"}", "application/json"), Times.Once);
    }

    [Fact]
    public void SetApiKey_DisconnectsTheSocketReplacesTheKeyOnBothClientsAndLogsIn()
    {
        LogInAndOpenTheWire();

        _network.SetApiKey("new-key");

        Rest.Verify(x => x.AddDefaultHeader("X-Casambi-Key", "new-key"), Times.Once);
        Socket.Verify(x => x.RemoveSubProtocol(ApiKey), Times.Once);
        Socket.Verify(x => x.AddSubProtocol("new-key"), Times.Once);
        Socket.Verify(x => x.Disconnect(), Times.Exactly(2));
        Assert.Equal(2, LoginPosts());
    }

    [Theory]
    [InlineData(KeyAuthenticateFailedInvented, "api-key")]
    [InlineData(KeyAuthorizeFailedInvented, "api-key")]
    [InlineData(TooManyWiresInvented, "wire")]
    [InlineData(OneWirePerNetworkInvented, "wire")]
    [InlineData(TooManyWiresOpenedInvented, "wire")]
    public void WireStatusFailure_RaisesACriticalIssueWithTheRawMessage_AndStaysInErrorWhenTheSocketCloses(string message, string issueKey)
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);

        Receive(message);

        var issue = Ongoing(issueKey);
        Assert.Equal(IssueSeverity.Critical, issue?.Severity);
        Assert.Contains(message, issue?.Message);
        Assert.Equal(message, Detail("Wire Status"));
        Assert.Equal(CommunicationState.Error, _network.CommunicationState);

        SetConnection(ConnectionState.Disconnected);

        Assert.Equal(CommunicationState.Error, _network.CommunicationState);

        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);

        Assert.Null(Ongoing(issueKey));
        Assert.Equal(CommunicationState.Unknown, _network.CommunicationState);
    }

    [Theory]
    [InlineData(InvalidValueTypeAsDocumented)]
    [InlineData(InvalidDataInvented)]
    public void BadMessageReply_RaisesAMomentaryIssueWithTheRawReplyAndTheLastMessageSent(string message)
    {
        OpenTheWire();
        _network.SetNetworkLevel(50);

        Receive(message);

        var issue = Assert.Single(_network.GetIssues(), issue => issue.Key == "rejected-command");
        Assert.Equal(IssueStatus.Momentary, issue.Status);
        Assert.Contains(message, issue.Message);
        Assert.Contains("{\"wire\":1,\"method\":\"controlNetwork\",\"level\":0.5}", issue.Message);
        Assert.Equal(CommunicationState.Okay, _network.CommunicationState);
        Assert.Equal(OpenWireSucceedInvented, Detail("Wire Status"));
    }

    [Fact]
    public void UnknownWireStatus_RaisesAMomentaryIssueWithTheRawMessage()
    {
        Receive(UnknownWireStatusInvented);

        Assert.Contains(_network.GetIssues(), issue => issue.Key == "wire-status" && issue.Message.Contains(UnknownWireStatusInvented));
        Assert.Equal(UnknownWireStatusInvented, Detail("Wire Status"));
    }

    [Fact]
    public void NetworkUpdated_ReadsTheNetworkAndSendsTheOpenMessageAgain()
    {
        LogInAndOpenTheWire();

        Receive(NetworkUpdatedInvented);

        Assert.Equal(2, NetworkReads());
        Assert.Equal(2, Opens());
    }

    [Fact]
    public void TooManyWires_WhileTheWireIsOpen_RaisesNoIssueAndKeepsTheWireStatus()
    {
        LogInAndOpenTheWire();

        Receive(OneWirePerNetworkInvented);

        Assert.Empty(_network.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _network.CommunicationState);
        Assert.Equal(OpenWireSucceedInvented, Detail("Wire Status"));
    }

    [Fact]
    public void OpenWireSucceed_WithNoGateway_RaisesAnIssueAfterThirtySecondsUntilAnOnlinePeerChange()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);

        Time.Advance(TimeSpan.FromSeconds(29));
        Assert.Null(Ongoing("gateway"));
        Assert.Equal(CommunicationState.Unknown, _network.CommunicationState);

        Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(IssueSeverity.Critical, Ongoing("gateway")?.Severity);
        Assert.Equal(CommunicationState.Error, _network.CommunicationState);

        Receive(PeerOfflineInvented);
        Assert.NotNull(Ongoing("gateway"));
        Assert.Equal(CommunicationState.Error, _network.CommunicationState);
        Assert.Equal(PeerOfflineInvented, Detail("Last Peer Change"));

        Receive(PeerOnlineInvented);
        Assert.Null(Ongoing("gateway"));
        Assert.Equal(CommunicationState.Degraded, _network.CommunicationState);
        Assert.Equal(PeerOnlineInvented, Detail("Last Peer Change"));
    }

    [Fact]
    public void PeerChanged_Offline_DoesNotStopTheGatewayWait()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);

        Receive(PeerOfflineInvented);
        Time.Advance(TimeSpan.FromSeconds(30));

        Assert.NotNull(Ongoing("gateway"));
    }

    [Fact]
    public void UnitChanged_CountsAsAGateway()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);

        Receive(UnitChangedValid);
        Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Null(Ongoing("gateway"));
        Assert.Equal(CommunicationState.Degraded, _network.CommunicationState);
    }

    [Fact]
    public void ReopenAfterNetworkUpdated_OnceAGatewayWasSeen_DoesNotStartTheGatewayWaitAgain()
    {
        LogInAndOpenTheWire();

        Receive(NetworkUpdatedInvented);
        Receive(OpenWireSucceedInvented);
        Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Null(Ongoing("gateway"));
        Assert.Equal(CommunicationState.Degraded, _network.CommunicationState);
    }

    [Fact]
    public void ReopenBeforeAGatewayWasSeen_DoesNotRestartTheGatewayWait()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);
        Time.Advance(TimeSpan.FromSeconds(20));

        Receive(OpenWireSucceedInvented);
        Time.Advance(TimeSpan.FromSeconds(10));

        Assert.NotNull(Ongoing("gateway"));
    }

    [Fact]
    public void Disconnected_SetsTheNetworkToNotConnectedAndItsLightsToUnknown()
    {
        var light = new CasambiLight("Luminaire", _network, 45);
        OpenTheWire();
        Receive(UnitChangedValid);

        SetConnection(ConnectionState.Disconnected);

        Assert.Equal(CommunicationState.NotConnected, _network.CommunicationState);
        Assert.Equal(CommunicationState.Unknown, light.CommunicationState);
    }

    [Fact]
    public void Reconnected_AfterTheGatewayIssue_SetsTheNetworkToUnknown()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);
        Time.Advance(TimeSpan.FromSeconds(30));
        SetConnection(ConnectionState.Disconnected);

        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);

        Assert.NotNull(Ongoing("gateway"));
        Assert.Equal(CommunicationState.Unknown, _network.CommunicationState);
    }

    [Fact]
    public void FromConstruction_TheNetworkIsNotConnected_AndALoginWithNoReplyRaisesTheLoginIssue()
    {
        Assert.Equal(CommunicationState.NotConnected, _network.CommunicationState);
        Assert.Empty(_network.GetOngoingIssues());

        Time.Advance(TimeSpan.FromSeconds(30));

        var issue = Ongoing("login");
        Assert.Equal(IssueSeverity.Critical, issue?.Severity);
        Assert.Contains("no reply", issue?.Message);
        Assert.Contains("door.casambi.com" + SessionPath, issue?.Message);
        Assert.Contains(Email, issue?.Message);
        Assert.Equal(CommunicationState.Error, _network.CommunicationState);

        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Assert.Null(Ongoing("login"));
        Assert.Equal(CommunicationState.Unknown, _network.CommunicationState);
    }

    [Fact]
    public void RejectedSession_WhileTheDriverHoldsTheSocket_IsErrorNotNotAttempted()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);

        Receive(InvalidSessionInvented);

        Assert.Equal(ConnectionState.Disconnected, Socket.Object.DesiredConnectionState);
        Assert.Equal(CommunicationState.Error, _network.CommunicationState);
    }

    [Fact]
    public void SocketDisconnectedBySomeoneElse_IsNotAttempted_AndTheDriverDoesNotConnectIt()
    {
        LogInAndOpenTheWire();

        Socket.Object.Disconnect();

        Assert.Equal(CommunicationState.NotAttempted, _network.CommunicationState);

        _network.Login();
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Socket.Verify(x => x.Connect(), Times.Once);
        Socket.Verify(x => x.Reconnect(), Times.Never);
        Assert.Equal(CommunicationState.NotAttempted, _network.CommunicationState);
        Assert.Equal(1, Opens());
    }

    [Fact]
    public void SocketDisconnectedBySomeoneElse_WhileTheWireIssueIsRaised_IsNotAttempted()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(TooManyWiresInvented);

        Socket.Object.Disconnect();

        Assert.NotNull(Ongoing("wire"));
        Assert.Equal(CommunicationState.NotAttempted, _network.CommunicationState);
    }

    [Fact]
    public void NetworkReply_ForAReadSentBeforeTheSessionWasRejected_ChangesNothing()
    {
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        SetConnection(ConnectionState.Connected);
        Receive(InvalidSessionInvented);

        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);

        Assert.NotNull(Ongoing("session"));
        Assert.Equal(CommunicationState.Error, _network.CommunicationState);
        Assert.Empty(_network.Units);
    }

    [Fact]
    public void Login_OnAnOpenWire_ReconnectsTheSocketAndOpensOnceWithTheNewSession()
    {
        var newSession = NetworkSessionAsDocumented.Replace(SessionId, ReplacedSessionInvented);
        LogInAndOpenTheWire();

        _network.Login();
        Reply(SessionPath, HttpStatusCode.OK, newSession);

        Socket.Verify(x => x.Reconnect(), Times.Once);
        Socket.Verify(x => x.Connect(), Times.Once);
        Assert.Equal(1, Opens());

        SetConnection(ConnectionState.Disconnected);
        SetConnection(ConnectionState.Connected);

        Assert.Equal(2, Opens());
        Assert.Single(Sent, message => message.Contains($"\"session\":\"{ReplacedSessionInvented}\""));
    }

    [Fact]
    public void Disconnected_RemovesTheWireStatusDetail()
    {
        OpenTheWire();
        Assert.Equal(OpenWireSucceedInvented, Detail("Wire Status"));

        SetConnection(ConnectionState.Disconnected);

        Assert.Null(Detail("Wire Status"));
    }

    [Fact]
    public void SessionReply_ArrivingWhileTheSocketIsBeingHeld_WaitsUntilTheHoldIsDone()
    {
        LogInAndOpenTheWire();
        _network.Login();
        var replyWaited = false;
        Task? reply = null;
        Socket.Setup(x => x.Disconnect()).Callback(() =>
        {
            SetDesiredConnection(ConnectionState.Disconnected);
            SetConnection(ConnectionState.Disconnected);
            reply = Task.Run(() => Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented));
            replyWaited = !reply.Wait(TimeSpan.FromMilliseconds(200));
        });

        _network.SetCredentials("other@address.com", "secret");
        reply!.Wait();

        Assert.True(replyWaited);
        Assert.Equal(ConnectionState.Disconnected, Socket.Object.DesiredConnectionState);
        Socket.Verify(x => x.Connect(), Times.Once);
        Assert.Equal(3, LoginPosts());

        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);

        Socket.Verify(x => x.Connect(), Times.Exactly(2));
        Assert.Equal(ConnectionState.Connected, Socket.Object.DesiredConnectionState);
    }

    [Fact]
    public void Message_ThatIsNotJson_IsLoggedWithItsText()
    {
        Receive("not json");

        Assert.Contains("not json", Assert.Single(_network.Errors).Message);
    }

    [Fact]
    public void PowerOnAndPowerOff_SendNothing()
    {
        OpenTheWire();
        Sent.Clear();

        _network.PowerOn();
        _network.PowerOff();

        Assert.Empty(Sent);
    }
}

public class CasambiLightTest : CasambiTestBase
{
    private const string Prefix = "{\"wire\":1,\"method\":\"controlUnit\",\"id\":45,\"targetControls\":";
    private readonly CasambiNetwork _network;
    private readonly CasambiLight _light;

    public CasambiLightTest()
    {
        _network = CreateNetwork();
        _light = new CasambiLight("Luminaire", _network, 45);
        OpenTheWire();
        Sent.Clear();
    }

    private Issue? Ongoing(string key) => _light.GetOngoingIssues().SingleOrDefault(issue => issue.Key == key);

    private string? Detail(string label) => _light.Details.SingleOrDefault(detail => detail.Label == label)?.Value;

    [Theory]
    [InlineData(0, "0")]
    [InlineData(50, "0.5")]
    [InlineData(33, "0.33")]
    [InlineData(100, "1")]
    public void SetLevel_SendsTheDimmerValue(int level, string expected)
    {
        _light.SetLevel(level);

        Assert.Equal([$"{Prefix}{{\"Dimmer\":{{\"value\":{expected}}}}}}}"], Sent);
    }

    [Fact]
    public void PowerOnAndPowerOff_SendTheDimmerAtOneAndZero()
    {
        _light.PowerOn();
        _light.PowerOff();

        Assert.Equal([$"{Prefix}{{\"Dimmer\":{{\"value\":1}}}}}}", $"{Prefix}{{\"Dimmer\":{{\"value\":0}}}}}}"], Sent);
    }

    [Fact]
    public void RecallPreset_SendsControlSceneAtFullLevel()
    {
        _light.RecallPreset(2);

        Assert.Equal(["{\"wire\":1,\"method\":\"controlScene\",\"id\":2,\"level\":1}"], Sent);
    }

    [Fact]
    public void SetColourTemperature_SendsTheKelvinAndTheTunableWhiteSource()
    {
        _light.SetColourTemperature(5000);

        Assert.Equal([$"{Prefix}{{\"ColorTemperature\":{{\"value\":5000}},\"Colorsource\":{{\"source\":\"TW\"}}}}}}"], Sent);
        Assert.Contains(_light.Events, entry => entry.Info == "Set the colour temperature to 5000 K");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2699)]
    [InlineData(6001)]
    public void SetColourTemperature_OutsideTheRangeTheUnitReported_SendsNothing(int kelvin)
    {
        Receive(UnitChangedValid);

        _light.SetColourTemperature(kelvin);

        Assert.Empty(Sent);
    }

    [Fact]
    public void SetHueSaturation_SendsTheHueSaturationAndTheRgbSource()
    {
        _light.SetHueSaturation(0.5, 0.5);

        Assert.Equal([$"{Prefix}{{\"RGB\":{{\"hue\":0.5,\"sat\":0.5}},\"Colorsource\":{{\"source\":\"RGB\"}}}}}}"], Sent);
    }

    [Fact]
    public void SetRgb_SendsTheRgbTextAndTheRgbSource()
    {
        _light.SetRgb(0, 125, 255);

        Assert.Equal([$"{Prefix}{{\"RGB\":{{\"rgb\":\"rgb(0, 125, 255)\"}},\"Colorsource\":{{\"source\":\"RGB\"}}}}}}"], Sent);
    }

    [Fact]
    public void SetXy_SendsTheCoordinatesAndTheXySource()
    {
        _light.SetXy(0.375, 0.425);

        Assert.Equal([$"{Prefix}{{\"XY\":{{\"x\":0.375,\"y\":0.425}},\"Colorsource\":{{\"source\":\"XY\"}}}}}}"], Sent);
    }

    [Fact]
    public void SetColourBalance_SendsTheColourBalanceValue()
    {
        _light.SetColourBalance(0.5);

        Assert.Equal([$"{Prefix}{{\"ColorBalance\":{{\"value\":0.5}}}}}}"], Sent);
    }

    [Fact]
    public void SetSlider_SendsTheSliderValue()
    {
        _light.SetSlider(75.0);
        _light.SetSlider(4, 0.5);

        Assert.Equal([$"{Prefix}{{\"Slider\":{{\"value\":75}}}}}}", $"{Prefix}{{\"slider4\":{{\"value\":0.5}}}}}}"], Sent);
    }

    [Fact]
    public void SetOnOff_SendsOneOrZero()
    {
        _light.SetOnOff(true);
        _light.SetOnOff(false);
        _light.SetOnOff(0, false);

        Assert.Equal([
            $"{Prefix}{{\"OnOff\":{{\"value\":1}}}}}}",
            $"{Prefix}{{\"OnOff\":{{\"value\":0}}}}}}",
            $"{Prefix}{{\"onoff0\":{{\"value\":0}}}}}}"
        ], Sent);
    }

    [Fact]
    public void SetDimmer_SendsTheIndexedDimmer()
    {
        _light.SetDimmer(1, 100);

        Assert.Equal([$"{Prefix}{{\"dimmer1\":{{\"value\":1}}}}}}"], Sent);
    }

    [Fact]
    public void OutOfRangeValues_SendNothing()
    {
        _light.SetLevel(101);
        _light.SetHueSaturation(1.1, 0.5);
        _light.SetHueSaturation(0.5, double.NaN);
        _light.SetXy(0.76, 0.4);
        _light.SetXy(0.4, 0.86);
        _light.SetColourBalance(-0.1);
        _light.SetSlider(8, 1);
        _light.SetSlider(double.PositiveInfinity);
        _light.SetOnOff(8, true);
        _light.SetDimmer(4, 50);
        _light.SetDimmer(0, 101);

        Assert.Empty(Sent);
    }

    [Fact]
    public void UnitChanged_AsDocumented_IsNotValidJsonSoItIsLoggedAndChangesNothing()
    {
        Receive(UnitChangedAsDocumented);

        Assert.Contains("Example Luminaire", Assert.Single(_network.Errors).Message);
        Assert.Equal(0u, _light.Brightness);
        Assert.Equal(PowerState.Unknown, _light.PowerState);
        Assert.Equal(CommunicationState.Unknown, _light.CommunicationState);
    }

    [Fact]
    public void UnitChanged_UpdatesTheLevelPowerAndCommunicationState()
    {
        List<uint> levels = [];
        _light.BrightnessChangeHandlers += levels.Add;

        Receive(UnitChangedValid);

        Assert.Equal(50u, _light.Brightness);
        Assert.Equal([50u], levels);
        Assert.Equal(PowerState.On, _light.PowerState);
        Assert.Equal(CommunicationState.Okay, _light.CommunicationState);
        Assert.Empty(_light.GetOngoingIssues());
        Assert.Empty(_light.Errors);
    }

    [Fact]
    public void UnitChanged_UpdatesTheColourControls()
    {
        List<uint> temperatures = [];
        List<string> sources = [];
        List<string> colours = [];
        List<CasambiXy> coordinates = [];
        _light.ColourTemperatureChangeHandlers += temperatures.Add;
        _light.ColourSourceChangeHandlers += sources.Add;
        _light.RgbChangeHandlers += colours.Add;
        _light.XyChangeHandlers += coordinates.Add;

        Receive(UnitChangedValid);
        Receive(UnitChangedValid);

        Assert.Equal([6000u], temperatures);
        Assert.Equal(2700u, _light.MinimumColourTemperature);
        Assert.Equal(6000u, _light.MaximumColourTemperature);
        Assert.Equal(["XY"], sources);
        Assert.Equal(["rgb(255, 143, 255)"], colours);
        Assert.Equal([new CasambiXy(0.368343917, 0.13)], coordinates);
        Assert.Null(_light.HueSaturation);
    }

    [Fact]
    public void UnitChanged_WithTheNestedControlsOfTheUnitStateExample_UpdatesTheControlsAndTheActiveScene()
    {
        var light = new CasambiLight("TestUnit", _network, 18);
        List<int> activeScenes = [];
        light.ActiveSceneChangeHandlers += activeScenes.Add;

        Receive(UnitStateAsAnEvent);
        Receive(UnitStateAsAnEvent);

        Assert.Equal("XY", light.ColourSource);
        Assert.Equal(6000u, light.ColourTemperature);
        Assert.Equal("rgb(136, 255, 255)", light.Rgb);
        Assert.Equal(new CasambiXy(0.14753297508549096, 0.13727405959941377), light.Xy);
        Assert.Equal(100u, light.Brightness);
        Assert.Equal([4], activeScenes);
        Assert.Equal(4, light.ActiveSceneId);
        Assert.Equal("4", light.Details.Single(detail => detail.Label == "Active Scene ID").Value);
        Assert.Contains("\"status_message\", condition 134", light.GetOngoingIssues().Single(issue => issue.Key == "unit-status").Message);
    }

    [Fact]
    public void UnitChanged_WithInventedSliderOnOffBalanceAndHueControls_UpdatesThem()
    {
        List<double> sliders = [];
        List<double> balances = [];
        List<PowerState> onOffs = [];
        List<CasambiHueSaturation> hues = [];
        _light.SliderChangeHandlers += sliders.Add;
        _light.ColourBalanceChangeHandlers += balances.Add;
        _light.OnOffChangeHandlers += onOffs.Add;
        _light.HueSaturationChangeHandlers += hues.Add;

        Receive(UnitChangedInvented(45, "\"controls\":[{\"type\":\"Slider\",\"value\":75,\"min\":0,\"max\":100},{\"type\":\"WhiteColorBalance\",\"value\":0.25},{\"type\":\"OnOff\",\"value\":1},{\"type\":\"Color\",\"hue\":0.5,\"sat\":0.75,\"rgb\":\"rgb(64, 255, 255)\"}]"));

        Assert.Equal([75.0], sliders);
        Assert.Equal(100.0, _light.MaximumSlider);
        Assert.Equal([0.25], balances);
        Assert.Equal([PowerState.On], onOffs);
        Assert.Equal([new CasambiHueSaturation(0.5, 0.75)], hues);
    }

    [Theory]
    [InlineData("\"on\":false,\"dimLevel\":0.5", PowerState.Off, 50u)]
    [InlineData("\"on\":true,\"dimLevel\":0", PowerState.On, 0u)]
    [InlineData("\"dimLevel\":0", PowerState.Off, 0u)]
    [InlineData("\"dimLevel\":0.004", PowerState.On, 0u)]
    [InlineData("\"dimLevel\":1", PowerState.On, 100u)]
    public void UnitChanged_TakesThePowerFromOnAndOtherwiseFromTheLevel(string properties, PowerState expectedPower, uint expectedLevel)
    {
        Receive(UnitChangedInvented(45, properties));

        Assert.Equal(expectedPower, _light.PowerState);
        Assert.Equal(expectedLevel, _light.Brightness);
    }

    [Fact]
    public void UnitChanged_Offline_SetsTheCommunicationStateToError()
    {
        Receive(UnitChangedInvented(45, "\"online\":false"));

        Assert.Equal(CommunicationState.Error, _light.CommunicationState);

        Receive(UnitChangedInvented(45, "\"online\":true"));

        Assert.Equal(CommunicationState.Okay, _light.CommunicationState);
    }

    [Theory]
    [InlineData("\"condition\":134,\"status\":\"overheated\"", IssueSeverity.Major, "\"overheated\"", "134")]
    [InlineData("\"condition\":8,\"status\":\"ok\"", IssueSeverity.Major, "\"ok\"", "8")]
    [InlineData("\"status\":\"lamp_failure\"", IssueSeverity.Major, "\"lamp_failure\"", "none")]
    [InlineData("\"condition\":1,\"status\":\"configuration_failed\"", IssueSeverity.Minor, "\"configuration_failed\"", "1")]
    public void UnitChanged_WithAFailureStatusOrCondition_RaisesAnIssueUntilTheUnitIsOkay(string properties,
        IssueSeverity severity, string status, string condition)
    {
        Receive(UnitChangedInvented(45, properties));

        var issue = Ongoing("unit-status");
        Assert.Equal(severity, issue?.Severity);
        Assert.Contains($"status {status}", issue?.Message);
        Assert.Contains($"condition {condition}", issue?.Message);

        Receive(UnitChangedInvented(45, "\"condition\":0,\"status\":\"ok\""));

        Assert.Null(Ongoing("unit-status"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(128)]
    [InlineData(160)]
    public void UnitChanged_WithAnOkayCondition_RaisesNoIssue(int condition)
    {
        Receive(UnitChangedInvented(45, $"\"condition\":{condition},\"status\":\"ok\""));

        Assert.Empty(_light.GetIssues());
        Assert.Equal(condition.ToString(), Detail("Condition"));
        Assert.Equal("ok", Detail("Status"));
    }

    [Fact]
    public void UnitChanged_ShowsTheIdentityAndTheUnitDetails()
    {
        Receive(UnitChangedValid);

        Assert.Equal("45", Detail("Unit ID"));
        Assert.Equal("Example Luminaire", Detail("Unit Name"));
        Assert.Equal("df89c844c301", Detail("Address"));
        Assert.Equal("1234", Detail("Fixture ID"));
        Assert.Equal("Luminaire", Detail("Type"));
        Assert.Equal("Casambi", Detail("OEM"));
        Assert.Equal("ExampleXY", Detail("fixture_model"));
        Assert.Equal("Xitanium 60W 0.08-0.35A 300V SR 230V", Detail("DALI / SERIAL.4456935198821319392 / model"));
        Assert.Equal("1560345734.924028", Detail("DALI / SERIAL.4456935198821319392 / energy_ts"));
    }

    [Fact]
    public void UnitChanged_WithAnUnreadableLevelOrOnline_KeepsTheStateAndChangesNothing()
    {
        Receive(UnitChangedValid);

        Receive(UnitChangedInvented(45, "\"dimLevel\":\"high\",\"online\":\"yes\""));
        Receive(UnitChangedInvented(45, "\"dimLevel\":1.5"));

        Assert.Equal(50u, _light.Brightness);
        Assert.Equal(CommunicationState.Okay, _light.CommunicationState);
    }

    [Fact]
    public void Presets_AreTheNetworkScenesThatHoldTheUnit()
    {
        var first = new CasambiLight("CBM", _network, 12);
        var second = new CasambiLight("TestZXY", _network, 18);

        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);

        Assert.Equal(["Timer"], first.Presets().Select(preset => preset.Name));
        Assert.Equal(1, Assert.IsType<CasambiScene>(Assert.Single(first.Presets())).Id);
        Assert.Equal(2, Assert.IsType<CasambiScene>(Assert.Single(second.Presets())).Id);
        Assert.Empty(_light.Presets());
    }

    [Fact]
    public void Inventory_WithoutTheUnit_RaisesAnIssueWithTheUnitIdsUntilItAppears()
    {
        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);

        var issue = Ongoing("unit-not-found");
        Assert.Contains("Unit 45", issue?.Message);
        Assert.Contains("12, 15, 18", issue?.Message);

        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented.Replace("\"id\": 18,", "\"id\": 45,"));

        Assert.Null(Ongoing("unit-not-found"));
        Assert.Equal("TestZXY", Detail("Unit Name"));
        Assert.Equal("32.10", Detail("Firmware"));
    }

    [Fact]
    public void Light_CreatedAfterTheInventory_IsCheckedAgainstIt()
    {
        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);

        var known = new CasambiLight("CBM", _network, 12);
        var unknown = new CasambiLight("Missing", _network, 99);

        Assert.Empty(known.GetOngoingIssues());
        Assert.Contains(unknown.GetOngoingIssues(), issue => issue.Key == "unit-not-found");
    }
}

[Collection(LoggerFactoryCollection.Name)]
public class CasambiLogTest : CasambiTestBase
{
    private readonly ScopeCapturingLoggerFactory _logs = new();
    private readonly CasambiNetwork _network;
    private readonly CasambiLight _light;

    public CasambiLogTest()
    {
        var originalLoggerFactory = LogBase.LoggerFactory;
        LogBase.LoggerFactory = _logs;
        try
        {
            _network = CreateNetwork();
            _light = new CasambiLight("CBM", _network, 12);
        }
        finally
        {
            LogBase.LoggerFactory = originalLoggerFactory;
        }
        Reply(SessionPath, HttpStatusCode.OK, NetworkSessionAsDocumented);
        Reply(NetworkPath, HttpStatusCode.OK, NetworkAsDocumented);
    }

    [Fact]
    public void UnitChanged_ForAUnitTheNetworkDoesNotHave_IsLoggedWithItsValues()
    {
        Receive(UnitChangedValid);

        var warning = Assert.Single(_logs.Logs, log => log.Level == LogLevel.Warning);
        Assert.Contains("Unit 45 (Example Luminaire)", warning.Message);
        Assert.Contains("12, 15, 18", warning.Message);
        Assert.Contains("\"address\": \"df89c844c301\"", warning.Message);
        Assert.Equal(0u, _light.Brightness);
    }

    [Fact]
    public void UnitChanged_ForAUnitWithNoLight_IsNotAWarning()
    {
        Receive(UnitChangedInvented(15, "\"online\":true"));

        Assert.DoesNotContain(_logs.Logs, log => log.Level >= LogLevel.Warning);
    }

    [Fact]
    public void UnitChanged_WithoutAnId_IsLoggedWithItsText()
    {
        Receive(UnitChangedWithoutAnIdInvented);

        Assert.Contains("Nameless", Assert.Single(_logs.Logs, log => log.Level == LogLevel.Warning).Message);
    }

    [Fact]
    public void UnitChanged_Offline_IsAWarningWithTheEventAndBackOnlineIsInformation()
    {
        var offline = UnitChangedInvented(12, "\"name\":\"CBM #5656\",\"online\":false");

        Receive(offline);
        Receive(offline);

        var warning = Assert.Single(_logs.Logs, log => log.Level == LogLevel.Warning && log.Message.Contains("went offline"));
        Assert.Contains("Unit 12 (CBM #5656) went offline", warning.Message);
        Assert.Contains(offline, warning.Message);

        Receive(UnitChangedInvented(12, "\"name\":\"CBM #5656\",\"online\":true"));

        Assert.Single(_logs.Logs, log => log.Level == LogLevel.Information && log.Message.Contains("Unit 12 (CBM #5656) is back online"));
    }

    [Fact]
    public void Command_WhileTheWireIsNotOpen_IsAWarningWithTheCommandAndTheStateOfTheWire()
    {
        SetConnection(ConnectionState.Connected);
        Receive(TooManyWiresInvented);

        _network.SetNetworkLevel(50);

        var warning = Assert.Single(_logs.Logs, log => log.Level == LogLevel.Warning && log.Message.StartsWith("Not sending"));
        Assert.Contains("{\"wire\":1,\"method\":\"controlNetwork\",\"level\":0.5}", warning.Message);
        Assert.Contains("Connected", warning.Message);
        Assert.Contains(TooManyWiresInvented, warning.Message);
        Assert.Contains("a session", warning.Message);
    }

    [Fact]
    public void SetUnitsLevel_WithUnitsTheNetworkDoesNotHave_IsAWarningWithTheUnitIds()
    {
        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);

        _network.SetUnitsLevel([12, 99], 50);

        var warning = Assert.Single(_logs.Logs, log => log.Level == LogLevel.Warning);
        Assert.Contains("Units 99 are not in network", warning.Message);
        Assert.Contains("12, 15, 18", warning.Message);
        Assert.Single(Sent, message => message.Contains("controlUnits"));
    }

    [Fact]
    public void Command_AfterTheSocketDisconnects_IsAWarningThatQuotesNoWireStatus()
    {
        SetConnection(ConnectionState.Connected);
        Receive(OpenWireSucceedInvented);
        SetConnection(ConnectionState.Disconnected);

        _network.SetNetworkLevel(50);

        var warning = Assert.Single(_logs.Logs, log => log.Level == LogLevel.Warning && log.Message.StartsWith("Not sending"));
        Assert.Contains("the last wire status is none", warning.Message);
        Assert.DoesNotContain("openWireSucceed", warning.Message);
    }

    [Fact]
    public void SecondLightOnTheSameUnit_IsLoggedWithBothNames()
    {
        var originalLoggerFactory = LogBase.LoggerFactory;
        LogBase.LoggerFactory = _logs;
        try
        {
            _ = new CasambiLight("Duplicate", _network, 12);
        }
        finally
        {
            LogBase.LoggerFactory = originalLoggerFactory;
        }

        var warning = Assert.Single(_logs.Logs, log => log.Level == LogLevel.Warning);
        Assert.Contains("CBM", warning.Message);
        Assert.Contains("Duplicate", warning.Message);
    }
}
