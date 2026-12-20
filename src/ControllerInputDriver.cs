using System;
using System.Collections.Generic;
using System.Reflection;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using Torpedia;
using Torpedia.App;
using Torpedia.InputSystem;
using Torpedia.Ui;

namespace TorpediaWithController;

/// <summary>
/// Translates <see cref="GamepadStateTracker"/> state into native Torpedia inputs:
///   - Moves the real cursor via <see cref="GlfwWindow.CursorPos"/> (only while the window is focused).
///   - Dispatches RT/LT clicks and scroll/zoom to both ImGui and <see cref="InputController"/>.
///   - Injects button &amp; chord bindings directly onto <see cref="Controls"/> <see cref="Binding"/> fields
///     so keyboard rebinds never break controller actions and Easy Orders double-presses work natively.
///   - Injects smooth 360-degree analog Left Stick velocity into <see cref="CameraController"/>.
/// </summary>
internal static class ControllerInputDriver
{
    private static readonly GamepadStateTracker Tracker = new();
    private static readonly HashSet<Binding> HeldBindings = new();
    private static readonly MethodInfo? PopupActiveHeadMethod = AccessTools.Method(typeof(Popup), "ActiveHead");

    private static GlfwWindow? _window;

    private static bool _cursorInitialized;
    private static bool _controllerDrivingCursor;
    private static int _warpSettleFrames;
    private static double _cursorX;
    private static double _cursorY;
    private static double _lastSetCursorX;
    private static double _lastSetCursorY;
    private static double2 _lastObservedGlfwPos;

    private static bool _syntheticLeftDown;
    private static bool _syntheticRightDown;
    private static bool _precisionMode;

    public static bool IsConnected => Tracker.IsConnected;
    public static ModifierLayer ActiveLayer => Tracker.ActiveLayer;

    public static void SetWindow(GlfwWindow window)
    {
        _window = window;
        _cursorInitialized = false;
        _controllerDrivingCursor = false;
        _warpSettleFrames = 0;
    }

    public static void ReplaceWindow(GlfwWindow window)
    {
        SetWindow(window);
    }

    /// <summary>
    /// Runs in <see cref="InputController.Update"/> Prefix (before <c>SwapBuffers()</c> and <c>Controls.Update()</c>).
    /// Polls GLFW gamepad state and injects cursor movement, mouse button clicks, and scroll/zoom deltas.
    /// </summary>
    public static void OnPreInputUpdate(InputController inputController, double deltaTime)
    {
        ControllerConfig config = TorpediaWithControllerMod.Config;

        if (!config.Enabled)
        {
            ReleaseAllSyntheticMouseButtons(inputController);
            return;
        }

        Tracker.Poll(config);

        if (Tracker.ConnectedThisFrame)
        {
            TorpediaWithControllerMod.SharedLog?.Info(
                $"Controller connected (slot {Tracker.ActiveGamepadId}): {Tracker.ActiveGamepadName}");
            if (config.ShowConnectionToasts)
                ShowToast(ToastLevel.Success, "Controller Connected", Tracker.ActiveGamepadName);
        }
        else if (Tracker.DisconnectedThisFrame)
        {
            TorpediaWithControllerMod.SharedLog?.Info(
                $"Controller disconnected: {Tracker.LastDisconnectedName}");
            if (config.ShowConnectionToasts)
                ShowToast(ToastLevel.Info, "Controller Disconnected", Tracker.LastDisconnectedName);
            ReleaseAllSyntheticMouseButtons(inputController);
        }

        if (!Tracker.IsConnected)
            return;

        GlfwWindow? window = ResolveActiveWindow();
        if (window == null || !IsWindowFocused(window))
        {
            ReleaseAllSyntheticMouseButtons(inputController);
            return;
        }

        float dt = (float)Math.Clamp(deltaTime, 0.0001, 0.1);

        // 1. Right Stick: Scroll/Zoom while holding ModDown, otherwise move the cursor.
        float2 rightStick = Tracker.RightStick;
        if (Tracker.ActiveLayer == ModifierLayer.ModDown)
        {
            SyncCursorFromPhysicalMouseIfIdle(window);
            if (MathF.Abs(rightStick.Y) > 0f)
            {
                // GLFW stick up is negative Y -> negate so pushing up scrolls up / zooms in.
                float scrollDelta = -rightStick.Y * config.ScrollSpeed * dt;
                InjectScroll(window, inputController, scrollDelta);
            }
        }
        else if (rightStick.X != 0f || rightStick.Y != 0f)
        {
            MoveCursor(window, inputController, rightStick, dt, config);
        }
        else
        {
            SyncCursorFromPhysicalMouseIfIdle(window);
        }

        // 2. Stepped ZoomIn / ZoomOut special actions (run pre-update so InputController.Update picks up _scrollOffset this frame).
        if (!IsTextInputOrTransitionBlocking())
        {
            for (int i = 0; i < GamepadStateTracker.BindableButtons.Length; i++)
            {
                GlfwGamepadButton btn = GamepadStateTracker.BindableButtons[i];
                if (!Tracker.WasButtonPressed(btn))
                    continue;

                IReadOnlyList<BoundActionEntry> actions = config.GetActions(Tracker.GetLatchedLayer(btn), btn);
                for (int j = 0; j < actions.Count; j++)
                {
                    if (actions[j].Special == SpecialControllerAction.ZoomIn)
                        InjectScroll(window, inputController, config.ZoomStepAmount);
                    else if (actions[j].Special == SpecialControllerAction.ZoomOut)
                        InjectScroll(window, inputController, -config.ZoomStepAmount);
                }
            }
        }

        // 3. RT -> Left Click, LT -> Right Click.
        if (Tracker.RightTriggerPressed && !_syntheticLeftDown)
            SetSyntheticMouseButton(window, inputController, isRightButton: false, down: true);
        else if (Tracker.RightTriggerReleased && _syntheticLeftDown)
            SetSyntheticMouseButton(window, inputController, isRightButton: false, down: false);

        if (Tracker.LeftTriggerPressed && !_syntheticRightDown)
            SetSyntheticMouseButton(window, inputController, isRightButton: true, down: true);
        else if (Tracker.LeftTriggerReleased && _syntheticRightDown)
            SetSyntheticMouseButton(window, inputController, isRightButton: true, down: false);
    }

