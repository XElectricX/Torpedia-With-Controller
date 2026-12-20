using System;
using Brutal.GlfwApi;
using Brutal.Numerics;

namespace TorpediaWithController;

/// <summary>
/// Polls GLFW gamepad slots (0..15), applies radial deadzones and response curves,
/// evaluates trigger press/release hysteresis, and tracks per-button latched modifier layers
/// so releasing a modifier early never leaks a held button into the base layer.
/// </summary>
internal sealed class GamepadStateTracker
{
    private const int MaxJoystickSlots = 16;
    private const int ButtonCount = 15; // GlfwGamepadButton.A (0) .. DpadLeft (14)

    // Buttons that can carry bindings (DpadUp and DpadDown act as layer modifiers; Guide is reserved).
    internal static readonly GlfwGamepadButton[] BindableButtons =
    {
        GlfwGamepadButton.A,
        GlfwGamepadButton.B,
        GlfwGamepadButton.X,
        GlfwGamepadButton.Y,
        GlfwGamepadButton.LeftBumper,
        GlfwGamepadButton.RightBumper,
        GlfwGamepadButton.Back,
        GlfwGamepadButton.Start,
        GlfwGamepadButton.LeftThumb,
        GlfwGamepadButton.RightThumb,
        GlfwGamepadButton.DpadLeft,
        GlfwGamepadButton.DpadRight,
    };

    private readonly bool[] _prevButtons = new bool[ButtonCount];
    private readonly bool[] _currButtons = new bool[ButtonCount];
    private readonly ModifierLayer[] _latchedLayers = new ModifierLayer[ButtonCount];

    public int ActiveGamepadId { get; private set; } = -1;
    public string ActiveGamepadName { get; private set; } = string.Empty;
    public bool IsConnected => ActiveGamepadId >= 0;

    public bool ConnectedThisFrame { get; private set; }
    public bool DisconnectedThisFrame { get; private set; }
    public string LastDisconnectedName { get; private set; } = string.Empty;

    public float2 LeftStick { get; private set; }
    public float2 RightStick { get; private set; }

    public bool RightTriggerDown { get; private set; }
    public bool RightTriggerPressed { get; private set; }
    public bool RightTriggerReleased { get; private set; }

    public bool LeftTriggerDown { get; private set; }
    public bool LeftTriggerPressed { get; private set; }
    public bool LeftTriggerReleased { get; private set; }

    public ModifierLayer ActiveLayer { get; private set; } = ModifierLayer.Base;

    public bool IsButtonDown(GlfwGamepadButton button) => _currButtons[(int)button];
    public bool WasButtonPressed(GlfwGamepadButton button) => _currButtons[(int)button] && !_prevButtons[(int)button];
    public bool WasButtonReleased(GlfwGamepadButton button) => !_currButtons[(int)button] && _prevButtons[(int)button];
    public ModifierLayer GetLatchedLayer(GlfwGamepadButton button) => _latchedLayers[(int)button];

