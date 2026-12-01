using System.Text.Json;
using AVCoders.Core;

namespace AVCoders.Lighting;

public record CasambiXy(double X, double Y);

public record CasambiHueSaturation(double Hue, double Saturation);

public delegate void CasambiValueHandler(double value);

public delegate void CasambiXyHandler(CasambiXy xy);

public delegate void CasambiHueSaturationHandler(CasambiHueSaturation hueSaturation);

public class CasambiLight : Light
{
    public const string TunableWhiteSource = "TW";
    public const string RgbSource = "RGB";
    public const string XySource = "XY";

    private const double MinimumFraction = 0;
    private const double MaximumFraction = 1;
    private const double MaximumX = 0.75;
    private const double MaximumY = 0.85;
    private const int MaximumDimmerIndex = 3;
    private const int MaximumSliderIndex = 7;
    private const int MaximumOnOffIndex = 7;
    private const int OkCondition = 0;
    private const int OkConditionAlternate = 128;
    private const int OkConditionSecondAlternate = 160;
    private const string OkStatus = "ok";
    private const string StartingStatus = "configuration_failed";

    private const string DimmerType = "Dimmer";
    private const string ColourSourceType = "Colorsource";
    private const string ColourType = "Color";
    private const string ColourTemperatureType = "CCT";
    private const string SliderType = "Slider";
    private const string OnOffType = "OnOff";
    private const string ColourBalanceType = "ColorBalance";
    private const string WhiteColourBalanceType = "WhiteColorBalance";

    private const string StatusIssueKey = "unit-status";
    private const string NotFoundIssueKey = "unit-not-found";

    private const string UnitIdLabel = "Unit ID";
    private const string UnitNameLabel = "Unit Name";
    private const string AddressLabel = "Address";
    private const string TypeLabel = "Type";
    private const string FixtureLabel = "Fixture ID";
    private const string FirmwareLabel = "Firmware";
    private const string GroupLabel = "Group ID";
    private const string StatusLabel = "Status";
    private const string ConditionLabel = "Condition";
    private const string ActiveSceneLabel = "Active Scene ID";
    private const string DetailSeparator = " / ";

    private static readonly int[] OkConditions = [OkCondition, OkConditionAlternate, OkConditionSecondAlternate];

    private readonly CasambiNetwork _network;
    private uint _colourTemperature;
    private string _colourSource = string.Empty;
    private string _rgb = string.Empty;
    private CasambiXy? _xy;
    private CasambiHueSaturation? _hueSaturation;
    private double _slider;
    private double _colourBalance;
    private PowerState _onOff = PowerState.Unknown;
    private int _activeSceneId;

    public readonly int UnitId;
    public UintHandler? ColourTemperatureChangeHandlers;
    public StringHandler? ColourSourceChangeHandlers;
    public StringHandler? RgbChangeHandlers;
    public CasambiXyHandler? XyChangeHandlers;
    public CasambiHueSaturationHandler? HueSaturationChangeHandlers;
    public CasambiValueHandler? SliderChangeHandlers;
    public CasambiValueHandler? ColourBalanceChangeHandlers;
    public PowerStateHandler? OnOffChangeHandlers;
    public IntHandler? ActiveSceneChangeHandlers;

    public CasambiLight(string name, CasambiNetwork network, int unitId) : base(name)
    {
        _network = network;
        UnitId = unitId;
        SetDetail(UnitIdLabel, unitId.ToString());
        _network.Register(this);
    }

    public uint MinimumColourTemperature { get; private set; }

    public uint MaximumColourTemperature { get; private set; }

    public double MinimumSlider { get; private set; }

    public double MaximumSlider { get; private set; }

    public uint ColourTemperature
    {
        get => _colourTemperature;
        private set
        {
            if (_colourTemperature == value)
                return;
            _colourTemperature = value;
            ColourTemperatureChangeHandlers?.Invoke(value);
        }
    }

    public string ColourSource
    {
        get => _colourSource;
        private set
        {
            if (_colourSource == value)
                return;
            _colourSource = value;
            ColourSourceChangeHandlers?.Invoke(value);
        }
    }

    public string Rgb
    {
        get => _rgb;
        private set
        {
            if (_rgb == value)
                return;
            _rgb = value;
            RgbChangeHandlers?.Invoke(value);
        }
    }

