using AVCoders.SignalR.Source;
using static AVCoders.SignalR.Destination.Tests.TestSources;
using Microsoft.AspNetCore.SignalR;

namespace AVCoders.SignalR.Destination.Tests;

public class DestinationUiSignalRTest
{
    private readonly List<SourceDefinition> _sources = [None, Laptop, Wireless];
    private readonly SourceManager _sourceManager;
    private readonly DestinationManager _destination;
    private readonly string _groupName;
    private readonly Mock<IDestinationHub> _groupClient = new();
    private readonly Mock<IHubClients<IDestinationHub>> _hubClients = new();
    private readonly Mock<IHubContext<DestinationHub, IDestinationHub>> _hubContext = new();
    private readonly DestinationUiSignalR _ui;

    public DestinationUiSignalRTest()
    {
        _groupName = $"ui-dst-{Guid.NewGuid()}";
        _sourceManager = new SourceManager($"src-{_groupName}", _sources);
        _destination = new DestinationManager(
            _groupName, "display-1", "tv", _sourceManager,
            defaultSource: "laptop", offSource: "None");

        _hubClients.Setup(c => c.Group(It.IsAny<string>())).Returns(_groupClient.Object);
        _hubContext.Setup(h => h.Clients).Returns(_hubClients.Object);

        _ui = new DestinationUiSignalR(_destination, _hubContext.Object);
        _groupClient.Invocations.Clear();
        _hubClients.Invocations.Clear();
    }

    [Fact]
    public async Task ConnectionJoinedBeforeRegistration_ReceivesTheSnapshotWhenTheManagerRegisters()
    {
        var groupName = $"ui-dst-late-{Guid.NewGuid()}";
        var destination = new DestinationManager(
            groupName, "display-2", "tv", _sourceManager,
            defaultSource: "laptop", offSource: "None");
        destination.RouteSource("wireless");
        var groupClient = new Mock<IDestinationHub>();
        _hubClients.Setup(c => c.Group(groupName)).Returns(groupClient.Object);
        var harness = DestinationHubTestHarness.CreateHub();
        await harness.Hub.JoinGroup(groupName);

        _ = new DestinationUiSignalR(destination, _hubContext.Object);

        harness.GroupsMock.Verify(g => g.AddToGroupAsync(
            It.IsAny<string>(), groupName, It.IsAny<CancellationToken>()), Times.Once);
        harness.CallerMock.VerifyNoOtherCalls();
        groupClient.Verify(c => c.OnDestinationChanged(destination.Snapshot), Times.Once);
        groupClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Constructor_RegistersManagerWithHub()
    {
        var harness = DestinationHubTestHarness.CreateHub();

        await harness.Hub.JoinGroup(_groupName);

        harness.GroupsMock.Verify(g => g.AddToGroupAsync(
            It.IsAny<string>(), _groupName, It.IsAny<CancellationToken>()), Times.Once);
        harness.CallerMock.Verify(c => c.OnDestinationChanged(
            It.Is<DestinationDefinition>(d => d.Name == _groupName)), Times.Once);
    }

    [Fact]
    public void ManagerRouteSource_NotifiesHubGroup()
    {
        _destination.RouteSource("wireless");

        _hubClients.Verify(c => c.Group(_groupName), Times.AtLeastOnce);
        _groupClient.Verify(c => c.OnDestinationChanged(
            It.Is<DestinationDefinition>(d => d.CurrentSource == Wireless)), Times.Once);
    }

    [Fact]
    public void ManagerSetVideoMute_NotifiesHubGroup()
    {
        _destination.SetVideoMute(true);

        _hubClients.Verify(c => c.Group(_groupName), Times.AtLeastOnce);
        _groupClient.Verify(c => c.OnDestinationChanged(
            It.Is<DestinationDefinition>(d => d.VideoMute)), Times.Once);
    }

    [Fact]
    public void PowerOn_DrivesManagerToDefaultSourceAndPropagatesSnapshot()
    {
        _ui.PowerOn();

        Assert.Equal(Laptop, _destination.CurrentSource);
        _groupClient.Verify(c => c.OnDestinationChanged(
            It.Is<DestinationDefinition>(d => d.CurrentSource == Laptop)), Times.Once);
    }

    [Fact]
    public void PowerOff_DrivesManagerToOffSourceAndPropagatesSnapshot()
    {
        _ui.PowerOn();
        _groupClient.Invocations.Clear();

        _ui.PowerOff();

        Assert.Equal(None, _destination.CurrentSource);
        _groupClient.Verify(c => c.OnDestinationChanged(
            It.Is<DestinationDefinition>(d => d.CurrentSource == None)), Times.Once);
    }
}
