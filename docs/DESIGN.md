# Design Document

## Elevator pitch
A 3D co-op incremental tycoon about building a timber empire. Start with an axe in a
forest, graduate to a chainsaw, then operate and automate real forestry machines
(cable yarders, harvesters, forwarders), truck logs to sawmills you build, and expand
into factories (furniture and more), eventually reaching near-future/sci-fi machinery.

## Design pillars
1. **Chopping is the hook.** The first minutes must feel incredible: responsive hits, deep notching, flying chips, satisfying falls. See `CHOPPING.md`.
2. **Do it by hand → automate it → do the next thing by hand.** Each new tier starts hands-on; the previous tier becomes automation the player pays for.
3. **No chores.** Anything repetitive must eventually be automatable (NPC drivers, crews, factories).
4. **Fun and performance above everything.**
5. **Better with friends.** Co-op (Steam), designed and tested for 4, aiming for 8.

## Genre definition
**Incremental tycoon, not a pure idler.** No offline progress. The "idle" layer is
the **sawmill and endgame factories**, which run and generate value while players
are busy elsewhere in the same session.

## Core supply chain
Forest → fell → limb/buck → skid/yard → landing → truck → sawmill → lumber →
sell OR feed factories (furniture, etc.) → money → upgrades/expansion.
Byproducts (bark, chips, sawdust) can feed later production lines (e.g. pellets).

## Progression tiers (draft)
| Tier | Player does by hand | Becomes automated by |
|---|---|---|
| 1. Axe | Fell, limb, buck small trees | Hired choppers |
| 2. Chainsaw | Fell and buck faster, strip branches by walking along the log | Chainsaw crews |
| 3. Skidding/forwarding | Drive forwarder/skidder | NPC drivers |
| 4. Cable yarding | Operate yarder on slopes | NPC operators |
| 5. Harvester | Operate cut-to-length harvester | NPC operators |
| 6. Trucking | Drive log trucks to the mill | NPC truck drivers (wages) |
| 7. Sawmill & factories | Build/design production | Runs continuously (idle layer) |
| 8. Near-future / sci-fi | Drones, AI harvesters, etc. | TBD |

## NPC workers
- Players hire NPC drivers/operators for vehicles and machines.
- **Wages are an ongoing money sink**, which keeps automation balanced: automating is a choice with a cost.
- NPC vehicles follow routes/roads defined by players. When no player is near, they are simulated abstractly (travel time along the route), not with full physics.
- **Decided (M4):** woodcutters work at half the speed of an unupgraded level-1 player and are paid every in-game day. See the 2026-12-06 crew entry in the decisions log.
- To decide: NPC experience / upgrades (producer: maybe later workers gain experience and work faster).

## Factories (idle layer)
- Sawmill first, then factories such as a furniture factory, with more to brainstorm.
- **Keep chains short** (2–4 steps). We are not building a belt-logistics factory game; buildings link abstractly or with simple connections.

## Co-op
- Steam lobbies, host-authoritative simulation.
- Each player's machine simulates the vehicle that player is driving and sends its position to everyone else (cheating doesn't matter in co-op).
- Tree chopping syncs as hit events (position, angle, force), not meshes. Deformation is deterministic, so every machine rebuilds the same tree.
- Open issues (save ownership, players at different progress levels) are deferred.

## Camera
- **Decided:** third-person camera on foot, with an optional first-person toggle.
- Third-person chopping needs a precise aim: a reticle plus a hit-point preview on the trunk (shows where the notch will land), and a camera that slightly zooms/shoulders in when close to a tree.
- Vehicle cameras: chase camera that swings back behind you, cab first-person on the view toggle (built with the skidder, M5a).
- Overview/tycoon camera for planning roads and factories: later.

## Art
- Stylized low-poly. Meshy (paid plan, commercial use) for characters, tools, vehicles, buildings and props. Claude cleans assets in Blender.
- Trees are generated procedurally in code. See `ART_GUIDE.md`.
- Steam store page must include an AI-generated content disclosure.

## Milestones
| # | Goal | Check before moving on |
|---|---|---|
| M0 | Foundation: project, input, debug console, events, save skeleton, sim/display split | Console + device switching work |
| M1 | The Chop: one procedural tree, notching, chips, felling | Is chopping one tree fun for 2 minutes? |
| M2 | Core loop: forest, wood, selling, axe upgrades | Fun for 15 minutes? |
| M3 | Chainsaw (auto-limbing), Foreman's Office orders, skill tree | Feels like a power spike? Short goals keep you going? |
| M4 | First automation: hired choppers, wages | Automation feels rewarding, not like losing the fun |
| M5 | Vehicles: skidder/forwarder, trucking, NPC drivers, roads | Driving fun; NPCs remove the chore |
| M6 | Sawmill + first factory (idle layer) | |
| M7 | Yarder, harvester, more factories | |
| M8 | Sci-fi tier, prestige (TBD) | |
| M9 | Co-op | |
| M10 | Steam: achievements, cloud saves, settings, demo | |

