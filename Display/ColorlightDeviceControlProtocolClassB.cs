using System.Globalization;
using System.Runtime.InteropServices;
using AVCoders.Core;

namespace AVCoders.Display;

public class ColorlightDeviceControlProtocolClassB : Display
{
    public const ushort TcpPort = 9999;
    public const ushort UdpPort = 9099;
    private const int PresetCount = 16;
    private const int SenderReportLength = 256;
    private const int SenderReportHeaderLength = 13;
    private const byte SenderReportCommand = 0xF1;
    private const byte SenderParametersType = 0x65;
    private const int SenderReportTypeIndex = 12;
    private const int ModelIndex = 24;
    private const int MinorVersionIndex = 25;
    private const int MajorVersionIndex = 26;
    private const int NetworkStatusIndex = 50;
    private const int IpAddressIndex = 51;
    private const int IpAddressLength = 4;
    private const int FlagsIndex = 66;
    private const int BlackoutBit = 0x04;
    private const int FreezeBit = 0x08;
    private const int NetworkConnectedBit = 0x01;
    private const int SignalConnectedBit = 0x01;
    private const int TemperatureIndex = 82;
    private const int BrightnessIndex = 94;
    private const int SignalStatusIndex = 188;
    private const int WidthIndex = 195;
    private const int HeightIndex = 197;
    private const int FrameRateIndex = 203;
    private const double HundredthsPerUnit = 100.0;
    private const int MaxMissedReports = 3;
    private const string SenderParametersIssueKey = "sender-parameters-read";
    private readonly byte[] _heartbeatResponse = [0x99, 0x99, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00];
    private readonly byte[] _heartbeatRequest = [0x99, 0x99, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00];
    private static readonly byte[] SenderReportMarker = [0xAB, 0xAB, 0xAB, 0xAB, SenderParametersType];
    private const int SenderReportMarkerIndex = 8;
    private static readonly byte[] SenderParametersRequest =
    [
        0x01, 0x00, 0x00, 0x22, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x65, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    private static readonly Dictionary<byte, string> SenderModels = new()
    {
        { 1, "V20" }, { 2, "Z8" }, { 3, "X100-4U" }, { 4, "X100-7U" }, { 5, "X40m" }, { 6, "D9" }, { 7, "D16" }, { 9, "Z5" }, { 10, "Z4 PRO" },
        { 11, "X20m" }, { 13, "V3 Pro" }, { 14, "V3" }, { 15, "V2 Pro" }, { 16, "V2" }, { 19, "Z3" }, { 20, "V4" }, { 21, "V7" }, { 23, "VX10" },
        { 24, "X100 Pro-4U" }, { 25, "X100 Pro-7U" }, { 26, "X100 Pro-11U" }, { 28, "S20 Pro" }, { 29, "X12m" }, { 30, "X8m" }, { 31, "X26m" },
        { 32, "VX6" }, { 33, "VX4" }, { 36, "X100 Pro-2U" },
    };

    private readonly List<byte> _gather = [];
    private uint _brightness;
    private bool _reportAwaited;
    private int _missedReports;


    public ColorlightDeviceControlProtocolClassB(IpComms comms, string name)
        : this(comms, name, null)
    {
    }

    internal ColorlightDeviceControlProtocolClassB(IpComms comms, string name, TimeProvider? timeProvider)
        : base([], name, Input.Unknown, comms, CommandStringFormat.Hex, DefaultPollSeconds, timeProvider)
    {
        CommunicationClient.ResponseByteHandlers += HandleResponse;
    }

    private void HandleResponse(byte[] response)
    {
        using (PushProperties())
        {
            _gather.AddRange(response);
            int start;
            while ((start = NextFrame()) >= 0)
            {
                if (start > 0)
                    LogDebug("Unhandled reply {Reply}", Convert.ToHexString(_gather.GetRange(0, start).ToArray()));
                _gather.RemoveRange(0, start);
                if (_gather[0] == SenderReportCommand)
                {
                    var report = _gather.GetRange(0, SenderReportLength).ToArray();
                    _gather.RemoveRange(0, SenderReportLength);
                    ShowSenderReport(report);
                    continue;
                }
                _gather.RemoveRange(0, _heartbeatRequest.Length);
                CommunicationState = CommunicationState.Okay;
                CommunicationClient.Send(_heartbeatResponse);
            }

            int reportStart = SenderReportStart();
            int unmatched = reportStart >= 0 ? reportStart : _gather.Count - (SenderReportHeaderLength - 1);
            if (unmatched <= 0)
                return;
            LogDebug("Unhandled reply {Reply}", Convert.ToHexString(_gather.GetRange(0, unmatched).ToArray()));
            _gather.RemoveRange(0, unmatched);
        }
    }

    private int NextFrame()
    {
        int heartbeat = CollectionsMarshal.AsSpan(_gather).IndexOf(_heartbeatRequest);
        int report = SenderReportStart();
        if (report >= 0 && (heartbeat < 0 || report < heartbeat))
            return _gather.Count - report >= SenderReportLength ? report : -1;
        return heartbeat;
    }

    private int SenderReportStart()
    {
        var gathered = CollectionsMarshal.AsSpan(_gather);
        for (int index = 0; index + SenderReportHeaderLength <= gathered.Length; index++)
        {
            if (gathered[index] == SenderReportCommand && gathered.Slice(index + SenderReportMarkerIndex, SenderReportMarker.Length).SequenceEqual(SenderReportMarker))
                return index;
        }
        return -1;
    }

    private void ShowSenderReport(byte[] report)
    {
        _reportAwaited = false;
        _missedReports = 0;
        ResolveIssue(SenderParametersIssueKey);
        SetDetail("Model", SenderModels.GetValueOrDefault(report[ModelIndex], $"Model code {report[ModelIndex]}"));
        SetDetail("Version", $"{report[MajorVersionIndex]}.{report[MinorVersionIndex]:00}");
        SetDetail("Network", (report[NetworkStatusIndex] & NetworkConnectedBit) == 0
            ? "Not connected"
            : $"Connected, {string.Join('.', report.Skip(IpAddressIndex).Take(IpAddressLength))}");
        SetDetail("Temperature", string.Create(CultureInfo.InvariantCulture,
            $"{BitConverter.ToInt16(report, TemperatureIndex) / HundredthsPerUnit:0.00} °C"));
        SetDetail("Blackout", (report[FlagsIndex] & BlackoutBit) == 0 ? "Off" : "On");
        SetDetail("Freeze", (report[FlagsIndex] & FreezeBit) == 0 ? "Off" : "On");
        SetDetail("Brightness", string.Create(CultureInfo.InvariantCulture,
            $"{BitConverter.ToUInt16(report, BrightnessIndex) / HundredthsPerUnit:0.00} %"));
        SetDetail("Signal", (report[SignalStatusIndex] & SignalConnectedBit) == 0
            ? "No signal"
            : string.Create(CultureInfo.InvariantCulture,
                $"{BitConverter.ToUInt16(report, WidthIndex)}x{BitConverter.ToUInt16(report, HeightIndex)} at {BitConverter.ToUInt16(report, FrameRateIndex) / HundredthsPerUnit:0.00} Hz"));
    }

    public void RecallPresetOnZ8(int preset)
    {
        if (RefuseInvalidPreset(preset))
            return;
        CommunicationClient.Send([0x02, 0x10, 0x00, 0x13, 0x00, 0x00, 0x00, 0xff, 0xff, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, (byte)preset, 0x00]);
    }

    public void RecallPreset(int preset)
    {
        if (RefuseInvalidPreset(preset))
            return;
        CommunicationClient.Send([0x07, 0x10, 0x03, 0x13, 0x00, 0x00, 0x00, 0xff, 0xff, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, (byte)preset, 0x00]);
    }

    private bool RefuseInvalidPreset(int preset)
    {
        if (preset is >= 0 and < PresetCount)
            return false;
        using (PushProperties("RefuseInvalidPreset"))
            LogWarning("Preset {Preset} is outside 0-{MaxPreset}", preset, PresetCount - 1);
        AddEvent(EventType.Error, $"Preset {preset} is outside 0-{PresetCount - 1}");
        return true;
    }

    protected override Task DoPoll(CancellationToken token)
    {
        if (CommunicationClient.ConnectionState != ConnectionState.Connected)
        {
            _reportAwaited = false;
            return Task.CompletedTask;
        }
        if (_reportAwaited)
            CountMissedReport();
        _reportAwaited = true;
        CommunicationClient.Send(SenderParametersRequest);
        return Task.CompletedTask;
    }

    private void CountMissedReport()
    {
        if (++_missedReports < MaxMissedReports)
        {
            using (PushProperties("CountMissedReport"))
                LogInformation("No sender parameters report to the last request, asking again ({Missed} of {MaxMissed})", _missedReports, MaxMissedReports);
            return;
        }
        RaiseOngoingIssue(SenderParametersIssueKey,
            $"The sender did not report its parameters to the last {MaxMissedReports} requests in a row", IssueSeverity.Minor);
    }

    protected override void DoPowerOn()
    {
        CommunicationClient.Send([0x10, 0x10, 0x00, 0x12, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
    }

    protected override void DoPowerOff()
    {
        CommunicationClient.Send([0x10, 0x10, 0x00, 0x12, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01]);
    }

    protected override void DoSetInput(Input input) { using (PushProperties("DoSetInput")) LogWarning("ColorlightDeviceControlProtocolClassB does not support input select"); }

    public override bool SupportsLevel => false;

    public override bool SupportsMute => false;

    protected override void DoSetVolume(int percentage) { using (PushProperties("DoSetVolume")) LogWarning("ColorlightDeviceControlProtocolClassB does not support volume"); }

    protected override void DoSetAudioMute(MuteState state) { using (PushProperties("DoSetAudioMute")) LogWarning("ColorlightDeviceControlProtocolClassB does not support audio mute"); }

    public void SetBrightness(uint percentage)
    {
        if (percentage > 100)
        {
            using (PushProperties("SetBrightness"))
            LogWarning("The brightness can't go over 100%");
            AddEvent(EventType.Error, $"The brightness can't go over 100%, you've requested {percentage}");
            return;
        }
        _brightness = percentage;
        
        // Step 1: Convert percentage to a value between 0 and 10,000
        int scaledValue = (int)(percentage * 100);

        // Step 2: Get the high and low bytes
        byte highByte = (byte)(scaledValue >> 8); // Extract high byte
        byte lowByte = (byte)(scaledValue & 0xFF); // Extract low byte
        CommunicationClient.Send([0x50, 0x10, 0x00, 0x13,  0x00, 0x00, 0x00, 0x00,  0x00, 0x00, 0x00, 0x00,  0x00, 0x00, 0x00, 0x00,  0x00, lowByte, highByte ]);
    }
    
    public void BrightnessUp(uint amount)
    {
        if (_brightness + amount > 100)
        {
            SetBrightness(100);
            return;
        }
        SetBrightness(_brightness + amount);
    }

    public void BrightnessDown(uint amount)
    {
        if (amount > _brightness)
        {
            SetBrightness(0);
            return;
        }
        SetBrightness(_brightness - amount);
    }
    
    protected override void HandleConnectionState(ConnectionState connectionState) { }
}