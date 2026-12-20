using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Brutal.GlfwApi;
using Torpedia.InputSystem;
using Torpedia.ModLoader;

namespace TorpediaWithController;

/// <summary>
/// Active chord modifier layer determined by holding D-Pad Up or D-Pad Down.
/// </summary>
public enum ModifierLayer
{
    Base = 0,
    ModUp = 1,
    ModDown = 2,
}

/// <summary>
/// Special controller actions that do not map 1:1 to a single <see cref="Controls"/> binding.
/// </summary>
public enum SpecialControllerAction
{
    None = 0,
    ToggleVesselLock,
    TogglePrecisionCursor,
    ZoomIn,
    ZoomOut,
}

/// <summary>
/// A single parsed action entry from an INI binding value (either a Torpedia <see cref="Controls"/>
/// binding name or a <see cref="SpecialControllerAction"/>).
/// </summary>
public sealed class BoundActionEntry
{
    public string RawName { get; }
    public SpecialControllerAction Special { get; }
    public Binding? GameBinding { get; internal set; }

    public BoundActionEntry(string rawName, SpecialControllerAction special)
    {
        RawName = rawName;
        Special = special;
    }
}

/// <summary>
/// Loads, validates, and saves <c>TorpediaWithController.ini</c> inside the mod folder.
/// Supports <c>+</c>-separated multi-action bindings (for example <c>RemoveBallast+MoveUp</c>)
/// so combined defaults can easily be split or remapped without recompiling.
/// </summary>
public sealed class ControllerConfig
{
    public const string FileName = "TorpediaWithController.ini";

    // [General]
    public bool Enabled { get; set; } = true;
    public bool ShowConnectionToasts { get; set; } = true;
    public bool ShowModifierHud { get; set; } = true;

    // [Sticks]
    public float LeftStickDeadzone { get; set; } = 0.18f;
    public float RightStickDeadzone { get; set; } = 0.16f;
    public float CursorSpeedPixelsPerSec { get; set; } = 900.0f;
    public float PrecisionCursorMultiplier { get; set; } = 0.40f;
    public float CursorResponseExponent { get; set; } = 1.60f;
    public float CameraPanSpeedMultiplier { get; set; } = 1.00f;
    public float ScrollSpeed { get; set; } = 12.0f;
    public float ZoomStepAmount { get; set; } = 1.0f;
    public bool InvertCameraY { get; set; } = false;
    public bool InvertCursorY { get; set; } = false;

    // [Triggers] (GLFW axes: -1.0 = released, +1.0 = fully pressed)
    public float TriggerPressThreshold { get; set; } = -0.30f;
    public float TriggerReleaseThreshold { get; set; } = -0.50f;

    // [Bindings] keyed by (Layer, Button) -> list of actions triggered simultaneously
    private readonly Dictionary<(ModifierLayer Layer, GlfwGamepadButton Button), List<BoundActionEntry>> _bindings = new();

    public ControllerConfig()
    {
        PopulateDefaultBindings();
    }

    /// <summary>
    /// Returns the list of actions bound to <paramref name="button"/> on <paramref name="layer"/>,
    /// or an empty list if unbound.
    /// </summary>
    public IReadOnlyList<BoundActionEntry> GetActions(ModifierLayer layer, GlfwGamepadButton button)
    {
        return _bindings.TryGetValue((layer, button), out List<BoundActionEntry>? list)
            ? list
            : Array.Empty<BoundActionEntry>();
    }

