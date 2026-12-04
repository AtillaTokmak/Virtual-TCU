using VirtualTCU.Core;

namespace VirtualTCU.Input
{
    /// <summary>
    /// Unified wheel input reader abstraction supporting both XInput (e.g., Rampage V900-S)
    /// and generic Windows DirectInput / HID Game Controllers (e.g., OpenFFBoard, Logitech, Thrustmaster, Moza).
    /// </summary>
    public interface IWheelInputReader
    {
        string Protocol { get; }
        RawControllerState LastRawState { get; }
        bool IsActiveProfileValid { get; }
        ProfileValidationResult ApplyProfile(WheelProfile profile);
        WheelProfile GetActiveProfileCopy();
        InputSnapshot Poll(long nowMs);
    }
}
