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
- **Limbing:** branches are separate pieces chopped off the fallen trunk.
- **Bucking:** cut the trunk into logs. Uses the same cut-grid system along the trunk's length.
- Logs become simple physics objects / sim items for carrying, skidding and trucking.

## Chainsaw
Same cut grid, but continuous: a thin, smooth kerf that advances while held, with
sawdust streams and engine-load audio. It should feel completely different from the
axe's chunky chipping.

## Performance
- Only actively chopped trees (and recently felled logs) are full nodes with dynamic meshes; everything else is MultiMesh.
- Mesh rebuild is localized to affected rings; trunk meshes stay small (low-poly).
- Particle pools, capped physics chunks, short lifetimes.

## Co-op
Hits are sent as events (tree id, height, angle, force, tool). Deformation is
deterministic, so every machine reproduces the same notch. The host decides when a tree falls
and its fall parameters; everyone else plays the fall.

## Console commands (planned)
`tree.spawn <species>`, `tree.reset`, `chop.hitstop <s>`, `chop.depth <m>`,
`chop.falloff <x>`, `chop.chips <n>`, `chop.showgrid` (debug overlay of the cut grid),
`tree.fell` (instant fall), `tree.hinge <threshold>`.
