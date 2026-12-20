using System;
using System.IO;
using Brutal.GlfwApi;
using Torpedia.ModLoader;

namespace TorpediaWithController;

/// <summary>
/// Main entrypoint for "Torpedia With Controller".
///
/// Inheriting from <see cref="TorpediaMod"/> lets Torpedo Loader automatically:
///   1. Discover this class in Assemblies\TorpediaWithController.dll.
///   2. Apply all [HarmonyPatch] classes in this assembly (see InputPatches.cs).
///   3. Call <see cref="OnLoad"/> during boot and <see cref="OnGameLoaded"/> when GameBoot finishes.
/// </summary>
public sealed class TorpediaWithControllerMod : TorpediaMod
{
    internal static ModLogger? SharedLog { get; private set; }

    /// <summary>Active configuration loaded from <c>TorpediaWithController.ini</c> inside the mod folder.</summary>
    public static ControllerConfig Config { get; private set; } = new();

    private static string _configPath = string.Empty;
    private static string _gamepadDbPath = string.Empty;

    protected override void OnLoad()
    {
        SharedLog = Log;
        _configPath = Mod.GetPath(ControllerConfig.FileName);
        _gamepadDbPath = Mod.GetPath("gamecontrollerdb.txt");

        ReloadConfig();
        TryLoadOptionalGamepadDatabase();

        Context.RegisterConsoleCommand(
            commandName: "controller_status",
            description: "Print detected gamepad, active layer, and cursor status",
            callback: PrintStatus);

        Context.RegisterConsoleCommand(
            commandName: "controller_reload",
            description: "Reload TorpediaWithController.ini without restarting the game",
            callback: ReloadConfig);
    }

    public override void OnGameLoaded()
    {
        // Re-resolve Controls.* bindings after GameBoot guarantees Controls.Initialise() has completed.
        Config.ResolveControlsBindings(SharedLog);
        Log.Info($"{Mod.Name} v{Mod.Version} ready.");
    }

    private static void ReloadConfig()
    {
        if (string.IsNullOrEmpty(_configPath))
            return;

        Config = ControllerConfig.LoadOrCreate(_configPath, SharedLog);
        Config.ResolveControlsBindings(SharedLog);

        SharedLog?.Info(
            $"Config loaded ({ControllerConfig.FileName}): Enabled={Config.Enabled}, " +
            $"CursorSpeed={Config.CursorSpeedPixelsPerSec:F0}px/s, ModifierHud={Config.ShowModifierHud}");
    }

    private static void TryLoadOptionalGamepadDatabase()
    {
        if (string.IsNullOrEmpty(_gamepadDbPath) || !File.Exists(_gamepadDbPath))
            return;

        try
        {
            string mappings = File.ReadAllText(_gamepadDbPath);
            if (!string.IsNullOrWhiteSpace(mappings))
            {
                bool ok = Glfw.UpdateGamepadMappings(mappings);
                if (ok)
                    SharedLog?.Info($"Loaded optional gamepad mappings from '{_gamepadDbPath}'.");
                else
                    SharedLog?.Warning($"Glfw.UpdateGamepadMappings returned false for '{_gamepadDbPath}'.");
            }
        }
        catch (Exception ex)
        {
            SharedLog?.Warning($"Failed reading optional '{_gamepadDbPath}': {ex.Message}");
        }
    }

    private static void PrintStatus()
    {
        SharedLog?.Info(ControllerInputDriver.GetStatusSummary());
    }
}