    public CasambiXy? Xy
    {
        get => _xy;
        private set
        {
            if (_xy == value)
                return;
            _xy = value;
            XyChangeHandlers?.Invoke(value!);
        }
    }

    public CasambiHueSaturation? HueSaturation
    {
        get => _hueSaturation;
        private set
        {
            if (_hueSaturation == value)
                return;
            _hueSaturation = value;
            HueSaturationChangeHandlers?.Invoke(value!);
        }
    }

    public double Slider
    {
        get => _slider;
        private set
        {
            if (_slider.Equals(value))
                return;
            _slider = value;
            SliderChangeHandlers?.Invoke(value);
        }
    }

    public double ColourBalance
    {
        get => _colourBalance;
        private set
        {
            if (_colourBalance.Equals(value))
                return;
            _colourBalance = value;
            ColourBalanceChangeHandlers?.Invoke(value);
        }
    }

    public PowerState OnOff
    {
        get => _onOff;
        private set
        {
            if (_onOff == value)
                return;
            _onOff = value;
            OnOffChangeHandlers?.Invoke(value);
        }
    }

    public int ActiveSceneId
    {
        get => _activeSceneId;
        private set
        {
            if (_activeSceneId == value)
                return;
            _activeSceneId = value;
            ActiveSceneChangeHandlers?.Invoke(value);
        }
    }

    public override List<LightPreset> Presets() => [.._network.Scenes.Where(scene => scene.UnitIds.Contains(UnitId))];

    protected override void DoRecallPreset(int preset) => _network.RecallScene(preset);

    protected override void DoPowerOn() => _network.ControlUnit(UnitId, "{\"Dimmer\":{\"value\":1}}");

    protected override void DoPowerOff() => _network.ControlUnit(UnitId, "{\"Dimmer\":{\"value\":0}}");

    protected override void DoSetLevel(int level) =>
        _network.ControlUnit(UnitId, $"{{\"Dimmer\":{{\"value\":{CasambiNetwork.Fraction(level)}}}}}");

    public void SetDimmer(int index, int level)
    {
        using (PushProperties())
        {
            if (index is < 0 or > MaximumDimmerIndex || level is < CasambiNetwork.MinimumLevel or > CasambiNetwork.MaximumLevel)
            {
                LogWarning("Not setting dimmer {Index} to level {Level}, the index must be between 0 and {MaximumIndex} and the level between 0 and {MaximumLevel}",
                    index, level, MaximumDimmerIndex, CasambiNetwork.MaximumLevel);
                return;
            }
            if (_network.ControlUnit(UnitId, $"{{\"dimmer{index}\":{{\"value\":{CasambiNetwork.Fraction(level)}}}}}"))
                AddEvent(EventType.Level, $"Set dimmer {index} to {level}%");
        }
    }

    public void SetColourTemperature(int kelvin)
    {
        using (PushProperties())
        {
            if (kelvin <= 0 || MaximumColourTemperature > 0 && (kelvin < MinimumColourTemperature || kelvin > MaximumColourTemperature))
            {
                LogWarning("Not setting the colour temperature to {Kelvin} K as it is out of range, the unit reports {Minimum} K to {Maximum} K",
                    kelvin, MinimumColourTemperature, MaximumColourTemperature);
                return;
            }
            if (_network.ControlUnit(UnitId, $"{{\"ColorTemperature\":{{\"value\":{kelvin}}},\"Colorsource\":{{\"source\":\"{TunableWhiteSource}\"}}}}"))
                AddEvent(EventType.Other, $"Set the colour temperature to {kelvin} K");
        }
    }

    public void SetHueSaturation(double hue, double saturation)
    {
        using (PushProperties())
        {
            if (hue is not (>= MinimumFraction and <= MaximumFraction) || saturation is not (>= MinimumFraction and <= MaximumFraction))
            {
                LogWarning("Not setting hue {Hue} and saturation {Saturation} as they are out of range, each must be between {Minimum} and {Maximum}",
                    hue, saturation, MinimumFraction, MaximumFraction);
                return;
            }
            if (_network.ControlUnit(UnitId,
                $"{{\"RGB\":{{\"hue\":{CasambiNetwork.Number(hue)},\"sat\":{CasambiNetwork.Number(saturation)}}},\"Colorsource\":{{\"source\":\"{RgbSource}\"}}}}"))
                AddEvent(EventType.Other, $"Set hue {hue} and saturation {saturation}");
        }
    }

