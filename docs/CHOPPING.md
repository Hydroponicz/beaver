# Chopping System — Technical Design

Goal: the most satisfying tree chopping in the genre. Deep, visible notches that
follow where you actually hit, chips flying, real felling technique, heavy satisfying falls.

## Procedural trunk with a cut grid
- The trunk mesh is built from stacked rings (height bands × angular sectors).
- Each trunk stores a **cut-depth grid**: for every (height band, angle sector), how deep the wood has been cut.
- An axe hit at a world position becomes a (height, angle) hit. It carves a wedge-shaped depth profile into nearby grid cells; deeper in the center, falloff at the edges.
- Only the affected ring vertices are rebuilt. Cut faces get fresh-wood / heartwood vertex colors, so the notch reads clearly against the bark.
- Hits that land close together deepen one notch. Scattered hits make messy, shallow cuts. **Accuracy is rewarded.**

## Philosophy: fun over realism (agreed 2026-12-05)
Realistic notching is the *look*, not a test. The priority is a fun, juicy fall with great
feedback. Felling technique is a light, optional skill layer: the notch side steers the fall,
but the game is generous. Players should never feel punished or slowed down by realism.

## Felling (real technique, simplified)
- **Face notch** on the side you want the tree to fall toward.
- **Back cut** on the opposite side, slightly higher.
- The uncut wood between them is the **hinge**. When the remaining cross-section drops below a threshold, the tree falls; the notch position decides the direction.
- Poor technique still works but falls less predictably (possibly onto something you didn't want hit).
- Early saplings need only a few hits; large trees need proper notching. Tune for speed: satisfying, never slow.

## Feedback ("juice") checklist
- Hit-stop (a few ms freeze on impact), camera kick, axe bounce
- Chip particles (small GPU mesh chips) + occasional larger physics chunks that despawn
- Bark flakes, sawdust puffs, leaf shake at the crown on every hit
- Layered sounds: impact, wood crack, creaking as the hinge weakens, crash on landing
- Controller rumble (strength scales with hit quality); PS5 haptics/triggers later via Steam Input if feasible
- Floating numbers / hit-quality feedback (subtle, toggleable)
- Trunk sways more as it weakens; groan before the fall; heavy ground impact with dust and camera shake

## After the fall
- **Limbing (built):** a tree's crown *is* its branches (`Branches.cs`, generated from the seed; only cut indices are stored). Pines: whorls of 3 branches, each a wedge of a tier, so 3 make one cone layer. Birches: a spiral of branches with round tufts. Plus a top tuft.
  - One hit per branch (`LimbCommand`, felled trees only). The branch pops off as debris with a leaf burst; `PieceLimbed` fires when a log has none left.
  - Branch hitboxes are aim-only `Area3D`s shaped like the visible branch (convex hull, ×`tree.branch_hitbox`). As physics shapes they acted like stilts and logs balanced on them butt-up, so felled trees lie on the ground.
  - When a felled log settles, branches pointing into the ground (`tree.snap_down`) snap off (world command, leaf burst). They'd be unreachable otherwise, and it trims limbing by ~a third.
  - On top of that, any branch whose wood or leaf tuft pokes into the terrain snaps off (`tree.bury_snap`, `tree.bury_depth`, checked every `tree.bury_interval` s against the heightfield). This covers slopes, logs that roll later and logs being dragged. `tree.buried` lists any branch still in the ground (should be none).
  - Unlimbed logs will still sell, at a lower price (M2 economy).
- **Bucking:** cut the trunk into logs. Uses the same cut-grid system along the trunk's length.
- Logs become simple physics objects / sim items for carrying, skidding and trucking.

## Chainsaw
Same cut grid, but continuous: a thin, smooth kerf that advances while held, with
sawdust streams and engine-load audio. It should feel completely different from the
axe's chunky chipping.

As built (M3, `src/Tools/ChainsawTool.cs`):
- Hold the button on a trunk: every `saw.interval` (0.08 s) the saw sends a `ChopCommand` with `Saw: true`. The sim cuts a thin kerf (`chop.saw_kerf` 0.035 m, `chop.saw_widen` 0.1) instead of an axe notch. Depth per second = `saw.rate` (0.2 m/s) × Sharper Chain ÷ wood hardness. Slow frames fold the missed passes into one command (up to 4), so the cut speed doesn't depend on frame rate.
- The aim has to rest on one spot for `saw.settle` (0.25 s) before the chain bites, so sweeping the aim (or walking along a log) doesn't leave cuts everywhere.
- Felling follows the same rules as the axe: a face cut and then a back cut drops it where you choose; or saw from one side until the weakest cross-section is below `chop.fell_threshold`.
- **Auto-limbing:** while held, the nearest uncut branch on a lying log within `saw.limb_radius` (2.4 m, measured to where it leaves the trunk, not behind you) is cut every `saw.limb_interval` (0.07 s) with the normal `LimbCommand`. Aiming straight at a branch cuts that one.
- **Limbing never cuts the log** (`saw.protect_unlimbed`): a lying log with branches left is only limbed by the trigger, never sawn. Hold Aim (Secondary: RMB / L2) as well to saw through it anyway. Once it's limbed, the trigger saws it (bucking). The trunk marker hides while the log is protected.
- `TreeHit.Saw` tells the presentation layer: fine pale sawdust every other pass, no chop sound or flying chunks, a tiny wobble/impulse. The engine is a synthesized seamless loop whose pitch follows idle / revving / cutting (with a little bog-down jitter).
- Movement while cutting 60%, while limbing 100%. The player turns to face the camera, as with the axe.

## Performance
- Only actively chopped trees (and recently felled logs) are full nodes with dynamic meshes; everything else is MultiMesh.
- Mesh rebuild is localized to affected rings; trunk meshes stay small (low-poly).
- Particle pools, capped physics chunks, short lifetimes.

## Co-op
Hits are sent as events (tree id, height, angle, force, tool). Deformation is
deterministic, so every machine reproduces the same notch. The host decides when a tree falls
and its fall parameters; everyone else plays the fall.

## As built (M1)
- **Grid:** `TrunkGrid` = 5 cm height bands × 16 sectors, storing the remaining radius per cell (`src/Sim/Trees/`, pure C#).
- **A hit** is a flat chord cut at (height, angle) with a V profile that widens as it deepens (`chop.notch_height`, `chop.notch_widen`). Bite = `chop.bite` × power ÷ species hardness × quality bonus. One side can cut at most 95% of the radius.
- **Hit quality:** *Clean* = into your existing notch within `chop.clean_angle`° (×`chop.clean_bonus`); *Back cut* = opposite the notch (×`chop.backcut_bonus`).
- **Face notch:** the first side cut deeper than `chop.face_depth` × radius. It sets the fall direction.
- **Fell rule:** the tree falls when the weakest band's remaining cross-section drops below `chop.fell_threshold` (0.58), **or** on hinge release: face notch plus a back cut ≥ `chop.backcut_fell_depth` × radius. Chopping only one side therefore drops the tree **toward you** (you made the notch on your side). That is the light skill lesson.
- **Directed fell / back cut:** a hit at least `chop.backcut_angle` (100°) around the trunk from the notch is a back cut (bonus), and a fell caused by one counts as proper technique. 100°, not 180°, because third-person aim rarely lands exactly opposite (a real run landed at 111°) (`TreeFelled.Directed`), whichever rule triggered. Unit-tested for back cuts above, level with and below the notch.
- **Felling** splits the trunk into a stump and a log at the cut band. The log is a `RigidBody3D` held by a hinge joint that tears at `tree.hinge_break`°.
- **Bucking:** chopping a log until an interior band is below `chop.buck_threshold` splits it, as long as both halves are ≥ `chop.min_log_bands` bands (30 cm).
- **Determinism:** all of the above is in the sim, so co-op peers get identical results. The physics of the fall is presentation only.
- **Not yet:** logs persisting across save/load (M2), chainsaw (M3), real sounds (current sounds are synthesized placeholders).


## Felling guide and hints (built)
- `FellingGuide`: spray-paint style. Aiming at an un-notched tree shows a faint arrow toward you ("notch here, it falls this way"). After the face notch: a solid arrow as long as the tree (where it lands) and a blue paint line on the back of the trunk, just above the notch ("back cut here").
- Setting `guide.felling`: 0 off / 1 until learned (default: hides after `guide.learn_target` = 3 directed fells) / 2 always. Per player, not a difficulty mode. When it retires itself, a hint says so and how to turn it back on (playtest: the line "disappeared" with no explanation).
- First-time hints (`data/hints.json`, shown once each): chop, notch, fell_toward / fell_directed, limb, limbed. A hint with `until` stays until the player does it (notch hint until the tree falls, limb hint until the first branch is cut); others stay long enough to read. Never cut short by newer hints (playtest: boxes were skipped/invisible).
