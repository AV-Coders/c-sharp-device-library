namespace AVCoders.Camera;

public interface ITrackingCamera
{
    const string SetTrackingAction = "set tracking";

    void SetTracking(CameraTrackingMode mode);
    CameraTrackingMode TrackingMode { get; }
    IReadOnlyList<CameraTrackingMode> SupportedTrackingModes { get; }
    event Action<CameraTrackingMode>? OnTrackingModeChange;
}