    /// <summary>
    /// Runs in <see cref="InputController.Update"/> Postfix (right after <c>Controls.Update()</c>).
    /// Applies controller-driven button/chord states directly onto <see cref="Controls"/> <see cref="Binding"/> objects.
    /// </summary>
    public static void OnPostInputUpdate()
    {
        ControllerConfig config = TorpediaWithControllerMod.Config;
        GlfwWindow? window = ResolveActiveWindow();
        bool activeAndFocused = config.Enabled && Tracker.IsConnected && window != null && IsWindowFocused(window);

        if (!activeAndFocused)
        {
            ReleaseAllHeldBindings();
            return;
        }

        if (IsTextInputOrTransitionBlocking())
        {
            ReleaseAllHeldBindings();
            return;
        }

        bool popupOpen = IsPopupBlockingGameplay();

        for (int i = 0; i < GamepadStateTracker.BindableButtons.Length; i++)
        {
            GlfwGamepadButton btn = GamepadStateTracker.BindableButtons[i];
            bool down = Tracker.IsButtonDown(btn);
            bool pressed = Tracker.WasButtonPressed(btn);
            bool released = Tracker.WasButtonReleased(btn);

            if (!down && !pressed && !released)
                continue;

            ModifierLayer layer = Tracker.GetLatchedLayer(btn);
            IReadOnlyList<BoundActionEntry> actions = config.GetActions(layer, btn);
            for (int j = 0; j < actions.Count; j++)
            {
                BoundActionEntry action = actions[j];

                if (action.Special != SpecialControllerAction.None)
                {
                    if (pressed && !popupOpen)
                        ExecuteSpecialAction(action.Special);
                    continue;
                }

                Binding? binding = action.GameBinding;
                if (binding == null)
                    continue;

                // Mirror InputController.OnKey popup gating: while a popup is open, only allow Cancel/CloseWindow/PauseMenu.
                if (popupOpen && !IsAllowedDuringPopup(binding))
                {
                    if (HeldBindings.Remove(binding))
                        binding.WasReleasedThisFrame = true;
                    continue;
                }

                if (down)
                {
                    binding.IsDown = true;
                    HeldBindings.Add(binding);
                }

                if (pressed)
                {
                    binding.WasPressedThisFrame = true;
                }

                if (released)
                {
                    binding.WasReleasedThisFrame = true;
                    HeldBindings.Remove(binding);
                }
            }
        }
    }

