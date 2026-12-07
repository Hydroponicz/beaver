# Debug Console

Available in debug builds (running from the editor) and in exported builds launched with `--console`.

## Opening
| Device | Open/close | Use |
|---|---|---|
| Keyboard | `` ` `` (backtick) or **F1** | Type commands. **Tab** autocompletes, **Up/Down** = history, **Ctrl+L** clears, **Esc** closes |
| Gamepad | Hold **Back/Create/View** + press **Start/Options/Menu** | **D-pad** picks a quick command or recent command, **A/Cross** runs it, **B/Circle** closes |

**F3** toggles the performance overlay. Watch **game code** (our own measured cost per frame). The engine
"process" number includes time Godot spends waiting (frame caps, vsync), so it jumps around and is not a problem by itself.

> **Running from the editor:** Godot 4.4+ embeds the game in the editor, and editor shortcuts win.
> **F1** (help) and **F5–F8** (run/pause/stop) won't reach the game. Bind other keys (e.g. `K`, `Kp1`)
> or turn off game embedding in the editor's Game tab.

## Basics
- `help` lists every command. `help <name>` shows usage.
- `cvars [filter]` lists variables (tunable values). `find <text>` searches everything.
- Type a variable name to see it; `name value` sets it, e.g. `cam.fov 90`.
- `toggle <bool var>`, `reset <var>` / `reset all`.
- Numbers accept suffixes: `give money 1.5M`, `give wood 2k`, `1e9`.
- Chain commands with `;`: `give money 1M; wallet`.
- `alias rich "give money 1M; give wood 10k"`, then type `rich`.
- `bind K "give money 1M"` runs commands from a key. `binds` lists them, `unbind K` removes one.
- `delay 2 "screenshot"` runs commands after a delay (real seconds).

## Files
| File | Purpose |
|---|---|
| `user://settings.cfg` | Auto-saved player settings (variables marked Archive) and binds |
| `res://debug/autoexec.cfg` | Shared dev setup, in git. Runs at startup |
| `user://autoexec.cfg` | Your personal startup script, not in git |
| `res://debug/quick_commands.cfg` | Gamepad quick-command list (`Label \| command`) |
| `user://quick_commands.cfg` | Your extra quick commands |

