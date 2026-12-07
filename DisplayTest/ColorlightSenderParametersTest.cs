using System.Reflection;
using AVCoders.Core;
using AVCoders.Core.Tests;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AVCoders.Display.Tests;

public class ColorlightSenderParametersTest
{
    private static readonly TimeSpan PollStep = TimeSpan.FromSeconds(23);

    // Colorlight Device Control Protocol Class B §5.2.2.1 example request (PDF p.23): from the manual, not captured.
    private static readonly byte[] ManualRequest = Convert.FromHexString(
        "01000022000000000000000000000100000000000000650000000000000000000000");

    // §5.2.2.2 example response (PDF p.28–29), 256 bytes, laid out from the manual's 16-byte rows: from the manual, not captured.
    private const string ManualReportHex =
        "F10000FA00000000ABABABAB6500000100000000000000000300010000000000" +
        "0000000000000000000000000000000000000000000000000000000000000000" +
        "00000C000000000000002000000000000000600D010000000000000000008813" +
        "6419000000000000000000000000000000000000000000000000000000000000" +
        "00004100550003504D3550373520000000000000000000000000000000000100" +
        "78204EE2FF000000000000000000000010001000100010001000100001000000" +
        "00000080073804000000006F1700000000000000000000000000000000000000" +
        "0000000000000000000000000000000000000000000000000000000000000000";

    private static readonly byte[] ManualReport = Convert.FromHexString(ManualReportHex);
    private static readonly byte[] Heartbeat = [0x99, 0x99, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00];

    private readonly FakeTimeProvider _time = new();
    private readonly Mock<TcpClient> _mockClient = TestFactory.CreateTcpClient(ColorlightDeviceControlProtocolClassB.TcpPort);
    private readonly List<byte[]> _sent = [];
    private readonly ColorlightDeviceControlProtocolClassB _display;

    public ColorlightSenderParametersTest()
    {
        _mockClient.Setup(x => x.Send(It.IsAny<byte[]>())).Callback<byte[]>(frame =>
        {
            lock (_sent)
                _sent.Add(frame);
        });
        _display = new ColorlightDeviceControlProtocolClassB(_mockClient.Object, "LED Wall", _time);
    }

    private void Connect() =>
        typeof(CommunicationClient).GetField("_connectionState", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_mockClient.Object, ConnectionState.Connected);

    private void Receive(byte[] bytes) => _mockClient.Object.ResponseByteHandlers!.Invoke(bytes);

    private int TimesSent(byte[] frame)
    {
        lock (_sent)
            return _sent.Count(sent => sent.SequenceEqual(frame));
    }

    private Task UntilRequested(int times) =>
        Wait.UntilAsync(_time, PollStep, () => TimesSent(ManualRequest) >= times, $"The sender parameters were requested fewer than {times} times");

    private string? Detail(string label) => _display.Details.SingleOrDefault(d => d.Label == label)?.Value;

    private static byte[] Report(Action<byte[]> change)
    {
        var report = Convert.FromHexString(ManualReportHex);
        change(report);
        return report;
    }

    [Fact]
    public async Task Poll_WhileConnected_RequestsTheSenderParametersEvery23Seconds()
    {
        Connect();

        await UntilRequested(1);
        var first = _time.GetUtcNow();
        await UntilRequested(2);

        Assert.Equal(PollStep, _time.GetUtcNow() - first);
    }

    [Fact]
    public async Task Poll_WhileNotConnected_SendsNothing_UntilConnected()
    {
        for (var step = 0; step < 3; step++)
            await Task.Run(() => _time.Advance(PollStep));

        lock (_sent)
            Assert.Empty(_sent);
        Connect();
        await UntilRequested(1);
    }

    [Fact]
    public void ManualReport_ShowsTheSenderParametersAsDetails_AndLeavesThePowerState()
    {
        Receive(ManualReport);

        Assert.Equal(
        [
            new DeviceDetail("Model", "X100-4U"),
            new DeviceDetail("Version", "1.00"),
            new DeviceDetail("Network", "Not connected"),
            new DeviceDetail("Temperature", "34.24 °C"),
            new DeviceDetail("Blackout", "On"),
            new DeviceDetail("Freeze", "On"),
            new DeviceDetail("Brightness", "50.00 %"),
            new DeviceDetail("Signal", "1920x1080 at 59.99 Hz"),
        ], _display.Details);
        Assert.Equal(PowerState.Unknown, _display.PowerState);
        lock (_sent)
            Assert.Empty(_sent);
    }

    [Fact]
    public void AReportSplitAcrossReceives_WithAHeartbeatEitherSide_IsReadWhole_AndBothHeartbeatsAreAnswered()
    {
        Receive([..Heartbeat, ..ManualReport[..100]]);
        Assert.Null(Detail("Model"));

        Receive([..ManualReport[100..], ..Heartbeat]);

        Assert.Equal("X100-4U", Detail("Model"));
        Assert.Equal(2, TimesSent(Heartbeat));
    }

    [Fact]
    public void AReportSplitInsideItsHeader_IsReadWhole()
    {
        Receive([0x01, 0x02, ..ManualReport[..10]]);
        Receive(ManualReport[10..]);

        Assert.Equal("X100-4U", Detail("Model"));
    }

    [Fact]
    public void AReportWithAConnectedNetworkAndNoSignal_ShowsTheAddressAndNoSignal()
    {
        Receive(Report(report =>
        {
            report[50] = 0x01;
            report[51] = 192;
            report[52] = 168;
            report[53] = 1;
            report[54] = 10;
            report[188] = 0x00;
            report[24] = 99;
        }));

        Assert.Equal("Connected, 192.168.1.10", Detail("Network"));
        Assert.Equal("No signal", Detail("Signal"));
        Assert.Equal("Model code 99", Detail("Model"));
    }

    [Fact]
    public async Task Poll_GivenNoReportThreeTimesInARow_RaisesAMinorIssue_AndAReportResolvesIt()
    {
        Connect();

        await UntilRequested(3);
        Assert.Empty(_display.GetOngoingIssues());

        await UntilRequested(4);
        var issue = Assert.Single(_display.GetOngoingIssues());
        Assert.Equal("sender-parameters-read", issue.Key);
        Assert.Equal(IssueSeverity.Minor, issue.Severity);

        Receive(ManualReport);
        Assert.Empty(_display.GetOngoingIssues());
    }

    [Fact]
    public async Task Poll_GivenAReportToEachRequest_RaisesNothing()
    {
        Connect();
        _mockClient.Setup(x => x.Send(It.IsAny<byte[]>())).Callback<byte[]>(frame =>
        {
            lock (_sent)
                _sent.Add(frame);
            if (frame.SequenceEqual(ManualRequest))
                Receive(ManualReport);
        });

        await UntilRequested(5);

        Assert.Empty(_display.GetIssues());
    }
}