    /// <summary>
    /// Reads the latest GLFW gamepad snapshot for this frame.
    /// </summary>
    public void Poll(ControllerConfig config)
    {
        ConnectedThisFrame = false;
        DisconnectedThisFrame = false;

        Array.Copy(_currButtons, _prevButtons, ButtonCount);
        bool prevRt = RightTriggerDown;
        bool prevLt = LeftTriggerDown;

        // 1. Validate active slot or scan 0..15 for a connected gamepad.
        if (ActiveGamepadId >= 0 && !TryReadGamepad(ActiveGamepadId, out _))
        {
            LastDisconnectedName = ActiveGamepadName;
            ActiveGamepadId = -1;
            ActiveGamepadName = string.Empty;
            DisconnectedThisFrame = true;
        }

        if (ActiveGamepadId < 0)
        {
            for (int id = 0; id < MaxJoystickSlots; id++)
            {
                if (TryReadGamepad(id, out _))
                {
                    ActiveGamepadId = id;
                    ActiveGamepadName = SafeGetGamepadName(id);
                    ConnectedThisFrame = true;
                    break;
                }
            }
        }

        // If disconnected, zero sticks/triggers/buttons cleanly so transitions fire Released events.
        if (ActiveGamepadId < 0 || !TryReadGamepad(ActiveGamepadId, out GlfwGamepadState state))
        {
            Array.Clear(_currButtons, 0, ButtonCount);
            LeftStick = default;
            RightStick = default;
            RightTriggerDown = false;
            LeftTriggerDown = false;
            RightTriggerPressed = false;
            RightTriggerReleased = prevRt;
            LeftTriggerPressed = false;
            LeftTriggerReleased = prevLt;
            ActiveLayer = ModifierLayer.Base;
            return;
        }

        // 2. Read raw button states and raw axes from the fixed buffers inside GlfwGamepadState.
        float rawLx, rawLy, rawRx, rawRy, rawLt, rawRt;
        unsafe
        {
            for (int i = 0; i < ButtonCount; i++)
            {
                _currButtons[i] = state.Buttons[i] != 0;
            }

            rawLx = state.Axes[(int)GlfwGamepadAxis.LeftX];
            rawLy = state.Axes[(int)GlfwGamepadAxis.LeftY];
            rawRx = state.Axes[(int)GlfwGamepadAxis.RightX];
            rawRy = state.Axes[(int)GlfwGamepadAxis.RightY];
            rawLt = state.Axes[(int)GlfwGamepadAxis.LeftTrigger];
            rawRt = state.Axes[(int)GlfwGamepadAxis.RightTrigger];
        }

        // 3. Evaluate modifier layer before latching newly pressed buttons.
        if (_currButtons[(int)GlfwGamepadButton.DpadUp])
            ActiveLayer = ModifierLayer.ModUp;
        else if (_currButtons[(int)GlfwGamepadButton.DpadDown])
            ActiveLayer = ModifierLayer.ModDown;
        else
            ActiveLayer = ModifierLayer.Base;

        // Latch the active layer on rising edges so releasing D-Pad Up/Down early doesn't misfire Base bindings.
        for (int i = 0; i < BindableButtons.Length; i++)
        {
            int idx = (int)BindableButtons[i];
            if (_currButtons[idx] && !_prevButtons[idx])
            {
                _latchedLayers[idx] = ActiveLayer;
            }
        }

        // 4. Radial deadzones & smooth response curves for sticks.
        LeftStick = ApplyRadialDeadzone(rawLx, rawLy, config.LeftStickDeadzone, exponent: 1.35f);
        RightStick = ApplyRadialDeadzone(rawRx, rawRy, config.RightStickDeadzone, exponent: config.CursorResponseExponent);

        // 5. Trigger digital transitions with hysteresis (prevents chatter near the threshold).
        RightTriggerDown = prevRt
            ? rawRt >= config.TriggerReleaseThreshold
            : rawRt >= config.TriggerPressThreshold;
        RightTriggerPressed = RightTriggerDown && !prevRt;
        RightTriggerReleased = !RightTriggerDown && prevRt;

        LeftTriggerDown = prevLt
            ? rawLt >= config.TriggerReleaseThreshold
            : rawLt >= config.TriggerPressThreshold;
        LeftTriggerPressed = LeftTriggerDown && !prevLt;
        LeftTriggerReleased = !LeftTriggerDown && prevLt;
    }

    private static bool TryReadGamepad(int id, out GlfwGamepadState state)
    {
        state = default;
        try
        {
            return Glfw.JoystickPresent(id) &&
                   Glfw.JoystickIsGamepad(id) &&
                   Glfw.GetGamepadState(id, out state);
        }
        catch
        {
            return false;
        }
    }

    private static string SafeGetGamepadName(int id)
    {
        try
        {
            string? name = Glfw.GetGamepadName(id);
            if (!string.IsNullOrWhiteSpace(name))
                return name;
            name = Glfw.GetJoystickName(id);
            return string.IsNullOrWhiteSpace(name) ? $"Gamepad #{id + 1}" : name;
        }
        catch
        {
            return $"Gamepad #{id + 1}";
        }
    }

    private static float2 ApplyRadialDeadzone(float x, float y, float deadzone, float exponent)
    {
        float mag = MathF.Sqrt(x * x + y * y);
        if (mag <= deadzone || mag <= 1e-5f)
            return default;

        float normalized = Math.Clamp((mag - deadzone) / (1.0f - deadzone), 0f, 1f);
        float curved = MathF.Pow(normalized, exponent);
        float scale = curved / mag;
        return new float2(x * scale, y * scale);
    }
}
