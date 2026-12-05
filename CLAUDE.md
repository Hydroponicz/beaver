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
- Claude cannot run Godot in its environment: the producer runs builds and reports errors and how things feel. Make every gameplay value tunable live from the debug console.

## Engineering rules (non-negotiable)
1. **Simulation and presentation stay separate.** Game state and rules live in plain C# (`src/Sim/`) with no node references. Godot nodes only render state and send input/commands. This enables co-op, tests and performance.
2. **Co-op aware from day one.** Every state change goes through a command/event, so it can later be sent over the network. Single-player = host with one local player. No hard player cap in code (design and test for 4, aim for 8).
3. **No node per tree.** Trees are data in arrays, drawn with MultiMesh. Only trees being interacted with become full nodes with physics.
4. **Every feature registers debug console commands** (spawn, give, set, toggle, inspect). Every tunable value is exposed as a console variable.
5. **Controller-first UI.** Every screen must work with a gamepad (focus navigation, device-specific button prompts) from the moment it is created. Input only goes through the Input Map, never hardcoded keys.
6. **Data-driven content.** Tools, upgrades, machines, recipes and prices live in data (Godot Resources/JSON), not hardcoded.
7. **Profile early.** Each major system reports its per-frame cost to the debug overlay.
8. Code style: standard C# conventions (PascalCase types/methods, _camelCase private fields), nullable enabled, small focused classes.

## Docs
- `docs/DESIGN.md` — pillars, core loop, progression, decisions log, open questions.
- `docs/ART_GUIDE.md` — Meshy style prompt, palette, asset specs, Blender pipeline.
- `docs/CHOPPING.md` — technical design of the tree chopping/notching system.
