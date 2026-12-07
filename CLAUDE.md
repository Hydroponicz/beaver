# CLAUDE.md — Project rules for Beaver (working title)

Read this file and everything in `docs/` before doing any work. These are decisions
agreed with the producer. Do not silently change them — propose changes, explain why,
and update the docs once agreed.

## Roles
- **Producer (the user):** owns the vision and final decisions, playtests (keyboard+mouse first, then PS5 controller), provides Meshy assets.
- **Claude:** everything else — design, code, tech art, Blender cleanup, docs.
- Claude must **push back honestly** on weak design decisions and explain trade-offs. Fun and performance come first.

## Git workflow
- All development happens on **`preview`**.
- **`main`** = stable, producer-approved builds only.
- When a feature is ready: tell the producer → they playtest `preview` → **ask before merging** → merge `preview` into `main` → switch back to `preview`.
- Never commit straight to `main`.

## Tech
- Engine: **Godot 4.7.2, C# (.NET)**. 3D.
- Claude can run Godot headless/software-rendered for smoke tests and screenshots (see below), but cannot feel the game, use real input devices or measure real GPU performance. The producer playtests and reports how things feel. Make every gameplay value tunable live from the debug console.

## Engineering rules (non-negotiable)
1. **Simulation and presentation stay separate.** Game state and rules live in plain C# (`src/Sim/`) with no node references. Godot nodes only render state and send input/commands. This enables co-op, tests and performance.
2. **Co-op aware from day one.** Every state change goes through a command/event, so it can later be sent over the network. Single-player = host with one local player. No hard player cap in code (design and test for 4, aim for 8).
3. **No node per tree.** Trees are data in arrays, drawn with MultiMesh. Only trees being interacted with become full nodes with physics.
4. **Every feature registers debug console commands** (spawn, give, set, toggle, inspect). Every tunable value is exposed as a console variable.
5. **Controller-first UI.** Every screen must work with a gamepad (focus navigation, device-specific button prompts) from the moment it is created. Input only goes through the Input Map, never hardcoded keys.
6. **Data-driven content.** Tools, upgrades, machines, recipes and prices live in data (Godot Resources/JSON), not hardcoded.
7. **Profile early.** Each major system reports its per-frame cost to the debug overlay.
8. Code style: standard C# conventions (PascalCase types/methods, _camelCase private fields), nullable enabled, small focused classes.

