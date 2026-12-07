using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;

namespace AVCoders.SignalR.Motor.Tests;

public class MotorHubTestHarness
{
    public MotorHub Hub { get; }
    public Mock<IMotorHub> CallerMock { get; } = new();
    public Mock<IHubCallerClients<IMotorHub>> ClientsMock { get; } = new();
    public Mock<IGroupManager> GroupsMock { get; } = new();
    public Mock<HubCallerContext> ContextMock { get; } = new();

    private MotorHubTestHarness()
    {
        ClientsMock.Setup(c => c.Caller).Returns(CallerMock.Object);
        ContextMock.Setup(c => c.ConnectionId).Returns($"conn-{Guid.NewGuid()}");
        ContextMock.Setup(c => c.Features).Returns(new FeatureCollection());
        Hub = new MotorHub
        {
            Clients = ClientsMock.Object,
            Groups = GroupsMock.Object,
            Context = ContextMock.Object,
        };
    }

    public Task JoinGroup(string groupName) => Hub.JoinGroup(groupName);

    public static MotorHubTestHarness CreateHub() => new();
}