    public void SetRgb(byte red, byte green, byte blue)
    {
        if (_network.ControlUnit(UnitId,
            $"{{\"RGB\":{{\"rgb\":\"rgb({red}, {green}, {blue})\"}},\"Colorsource\":{{\"source\":\"{RgbSource}\"}}}}"))
            AddEvent(EventType.Other, $"Set the colour to rgb({red}, {green}, {blue})");
    }

    // The developer page marks XY control as experimental
    public void SetXy(double x, double y)
    {
        using (PushProperties())
        {
            if (x is not (>= MinimumFraction and <= MaximumX) || y is not (>= MinimumFraction and <= MaximumY))
            {
                LogWarning("Not setting x {X} and y {Y} as they are out of range, x must be between {Minimum} and {MaximumX} and y between {Minimum} and {MaximumY}",
                    x, y, MinimumFraction, MaximumX, MinimumFraction, MaximumY);
                return;
            }
            if (_network.ControlUnit(UnitId,
                $"{{\"XY\":{{\"x\":{CasambiNetwork.Number(x)},\"y\":{CasambiNetwork.Number(y)}}},\"Colorsource\":{{\"source\":\"{XySource}\"}}}}"))
                AddEvent(EventType.Other, $"Set x {x} and y {y}");
        }
    }

    public void SetColourBalance(double balance)
    {
        using (PushProperties())
        {
            if (balance is not (>= MinimumFraction and <= MaximumFraction))
            {
                LogWarning("Not setting the colour balance to {Balance} as it is out of range, must be between {Minimum} and {Maximum}",
                    balance, MinimumFraction, MaximumFraction);
                return;
            }
            if (_network.ControlUnit(UnitId, $"{{\"ColorBalance\":{{\"value\":{CasambiNetwork.Number(balance)}}}}}"))
                AddEvent(EventType.Other, $"Set the colour balance to {balance}");
        }
    }

    public void SetSlider(double value)
    {
        using (PushProperties())
        {
            if (!double.IsFinite(value) || MaximumSlider > MinimumSlider && (value < MinimumSlider || value > MaximumSlider))
            {
                LogWarning("Not setting the slider to {Value} as it is out of range, the unit reports {Minimum} to {Maximum}",
                    value, MinimumSlider, MaximumSlider);
                return;
            }
            if (_network.ControlUnit(UnitId, $"{{\"Slider\":{{\"value\":{CasambiNetwork.Number(value)}}}}}"))
                AddEvent(EventType.Level, $"Set the slider to {value}");
        }
    }

    public void SetSlider(int index, double value)
    {
        using (PushProperties())
        {
            if (index is < 0 or > MaximumSliderIndex || !double.IsFinite(value))
            {
                LogWarning("Not setting slider {Index} to {Value}, the index must be between 0 and {MaximumIndex}", index, value, MaximumSliderIndex);
                return;
            }
            if (_network.ControlUnit(UnitId, $"{{\"slider{index}\":{{\"value\":{CasambiNetwork.Number(value)}}}}}"))
                AddEvent(EventType.Level, $"Set slider {index} to {value}");
        }
    }

    public void SetOnOff(bool on)
    {
        if (_network.ControlUnit(UnitId, on ? "{\"OnOff\":{\"value\":1}}" : "{\"OnOff\":{\"value\":0}}"))
            AddEvent(EventType.Power, $"Set OnOff {(on ? "on" : "off")}");
    }

    public void SetOnOff(int index, bool on)
    {
        using (PushProperties())
        {
            if (index is < 0 or > MaximumOnOffIndex)
            {
                LogWarning("Not setting onoff {Index}, the index must be between 0 and {MaximumIndex}", index, MaximumOnOffIndex);
                return;
            }
            if (_network.ControlUnit(UnitId, $"{{\"onoff{index}\":{{\"value\":{(on ? 1 : 0)}}}}}"))
                AddEvent(EventType.Power, $"Set onoff {index} {(on ? "on" : "off")}");
        }
    }

    internal void HandleWireClosed() => CommunicationState = CommunicationState.Unknown;

