using Brutal.GlfwApi;
using Brutal.Numerics;
using HarmonyLib;
using Torpedia;
using Torpedia.InputSystem;
using Torpedia.Ui;

namespace TorpediaWithController;

/// <summary>
/// Minimal Harmony patch set (5 hooks total) connecting GLFW gamepad polling to Torpedia's
/// input, camera, and ImGui HUD systems without patching low-level GLFW key/mouse getters.
/// </summary>
internal static class InputPatches
{
    /// <summary>
    /// Captures the main <see cref="GlfwWindow"/> and <see cref="InputController"/> on boot.
    /// </summary>
    [HarmonyPatch(typeof(InputController), nameof(InputController.Initialise))]
    internal static class InputControllerInitialisePatch
    {
        private static void Postfix(GlfwWindow window)
        {
            ControllerInputDriver.SetWindow(window);
        }
    }

    /// <summary>
    /// Keeps our captured <see cref="GlfwWindow"/> current when Torpedia replaces the splash window
    /// or toggles display mode.
    /// </summary>
    [HarmonyPatch(typeof(InputController), nameof(InputController.ReplaceWindow))]
    internal static class InputControllerReplaceWindowPatch
    {
        private static void Postfix(GlfwWindow window)
        {
            ControllerInputDriver.ReplaceWindow(window);
        }
    }

    /// <summary>
    /// Prefix polls the gamepad and feeds cursor movement, trigger clicks, and scroll/zoom BEFORE
    /// <c>SwapBuffers()</c> and <c>Controls.Update(this)</c>.
    /// Postfix injects controller button/chord states directly onto <c>Controls.*</c> bindings right
    /// AFTER <c>Controls.Update(this)</c>, ensuring compatibility with keyboard rebinds and Easy Orders.
    /// </summary>
    [HarmonyPatch(typeof(InputController), nameof(InputController.Update))]
    internal static class InputControllerUpdatePatch
    {
        private static void Prefix(InputController __instance, double deltaTime)
        {
            ControllerInputDriver.OnPreInputUpdate(__instance, deltaTime);
        }

        private static void Postfix()
        {
            ControllerInputDriver.OnPostInputUpdate();
        }
    }

    /// <summary>
    /// Adds smooth 360-degree Left Stick analog panning directly to <see cref="CameraController"/>'s
    /// <c>_frameVelocity</c> using the game's own zoom-and-delta-scaled <c>_movementThisFrame</c>.
    /// </summary>
    [HarmonyPatch(typeof(CameraController), "HandleKeyboardCameraMovement")]
    internal static class CameraPanPatch
    {
        private static void Postfix(ref float3 ____frameVelocity, float ____movementThisFrame)
        {
            ControllerInputDriver.ApplyAnalogCameraPan(ref ____frameVelocity, ____movementThisFrame);
        }
    }

    /// <summary>
    /// Renders the optional non-interactive Modifier Hint Bar while holding D-Pad Up or D-Pad Down.
    /// </summary>
    [HarmonyPatch(typeof(TopBarUi), nameof(TopBarUi.Draw))]
    internal static class TopBarModifierHudPatch
    {
        private static void Postfix()
        {
            ModifierHudOverlay.Draw();
        }
    }
}