    /// <summary>
    /// Runs in <see cref="CameraController.HandleKeyboardCameraMovement"/> Postfix.
    /// Adds smooth analog Left Stick velocity scaled by Torpedia's own <c>_movementThisFrame</c>.
    /// </summary>
    public static void ApplyAnalogCameraPan(ref float3 frameVelocity, float movementThisFrame)
    {
        ControllerConfig config = TorpediaWithControllerMod.Config;
        GlfwWindow? window = ResolveActiveWindow();
        if (!config.Enabled || !Tracker.IsConnected || window == null || !IsWindowFocused(window))
            return;

        if (IsTextInputOrTransitionBlocking() || IsPopupBlockingGameplay())
            return;

        float2 leftStick = Tracker.LeftStick;
        if (leftStick.X == 0f && leftStick.Y == 0f)
            return;

        // GLFW stick up is negative Y; Torpedia world Y points upward.
        float ySign = config.InvertCameraY ? 1f : -1f;
        float speed = movementThisFrame * config.CameraPanSpeedMultiplier;
        frameVelocity += new float3(leftStick.X * speed, leftStick.Y * ySign * speed, 0f);
    }

    public static string GetStatusSummary()
    {
        ControllerConfig config = TorpediaWithControllerMod.Config;
        string pad = Tracker.IsConnected
            ? $"connected (slot {Tracker.ActiveGamepadId}: '{Tracker.ActiveGamepadName}')"
            : "none detected";
        GlfwWindow? window = ResolveActiveWindow();
        bool focused = window != null && IsWindowFocused(window);
        return $"Torpedia With Controller: enabled={config.Enabled}, gamepad={pad}, " +
               $"layer={Tracker.ActiveLayer}, precision={_precisionMode}, windowFocused={focused}";
    }

    private static void SyncCursorFromPhysicalMouseIfIdle(GlfwWindow window)
    {
        double2 actualPos = window.CursorPos;

        if (!_cursorInitialized)
        {
            _cursorX = actualPos.X;
            _cursorY = actualPos.Y;
            _lastSetCursorX = Math.Round(actualPos.X);
            _lastSetCursorY = Math.Round(actualPos.Y);
            _lastObservedGlfwPos = actualPos;
            _cursorInitialized = true;
            return;
        }

        // After stopping the right stick, wait a few frames so the final deferred WM_MOUSEMOVE
        // from glfwSetCursorPos settles into GlfwWindow._cursorPos without snapping back.
        if (_warpSettleFrames > 0)
        {
            _warpSettleFrames--;
            _lastObservedGlfwPos = actualPos;
            return;
        }

        bool physicalMoved =
            Math.Abs(actualPos.X - _lastObservedGlfwPos.X) > 0.5 ||
            Math.Abs(actualPos.Y - _lastObservedGlfwPos.Y) > 0.5;

        if (physicalMoved)
        {
            _lastObservedGlfwPos = actualPos;
            // Ignore the echo of our own final warp arriving on a later frame.
            if (!_controllerDrivingCursor ||
                Math.Abs(actualPos.X - _lastSetCursorX) > 2.0 ||
                Math.Abs(actualPos.Y - _lastSetCursorY) > 2.0)
            {
                _cursorX = actualPos.X;
                _cursorY = actualPos.Y;
                _controllerDrivingCursor = false;
            }
        }
    }

    private static void MoveCursor(GlfwWindow window, InputController inputController, float2 rightStick, float dt, ControllerConfig config)
    {
        if (!_cursorInitialized)
        {
            double2 initialPos = window.CursorPos;
            _cursorX = initialPos.X;
            _cursorY = initialPos.Y;
            _lastSetCursorX = Math.Round(initialPos.X);
            _lastSetCursorY = Math.Round(initialPos.Y);
            _lastObservedGlfwPos = initialPos;
            _cursorInitialized = true;
        }

        float multiplier = (_precisionMode || Tracker.ActiveLayer == ModifierLayer.ModUp)
            ? config.PrecisionCursorMultiplier
            : 1.0f;
        float speed = config.CursorSpeedPixelsPerSec * multiplier;
        float ySign = config.InvertCursorY ? -1f : 1f;

        int2 size = window.Size;
        double maxX = Math.Max(1, size.X - 1);
        double maxY = Math.Max(1, size.Y - 1);

        // Keep sub-pixel precision in our accumulator, NEVER overwriting it from the lagging
        // GlfwWindow._cursorPos cache while the stick is actively deflecting.
        _cursorX = Math.Clamp(_cursorX + rightStick.X * speed * dt, 0.0, maxX);
        _cursorY = Math.Clamp(_cursorY + rightStick.Y * ySign * speed * dt, 0.0, maxY);

        _controllerDrivingCursor = true;
        _warpSettleFrames = 3;

        // Emit integer pixels so glfwSetCursorPos, InputController, ImGui, and CursorLightStager
        // all agree on the exact same pixel (preventing cursor/light shift and ghost trails).
        double roundedX = Math.Round(_cursorX);
        double roundedY = Math.Round(_cursorY);
        if (roundedX == _lastSetCursorX && roundedY == _lastSetCursorY)
            return;

        _lastSetCursorX = roundedX;
        _lastSetCursorY = roundedY;

        var nextPos = new double2(roundedX, roundedY);
        window.CursorPos = nextPos;
        inputController.OnCursorPos(window, nextPos);
        ImGui.GetIO().AddMousePosEvent((float)roundedX, (float)roundedY);
    }

