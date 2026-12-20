# Torpedia With Controller

Adds gamepad/controller support to **Torpedia** (requires **Torpedo Loader** `v1` or newer).

- **Smooth dual-stick control:** Pan the camera with the **Left Stick** and move the cursor with the **Right Stick**.
- **Natural clicks & dragging:** Pull **RT** for left-click (hold to drag area orders or sliders) and **LT** for right-click.
- **Submarine throttle & ballast:** Hold **RB** / **LB** for forward/reverse (double-tap for cruise control!), and use **D-Pad Down** chords to rise, sink, or equalize ballast.
- **Modifier hint bar:** Hold **D-Pad Up** (Orders) or **D-Pad Down** (Submarine & Utilities) to see a live on-screen legend of every chord binding.
- **Easy Orders compatible:** Double-pressing an order chord (like **D-Pad Up + A** for Harvest) or double-pulling **RT** on a toolbar button works seamlessly with **Easy Orders**.
- **100% Save-Safe:** Safe to add or remove mid-campaign at any time.

---

## Quick Install

1. Install **Torpedo Loader** (`v1` or newer).
2. Download `TorpediaWithController-v1.zip` from **Releases** and extract the `torpedia_with_controller` folder into:
   ```text
   Documents\My Games\Torpedia\Mods\torpedia_with_controller
   ```
3. Launch Torpedia with Torpedo Loader, open **Mods** on the main menu, enable **Torpedia With Controller**, and click **Restart**.

---

## Default Controls (Xbox Layout)

| Input | Base | Hold **D-Pad Up** (Orders) | Hold **D-Pad Down** (Submarine & Utilities) |
| :--- | :--- | :--- | :--- |
| **Left Stick** | Pan Camera | Pan Camera | Pan Camera |
| **Right Stick** | Move Cursor | Precision Cursor | Scroll UI / Zoom Camera |
| **RT / LT** | Left Click / Right Click | Left Click / Right Click | Left Click / Right Click |
| **RB / LB** | Vessel Forward / Reverse | Attack / Demolish | Cycle Crew / Center Sub |
| **A** | Pause / Resume | **Harvest** *(2x = Easy Orders)* | **Sink** (Add Ballast + Dive) |
| **B** | Cancel / Close Window | **Cancel Orders** | **Winch Toggle** |
| **X** | Rotate Structure | **Salvage** *(2x = Easy Orders)* | **Equalize Ballast** (Hover) |
| **Y** | Build Menu | **Stow** *(2x = Easy Orders)* | **Rise** (Remove Ballast + Ascend) |
| **D-Pad Left / Right** | Slower / Faster Speed | — | — |
| **L3 / R3** | Vessel Camera Lock / Precision Toggle | Firefight / Bail Out | Return to Stations / Equalize Ballast |
| **Start / Back** | Pause Menu / World Map | — | — |

### Non-Xbox & Third-Party Controllers
Standard Xbox, PlayStation (DualShock 4 / DualSense), Nintendo Switch Pro, and many common third-party controllers work out of the box via GLFW's built-in mapping list. If your specific controller isn't recognized automatically, download SDL's community [`gamecontrollerdb.txt`](https://github.com/mdqinc/SDL_GameControllerDB) and drop it directly inside your `torpedia_with_controller` mod folder — the mod loads it automatically on startup.

---

## Settings (`TorpediaWithController.ini`)

A default [`TorpediaWithController.ini`](TorpediaWithController.ini) is created automatically in your `torpedia_with_controller` folder on first launch (and preserved across updates). You can adjust deadzones, cursor/camera speed, trigger sensitivity, toggle the modifier hint bar, or rebind any button on any layer — including combining multiple actions with `+` (such as `RemoveBallast+MoveUp`) or separating them.

Changes apply on restart, or immediately by running `controller_reload` in the `\` console.

---

## Troubleshooting

- Open the in-game `\` console and run `controller_status` to check the detected gamepad, active modifier layer, and cursor state.
- Run `modinfo torpedia_with_controller` to confirm the mod loaded cleanly (`status=LOADED`, `harmonyPatches=5`).
- Check `<GameDir>\ModLoader\ModLoader.log` for any config warnings or errors.

---

## Developer Info

### Architecture Notes
- **Cross-platform GLFW gamepad polling:** Uses `Brutal.GlfwApi.Glfw.GetGamepadState` directly (no XInput or Windows-only P/Invoke).
- **Zero low-level polling patches:** `Torpedia.dll` never calls `GlfwWindow.GetMouseButton`, and only calls `GetKey` for ImGui modifier flags. All gameplay input routes through `InputController` and `Controls.*`.
- **Direct `Controls.Binding` injection:** Sets `IsDown`, `WasPressedThisFrame`, and `WasReleasedThisFrame` on `Torpedia.InputSystem.Controls.*` bindings right after `Controls.Update`, keeping controller actions independent of keyboard rebinds while preserving native cruise latching (`_throttleLatch`), UI guards, and `Easy-Orders` double-press detection.
- **Native cursor warping:** Moves the real cursor via `GlfwWindow.CursorPos` (only when `window.IsFocused` is true), so ImGui hover states, tooltips, and Torpedia's custom order cursors work natively.

### Building from Source
Requires **Torpedo Loader**'s `sdk/` folder (`Torpedia.ModSdk.props` / `Torpedia.ModSdk.targets`) and the extracted reference assemblies in `Torpedo-Loader/extracted/`.

- Side-by-side with `Torpedo-Loader` (`..\Torpedo-Loader\sdk\` exists):
  ```powershell
  dotnet build -c Release
  ```
- Standalone checkout:
  ```powershell
  dotnet build -c Release -p:TorpediaSdkDir="C:\path\to\Torpedo-Loader\sdk"
  ```
- Build and copy straight into your live `Mods\` folder:
  ```powershell
  dotnet build -c Release -p:DeployMod=true
  ```

Compiled output is staged in `dist/torpedia_with_controller/`. Run `.\package_release.ps1` to package `dist/TorpediaWithController-v1.zip` for GitHub Releases.

### Project Layout
```text
Torpedia-With-Controller/
├── mod.toml                       # Torpedia mod manifest (id = "torpedia_with_controller")
├── TorpediaWithController.csproj  # MSBuild project (imports Torpedia.ModSdk)
├── TorpediaWithController.ini     # Default configuration template
├── src/
│   ├── TorpediaWithControllerMod.cs  # TorpediaMod entrypoint, gamecontrollerdb.txt loader & console commands
│   ├── ControllerConfig.cs           # INI parser, defaults & multi-action binding table
│   ├── GamepadStateTracker.cs        # GLFW polling, deadzones, response curves, trigger hysteresis & layers
│   ├── ControllerInputDriver.cs      # Cursor warping, clicks, scroll/zoom & direct Controls.Binding injection
│   ├── ModifierHudOverlay.cs         # Dynamic non-interactive ImGui modifier chord legend
│   └── InputPatches.cs               # 5 minimal Harmony hooks (InputController, CameraController, TopBarUi)
├── package_release.ps1            # Local release build & zip packager
├── LICENSE                        # PolyForm Noncommercial License 1.0.0
└── README.md
```

---

## License

Licensed under the [PolyForm Noncommercial License 1.0.0](LICENSE).
