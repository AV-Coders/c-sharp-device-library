using AVCoders.Core;

namespace AVCoders.Display;

internal sealed class DisplayAudio(Display display) : VolumeControl(display.Name, VolumeType.Speaker)
{
    public override bool SupportsLevel => display.SupportsLevel;

    public override bool SupportsMute => display.SupportsMute;

    public void ReportVolume(int volume) => Volume = volume;

    public void ReportMuteState(MuteState state) => MuteState = state;

    public override void LevelUp(int amount) => display.LevelUp(amount);

    public override void LevelDown(int amount) => display.LevelDown(amount);

    public override void SetLevel(int percentage) => display.SetLevel(percentage);

    public override void ToggleAudioMute() => display.ToggleAudioMute();

    public override void SetAudioMute(MuteState state) => display.SetAudioMute(state);
}