## Decisions log
- 2026-12-05 — 3D, Godot 4.7.2 C#. Producer = vision; Claude = everything else.
- 2026-12-05 — Branches: `preview` (dev) → `main` (approved). Claude asks before merging.
- 2026-12-05 — Stylized low-poly; Meshy for assets; Claude does Blender cleanup.
- 2026-12-05 — Trees procedural in code (Claude's call) for notching, variety and performance.
- 2026-12-05 — No offline progress. Idle layer = sawmill + factories during sessions.
- 2026-12-05 — Co-op: no hard cap in code, design/test for 4, target 8.
- 2026-12-05 — NPC drivers with wages solve the trucking chore and act as a money sink.
- 2026-12-05 — Camera: third-person on foot + optional first-person; vehicle cameras later.
- 2026-12-05 — Chopping: fun and feedback over realism; notching is visual + a light optional skill.
- 2026-12-05 — M0 foundation built: sim/display split, debug console, input (KB/M + all gamepads), saves, overlay, 3rd-person controller.
- 2026-12-05 — M0 KB/M playtest passed: sensitivity, walk speed, jump and camera feel approved. Producer dev PC: RTX 3060 + i5-11400 (120 fps cap). Controller pass pending.
- 2026-12-05 — Chopping inspired by the feel of survival games like The Forest, with deeper chipping and notching. Our own implementation and art.
- 2026-12-05 — M1 built: cut-grid notching, Clean/Back-cut hit bonuses, face notch steers the fall, hinge-release felling, physics falls with a tearing hinge, bucking logs, chips/chunks/dust/leaves, hit-stop, shake, FOV kick, rumble. Placeholder synthesized sounds. Logs not saved until M2.

- 2026-12-05 — M1 merged to main after the producer's playtest ("fun and cool so far"). Logs can be pushed/rolled.
- 2026-12-05 — Felling guide (ground arrow + back-cut paint line) is a per-player setting: Off / Until learned (default) / Always, not an "easy mode" (a difficulty mode would split balancing for one feature). Settings menu exposes it later; cvar `guide.felling` now.
- 2026-12-05 — First-time contextual hints, data-driven (`data/hints.json`), shown once each.
- 2026-12-05 — Branches + limbing: one hit per branch. Unlimbed logs can still be sold at a lower price (implemented with the M2 economy).

- 2026-12-05 — Bucking will be required for processing: the sawmill/log deck only accepts logs up to a max length (~4 m, tunable), so trunks must be cut into shorter logs before they become planks. Optional standard lengths (e.g. 2.5/4 m) give a small bonus and plank yield rewards limbed, right-length logs. Needs a length guide (like the felling arrow). Hand-bucking is the manual version of what the cut-to-length harvester automates later. (Planned for M2 economy / M6 sawmill.)

- 2026-12-05 — Guide/limbing playtest: first-try perfect fell. Fixed: hints skipped/invisible (now wait for the action), upward branches hard to target (hitboxes match visible branch), back cut accepted from 100° (was 120°), crushed branches snap off on landing.

- 2026-12-05 — M2 scope agreed:
  - Move logs by **dragging** (hold Interact on a log) and rolling (kept). Heavier logs drag slower.
  - **Sell area** near camp: logs put inside are sold **instantly** for cash. Later: log trucks haul to selling points (NPC or player-driven). Drag distance grows as the forest near camp is cleared, which is the natural motivation for trucks/roads.
  - **No regrowth yet.** Undecided between procedural maps + replanting vs. map reset + prestige.
  - **Starting area is sparse**; the forest gets denser further out. Pulls players deeper, and later toward roads and elevation (cable yarders).
- 2026-12-05 — M2 part 1 built (drag + log yard + money):
  - Dragging is **press Interact to grab, press again to let go** (not hold): holding a button for a long drag is tiring, and on a gamepad it ties up a thumb needed for the sticks. Axe/Primary also lets go. You grab the nearer **end**; it is lifted a little and pulled on a springy rope, so the log trails behind you and can still roll. Heavier logs slow you (down to 45% at 900 kg; a 10 m pine is ~390 kg → 76%). Rope snaps if stretched past 3.2 m (e.g. log snagged on a stump).
  - **Log yard** 14 m behind spawn (8×6 m dirt patch, sign). A log is sold as soon as its center of mass is inside. Pay = volume × species price (pine $40/m³, birch $60/m³), unlimbed × 0.6. A 10 m pine log ≈ $30 limbed / $18 unlimbed.
  - Money shows top-right, counts up and pops on income; sales show a floating "+$" (green = limbed) and a cash sound.
  - Lying logs are saved (position/rotation) and come back on load.
- 2026-12-05 — Idea for ~1.0 (with day/night): players build homes/sleeping quarters at their operation to skip the night.
- 2026-12-05 — **Dragging is a visible rope** (producer request): tied exactly where you press Interact on the log, held in your hand. It only pulls when taut and sags when slack. Tie near an end to pull a log straight, or in the middle to drag it sideways. The rope's angle lifts the tied end a little.
- 2026-12-05 — **Performance target (producer request): 120 fps** on the 8 × 8 km maps on a mid-range gaming PC (agreed: RTX 3060 / Ryzen 5 5600 class at 1080p, medium-high settings). Steam Deck stays at 60 (low settings), 30 minimum. 120 fps = 8.3 ms per frame for everything, so world streaming, tree drawing and physics need budgets from the start. Claude can only measure CPU timings here; real fps comes from the producer's playtests (the `perf` overlay).
- 2026-12-05 — M2 part 1 playtested: rope dragging, log yard and money "feel good".
- 2026-12-05 — **World (producer decision):** every save is a procedurally generated, forested, mountainous area of about **8 × 8 km**, from a seed.
  - The log yard always spawns at **low elevation** (valley floor).
  - Trees get **bigger and denser the farther they are from the yard**, so hauling (trucks) and a real operation become necessary.
  - Later, players **carve paths and logging roads** for vehicles.
  - Claude's proposed build plan (not yet agreed):
    - M2 part 2 lays the foundation with the **real generator at a smaller size (~2 × 2 km)**: seed → heightmap + tree data, chunked terrain with LOD, MultiMesh tree chunks, and trees streaming in and out around the player. The world is stored as **seed + changes** (cut trees, moved logs), so saves stay small.
    - Grow to 8 × 8 km once streaming holds 60 fps.
    - Roads come with vehicles (M5): carving = clearing trees + flattening/grading terrain along a path. Roads before vehicles would have nothing to use them.
  - Plan agreed by the producer ("Your plan sounds fine").
  - Risks: walking 8 km on foot is slow and could feel empty, so the map needs landmarks/variety. Slopes need player controller and log rolling work (logs rolling downhill could be fun). In co-op, players far apart mean physics/streaming around every player on the host.
- 2026-12-05 — **M2 part 2 built (world generator, 2 × 2 km):**
  - A save stores only the **seed, map size and which generated trees were touched**. Terrain and the forest are rebuilt from the seed on load; untouched trees never enter the save.
  - Terrain: flat valley around the yard (height 0), gentle hills, ridged mountains rising outward, and a **ring of high mountains at the map edge** so you never see off the map. 2 m heightmap, chunked mesh with 4 LOD levels, one heightfield collider. Grass/dry grass/rock on slopes/snow on peaks via vertex colors.
  - Forest: deterministic per 64 m chunk. Density ramps from 0.002 trees/m² at camp to 0.032 at ~750 m, size from ×0.85 to ×1.9 at ~950 m. Patches (clearings/thickets), no trees on slopes past ~42°, birch in the valley, pine higher up. ~55–65k trees on a 2 km map.
  - Drawing: far tiles use cheap silhouettes, near chunks the exact tree meshes (4 shape variants per species), all MultiMesh. Within 32 m trees become full trees (sharing the variant mesh until hit). The first hit "claims" a tree into the save.
  - Performance (CPU, measured here): streaming work per frame stays under ~2.5 ms worst case even when teleporting; placement runs on worker threads. Real fps needs the producer's playtest.
  - All settings in `data/world.json`; runtime budgets as `terrain.*` / `forest.*` cvars.
  - Next: walking playtest, then scale to 8 km once fps holds. Stumps are still one node each (fine until a lot is cut).
- 2026-12-06 — Mountain playtest: steady 120 fps everywhere. Rope kept snapping on mountain drags. Causes and fixes:
  - Far trees are 1–2.7 t whole trunks; the old 5 kN pull could move ~540 kg on flat ground, but you could still walk away, so the rope over-stretched and snapped. Now the rope is a **leash**: once it pulls at full strength you can't walk farther. It only snaps if the log is yanked away. Pull 9 kN; a dragged log skids (friction 0.45 instead of 0.9). If a log won't budge for ~1 s the HUD says "too heavy or snagged: pull from another angle or buck it shorter". Whole far trunks are meant to be bucked (or hauled by machines later).
  - Logs could fall **through the terrain** (fast trunk tip vs. a heightfield with no thickness). Logs now use continuous collision, plus a safety net that lifts a log back up if it ends fully under the ground.
  - A log snagged on its own stump. A dragged log now ignores its own stump.
  - **Rope sledding exploit:** standing on the log you drag made the rope pull the log along under you. The rope now doesn't pull while you stand on that log.
  - ~~Open: a log that slides down a steep slope by itself can still be ridden.~~ Decided below: riding removed.
- 2026-12-06 — Producer playtest: notching striped the bark up the whole trunk (fixed: a mesh merge bug since M1).
- 2026-12-06 — **Reading weight and value (producer request).** Players must be able to judge a tree or log at a glance.
  - **Timber card** next to the crosshair when you look at a tree/log (within 9 m), aim the axe at it, or drag it: species, length, diameter, weight with a meter, a weight class and value. Classes come from the live drag settings, so they stay true when pull strength changes (upgrades): **Light** (barely slows you and you can still sprint, ≤ ~170 kg at base pull), **Heavy** (drags at x% walking speed), **Too heavy** (won't move on flat ground at your current pull, ~1.5 t: buck it). The meter's tick marks are the class lines. Values: standing trees show what they yield limbed; logs show the price now and limbed.
  - **Bucking preview:** with the axe on a log, the card shows the two pieces' length and weight, colored by class, and a painted ring marks where it would split (the deepest existing cut once you have started one). This turns "too heavy" into a clear next step.
  - Physical size: trees already scale with distance (×0.85 near camp to ×1.9 far out), and weight grows with the cube of size (a ×1.9 tree weighs ~7×). Claude advised against making big trees disproportionately thick for now: shared forest meshes must match the full tree exactly when you start chopping, so a different crown shape would visibly pop on the first hit unless branch generation is reworked. Revisit if trees still read wrong after the card.
- 2026-12-06 — **No log riding; moving logs knock you over (producer request).** Riding a sliding log felt like being shoved down the mountain or riding a broomstick, not fun.
  - Logs never carry you any more (they are no longer "moving platforms"). You can stand on a still log, but one that slides out from under you faster than 2 m/s throws you off.
  - A log (or falling tree) moving **toward you** faster than 2.5 m/s at the contact point knocks you down. Only the log's own speed counts, so walking into a resting log, or a log you're pushing, never does. Logs under 60 kg never do.
  - Knocked down: thrown back, you fall flat (camera drops with you), you drop the rope and can't move, chop or grab for ~1.4–2.4 s (harder hits = longer), then get up, with 1 s of immunity. **No damage**, only lost time. That closes the old "damage from falling trees" question as knockdown, not death. Falling trees use the same rule (switchable with `player.knock_felling`).
  - Claude's note: the risk is cheap-feeling knockdowns, e.g. a dragged log on a slope catching up with you. The thresholds are cvars; tune them from playtests.
- 2026-12-06 — Producer playtest feedback, round 2:
  - **No callout popups** ("Clean!", "Back cut!", "TIMBER!", "Bucked!", "Limbed!", "Knocked down!"). The producer prefers none; missions/quests will give goals later. Kept behind `ui.callouts` (off). Selling still shows the floating money amount, and hits still have sound, chips and shake.
  - **Knockdown is fun, make it bigger:** thrown harder and higher with a tumble in the air, and down 3 s longer (4.4 s for a light hit, up to 5.9 s). Claude's note: 4–6 s face-down is long in a game about hauling; if it starts to feel like a punishment, lower `player.down_time` or add "mash to get up faster".
  - **Heavier logs are more dangerous:** a hit counts momentum, not just speed (severity = speed × √(mass / 400 kg)). A 1.6 t log knocks you down at half the speed of a 400 kg one, throws you harder and keeps you down longer. They also roll faster and farther: big logs lose less to drag (it grows with surface, mass with volume), so spin damping scales with √(400 kg / mass). Gravity alone wouldn't do it: heavy and light logs speed up downhill equally.
  - **Crown impact:** the leaf burst used to appear across the whole crown and drift down slowly like snow. Now a crown hitting the ground blasts leaves and twigs up and out from the impact (leaves slowed by air drag, twigs on real arcs) with a dust shockwave rolling out along the ground. Scales with impact speed and crown size.
  - **Debris stuck on the player:** GPU particles land on a height map captured from everything visible, including the player. The player (and the yard beacon) now render on their own layers that the capture ignores.
  - **Lost on the mountain:** a compass strip at the top shows a log yard marker and the distance (hidden within 25 m of the yard; an edge arrow when it's behind you), and a soft light column rises over the yard, visible from the mountains and fading out up close. Claude's view: this is the cheap fix; roads/trails toward the yard (M5) are the real one.
  - **Tree size vs. stats (question):** yes, the drawn tree is built from the same numbers as the card (height, radius per band); bigger trees far out are scaled up in both. Verified with `tree.measure`, e.g. a 20.15 m × 0.88 m mountain pine is drawn exactly 20.15 m × 0.88 m.
  - The perf overlay moved to the top-left so it no longer covers the money.
- 2026-12-06 — Playtest round 3:
  - **Wood chips appeared in the air near the tree** (probably since M1). GPU particles collide with a height map captured from above; it captured trees too, so chips spawned at a trunk were "inside" that surface and got pushed up onto the crown. The capture now sees only the terrain (also fixes debris on the player for good). Chips now fly out of the notch.
  - **Limbing leaves** fell like low gravity. Now a leafy burst like the crown impact: up and out fast, slowed by air drag, then down at near-real gravity.
  - **Knockdown was too easy and too long** (producer: "my fault" for asking +3 s). Tuned: a 400 kg log must come at 4 m/s (was 2.5); heavy logs still count more, but capped at ×1.6 (a 1 t+ log at 2.5 m/s); the log on your own rope needs 1.5× more; a log sliding out from under you at 3 m/s (was 2); down 2 s (+ up to 1 s for hard hits; was 4.4 + 1.5); 2 s immunity after getting up. Throw and tumble unchanged.
- 2026-12-06 — Still knocked down too often while hauling (producer). The log on your rope never knocks you down now, nor for 1.5 s after you let go of it (`player.knock_rope_safe`, `player.knock_rope_grace`). Other logs and falling trees still do.
- 2026-12-06 — **M2 part 3: upgrades (built).** Producer approved the build so far (merged to main) and asked to continue.
  - A **tool shed** beside the log yard (on the camp side). Walk up, press Interact, and the shop opens. The first sale shows a hint pointing to it.
  - Three tracks in `data/upgrades.json` (data-driven; values and prices are first guesses to tune):
    - **Sharper Edge**: chop depth ×1.35 → ×4.2 over 5 levels, $60 → $2,600.
    - **Lighter Handle**: swing speed ×1.12 → ×1.6 over 4 levels, $90 → $1,800.
    - **Stronger Rope**: pull ×1.4 → ×3.5 over 4 levels, $120 → $2,200. Drag capacity goes from ~1.5 t to ~5.3 t. Heavy logs also slow you down less, and the timber card's weight classes follow automatically.
  - Pacing target: the first tree (~$30–60) buys the first edge level; a full set costs ~$10k, the far end of the 15-minute M2 check and beyond.
  - Rules live in the sim (`BuyUpgradeCommand`, levels in `GameState.Upgrades`, unit-tested). Upgrades are shared by the whole team, like the wallet (co-op).
  - The shop is the first real menu: controller-first focus navigation, accept buys, cancel/Interact closes, button prompts follow the device, the mouse works too.
  - Claude's note: the rope is the most interesting track (it opens the big mountain trees without bucking). Axe levels mostly cut time per tree. M3's chainsaw will make the edge track feel small, which is fine as long as it stays useful for limbing.
- 2026-12-06 — **Extra Ropes upgrade (built).** Producer asked for a track that lets you rope several logs at once (5 at max), starting at $30.
  - **Extra Ropes**: 2 → 5 ropes over 4 levels, $60 / $140 / $450 / $1,300. First level was $30, raised to $60 by the producer after playtesting (same price as the first Sharper Edge, so the first sale is a choice between them).
  - **Decision (Claude's pushback, agreed by default): ropes share your pull.** If every rope pulled at full strength, five ropes would be five times your strength and Stronger Rope would be pointless. Shared pull keeps both tracks meaningful: Extra Ropes is for hauling *several lighter logs* (bucked pieces, small trees) in one trip; Stronger Rope is for *heavier* loads. Walking speed slows with the total weight. `drag.shared_pull 0` gives every rope full strength, if playtesting says shared feels bad.
  - Controls stay on one button: Interact on a free log ties another rope (while you have one spare), Interact on a roped log unties just that one, Interact anywhere else (or Primary) lets go of all. A first-time hint explains it when the second rope is tied.
  - Every roped log is knockdown-safe (`player.knock_rope_safe`), with the same grace after letting go.
- 2026-12-06 — **Buried branches.** Producer saw birch limbs stuck in the ground. The old rule only ran once when a tree settled and only looked at branch direction, so on slopes (and after rolling or dragging) 8 of 26 test branches stayed buried. Now every branch is checked against the terrain a few times a second and snaps off once it pokes into the ground: 0 buried in the same test.

- 2026-12-06 — **Plan agreed: finish M2 before M3.** Producer chose to close M2 first (saving + pause menu, then a 15-minute playtest from a fresh world). For M3: the **chainsaw starts at $2,000** at the Tool Shed, and there is **no fuel or chain wear** (no chores). Proposed, still to confirm when M3 starts: the chainsaw cuts continuously with the same notching grid, two tool slots (axe stays best for limbing), bar length and engine power upgrade tracks, bigger old trees deeper in the forest.
- 2026-12-06 — **M2 part 4: saving and pause menu (built).**
  - Your world (money, upgrades, trees, logs where they lie, where you stand and face) is **saved automatically**: every 2 minutes, after buying an upgrade, and whenever you quit (window close, pause menu, console). It **loads at launch**. One world slot for now; the previous save is kept as a .bak.
  - **Pause menu** (Esc / Start): Resume, Settings (mouse/controller look, FOV, camera shake, invert Y, first person, hints, autosave), Save now, New world (asks first, backs the old world up to `world-previous`, shows the hints again), Save & quit. It pauses the game in single player; in co-op it will only open the menu.
  - Respawn still goes to camp, so a save that leaves you stuck can't trap you.
  - Next: producer plays 15 minutes from a fresh world (pause menu → New world) and reports where it gets boring. That's the M2 check.

- 2026-12-06 — **Notices, challenges, XP, drag camera (built).** Producer asked for all four; the skill tree is left to Claude's timing.
  - **Upgrade notices:** when your money first crosses the price of an upgrade's next level, a notice slides in at the right edge ("Stronger Rope ($120): buy it at the Tool Shed next to the log yard"). Once per level per session, not while you're at the shed. Producer: it must not stay forever, so it **stays 30 s and fades out** (real time, so slow motion or hit-stop can't stretch it); a newer upgrade notice replaces the old one. Challenge/level notices stay ~6 s. The same slide-in notices show finished challenges and level ups (`ui.toasts`).
  - **Challenges:** data-driven ladders in `data/challenges.json` (fell, limb, sell, buck, directed fells, branches, money earned, upgrades bought). One challenge per stat is active at a time, 3 shown under the money with progress bars. Progress counts from when a challenge appears. Rewards: XP plus a little money (kept small next to log income so selling stays the main way to earn). Team-wide, like the wallet; world actions (branches snapping off under a log) don't count as cuts. Counted in the sim on every event, so it is saved and co-op ready.
  - **XP and levels:** level 2 at 100 XP, each level needs 50 more. A starter session (first tree, limb, sell, first upgrade) reaches level 2.
  - **Skill tree, Claude's recommendation: build it right after the chainsaw (early M3 → end of M3), not now.** Skills need something to change: with only the axe and rope, most skills would be more of the same stat as the upgrades. With the chainsaw there are real choices (axe vs saw, felling precision, hauling, money). Levels earned before then still count: each level will give a skill point when the tree arrives. Note for later: keep skills about *how* you play (aim assist on the notch, faster limbing streaks, rope tricks) more than raw +% that overlap the shop.
  - **Drag camera:** while you drag, the third-person camera pulls back, rises and tilts down just enough that every roped log (both ends and the middle) fits on screen, then eases back when you let go. It solves the smallest pull-back each frame (up to 16 m, `cam.drag_*`). Logs in front of you need none; logs trailing behind need the most.

- 2026-12-06 — **Balance change next to the money.** Producer: a sale should also show at the balance, in case you miss the floating number. The last change shows left of the balance (green +$ for sales and rewards, red −$ for spending), adds up while changes keep coming ("+$85.20 (3 logs)"), and fades after 4 s of real time.

- 2026-12-06 — **Heavy logs slow you down much more.** Producer: even heavy logs barely slowed them; more slowdown also makes Stronger Rope worth buying. Cause found: the drag slowdown multiplied the *sprint* speed, so sprinting with a 450 kg log (5.4 m/s) beat walking empty-handed (4.5 m/s). Now:
  - Sprinting fades out with the load: full sprint up to Light, none from twice that.
  - Steeper slowdown curve: speed = 1 → 25% at ~1.5 t (the 'too heavy' line), shaped so medium logs already slow you (`drag.slow_curve` 0.6). A 450 kg log: 2.9 m/s (was 5.4 sprinting); 900 kg: 2.0 m/s; 1.5 t: 1.1 m/s.
  - Stronger Rope multiplies the heavy point, so each level is felt: the same 450 kg log goes 3.2 m/s at level 1 and 3.7 m/s walking / 6.2 m/s sprinting at level 4.
  - Light now means "at least 80% speed" (`drag.light_speed`): ~170 kg at base pull, more with the rope.

- 2026-12-06 — **M3 starts: the chainsaw at $1,200, and the Foreman's Office next.** Producer got bored around $174 after a few rope upgrades. Claude's read: no new verbs after the first purchases, the next goal far away and invisible, every log worth about the same, and walking back and forth getting longer. Decisions (they replace the $2,000 price and the proposals in the 2026-12-05 "finish M2 first" entry):
  - **One chainsaw, $1,200** at the Tool Shed. No old/pro tiers. Still no fuel or chain wear. Shown in the shop from the start (in red until you can afford it) so it works as the next goal.
  - **Its job is automating the chore, not big trees.** Hold the button next to a felled log and it strips every branch within ~1.9 m, so limbing becomes "walk along the log". On lying logs it limbs first and only saws the trunk once no branch is in reach (real practice: limb, then buck), and only after you hold the aim on one spot for a moment, so walking along a log doesn't score it. It also fells and bucks: a thin kerf at ~0.1 m/s, about 2–3 s for a 45 cm pine against ~20 s of axe swings. No rare big old trees for now.
  - **One upgrade track for it, Sharper Chain** (1.3× / 1.7× / 2.2× cut speed, $300 / $800 / $1,900). It shows as Locked ("Needs the Chainsaw") until you own the saw; "you can afford" notices skip locked upgrades.
  - **Tool switching:** Q / mouse wheel / Triangle-Y swaps axe ↔ chainsaw; buying the saw puts it in your hands and shows a hint. The axe stays (some players will like it; the skill tree can give it a reason later).
  - **No placeable log deck:** producer, it goes against later hauling with log trucks and building roads. The long walk is a problem trucks (M5) solve, not a building.
  - **Next: orders at a Foreman's Office** (a new building near the yard and shed). Orders like "the mill wants 3 birch logs over 4 m: +$120" give short goals and make logs differ (species, length, limbed). Data-driven, run in the sim, controller-first board UI.
  - Money now shows exact up to $9,999.99 ("$1,200.00", not "$1.20K"); the K/M suffixes start at $10,000.

- 2026-12-06 — **Chainsaw vs axe tuning after the first saw playtest.** Producer: the saw needs to cut about twice as fast to feel worth it, the axe should take a fair bit longer, the axe should no longer swing while you hold the button, and the saw kept sawing into logs while they were trying to limb them.
  - **Chainsaw 2× faster:** `saw.rate` 0.1 → 0.2 m/s. A 46 cm pine falls in ~1.3 s of sawing.
  - **Axe slower:** base chop power 1 → 0.5 (`axe.power`), so the same small pine takes ~12 hits instead of 6. Sharper Edge levels still multiply on top, so the axe track keeps its value. Claude's note: this also makes the road to $1,200 longer, and the producer already got bored at $174. Watch the first 15 minutes in the next playtest; if they drag, lower the chainsaw price or make the early Sharper Edge levels cheaper rather than speeding the axe back up.
  - **One press = one swing.** Holding no longer repeats. A press during a swing is remembered for 0.35 s (`axe.buffer`), so tapping in rhythm chains swings smoothly. `axe.hold_to_swing 1` brings back hold-to-swing for comparison.
  - **Limbing never cuts the log.** A log that still has branches is only limbed by the trigger, whatever you aim at. The prompt counts what's left ("Strip branches (5 left)", or "Walk along the log: 2 branches left" when none are in reach). Hold Aim (RMB / L2) with the trigger to saw through an unlimbed log anyway. A limbed log gets sawn by the trigger (bucking). Limbing is faster and wider: 2.4 m reach, a branch every 0.07 s, full walking speed.

- 2026-12-06 — **Drag camera pulls back less.** Producer: much too far out, especially with long trees. The camera now keeps only the first 5 m of each roped log in view (from the end nearest you, `cam.drag_frame_length`), at most 7 m of pull-back (was 16), with less tilt. An 11 m pine needs ~2 m of pull-back.

- 2026-12-06 — **Foreman's Office and orders (built).** A log cabin on the other side of the log yard from the tool shed, with an order board out front (Interact). Short goals that make logs differ:
  - The board offers 3 orders: who wants it, what (species, length range, thickness, limbed), the bonus and XP. You can work on 2 at once. Take one, then **sell fitting logs at the log yard as usual**: each one that fits counts towards your oldest fitting order, and the last one pays the bonus (on top of the normal sale price, roughly +50%) and XP. Logs still sell normally whether or not they fit.
  - Templates in `data/orders.json` (ranges rolled when an order goes up): Sawmill (long limbed pine), Plywood mill (limbed birch), Pulp mill (any logs, easy), Firewood yard (lots of short logs, offered only once you own the chainsaw, since it's bucking work), Fence builder (2–3.5 m pine posts, level 2), Furniture maker (thick birch, level 2), Cabin builder (long thick pine, level 3).
  - The board prefers kinds you don't already have. Dropping an order asks twice and puts a new one up. Orders are saved with the world and rolled deterministically from the world seed (co-op ready).
  - Feedback: your orders show under the challenges with progress bars; the timber card says "Fits your Sawmill order (1/3)" or "Limb it to fit your Sawmill order"; a notice per delivered log and a bigger one when it's done. New challenges: fill 1 / 5 / 15 orders. A hint points at the office after your third sale.
  - Claude's note: orders are where species, length and limbing start to matter. Later they're the natural hook for the sawmill (M6) and for trucks (M5: bigger orders delivered by truck).

- 2026-12-06 — **Hold Interact to let go of every rope.** Producer: tapping E let go by accident. Letting go of all ropes now needs Interact held for 0.5 s (`drag.release_hold`); the prompt shows "Hold [E] to let go" with a fill bar. A tap on a roped log still unties just that one. The primary button no longer lets go while dragging (another accidental drop).

- 2026-12-06 — **Skill tree (built).** Producer: "work on the skill tree next".
  - **Points come from levels:** one point per level after the first, counted from total XP, so levels earned before the tree existed count. The level-up notice says "New skill point", and the HUD level line shows unspent points with the key to open the tree.
  - **Opening it:** K, D-pad up, or "Skills" in the pause menu.
  - **4 branches, 14 skills,** each changing *how* you play rather than repeating the shop's +%:

    | Branch | Skills |
    |---|---|
    | Felling | Clean Strokes (notch hits bite deeper), Steady Aim (stronger aim assist for axe and saw), Feller's Eye (+15 XP per directed fell), Back Cut Master |
    | Chainsaw (needs the saw) | Long Bar (wider limbing reach), Rip Through (faster limbing), Bucking Pro (faster cuts) |
    | Hauling | Strong Back, Sure Footing (harder to knock over), Light Feet (sprint with more load), Extra Coil (+1 rope) |
    | Trade | Foreman's Favourite (bigger order bonuses), Haggler (+10% log price), Third Hand (+1 order at once) |

  - **Structure:** branch skills unlock top to bottom. The last skill of each branch costs 2 points.
  - **Reset:** costs $100 (asks twice) and gives every point back, so trying a build isn't a trap.
  - **Co-op:** skills are team-wide like upgrades for now. Per-player skills are an open question for co-op.
  - **Data:** `data/skills.json` (`effects` multiply or add to named stats); `LearnSkillCommand` / `ResetSkillsCommand` in the sim.
  - **Claude's note:** at 1 point per level a player has ~3–5 points by the chainsaw. If choices feel too slow, raise `pointsPerLevel` or lower the XP curve rather than making skills cheaper.

- 2026-12-06 — **M4 starts: hired woodcutters (built).** Producer: choppers take wages every in-game day, cut and limb trees, and the player chooses whether they haul the logs to the yard or leave them. They work about half as fast as a level-1 player with no upgrades. Cap the crew at 4 to start. Later, maybe workers gain experience and work faster.
  - **Hiring:** Crew tab on the Foreman's Office board at first; moved to its own bunkhouse the same day (see the bunkhouse entry). Up to 4 woodcutters (`maxWorkers` in `data/workers.json`). Hiring pays the wage for what's left of today; then wages come out at the start of every day.
  - **In-game day:** there was none, so the sim now has a day clock (`time.day_length`, 10 real minutes by default). No day/night lighting yet: it only drives wages. Shown under the money once you have a crew ("Day 3 · crew 2 · wages in 4:12").
  - **Can't pay:** a worker you can't pay stops ("Unpaid", red tag) and goes back to work by itself as soon as you have the money (it takes the owed wage then). Nothing piles up beyond one owed day.
  - **What they do:** walk to the untouched forest tree nearest the log yard (short hauls first; they never touch a tree you've hit, and two workers never pick the same tree), notch it on the fall side, back-cut from the other side so it falls away from the yard (a directed fell), wait for it to land, limb it branch by branch, then either drag it to the yard and sell it (money to you) or leave it limbed and go to the next tree. Hauling is a per-worker toggle.
  - **Speed:** one axe hit per second at the unupgraded axe's power (the player swings about every 0.5 s), one branch per second when limbing, walk 3 m/s, haul 1.5 m/s. All in `data/workers.json`; `worker.speed` multiplies everything for testing.
  - **Wage $60/day** to start. First measurement: a woodcutter sells about $110–150 of small near-yard logs per 10-minute day, so they pay for themselves about twice over. Hauls get longer as the near trees run out, which is the setup for M5 vehicles.
  - **Your progress is yours:** crew work earns money and fills orders, but no XP, stats or challenges (otherwise you'd level up and get skill points idly).
  - **How it runs:** woodcutters are sim data (co-op ready, saved). They chop through the same commands as you. Logs still fall with real physics and report where they land; while a worker hauls a log the sim moves it (kinematic, it slides along the ground and doesn't snag, and you can't rope it). A "Name: TIMBER!" callout warns you when a worker's tree comes down within 40 m.
  - **Known placeholders:** capsule look, they walk in straight lines through trees and over logs, hauled logs pass through trees. Claude's note: fine for testing the loop; real pathing belongs with roads (M5).
  - **Later:** worker experience / levels (producer's idea), a way to point the crew at an area of the forest.

- 2026-12-06 — **Bunkhouse, and 30-minute days.** Producer: a new building for hiring workers (a basic barrack); each in-game day 30 minutes, and later, with a day/night cycle, 20 minutes of day and 10 of night.
  - **Bunkhouse** past the tool shed, in line with the office, yard and shed (all facing camp, so it isn't in the way of logs dragged in from the forest). A long low log barrack with a porch, chimney and a "HIRING" sign by the door: Interact there opens the crew screen (hire / hauling on/off / let go). One bunk window lights up per woodcutter. New hires walk out of its door and unpaid woodcutters walk back and wait in front of it. The Crew tab on the office board is gone: the office is orders only again. Position: `bunkhouseX/Z` in `data/workers.json`.
  - **Days are 30 real minutes** (`time.day_length` 1800). Wages are per day, so the wage went from $60 to **$180** to keep the same cost per minute (a woodcutter still roughly pays for themselves twice over). Hiring still only charges the rest of today, but at the start of a day that's the full $180, a bigger first step than before.
  - **Day/night later:** the plan is 20 minutes of daylight and 10 of night inside the same 30-minute day, so the clock and wages won't change when lighting arrives. Open question for then: do woodcutters work at night (slower? lanterns?) or go back to the bunkhouse?

- 2026-12-06 — **Camera pulls in for trees.** Producer: while chopping, a tree behind them clipped into the camera and they couldn't see where they were striking. The spring arm only collided with the ground, and standing trees have no branch or foliage colliders.
  - The third-person camera now checks its line against nearby trees' data (tapered trunk, branch wood, pine tiers, broadleaf tufts, top tuft) and moves in front of anything in the way. It snaps in at once, so you never look through bark, and eases back out (`cam.collide_return`), so walking past a tree doesn't make the view pump.
  - If you stand under a low branch, that branch is ignored instead of collapsing the camera onto your head.
  - Checked against the tree data, not physics shapes: no new colliders on the dozens of nearby proxy trees, and the cost shows as `Camera.Occlusion` in the profiler.
  - Logs on the ground don't pull the camera in: a log you drag behind you would keep yanking it forward.
  - Tunables: `cam.collide_trees` (on/off, saved), `cam.collide_foliage` (how much foliage counts as solid, 0 = trunks and branch wood only), `cam.collide_radius`, `cam.collide_step`. `cam.info` prints the current room. Claude's note: if foliage pulling in feels jumpy in dense forest, try `cam.collide_foliage 0.5`, or 0 for trunks only.

- 2026-12-06 — **M5a: the skidder (built, placeholder model).** Producer: add the skidder with a placeholder model; driving must be fun and feel good. Roads, trucks and NPC drivers wait until driving has been playtested (Claude's recommendation, agreed).
  - **Buying:** a "tool" in the tool shed, **$3,500** (about three chainsaws). It's delivered to a parking spot beside the log yard (`data/vehicles.json`). Upgrades after it: Winch Gearbox (pull), More Chokers (2 → 5 logs at once), Longer Cable (14 m → 27 m).
  - **Driving feel** (all `skidder.*` cvars). A raycast vehicle, tuned for fun rather than simulation:
    - (Superseded by the weight pass below.) Punchy: 0 to 20 km/h in about a second, top speed 36 km/h, reverse 16 km/h. Brake/reverse is on one control (S / L2), like most driving games.
    - Heavy and planted: 7 t (now 11 t), extra gravity, low centre of mass, anti-roll bars. Tyre forces act near the centre of mass, so it leans in turns but rarely rolls.
    - Steering ramps in (smooth on a keyboard) and narrows with speed. The rear wheels also steer the other way, like a real skidder's articulated frame, so it turns tight at crawling speed; that fades out at speed so it stays calm.
    - It holds itself on slopes when you let go, and levels itself in the air. On its side or roof, hold the handbrake for a second to set it back on its wheels.
    - Bumps shake the camera and rumble the pad. Engine pitch follows speed and load. The body is slippery, so it glances off trunks rather than sticking to them.
  - **Chase camera:** about 8.5 m behind. It turns with the vehicle and swings back behind you 1.2 s after you stop looking around. A small field-of-view boost at speed gives a sense of speed. V / R3 switches to the cab view. The camera pulls in for trees as on foot.
  - **Winch (the skidder's job):**
    - On foot, aim at a log and press **F / Circle** to choke it to the nearest skidder. The choker goes on the end nearest the skidder, and the log must be within cable reach.
    - In the cab, **R / R1** reels in and **F / L1** pays cable out. Reeling lifts the log's end up to the arch, so the log drags on its tail with less friction. Hold **G / D-pad down** to drop everything.
    - The cable pulls on the skidder too, so a heavy load slows you, and the winch stalls if the load is too heavy to reel in ("drive to drag it").
    - Logs sell as soon as they reach the log yard, still on the winch.
  - **Getting in:** E / Square next to the cab; E again gets out (on the driver's side, or wherever there's room). Driving a 7 t machine into someone at more than 2.5 m/s knocks them down.
  - **How it runs:** vehicles, their pose, who drives and which logs are on the winch are sim state (commands, saved, co-op ready). Physics runs on the machine that simulates the vehicle (the driver's in co-op; the host's when parked) and reports its pose. Hooked logs don't collide with their own skidder, so a reeled-in load can't fight the chassis.
  - **Known placeholders / limits:**
    - Box model.
    - (Fixed 2026-12-07) Reversing over your own load passed through it.
    - You can wedge it between trunks in dense forest; reverse out, or use `vehicle.park` to send it home.
    - Standing trees are solid (no pushing small trees over yet).
    - No dust or tyre tracks.
  - **Later (M5):** NPC skidder driver collecting the crew's left logs, skid trails becoming roads, forwarder, trucks.
- 2026-12-06 — **The garage (built, placeholder model).** Producer: a building to buy and store vehicles, a garage with a couple of parking bays and an attached office where vehicles are sold.
  - **Where:** past the Foreman's Office, in line with the other camp buildings and facing camp (yard −24, −2). Open front, so you drive straight out toward the forest. Two bays to start; the bay list is data (`data/vehicles.json` → `garage`), and the shed is built to fit however many bays it lists.
  - **Office = the garage counter of the shop.** Every upgrade now says which shop sells it (`"shop"` in `data/upgrades.json`: `tools` or `garage`). The skidder and its winch upgrades (pull, chokers, cable) moved from the Tool Shed to the garage office, so the Tool Shed stays about hand tools. Same menu, same controls, one place to tune.
  - **Storing:** each vehicle gets a home bay when it's delivered (first free bay; older saves get one on load) and parks there nose out. Its bay is its "send home" spot: `vehicle.park`, and **Fetch** in the garage office for a vehicle that's out (stuck, flipped, left in the woods). Fetch drops the load and is refused while someone is driving it. If every bay is taken, extra vehicles wait on the apron in front.
  - **Claude's notes / open points for the producer:**
    - Fetch is free for now. A small tow fee (scaled by distance) would make leaving the skidder in the woods a choice; easy to add once driving distances are known from playtests.
    - Bays don't limit how many vehicles you can own. Once there's a second vehicle (forwarder), "buy another bay" could be a garage upgrade.
    - The shop menu is still one list per counter. With more vehicles it should get vehicle cards with a preview; that waits for real models.

- 2026-12-06 — **Skidder weight pass + parking brake.** Playtest: acceleration and top speed a bit lower, and it should feel heavier. Wanted a parking brake so it doesn't roll down steep ground.
  - **Heavier:** 11 t instead of 7 t. Springs, dampers and anti-roll bars scaled up with it, so it sits at the same ride height. Steering turns in a little slower (`skidder.steer_rate` 2.0).
  - **Engine like a big diesel:** full pulling force from a standstill (for climbing and hill starts), then limited by power (`skidder.power`, 150 kW), so it pulls hard off the line and then gathers speed slowly. The throttle also takes about 0.7 s to come fully on (`skidder.throttle_rise`); letting off is instant.
  - **Result:** 0 to 20 km/h in about 2.2 s (was 1 s), top speed about 25 km/h (was 34), reverse about 12 km/h. Climbs 15° at about 12 km/h and 21° at about 7 km/h; tops out around 27° unloaded.
  - **Off the gas it holds back on hills** (hydrostatic drive, like a real skidder; `skidder.hill_holdback`): lift off on a slope and it slows to a stop instead of running away, then the parking brake sets. With the gas on, downhill still picks up speed.
  - **Parking brake (automatic):** sets when you're stopped with no gas, when you hold the handbrake at a standstill, and always when nobody is driving. If you jump out while rolling, it brakes to a stop by itself. It holds the skidder where it stopped, like a brake rather than a slowdown, so it doesn't creep. Grip still limits it, so very steep ground (about 45°+) slides. A hard shove (a log hitting it) slides it instead of springing back. Hill start: pressing gas uphill keeps it held until the engine out-pulls the slope, so it doesn't roll back. HUD shows **(P)** while it's set.
  - **Before:** the old "hold" was a weak slowdown that only worked below walking pace. A parked skidder on 20–30° rolled off at 20–40 km/h. Now it stays within a few cm.
  - **Claude's note:** I made the parking brake automatic rather than a toggle key. A separate button would be one more thing to forget, and forgetting it is exactly what loses the skidder down a hill. Easy to add a manual toggle if you'd like one.

- 2026-12-07 — **Winch fix: logs clipping into the skidder and flying around.** Playtest: the log on the winch clipped through the world and the skidder and flew around; you could reel it in too far.
  - **Causes:**
    - The cable was a fixed-stiffness spring (120 kN/m), the same for every log. That's far too stiff for a light piece at 60 physics steps a second, so light logs overshot and got flung.
    - Hooked logs don't collide with their own skidder, so the arch could winch a log into the chassis. Measured: 1.4 m deep when fully reeled, 30–70 cm while driving and reversing.
  - **Fixes:**
    - The cable force scales with the mass being moved: `winch.frequency` 2.5 Hz, `winch.damping_ratio` 0.9 (replacing `winch.stiffness` / `winch.damping`). The same firm, non-bouncy pull for a 100 kg birch or a 700 kg butt log.
    - A keep-out zone around the skidder's body and wheels. Hooked logs are pushed out of it backwards, sideways or up, never forward or into the ground.
    - Reeling stops at 1 m of cable (`winch.min`, was 0.5) or when the choked end reaches the back of the arch; the HUD/info says "fully in".
    - Hooked logs get extra spin damping (`winch.log_spin_damp`) and their sideways swing behind the arch is calmed (`winch.swing_damp`). A safety cap (`winch.max_log_speed`, 12 m/s relative to the skidder) means a log can't be flung whatever happens.
  - **Measured after** (light birch 113 kg, pine 410 kg and 674 kg, and two logs at once; reel in, drive straight, hard turns, reverse into the load): 0 cm inside the skidder, nothing under the ground, logs spin under 2 rad/s and swing up to about 3 m/s in hard turns. `winch.peak` reports these numbers live.

- 2026-12-07 — **Leaf bursts in the distance.** Playtest: while felling, random leaf bursts showed up far away.
  - **Cause:** with a crew working, 84 leaf bursts in 2.5 minutes, 30–65 m away. 47 were branches the world snaps off by itself (crushed under a log, or poking into the ground; a background check), mostly on the crew's logs. 32 were the crew limbing, and 5 were crew trees landing. Each snapped branch played a full burst.
  - **Fix:**
    - Self-snapping branches puff leaves only within 20 m of you, once per check (`fx.world_snap_leaves`).
    - Crew limbing shows leaves only within 30 m (`fx.crew_leaves`).
    - A crew tree landing still shows its crown burst at any distance: one per tree, and it tells you a tree came down over there.
    - Same 2.5 minutes after the fix: 3 bursts (the crew's trees landing). Your own trees look the same up close.
  - `fx.trace_leaves 1` logs every leaf burst with its cause and distance, for checking.

- 2026-12-07 — **Undergrowth at forest edges + trees that bend and get pushed over.** Request: smaller, skinnier trees around forest edges; trees that bend and react to impacts, so a skidder can push down small trees and brush to carve new paths.
  - **New species** (`data/trees.json`, new `role` / `family` fields): `young_pine` and `young_birch` (3–6 m, 7–16 cm across) and `bush` (a 1.3–2.2 m shrub, worth nothing). Existing pine and birch are `role: canopy`.
  - **Map generation:** undergrowth is thickest in a 40 m ring around the camp clearing and along the borders of clearings in the forest (where the patch noise thins out), with a little scattered inside the forest. It only fills slots the canopy left empty, so **existing saves keep exactly the same big trees**; they just gain brush around them. Young trees follow the same birch-low / pine-high rule. Tunables in `data/world.json` (`edgeBand`, `undergrowthEdge`, `undergrowthInside`, `bushShare`, `edgePatch*`, `undergrowthVariants`).
  - **Pushing over (`BrushPusher`):** young trees and shrubs have no solid collider. Instead, each physics frame the game works out how far anything pressing on them bends them:
    - A **skidder** bends a sapling ahead of the blade (or sideways when it only clips it). Past 55° a young tree snaps just above the ground and falls as a small log you can still sell; past 40° a shrub is flattened and gone. Each one pushes back a little (`tree.push_resist`, scales with trunk thickness³), so a thicket slows you a touch while a lone sapling hardly does. Back off before it breaks and it whips back upright.
    - A **player on foot** brushes saplings aside (up to 25°), never breaks them, and walks through shrubs.
    - A **moving log** (a tree you fell, or a log on the winch) snaps the saplings and shrubs it sweeps through.
    - **Canopy trees stay solid.** Driving into one shakes it (`tree.bump_wobble`, thinner trees shake more), and a log hitting a standing tree shakes it too (`tree.log_wobble`).
    - Sim command `CrushTreeCommand` / event `TreeCrushed`, so it's co-op ready. Like the other physics outcomes, in co-op only the host should decide it.
  - **What stays the same:** the crew only fells canopy trees. You can still chop young trees with the axe; shrubs aren't targetable (they'd steal aim from the tree behind them).
  - **Performance:** standing in the edge brush there are about 50 full-tree nodes nearby (was about 10); BrushPusher costs about 0.01 ms per frame. Forest draw calls went from about 550 to 840. Undergrowth is left out of the far forest (too small to see) and uses 2 mesh variants instead of 4. If that's too much on your GPU, `undergrowthVariants: 1` or a lower `undergrowthEdge` brings it down.
  - **Claude's notes / open points for the producer:**
    - The bend is a stiff tilt from the base, not a curve. A real curve needs a bend shader on the shared tree material, which can come with the real Meshy tree assets.
    - Snapped saplings become logs and pile up a little along a new path. If that turns into clutter, they could be flattened like shrubs instead, or rot away after a while.

- 2026-12-07 — **Shrubs ragdoll when run over; grazed shrubs recover; big trees react to hits.** Playtest requests: driving straight over a bush should send it tumbling like a cut branch and then despawn; grazing one should bend it, then let it spring back and recover, like a damage threshold. Hitting big trees, especially at full speed, should shake them and drop some leaves.
  - **Run over (bent past 50°, `tree.bush_break`):** the shrub ragdolls. Its whole mesh becomes a light physics body that pops up, tips over the way it was pushed and is carried along at about the vehicle's speed (`fx.bush_carry`, `fx.bush_pop`). The skidder can bat it again. After 2.5 s (`fx.bush_life`) it shrinks away like a cut branch. At most 10 at once (`fx.max_bushes`). Measured: thrown at 5–7 m/s, tumbles about 7 m, nothing flung.
  - **Grazed (bent less than that):** it takes damage, more the deeper it's bent and the faster you go (`tree.bush_damage`). It only gives way (ragdolls) once the damage adds up to 1, for example by grinding against it. Left alone, it stays drooped in proportion to its damage, then after 1.5 s (`tree.bush_recover_delay`) heals at 25% a second (`tree.bush_recover`) and straightens back up. Measured: clipping a shrub with the side of the skidder at full speed does 0.6 damage and a ~18° droop, and it's fully upright again about 4 s later. `tree.bushes` lists damaged shrubs.
  - **Big trees, hit by a vehicle:** they now visibly sway: about 1° per m/s for a 50 cm trunk, more for thinner trees, at most 12° (`tree.bump_deg`, `tree.bump_max_deg`). Full speed into a mid-size pine sways it about 7°. Before this it was well under 1° and you couldn't see it. From 2 m/s up, leaves are shaken loose from the crown and drift down; more and higher the harder the hit (`tree.bump_leaves_speed`). The driver gets a thud, a camera shake (`tree.bump_shake`) and rumble.
  - **Big trees, hit by a log:** they sway too (`tree.log_wobble`, now in degrees), with leaves on a hard hit.
  - Young trees are unchanged: they still snap past 55° and spring back if you back off sooner.

## Open questions
- Day/night (20 min day + 10 min night): what do woodcutters do at night, and does night change anything for the player?
- Skills per player or per team in co-op (team-wide for now, like upgrades).
- When to scale to the full 8 km world (own chunked heightmap chosen; 8 km at 2 m spacing = 16M heights = 64 MB, may need 4 m spacing far from camp or streamed collision).
- Regrowth: procedural maps + replanting, or map reset + prestige? (Decide before M8.)
- Prestige/reset loop (idea: rewilding/replanting the land unlocks better species).
- Sci-fi tone and the story bridge to it.
- Full factory list beyond the sawmill and furniture factory.