`user://` on Windows is `%APPDATA%\Godot\app_userdata\Beaver\`.

## Launch options
Add after `--` in the editor's run arguments or on the command line:
- `--console`: enable the console in exported builds
- `--exec="give money 1M; noclip"`: run commands right after startup

## Current commands (M0–M3)
| Area | Commands |
|---|---|
| Console | `help`, `cvars`, `find`, `echo`, `clear`, `set`, `reset`, `toggle`, `alias`, `unalias`, `exec`, `bind`, `unbind`, `binds`, `delay`, `con.open`, `con.close`, `quick.reload` |
| Economy | `give`, `setres`, `wallet`, `newgame [seed] [size]` (new map; seed 0 = random) |
| World | `world.info` (seed, size, heights), `world.stats` (slope histogram, tree counts), `world.tp x z` (teleport onto the ground); vars `terrain.*` (near, lod_distance, budget, wireframe), `forest.*` (near, view, proxy = full-tree radius, proxy_budget, proxy_ms, budget, far_shadows); `terrain.info`, `forest.info` (incl. slowest build times since last call), `forest.count`. Generation settings live in `data/world.json` |
| Saves | `save [slot]`, `load [slot]`, `saves`, `save.delete`. Your world: `save.now`, `save.status`, `world.new` (same as the pause menu: backs up to `world-previous`, resets hints); vars `save.auto`, `save.auto_interval`, `save.slot` (default `world`), `save.continue` (load it at launch). Test runs started with `--exec` never load or write the world save; add `--real-save` to test that path |
| Challenges / XP | `challenge.list` (x done, > active), `challenge.complete [id]` (with rewards), `challenge.stats`, `xp.give <n>`; var `ui.challenges`. Data: `data/challenges.json` |
| Notices | `ui.toast <title> [body]`, `ui.toast_list` (ages, real time), `ui.upgrade_alerts_reset`; vars `ui.toasts`, `ui.toast_time` (challenge/level notices, 5.5 s), `ui.toast_max`, `ui.upgrade_alerts`, `ui.upgrade_alert_time` (30 s). Balance change next to the money: `ui.money_delta_now`; vars `ui.money_delta`, `ui.money_delta_time` (4 s) |
| Pause menu | `pause.open`, `pause.close`, `pause.page main\|settings\|newworld`. Settings rows are bound to cvars (`cam.mouse_sens`, `cam.stick_sens`, `cam.fov`, `cam.shake`, `cam.invert_y`, `cam.first_person`, `hints.enabled`, `save.auto`) |
| Simulation | `sim.info`, `sim.pause`, `sim.step`, var `sim.tickrate` |
| Player | `noclip`, `tp x y z`, `pos`, `respawn`, `view`; vars `player.*` (incl. `player.push_force`, `player.push_max_speed` for shoving logs, `player.max_slope`, `player.floor_snap`) |
| Knockdown | `player.knockdown_test [speed]`, `player.knockdown_status` (touching logs, state, count), `player.knock_throw [speed] [distance] [roll\|under]` (rolls the nearest log at you, or slides it out from under you); vars `player.knockdown`, `player.knock_speed`, `player.knock_ref_mass` (heavier logs hit harder), `player.knock_max_weight`, `player.knock_rope_safe` (the log on your rope can't knock you down), `player.knock_rope_grace` (…nor right after letting go), `player.knock_min_mass`, `player.knock_felling`, `player.footing_speed`, `player.down_time`, `player.knockback`, `player.knock_lift`, `player.knock_spin`, `player.knock_grace`; log rolling: `log.roll_damp`, `log.damp_ref_mass` |
| Camera | vars `cam.*` (sensitivity, invert, FOV, distance, shoulder, first person...) |
| Input | `input.simkey`, `input.hold <action> <s>`, `input.device`, `input.joys`, `input.prompts`, `input.bindings`, `rumble`; vars `input.deadzone`, `input.rumble` |
| Engine | `timescale`, `fps_max`, `vsync`, `window`, `scene.reload`, `perf`, `gc`, `log.level`, `screenshot`, `settings.save`, `version`, `quit` (saves your world first) |
| Trees | `tree.spawn [species] [distance] [size 0..1]`, `tree.spawn_at <species> <x> <z> [size]`, `tree.brush` (young trees / shrubs drawn as full trees nearby, how many were pushed over), `tree.bushes` (grazed shrubs: damage, recovering or not), `tree.forest`, `tree.clear`, `tree.reset`, `tree.list`, `tree.info <id>`, `tree.fell <id>`, `tree.limb [count] [id]`, `tree.logs` (butt/top positions, mass, branches, logs rescued from under the ground), `tree.buried` (branches inside the ground right now); vars `tree.*` (bury_snap, bury_depth, bury_interval, ground_rescue, sway, hinge_break, fall_push, impact_speed, spacing, branch_hitbox, snap_down). Undergrowth: `tree.push` (on/off), `tree.push_break`, `tree.bush_break` (bend in degrees that snaps a young tree / flattens a shrub), `tree.push_height` (lowest contact height of a vehicle), `tree.push_resist`, `tree.push_player` (most a player bends a sapling), `tree.push_log_speed` (a log this fast snaps saplings), `tree.push_per_frame`, `tree.bush_damage`, `tree.bush_recover_delay`, `tree.bush_recover`, `tree.bush_droop` (grazed shrubs wear down, droop and heal), `tree.bump_deg`, `tree.bump_max_deg`, `tree.bump_leaves_speed`, `tree.bump_shake` (vehicle into a canopy tree: sway, leaves, driver shake), `tree.log_wobble` (log into a standing tree, deg per m/s); `fx.max_bushes`, `fx.bush_life`, `fx.bush_pop`, `fx.bush_carry` (run-over shrub ragdoll) |
| Felling guide | `guide.status`, `guide.reset`; vars `guide.felling` (0 off / 1 until learned / 2 always), `guide.learned`, `guide.learn_target`, `guide.focus_distance` |
| Hints | `hints.list`, `hints.show <id>`, `hints.reset`; vars `hints.enabled`, `hints.read_speed` |
| Chopping rules | vars `chop.*` (saw_kerf, saw_widen, backcut_angle, bite, notch_height, notch_widen, clean_bonus, clean_angle, backcut_bonus, backcut_fell_depth, fell_threshold, buck_threshold, face_depth, min_log_bands) |
| Tools | `tool.equip axe\|chainsaw`, `tool.switch` (same as the switch tool button: Q / wheel / Triangle-Y) |
| Chainsaw | `saw.status` (mode, target, next branch, cut speed), `saw.hold [1\|0]` (hold the trigger without input, for tests), `saw.aim [1\|0]` (hold Aim too: saws logs that still have branches); vars `saw.*` (rate = cut depth m/s, interval, settle, reach, limb_radius, limb_interval, protect_unlimbed, move_cut, move_limb, shake, rumble, volume, sound, assist_mouse, assist_pad); `chop.saw_kerf`, `chop.saw_widen`. Test: `give money 1300; upgrade.buy chainsaw; tree.face; saw.hold 1` |
| Axe | `axe.swing`, `axe.debug`; vars `axe.*` (windup, strike, recover, hitstop, hitstop_global, reach, power (0.5 base), hold_to_swing (off: one press = one swing), buffer, move_mult, assist_mouse, assist_pad, shake, fov_kick, rumble) |
| FX / audio | `fx.test`, `fx.crown_test [distance] [radius] [strength]` (crown-hits-the-ground burst); `fx.trace_leaves 1` (log every leaf burst: cause and distance); vars `fx.world_snap_leaves` (m: branches that snap off by themselves puff leaves only this close), `fx.crew_leaves` (m: crew limbing leaves only this close), `fx.crown_burst`, `fx.crown_speed`, `fx.chips`, `fx.chip_speed`, `fx.max_chunks`, `fx.chunk_life`, `fx.max_branches`, `fx.branch_life`, `fx.branch_pop`, `audio.volume` (0–1), `audio.mute`, `audio.chop_pitch_var`; aliases `mute` (toggle), `quiet` (20%), `loud` (80%). Tip: `bind m mute` |
| Camera extras | `lookat x y z`; vars `cam.shake`, `cam.shake_angle`, `cam.shake_decay` |
| Camera vs trees | `cam.info` (wanted arm length, room the trees leave, actual distance); vars `cam.collide_trees` (pull in for trunks/branches/foliage), `cam.collide_foliage` (share of foliage size treated as solid, 0 = trunks and wood only), `cam.collide_radius` (clearance), `cam.collide_step` (check spacing), `cam.collide_return` (ease-out speed) |
| Dragging logs | `drag.status` (mass, position, contacts), `drag.release`, `drag.grab [near\|butt\|top]` (walks you to the nearest free log and ties a rope; while already dragging it ties another rope without moving you); `drag.status` lists every rope; vars `cam.drag_*` (frame = pull the camera back so roped logs stay in view, frame_length = how much of each log is kept in view, max, tilt, raise, speed, margin; `drag.status` shows the pull-back); vars `drag.*` (release_hold = hold Interact this long to let go of all, shared_pull = ropes split your pull, extra_ropes = cheat ropes on top of upgrades, reach, rope = rope length, hand_height, stiffness, damping, max_force, break = stretch before it snaps, heavy = load at which you're slowest, slowest, slow_curve, light_speed = speed that still counts as Light (sprint allowed), leash, stuck_time, skid_friction, rope_thickness). `drag.status` shows STUCK and whether you stand on the log |
| Selling | `sell.tp` (go to the log yard), `sell.prices` (value of every lying log), `sell.all` (cheat: sell all logs now); vars `sell.enabled`, `econ.price_mult`, `econ.unlimbed_mult` |
| Timber card | `ui.log_info_now` (print what the card shows); vars `ui.log_info`, `ui.inspect_range`, `ui.cut_ring`, `ui.log_info_debug` (band numbers on the bucking preview), `drag.capacity_margin` (sets the "too heavy" line); `tree.measure [id]` (does the drawn trunk match the card?) |
| Orders (Foreman's Office) | `orders.list`, `orders.open`, `orders.close`, `orders.take <id>`, `orders.drop <id>`, `orders.reroll` (new offers), `orders.complete [id]` (with rewards), `orders.tp`; var `orders.range`. Data: `data/orders.json` (templates, offers, maxTaken) |
| Crew (woodcutters) | `worker.list`, `worker.hire [count]`, `worker.fire <id>`, `worker.haul <id> <0\|1>` (id 0 = everyone), `worker.tp [id]` (teleport + look at them), `crew.open` / `crew.close` (bunkhouse hiring screen), `crew.tp` (teleport to the bunkhouse), `day`, `day.skip` (next day = payday). Vars: `worker.speed` (multiplies all their work and walking), `worker.timber_callout`, `worker.haul_smooth`, `crew.range`, `time.day_length` (1800 s). Data: `data/workers.json` (maxWorkers, wagePerDay, speeds, bunkhouse position, names) |
| Vehicles (skidder) | `vehicle.give` (own the skidder free; it's delivered to a garage bay), `vehicle.list`, `vehicle.info [id]` (speed, steering, suspension per wheel, load, cable lengths and tension, how high the hooked ends hang), `vehicle.enter [id]` / `vehicle.exit`, `vehicle.spawn [kind] [distance]`, `vehicle.remove <id>`, `vehicle.park [id]` (back to its garage bay, drops the load), `vehicle.flip`, `vehicle.tp <x> <z> [yaw]`, `vehicle.drive <throttle -1..1> <steer -1..1> <seconds>` (scripted driving for tests), `vehicle.slope <degrees> [down|up|across]` (put it on the nearest even slope that steep: test the parking brake and climbing). Vars `skidder.*` (mass, engine, power, throttle_rise, reverse_engine, top_speed, reverse_speed, power_curve, brake, coast, hold_speed, park_stiffness, park_slip, grip, side_stiffness, handbrake_grip, steer, steer_fast, steer_rate, steer_return, rear_steer, rear_steer_fade, spring, damp, rebound, travel, antiroll, roll_center, gravity, com_height, air_righting, flip_hold, volume), `vehicle.enter_range`, `vehicle.pose_interval`, `player.knock_vehicle_speed`, chase camera `cam.vehicle_*` (distance, height, follow, recenter, pitch, fov). Data: `data/vehicles.json` |
| Garage | `garage.tp` (to the office door), `garage.info` (bays and what's parked in them), `shop.open garage` (the garage counter anywhere); var `garage.range`. Bay positions and where the garage stands: `data/vehicles.json` → `garage` |
| Winch | `winch.hook [count]` (choke the nearest free logs), `winch.reel <1\|-1\|0>`, `winch.drop`, `winch.face` (stand beside the nearest log and aim at it), `winch.status` (what the choker prompt sees), `winch.peak` (worst hooked-log behaviour since the last call: speed vs the skidder, spin, how deep inside the skidder / under ground; then resets). Vars `winch.*` (reach, frequency + damping_ratio = how taut the cable is (scaled by mass), max_force, min = shortest cable, keepout_frequency (pushes hooked logs out of the skidder), swing_damp, log_spin_damp, max_log_speed (safety cap), skid_friction, release_hold, thickness). Upgrades: `winch_pull`, `chokers`, `winch_cable` |
| Skills | `skill.list` (x learned, > learnable, else why not), `skill.points`, `skill.learn <id>`, `skill.reset [free]` (free=1 skips the $ cost), `skill.open`, `skill.close`. Points come from levels: `xp.give <n>`. Data: `data/skills.json` (branches, skills, effects, pointsPerLevel, resetCost) |
| Upgrades / shop | `upgrade.list`, `upgrade.buy <id>`, `upgrade.set <id> <level>` (free), `upgrade.reset`, `shop.open [tools|garage]`, `shop.close`, `shop.tp`; var `shop.range`. Each upgrade's `shop` says which counter sells it. Ids (`chainsaw` (a tool: bought once), `saw_chain` (needs the chainsaw), `axe_edge`, `axe_handle`, `rope`, `extra_ropes`) and prices are in `data/upgrades.json`. `axe.power` and `drag.max_force` stay as tuning multipliers on top of upgrades |
| Navigation / HUD | vars `ui.compass`, `ui.compass_hide_near`, `ui.compass_span`, `ui.yard_beacon`, `ui.yard_beacon_near`, `ui.callouts` (center-screen "Clean!/TIMBER!/Bucked!" callouts, off by default) |
| Test helpers | `tree.face [id] [distance]` (walk up to a tree and aim at it), `log.face [fraction] [distance]` (stand beside the nearest log and aim at that point along it) |
| Graphics | vars `gfx.shadows`, `gfx.fog`, `gfx.ssao`, `debug.overlay` (perf panel, top-left) |

## Adding commands to a new feature (rule: every feature does this)
```csharp
// A tunable value, declared next to the code that uses it:
static readonly CVar<float> HitStop =
    new CVar<float>("chop.hitstop", 0.06f, "Freeze time on hit (s)").WithRange(0f, 0.5f);

// A command: any static method. Parameters are parsed automatically.
[ConCommand("tree.spawn", "Spawn a tree in front of the player")]
static string SpawnTree(TreeSpecies species = TreeSpecies.Pine, float size = 1f) { ...; return "Spawned"; }
```
Flags: `CVarFlags.Archive` (saved as a player setting), `Cheat` (gameplay-changing, host-only in co-op later), `ReadOnly`.