    /// <summary>
    /// Returns a compact, human-readable label for the Modifier Hint Bar (e.g. "Harvest" or "Rise").
    /// </summary>
    public string GetFriendlyLabel(ModifierLayer layer, GlfwGamepadButton button)
    {
        IReadOnlyList<BoundActionEntry> actions = GetActions(layer, button);
        if (actions.Count == 0)
            return string.Empty;

        if (actions.Count == 2)
        {
            string pair = $"{actions[0].RawName}+{actions[1].RawName}";
            if (pair.Equals("RemoveBallast+MoveUp", StringComparison.OrdinalIgnoreCase) ||
                pair.Equals("MoveUp+RemoveBallast", StringComparison.OrdinalIgnoreCase))
                return "Rise";
            if (pair.Equals("AddBallast+MoveDown", StringComparison.OrdinalIgnoreCase) ||
                pair.Equals("MoveDown+AddBallast", StringComparison.OrdinalIgnoreCase))
                return "Sink";
            if (pair.Equals("Cancel+CloseWindow", StringComparison.OrdinalIgnoreCase) ||
                pair.Equals("CloseWindow+Cancel", StringComparison.OrdinalIgnoreCase))
                return "Cancel";
        }

        string[] parts = new string[actions.Count];
        for (int i = 0; i < actions.Count; i++)
            parts[i] = FormatSingleActionLabel(actions[i].RawName);

        return string.Join("+", parts);
    }

    /// <summary>
    /// Resolves all non-special action names against <see cref="Controls"/> static <see cref="Binding"/> fields.
    /// Safe to call before and after <c>Controls.Initialise()</c> finishes.
    /// </summary>
    public void ResolveControlsBindings(ModLogger? log)
    {
        var lookup = new Dictionary<string, Binding>(StringComparer.OrdinalIgnoreCase);
        FieldInfo[] fields = typeof(Controls).GetFields(BindingFlags.Public | BindingFlags.Static);
        for (int i = 0; i < fields.Length; i++)
        {
            if (fields[i].FieldType == typeof(Binding) && fields[i].GetValue(null) is Binding b)
            {
                lookup[fields[i].Name] = b;
            }
        }

        // Controls.Initialise() may not have run yet during early OnLoad(); OnGameLoaded() calls this again.
        if (lookup.Count == 0)
            return;

        foreach (var kvp in _bindings)
        {
            List<BoundActionEntry> list = kvp.Value;
            for (int i = 0; i < list.Count; i++)
            {
                BoundActionEntry entry = list[i];
                if (entry.Special != SpecialControllerAction.None)
                    continue;

                if (lookup.TryGetValue(entry.RawName, out Binding? binding))
                {
                    entry.GameBinding = binding;
                }
                else
                {
                    entry.GameBinding = null;
                    log?.Warning($"Unknown Torpedia Controls binding '{entry.RawName}' for {kvp.Key.Layer}_{kvp.Key.Button}.");
                }
            }
        }
    }

    public static ControllerConfig LoadOrCreate(string filePath, ModLogger? log)
    {
        var config = new ControllerConfig();

        try
        {
            if (!File.Exists(filePath))
            {
                WriteDefaultFile(filePath);
                log?.Info($"Created default config file at '{filePath}'.");
                return config;
            }

            string[] lines = File.ReadAllLines(filePath);
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i].Trim();
                if (raw.Length == 0 || raw.StartsWith('#') || raw.StartsWith(';') || raw.StartsWith('['))
                    continue;

                int equalsIdx = raw.IndexOf('=');
                if (equalsIdx <= 0)
                {
                    log?.Warning($"Config line {i + 1} ignored (expected 'Key = Value'): '{raw}'");
                    continue;
                }

                string key = raw.Substring(0, equalsIdx).Trim();
                string value = raw.Substring(equalsIdx + 1).Trim();

                int commentIdx = value.IndexOfAny(new[] { '#', ';' });
                if (commentIdx >= 0)
                    value = value.Substring(0, commentIdx).Trim();

                if (TryParseBindingKey(key, out ModifierLayer layer, out GlfwGamepadButton button))
                {
                    config.SetBindingFromSpec(layer, button, value);
                    continue;
                }

                ApplyScalarSetting(config, key, value, i + 1, log);
            }