## Project structure
```
project.godot, Beaver.csproj     Godot 4.7.2 C# project (Godot.NET.Sdk 4.7.2, net8.0)
scenes/Main.tscn                 Entry scene (GameWorld)
debug/                           autoexec.cfg + quick_commands.cfg (dev console scripts, shipped)
src/Core/        PURE C#         Log, EventBus, Profiler, NumberFormat
src/Sim/         PURE C#         GameState, Simulation (fixed tick), commands, events, Economy, Upgrades (UpgradeDb + buy command; tools and requirements), Progression (stats, challenges, XP/levels; runs on every emitted event), Orders (Foreman's Office order board; sold logs fill taken orders), Skills (skill tree: points from levels, effects on named stats), DayClock (in-game days), Workers + WorkerSystem (hired woodcutters: wages, fell/limb/haul AI), Vehicles (owned vehicles, garage bays, drivers, winch hooks), Players (saved pose)
src/Save/        PURE C#         SaveSystem (JSON, atomic writes, .bak, migrations)
src/DevConsole/  PURE C#         Console engine: [ConCommand], CVar<T>, parser, autocomplete
src/Bootstrap/   Godot           Game autoload (owns everything, Quit saves), KeyBinds, AutoSave (continue at launch, autosave, "Saved" toast)
src/Input/       Godot           Actions, InputSetup (default bindings), InputDevices, InputPrompts, Rumble
src/Debug/       Godot           Console UI, perf overlay, engine/game console commands
src/Player/      Godot           PlayerController (placeholder capsule), CameraRig (3rd/1st person), CameraOcclusion (pulls the camera in for trunks/branches/foliage), Knockdown (moving logs knock you over)
src/World/       Godot           GameWorld (builds the scene from the generated map), TerrainView (chunked LOD terrain + collision), SellArea (log yard), ToolShed (opens the shop), ForemansOffice (opens the order board), Bunkhouse (woodcutters live here; opens the crew screen), Garage (vehicle bays + sales office; opens the garage shop)
src/Trees/       Godot           TrunkMeshBuilder, BranchMeshBuilder, TreeView (standing; bends), TreePiece (log), TreeManager, FellingGuide, BrushPusher (vehicles/players/logs bend and push over young trees and shrubs),
                                 ForestView (MultiMesh forest streaming + full-tree proxies), TreePrototypes (shared variant meshes)
src/Tools/       Godot           IChopTool, AxeTool (swing state machine), ChainsawTool (continuous cuts + auto-limbing), ChopTargeting (raycast + aim assist), LogDragger (drag logs by the end)
src/Workers/     Godot           WorkerManager (crew views, notices, worker.* commands), WorkerView (placeholder woodcutter)
src/Vehicles/    Godot           Skidder (raycast-vehicle physics, placeholder model, winch cables), VehicleManager (views, get in/out, chokers on foot, poses, vehicle.*/winch.* commands)
src/Fx/          Godot           FxManager (pooled particles/audio), SynthSounds (placeholder audio)
src/UI/          Godot           Hud (reticle, prompts, flashes), Hints (first-time hints), LogInfoCard (size/weight/value card + bucking preview), Compass (log yard marker), ShopMenu (upgrade shop: tool shed and garage counters), PauseMenu (resume/settings/save/new world/quit), UiStyle (shared menu look), Toasts (slide-in notices), UpgradeAlerts ("you can afford" notices), ChallengeTracker (level/XP + active challenges + taken orders), OrderBoard (Foreman's Office orders), CrewBoard + CrewPanel (bunkhouse: hire / haul / let go), SkillTree (K / D-pad up / pause menu)
src/Sim/Trees/   PURE C#         TrunkGrid, Branches, TreeData, species db, ChopRules cvars, LogPricing, LogInfo (mass/value/weight class/split), tree commands/events
src/Sim/World/   PURE C#         Noise, WorldParams, WorldMap (heightfield from seed), ForestGen (deterministic trees; young trees and shrubs at forest edges), TreeClaims
data/            JSON            trees.json (species + branches; role canopy/young/bush), hints.json, world.json (map generation), upgrades.json (shop tracks + prices, which shop sells them), challenges.json (challenge ladders, rewards, XP curve), orders.json (order templates), skills.json (skill tree), workers.json (crew cap, wages, woodcutter speeds), vehicles.json (vehicles + winch, garage position and bays). Needs an export include filter before shipping.
tests/Beaver.Tests               xUnit tests for the PURE folders (has .gdignore)
docs/                            Design docs
```
**PURE folders must never reference Godot** (`using Godot` is forbidden there). That keeps them unit-testable and lets the simulation run on a co-op host.

## Building & verifying (for Claude)
- Unit tests: `dotnet test tests/Beaver.Tests`
- Compile check: `dotnet build Beaver.csproj` (no Godot needed)
- Real engine smoke test (Godot 4.7.2 mono binary downloaded from GitHub releases into the scratchpad):
  `godot --headless --quit-after 300 -- '--exec=<commands>'` — console output goes to stdout when headless.
- Screenshots: `xvfb-run -a -s "-screen 0 1600x900x24" godot --rendering-driver opengl3 -- '--exec=delay 3 "screenshot name; quit"'` → `~/.local/share/godot/app_userdata/Beaver/screenshots/`
- Runs with `--exec` never load or write the player's world save (`user://saves/world.json`); add `--real-save` to test continue/autosave.
- Always run tests + build before pushing. Smoke-test in the engine when touching Godot-layer code.

## Docs
- `docs/DESIGN.md` — pillars, core loop, progression, decisions log, open questions.
- `docs/ART_GUIDE.md` — Meshy style prompt, palette, asset specs, Blender pipeline.
- `docs/CHOPPING.md` — technical design of the tree chopping/notching system.
- `docs/DEBUG_CONSOLE.md` — how to use the console and how to add commands/cvars to new features.
