using System;
using System.Text;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace TorpediaWithController;

/// <summary>
/// Renders a compact, non-interactive ImGui hint bar at the bottom-center of the screen
/// whenever the player holds a modifier button (D-Pad Up or D-Pad Down), showing the
/// live configured bindings from <see cref="ControllerConfig"/>.
/// </summary>
internal static class ModifierHudOverlay
{
    private const ImGuiWindowFlags HudFlags =
        ImGuiWindowFlags.NoTitleBar |
        ImGuiWindowFlags.NoResize |
        ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoScrollbar |
        ImGuiWindowFlags.NoSavedSettings |
        ImGuiWindowFlags.AlwaysAutoResize |
        ImGuiWindowFlags.NoFocusOnAppearing |
        ImGuiWindowFlags.NoNav |
        ImGuiWindowFlags.NoInputs;

    private static readonly (GlfwGamepadButton Button, string Glyph)[] DisplayedButtons =
    {
        (GlfwGamepadButton.A, "A"),
        (GlfwGamepadButton.X, "X"),
        (GlfwGamepadButton.Y, "Y"),
        (GlfwGamepadButton.B, "B"),
        (GlfwGamepadButton.LeftBumper, "LB"),
        (GlfwGamepadButton.RightBumper, "RB"),
        (GlfwGamepadButton.DpadLeft, "D-Left"),
        (GlfwGamepadButton.DpadRight, "D-Right"),
        (GlfwGamepadButton.LeftThumb, "L3"),
        (GlfwGamepadButton.RightThumb, "R3"),
    };

    private static readonly StringBuilder LineBuilder = new(192);

    public static void Draw()
    {
        ControllerConfig config = TorpediaWithControllerMod.Config;
        if (!config.Enabled || !config.ShowModifierHud || !ControllerInputDriver.IsConnected)
            return;

        ModifierLayer layer = ControllerInputDriver.ActiveLayer;
        if (layer == ModifierLayer.Base)
            return;

        try
        {
            ImGuiViewportPtr viewport = ImGui.GetMainViewport();
            float2 anchor = new float2(
                viewport.WorkPos.X + viewport.WorkSize.X * 0.5f,
                viewport.WorkPos.Y + viewport.WorkSize.Y - 22f);
            float2? pivot = new float2(0.5f, 1.0f);

            ImGui.SetNextWindowPos(in anchor, ImGuiCond.Always, in pivot);
            ImGui.SetNextWindowBgAlpha(0.84f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6.0f);

            if (ImGui.Begin("##TorpediaWithControllerModifierHud", HudFlags))
            {
                bool isOrders = layer == ModifierLayer.ModUp;
                float4 headerColor = isOrders
                    ? new float4(0.95f, 0.78f, 0.35f, 1.0f)  // Warm brass/amber for Orders
                    : new float4(0.45f, 0.86f, 0.96f, 1.0f); // Sonar cyan for Submarine/Utility

                string title = isOrders
                    ? "[ORDERS — Hold D-Pad Up]"
                    : "[SUBMARINE — Hold D-Pad Down]";

                ImGui.TextColored(in headerColor, title);
                ImGui.SameLine(0f, 12f);

                string stickNote = isOrders
                    ? "R-Stick: Precision Cursor"
                    : "R-Stick: Scroll / Zoom";
                float4 mutedColor = new float4(0.75f, 0.82f, 0.86f, 1.0f);
                ImGui.TextColored(in mutedColor, stickNote);

                // Row 1: Face buttons & bumpers
                BuildRow(config, layer, startIndex: 0, count: 6);
                if (LineBuilder.Length > 0)
                    ImGui.Text(LineBuilder.ToString());

                // Row 2: D-Pad Left/Right & L3/R3
                BuildRow(config, layer, startIndex: 6, count: 4);
                if (LineBuilder.Length > 0)
                    ImGui.TextColored(in mutedColor, LineBuilder.ToString());
            }

            ImGui.End();
            ImGui.PopStyleVar(1);
        }
        catch
        {
            // Never disrupt TopBarUi rendering if ImGui state is mid-transition.
        }
    }

    private static void BuildRow(ControllerConfig config, ModifierLayer layer, int startIndex, int count)
    {
        LineBuilder.Clear();
        int end = Math.Min(DisplayedButtons.Length, startIndex + count);
        for (int i = startIndex; i < end; i++)
        {
            var (btn, glyph) = DisplayedButtons[i];
            string label = config.GetFriendlyLabel(layer, btn);
            if (string.IsNullOrEmpty(label))
                continue;

            if (LineBuilder.Length > 0)
                LineBuilder.Append("   |   ");

            LineBuilder.Append(glyph);
            LineBuilder.Append(": ");
            LineBuilder.Append(label);
        }
    }
}