    internal void HandleInventory(IReadOnlyList<CasambiUnit> units)
    {
        using (PushProperties())
        {
            var unit = units.FirstOrDefault(candidate => candidate.Id == UnitId);
            if (unit == null)
            {
                var unitIds = string.Join(", ", units.Select(candidate => candidate.Id));
                LogError("Unit {UnitId} is not in the Casambi network, its units are {UnitIds}", UnitId, unitIds);
                RaiseOngoingIssue(NotFoundIssueKey, $"Unit {UnitId} is not in the Casambi network, its units are {unitIds}");
                return;
            }
            ResolveIssue(NotFoundIssueKey);
            SetDetail(UnitNameLabel, unit.Name);
            SetDetail(TypeLabel, unit.Type);
            SetDetail(AddressLabel, unit.Address);
            SetDetail(FixtureLabel, unit.FixtureId);
            SetDetail(FirmwareLabel, unit.FirmwareVersion);
            SetDetail(GroupLabel, unit.GroupId.ToString());
        }
    }

    internal void HandleUnitChanged(JsonElement data)
    {
        using (PushProperties())
        {
            ShowOnline(data);
            ShowLevel(data);
            ShowPower(data);
            ShowStatus(data);
            ShowIdentity(data);
            if (data.TryGetProperty("activeSceneId", out var activeScene) && activeScene.TryGetInt32(out var activeSceneId))
            {
                ActiveSceneId = activeSceneId;
                SetDetail(ActiveSceneLabel, activeSceneId.ToString());
            }
            if (data.TryGetProperty("controls", out var controls) && controls.ValueKind == JsonValueKind.Array)
                ShowControls(controls);
            if (data.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
                ShowDetails(string.Empty, details);
        }
    }

    private void ShowOnline(JsonElement data)
    {
        if (!data.TryGetProperty("online", out var online))
            return;
        if (online.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            LogWarning("The unit sent online as {Online}, expected true or false", online.GetRawText());
            return;
        }
        var unitName = data.TryGetProperty("name", out var name) ? CasambiNetwork.Text(name) : Name;
        if (!online.GetBoolean() && CommunicationState != CommunicationState.Error)
            LogWarning("Unit {UnitId} ({UnitName}) went offline: {Event}", UnitId, unitName, data.GetRawText());
        if (online.GetBoolean() && CommunicationState == CommunicationState.Error)
            LogInformation("Unit {UnitId} ({UnitName}) is back online", UnitId, unitName);
        CommunicationState = online.GetBoolean() ? CommunicationState.Okay : CommunicationState.Error;
    }

    private void ShowLevel(JsonElement data)
    {
        if (!data.TryGetProperty("dimLevel", out var dimLevel))
            return;
        if (dimLevel.ValueKind != JsonValueKind.Number || dimLevel.GetDouble() is not (>= MinimumFraction and <= MaximumFraction))
        {
            LogWarning("The unit sent dimLevel as {DimLevel}, expected a number from {Minimum} to {Maximum}",
                dimLevel.GetRawText(), MinimumFraction, MaximumFraction);
            return;
        }
        Brightness = (uint)Math.Round(dimLevel.GetDouble() * CasambiNetwork.PercentScale, MidpointRounding.AwayFromZero);
    }

    // The developer page lists "on" among the unitChanged fields but its example event has none
    private void ShowPower(JsonElement data)
    {
        if (data.TryGetProperty("on", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False)
            PowerState = on.GetBoolean() ? PowerState.On : PowerState.Off;
        else if (data.TryGetProperty("dimLevel", out var dimLevel) && dimLevel.ValueKind == JsonValueKind.Number)
            PowerState = dimLevel.GetDouble() > MinimumFraction ? PowerState.On : PowerState.Off;
    }

    private void ShowStatus(JsonElement data)
    {
        var hasStatus = data.TryGetProperty("status", out var status);
        var hasCondition = data.TryGetProperty("condition", out var condition);
        if (hasStatus)
            SetDetail(StatusLabel, CasambiNetwork.Text(status));
        if (hasCondition)
            SetDetail(ConditionLabel, condition.GetRawText());
        if (!hasStatus && !hasCondition)
            return;

        var statusText = hasStatus ? CasambiNetwork.Text(status) : OkStatus;
        var conditionOk = !hasCondition || condition.TryGetInt32(out var value) && OkConditions.Contains(value);
        if (statusText == OkStatus && conditionOk)
        {
            ResolveIssue(StatusIssueKey);
            return;
        }
        RaiseOngoingIssue(StatusIssueKey,
            $"The unit reports status {(hasStatus ? status.GetRawText() : "none")}, condition {(hasCondition ? condition.GetRawText() : "none")}",
            statusText == StartingStatus ? IssueSeverity.Minor : IssueSeverity.Major);
    }

    private void ShowIdentity(JsonElement data)
    {
        if (data.TryGetProperty("name", out var name))
            SetDetail(UnitNameLabel, CasambiNetwork.Text(name));
        if (data.TryGetProperty("type", out var type))
            SetDetail(TypeLabel, CasambiNetwork.Text(type));
        if (data.TryGetProperty("address", out var address))
            SetDetail(AddressLabel, CasambiNetwork.Text(address));
        if (data.TryGetProperty("fixtureId", out var fixtureId))
            SetDetail(FixtureLabel, CasambiNetwork.Text(fixtureId));
        if (data.TryGetProperty("groupId", out var groupId))
            SetDetail(GroupLabel, CasambiNetwork.Text(groupId));
    }

    // The event example lists the controls in one array, the REST unit state nests them in a second
    private void ShowControls(JsonElement controls)
    {
        HashSet<string> seen = [];
        foreach (var entry in controls.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Array)
            {
                foreach (var control in entry.EnumerateArray())
                    ShowControl(control, seen);
                continue;
            }
            ShowControl(entry, seen);
        }
    }

    private void ShowControl(JsonElement control, HashSet<string> seen)
    {
        if (control.ValueKind != JsonValueKind.Object || !control.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String || !seen.Add(type.GetString()!))
            return;

        switch (type.GetString())
        {
            case ColourSourceType:
                if (control.TryGetProperty("source", out var source))
                    ColourSource = CasambiNetwork.Text(source);
                break;
            case ColourType:
                ShowColour(control);
                break;
            case ColourTemperatureType:
                if (TryGetNumber(control, "min", out var minimumKelvin))
                    MinimumColourTemperature = (uint)Math.Max(0, Math.Round(minimumKelvin));
                if (TryGetNumber(control, "max", out var maximumKelvin))
                    MaximumColourTemperature = (uint)Math.Max(0, Math.Round(maximumKelvin));
                if (TryGetNumber(control, "value", out var kelvin))
                    ColourTemperature = (uint)Math.Max(0, Math.Round(kelvin));
                break;
            case SliderType:
                if (TryGetNumber(control, "min", out var minimumSlider))
                    MinimumSlider = minimumSlider;
                if (TryGetNumber(control, "max", out var maximumSlider))
                    MaximumSlider = maximumSlider;
                if (TryGetNumber(control, "value", out var slider))
                    Slider = slider;
                break;
            case OnOffType:
                if (TryGetNumber(control, "value", out var onOff))
                    OnOff = onOff > MinimumFraction ? PowerState.On : PowerState.Off;
                break;
            case ColourBalanceType:
            case WhiteColourBalanceType:
                if (TryGetNumber(control, "value", out var balance))
                    ColourBalance = balance;
                break;
            case DimmerType:
                break;
            default:
                LogVerbose("The unit has a {Type} control this driver does not track: {Control}", type.GetString(), control.GetRawText());
                break;
        }
    }

    private void ShowColour(JsonElement control)
    {
        if (control.TryGetProperty("rgb", out var rgb))
            Rgb = CasambiNetwork.Text(rgb);
        if (TryGetNumber(control, "x", out var x) && TryGetNumber(control, "y", out var y))
            Xy = new CasambiXy(x, y);
        if (TryGetNumber(control, "hue", out var hue) && TryGetNumber(control, "sat", out var saturation))
            HueSaturation = new CasambiHueSaturation(hue, saturation);
    }

    private static bool TryGetNumber(JsonElement control, string property, out double value)
    {
        value = 0;
        return control.TryGetProperty(property, out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetDouble(out value);
    }

    private void ShowDetails(string prefix, JsonElement details)
    {
        foreach (var property in details.EnumerateObject())
        {
            var label = prefix.Length == 0 ? property.Name : $"{prefix}{DetailSeparator}{property.Name}";
            if (property.Value.ValueKind == JsonValueKind.Object)
                ShowDetails(label, property.Value);
            else
                SetDetail(label, CasambiNetwork.Text(property.Value));
        }
    }
}
