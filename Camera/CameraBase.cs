using AVCoders.Core;

namespace AVCoders.Camera;

public abstract class CameraBase(string name, CommunicationClient client, Dictionary<int, string> presetNames)
    : DeviceBase(name, client)
{
    public const int NoActivePreset = -1;
    private int _lastRecalledPreset = -1;
    /// <summary>
    /// Invoked when the last recalled preset changes.
    /// A value of -1 indicates that the driver received a move command.
    /// </summary>
    public event Action? OnPresetCleared;
    public event Action<int>? OnPresetRecalled;
    public Dictionary<int, string> PresetNames { get; } = presetNames;

    public new bool DeviceSendsResponses
    {
        get => base.DeviceSendsResponses;
        set
        {
            if (value == base.DeviceSendsResponses)
                return;
            if (value && !ReadsReplies)
            {
                LogWarning("This driver never reads replies, so DeviceSendsResponses stays false");
                return;
            }
            base.DeviceSendsResponses = value;
            OnDeviceSendsResponsesChanged();
        }
    }

    protected virtual bool ReadsReplies => true;

    protected virtual void OnDeviceSendsResponsesChanged() { }

    /// <summary>
    /// The last recalled preset number. Returns <see cref="NoActivePreset"/> when no preset is active.
    /// </summary>
    public int LastRecalledPreset
    {
        get => _lastRecalledPreset;
        protected set
        {
            if (value == _lastRecalledPreset)
                return;
            _lastRecalledPreset = value;
            OnPresetRecalled?.Invoke(value);
        }
    }

    public void ZoomStop() { DoZoomStop(); ClearPreset(); }

    protected abstract void DoZoomStop();

    public abstract void ZoomIn();

    public abstract void ZoomOut();

    public void PanTiltStop() { DoPanTiltStop(); ClearPreset(); }

    protected void ClearPreset()
    {
        if(LastRecalledPreset == NoActivePreset)
            return;
        _lastRecalledPreset = NoActivePreset; // Don't invoke OnPresetRecalled
        OnPresetCleared?.Invoke();
    }

    protected abstract void DoPanTiltStop();

    public abstract void PanTiltUp();

    public abstract void PanTiltDown();

    public abstract void PanTiltLeft();

    public abstract void PanTiltRight();

    public abstract void SetAutoFocus(PowerState state);

    /// <summary>
    /// Recalls a preset. When the camera does not reply, the preset is reported as recalled
    /// immediately; otherwise the driver reports it when the camera confirms.
    /// </summary>
    public virtual void RecallPreset(int presetNumber)
    {
        DoRecallPreset(presetNumber);
        // Do not assume a recall the transport rejected; drivers report that as a communication error.
        if (!DeviceSendsResponses && CommunicationState != CommunicationState.Error)
            LastRecalledPreset = presetNumber;
    }

    public abstract void DoRecallPreset(int presetNumber);

    public abstract void SavePreset(int presetNumber);
}