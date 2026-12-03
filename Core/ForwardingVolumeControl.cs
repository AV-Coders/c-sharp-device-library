namespace AVCoders.Core;

public interface IVolumeCommands
{
    bool SupportsLevel { get; }

    bool SupportsMute { get; }

    void LevelUp(int amount);

    void LevelDown(int amount);

    void SetLevel(int percentage);

    void ToggleAudioMute();

    void SetAudioMute(MuteState state);
}

public sealed class ForwardingVolumeControl(string name, VolumeType type, IVolumeCommands device) : VolumeControl(name, type)
{
    public override bool SupportsLevel => device.SupportsLevel;

    public override bool SupportsMute => device.SupportsMute;

    public void ReportVolume(int volume) => Volume = volume;

    public void ReportMuteState(MuteState state) => MuteState = state;

    public override void LevelUp(int amount) => device.LevelUp(amount);

    public override void LevelDown(int amount) => device.LevelDown(amount);

    public override void SetLevel(int percentage) => device.SetLevel(percentage);

    public override void ToggleAudioMute() => device.ToggleAudioMute();

    public override void SetAudioMute(MuteState state) => device.SetAudioMute(state);
}