            // Clamp values into sane ranges so a typo in the INI can never freeze sticks or triggers.
            config.LeftStickDeadzone = Math.Clamp(config.LeftStickDeadzone, 0.02f, 0.85f);
            config.RightStickDeadzone = Math.Clamp(config.RightStickDeadzone, 0.02f, 0.85f);
            config.CursorSpeedPixelsPerSec = Math.Clamp(config.CursorSpeedPixelsPerSec, 100f, 4000f);
            config.PrecisionCursorMultiplier = Math.Clamp(config.PrecisionCursorMultiplier, 0.05f, 1.0f);
            config.CursorResponseExponent = Math.Clamp(config.CursorResponseExponent, 1.0f, 3.0f);
            config.CameraPanSpeedMultiplier = Math.Clamp(config.CameraPanSpeedMultiplier, 0.1f, 5.0f);
            config.ScrollSpeed = Math.Clamp(config.ScrollSpeed, 1.0f, 60.0f);
            config.ZoomStepAmount = Math.Clamp(config.ZoomStepAmount, 0.1f, 5.0f);
            config.TriggerPressThreshold = Math.Clamp(config.TriggerPressThreshold, -0.95f, 0.95f);
            config.TriggerReleaseThreshold = Math.Clamp(config.TriggerReleaseThreshold, -0.99f, config.TriggerPressThreshold - 0.02f);
        }
        catch (Exception ex)
        {
            log?.Error($"Failed reading '{filePath}'; using default settings", ex);
            return new ControllerConfig();
        }

        return config;
    }

    private void PopulateDefaultBindings()
    {
        // Base layer (no modifier held)
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.A, "Pause");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.B, "Cancel+CloseWindow");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.X, "RotateStructure");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.Y, "BuildMenu");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.LeftBumper, "MoveLeft");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.RightBumper, "MoveRight");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.Back, "WorldMap");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.Start, "PauseMenu");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.LeftThumb, "ToggleVesselLock");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.RightThumb, "TogglePrecisionCursor");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.DpadLeft, "DecreaseGameSpeed");
        SetBindingFromSpec(ModifierLayer.Base, GlfwGamepadButton.DpadRight, "IncreaseGameSpeed");

        // ModUp layer (hold D-Pad Up — Orders)
        SetBindingFromSpec(ModifierLayer.ModUp, GlfwGamepadButton.A, "HarvestCursor");
        SetBindingFromSpec(ModifierLayer.ModUp, GlfwGamepadButton.B, "CancelOrdersCursor");
        SetBindingFromSpec(ModifierLayer.ModUp, GlfwGamepadButton.X, "SalvageCursor");
        SetBindingFromSpec(ModifierLayer.ModUp, GlfwGamepadButton.Y, "StowCursor");
        SetBindingFromSpec(ModifierLayer.ModUp, GlfwGamepadButton.LeftBumper, "DemolishCursor");
        SetBindingFromSpec(ModifierLayer.ModUp, GlfwGamepadButton.RightBumper, "AttackCursor");
        SetBindingFromSpec(ModifierLayer.ModUp, GlfwGamepadButton.LeftThumb, "FirefightCursor");
        SetBindingFromSpec(ModifierLayer.ModUp, GlfwGamepadButton.RightThumb, "BailOutCursor");

        // ModDown layer (hold D-Pad Down — Submarine Ballast & Utilities)
        SetBindingFromSpec(ModifierLayer.ModDown, GlfwGamepadButton.A, "AddBallast+MoveDown");
        SetBindingFromSpec(ModifierLayer.ModDown, GlfwGamepadButton.B, "WinchToggle");
        SetBindingFromSpec(ModifierLayer.ModDown, GlfwGamepadButton.X, "EqualizeBallast");
        SetBindingFromSpec(ModifierLayer.ModDown, GlfwGamepadButton.Y, "RemoveBallast+MoveUp");
        SetBindingFromSpec(ModifierLayer.ModDown, GlfwGamepadButton.LeftBumper, "CycleVessel");
        SetBindingFromSpec(ModifierLayer.ModDown, GlfwGamepadButton.RightBumper, "CycleCrew");
        SetBindingFromSpec(ModifierLayer.ModDown, GlfwGamepadButton.LeftThumb, "ReturnToStations");
        SetBindingFromSpec(ModifierLayer.ModDown, GlfwGamepadButton.RightThumb, "EqualizeBallast");
    }

    private void SetBindingFromSpec(ModifierLayer layer, GlfwGamepadButton button, string spec)
    {
        var list = new List<BoundActionEntry>();
        if (!string.IsNullOrWhiteSpace(spec) && !spec.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            string[] tokens = spec.Split(new[] { '+', ',' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                string name = tokens[i].Trim();
                if (name.Length == 0 || name.Equals("None", StringComparison.OrdinalIgnoreCase))
                    continue;

                SpecialControllerAction special = ParseSpecialAction(name);
                list.Add(new BoundActionEntry(name, special));
            }
        }

        _bindings[(layer, button)] = list;
    }

    private static SpecialControllerAction ParseSpecialAction(string name)
    {
        return name.ToLowerInvariant() switch
        {
            "togglevessellock" => SpecialControllerAction.ToggleVesselLock,
            "toggleprecisioncursor" => SpecialControllerAction.TogglePrecisionCursor,
            "zoomin" => SpecialControllerAction.ZoomIn,
            "zoomout" => SpecialControllerAction.ZoomOut,
            _ => SpecialControllerAction.None,
        };
    }

    private static bool TryParseBindingKey(string key, out ModifierLayer layer, out GlfwGamepadButton button)
    {
        layer = ModifierLayer.Base;
        button = GlfwGamepadButton.A;

        int sep = key.IndexOf('_');
        if (sep <= 0 || sep >= key.Length - 1)
            return false;

        string prefix = key.Substring(0, sep).Trim().ToLowerInvariant();
        string btnName = key.Substring(sep + 1).Trim().ToLowerInvariant();

        switch (prefix)
        {
            case "base": layer = ModifierLayer.Base; break;
            case "modup": layer = ModifierLayer.ModUp; break;
            case "moddown": layer = ModifierLayer.ModDown; break;
            default: return false;
        }

        switch (btnName)
        {
            case "a": case "cross": button = GlfwGamepadButton.A; return true;
            case "b": case "circle": button = GlfwGamepadButton.B; return true;
            case "x": case "square": button = GlfwGamepadButton.X; return true;
            case "y": case "triangle": button = GlfwGamepadButton.Y; return true;
            case "lb": case "leftbumper": case "l1": button = GlfwGamepadButton.LeftBumper; return true;
            case "rb": case "rightbumper": case "r1": button = GlfwGamepadButton.RightBumper; return true;
            case "back": case "view": case "select": button = GlfwGamepadButton.Back; return true;
            case "start": case "menu": case "options": button = GlfwGamepadButton.Start; return true;
            case "leftthumb": case "l3": case "ls": button = GlfwGamepadButton.LeftThumb; return true;
            case "rightthumb": case "r3": case "rs": button = GlfwGamepadButton.RightThumb; return true;
            case "dpadleft": button = GlfwGamepadButton.DpadLeft; return true;
            case "dpadright": button = GlfwGamepadButton.DpadRight; return true;
            default: return false;
        }
    }

    private static void ApplyScalarSetting(ControllerConfig config, string key, string value, int lineNumber, ModLogger? log)
    {
        switch (key.ToLowerInvariant())
        {
            case "enabled":
                if (TryParseBool(value, out bool enabled)) config.Enabled = enabled;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "showconnectiontoasts":
                if (TryParseBool(value, out bool toasts)) config.ShowConnectionToasts = toasts;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "showmodifierhud":
                if (TryParseBool(value, out bool hud)) config.ShowModifierHud = hud;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "invertcameray":
                if (TryParseBool(value, out bool invCam)) config.InvertCameraY = invCam;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "invertcursory":
                if (TryParseBool(value, out bool invCur)) config.InvertCursorY = invCur;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "leftstickdeadzone":
                if (TryParseFloat(value, out float ldz)) config.LeftStickDeadzone = ldz;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "rightstickdeadzone":
                if (TryParseFloat(value, out float rdz)) config.RightStickDeadzone = rdz;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "cursorspeedpixelspersec":
                if (TryParseFloat(value, out float csp)) config.CursorSpeedPixelsPerSec = csp;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "precisioncursormultiplier":
                if (TryParseFloat(value, out float pcm)) config.PrecisionCursorMultiplier = pcm;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "cursorresponseexponent":
                if (TryParseFloat(value, out float cre)) config.CursorResponseExponent = cre;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "camerapanspeedmultiplier":
                if (TryParseFloat(value, out float cpm)) config.CameraPanSpeedMultiplier = cpm;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "scrollspeed":
                if (TryParseFloat(value, out float ss)) config.ScrollSpeed = ss;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "zoomstepamount":
                if (TryParseFloat(value, out float zs)) config.ZoomStepAmount = zs;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "triggerpressthreshold":
                if (TryParseFloat(value, out float tpt)) config.TriggerPressThreshold = tpt;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            case "triggerreleasethreshold":
                if (TryParseFloat(value, out float trt)) config.TriggerReleaseThreshold = trt;
                else WarnInvalid(lineNumber, key, value, log);
                break;
            default:
                log?.Warning($"Config line {lineNumber} unknown key ignored: '{key}'");
                break;
        }
    }

    private static string FormatSingleActionLabel(string rawName)
    {
        return rawName.ToLowerInvariant() switch
        {
            "harvestcursor" => "Harvest",
            "salvagecursor" => "Salvage",
            "stowcursor" => "Stow",
            "cancelorderscursor" => "Cancel Orders",
            "demolishcursor" => "Demolish",
            "attackcursor" => "Attack",
            "firefightcursor" => "Firefight",
            "bailoutcursor" => "Bail Out",
            "addballast" => "Add Ballast",
            "removeballast" => "Remove Ballast",
            "equalizeballast" => "Equalize",
            "emptyballast" => "Empty Ballast",
            "fillballast" => "Fill Ballast",
            "winchtoggle" => "Winch",
            "cyclevessel" => "Center Sub",
            "cyclecrew" => "Next Crew",
            "returntostations" => "Stations",
            "repairall" => "Repair All",
            "trystowallitems" => "Stow All",
            "zoomin" => "Zoom In",
            "zoomout" => "Zoom Out",
            "togglevessellock" => "Vessel Lock",
            "toggleprecisioncursor" => "Precision",
            _ => rawName,
        };
    }

    private static void WarnInvalid(int lineNumber, string key, string value, ModLogger? log)
    {
        log?.Warning($"Config line {lineNumber} invalid value for '{key}': '{value}' (keeping default).");
    }

    private static bool TryParseBool(string text, out bool result)
    {
        switch (text.ToLowerInvariant())
        {
            case "true": case "1": case "yes": case "on":
                result = true;
                return true;
            case "false": case "0": case "no": case "off":
                result = false;
                return true;
            default:
                result = false;
                return false;
        }
    }

    private static bool TryParseFloat(string text, out float result)
    {
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    private static void WriteDefaultFile(string filePath)
    {
        string? parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        const string defaultContent =
            "# Torpedia With Controller Configuration\n" +
            "# Changes take effect on restart, or immediately via the 'controller_reload' command in the \\ console.\n" +
            "\n" +
            "[General]\n" +
            "Enabled = true\n" +
            "ShowConnectionToasts = true\n" +
            "ShowModifierHud = true\n" +
            "\n" +
            "[Sticks]\n" +
            "LeftStickDeadzone = 0.18\n" +
            "RightStickDeadzone = 0.16\n" +
            "CursorSpeedPixelsPerSec = 900.0\n" +
            "PrecisionCursorMultiplier = 0.40\n" +
            "CursorResponseExponent = 1.60\n" +
            "CameraPanSpeedMultiplier = 1.00\n" +
            "ScrollSpeed = 12.0\n" +
            "ZoomStepAmount = 1.0\n" +
            "InvertCameraY = false\n" +
            "InvertCursorY = false\n" +
            "\n" +
            "[Triggers]\n" +
            "# GLFW trigger axes range from -1.0 (fully released) to +1.0 (fully pressed).\n" +
            "TriggerPressThreshold = -0.30\n" +
            "TriggerReleaseThreshold = -0.50\n" +
            "\n" +
            "[Bindings]\n" +
            "# Bind any button on Base, ModUp (hold D-Pad Up), or ModDown (hold D-Pad Down) layers.\n" +
            "# Combine multiple actions with '+' (e.g. RemoveBallast+MoveUp), or set to 'None' to disable.\n" +
            "# Special mod actions: ToggleVesselLock, TogglePrecisionCursor, ZoomIn, ZoomOut.\n" +
            "# Standard Torpedia actions match Torpedia.InputSystem.Controls field names (e.g. Pause, MoveRight,\n" +
            "# MoveLeft, MoveUp, MoveDown, AddBallast, RemoveBallast, EqualizeBallast, EmptyBallast, FillBallast,\n" +
            "# HarvestCursor, SalvageCursor, StowCursor, DemolishCursor, AttackCursor, FirefightCursor,\n" +
            "# BailOutCursor, CancelOrdersCursor, BuildMenu, WorldMap, RotateStructure, Cancel, CloseWindow, etc.).\n" +
            "\n" +
            "# Base Layer (no modifier held)\n" +
            "Base_A = Pause\n" +
            "Base_B = Cancel+CloseWindow\n" +
            "Base_X = RotateStructure\n" +
            "Base_Y = BuildMenu\n" +
            "Base_LB = MoveLeft\n" +
            "Base_RB = MoveRight\n" +
            "Base_Back = WorldMap\n" +
            "Base_Start = PauseMenu\n" +
            "Base_LeftThumb = ToggleVesselLock\n" +
            "Base_RightThumb = TogglePrecisionCursor\n" +
            "Base_DpadLeft = DecreaseGameSpeed\n" +
            "Base_DpadRight = IncreaseGameSpeed\n" +
            "\n" +
            "# ModUp Layer (hold D-Pad Up — Orders)\n" +
            "# Optional extra actions you can bind anywhere: RepairAll, TryStowAllItems\n" +
            "ModUp_A = HarvestCursor\n" +
            "ModUp_B = CancelOrdersCursor\n" +
            "ModUp_X = SalvageCursor\n" +
            "ModUp_Y = StowCursor\n" +
            "ModUp_LB = DemolishCursor\n" +
            "ModUp_RB = AttackCursor\n" +
            "ModUp_LeftThumb = FirefightCursor\n" +
            "ModUp_RightThumb = BailOutCursor\n" +
            "\n" +
            "# ModDown Layer (hold D-Pad Down — Submarine Ballast & Utilities)\n" +
            "ModDown_A = AddBallast+MoveDown\n" +
            "ModDown_B = WinchToggle\n" +
            "ModDown_X = EqualizeBallast\n" +
            "ModDown_Y = RemoveBallast+MoveUp\n" +
            "ModDown_LB = CycleVessel\n" +
            "ModDown_RB = CycleCrew\n" +
            "ModDown_LeftThumb = ReturnToStations\n" +
            "ModDown_RightThumb = EqualizeBallast\n";

        File.WriteAllText(filePath, defaultContent);
    }
}