    private static void SetSyntheticMouseButton(GlfwWindow window, InputController inputController, bool isRightButton, bool down)
    {
        if (isRightButton)
            _syntheticRightDown = down;
        else
            _syntheticLeftDown = down;

        int imguiButton = isRightButton ? 1 : 0;
        GlfwMouseButton glfwButton = isRightButton ? GlfwMouseButton.Right : GlfwMouseButton.Left;
        GlfwButtonAction action = down ? GlfwButtonAction.Press : GlfwButtonAction.Release;

        ImGui.GetIO().AddMouseButtonEvent(imguiButton, down);
        inputController.OnMouseButton(window, glfwButton, action, inputController.ActiveModifiers);
    }

    private static void InjectScroll(GlfwWindow window, InputController inputController, float scrollDelta)
    {
        if (MathF.Abs(scrollDelta) <= 1e-5f)
            return;

        ImGui.GetIO().AddMouseWheelEvent(0f, scrollDelta);
        inputController.OnScroll(window, new double2(0.0, scrollDelta));
    }

    private static void ReleaseAllSyntheticMouseButtons(InputController inputController)
    {
        if (_window == null)
        {
            _syntheticLeftDown = false;
            _syntheticRightDown = false;
            return;
        }

        if (_syntheticLeftDown)
            SetSyntheticMouseButton(_window, inputController, isRightButton: false, down: false);
        if (_syntheticRightDown)
            SetSyntheticMouseButton(_window, inputController, isRightButton: true, down: false);
    }

    private static void ReleaseAllHeldBindings()
    {
        if (HeldBindings.Count == 0)
            return;

        foreach (Binding binding in HeldBindings)
        {
            binding.WasReleasedThisFrame = true;
        }
        HeldBindings.Clear();
    }

    private static void ExecuteSpecialAction(SpecialControllerAction action)
    {
        switch (action)
        {
            case SpecialControllerAction.ToggleVesselLock:
                if (GameManager.PlayerGridBase != null && !WorldMapScreen.ShowWorldMap)
                    CameraController.ToggleVesselLock();
                break;

            case SpecialControllerAction.TogglePrecisionCursor:
                _precisionMode = !_precisionMode;
                break;
        }
    }

    private static bool IsWindowFocused(GlfwWindow window)
    {
        try
        {
            return window.IsFocused;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsTextInputOrTransitionBlocking()
    {
        try
        {
            if (GameConsole.IsOpen)
                return true;
            if (ImGui.GetIO().WantTextInput)
                return true;
            if (ScreenTransition.BlocksInput)
                return true;
        }
        catch
        {
            // Safe fallback if ImGui/UI isn't initialized yet during early boot.
        }
        return false;
    }

    private static GlfwWindow? ResolveActiveWindow()
    {
        if (_window != null)
            return _window;

        try
        {
            GlfwWindow? liveWindow = Game.Instance?.Window?.Context?.Window;
            if (liveWindow != null)
            {
                _window = liveWindow;
                _cursorInitialized = false;
            }
        }
        catch
        {
            // Ignore during early boot before Game.Instance is initialized.
        }

        return _window;
    }

    private static bool IsPopupBlockingGameplay()
    {
        try
        {
            return PopupActiveHeadMethod?.Invoke(null, null) != null;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAllowedDuringPopup(Binding binding)
    {
        return ReferenceEquals(binding, Controls.Cancel) ||
               ReferenceEquals(binding, Controls.CloseWindow) ||
               ReferenceEquals(binding, Controls.PauseMenu);
    }

    private static void ShowToast(ToastLevel level, string title, string body)
    {
        try
        {
            Toasts.ShowText(level, title.AsSpan(), body.AsSpan(), ToastTime.For(2.5f), default);
        }
        catch
        {
            // Ignore if toast UI is unavailable during boot.
        }
    }
}
