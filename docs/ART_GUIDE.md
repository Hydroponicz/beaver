# Art Guide

## Style
Stylized low-poly: chunky simplified shapes, flat or softly shaded faces, slightly
exaggerated proportions, muted natural palette with warm accent colors. Readable
silhouettes from a distance. No photorealism, no fine noise or grime.

### Proposed direction: "Warm Timberland" (awaiting producer test batch)
- **Geometry:** faceted low-poly, visible flat faces. Chunky, slightly toy-like proportions for
  machines and characters (bigger wheels, cabs and hands), but grounded, not cartoony.
- **Textures:** flat color blocks only. No painted detail, no baked lighting or shadows, no PBR
  detail maps. Our lighting and atmosphere (sun, fog, sunsets, dust) do the mood work.
  This also lets our procedural trees match Meshy assets exactly.
- **Palette:** muted naturals (moss greens, bark browns, warm fresh-wood tan) + one strong
  accent for machines (orange-yellow). Sci-fi tier introduces cool teal/white accents later.
- **Why:** reads well from far away (important for the tycoon camera and many trees), is cheap to
  render, hides AI-generation inconsistencies better than detailed styles, and ages well.
- **Test batch before committing:** axe, lumberjack character, log truck, small sawmill building.
  Claude cleans them and drops them into the test world next to placeholder trees, then we decide.

## Meshy style prompt (reuse for EVERY asset)
Replace `[SUBJECT]` only. Keep everything else identical so assets match.

**Prompt:**
```
Stylized low-poly 3D game asset of [SUBJECT]. Chunky simplified proportions,
slightly exaggerated shapes, clean flat-shaded faces, large readable flat color blocks,
muted natural colors with warm accents, minimal surface detail, no baked lighting,
no text, no logos, single object, centered, neutral pose, game-ready.
```

**Negative prompt:**
```
photorealistic, realistic, high detail, noisy texture, grime, scratches, baked shadows,
ambient occlusion, gradients, text, logos, brand names, multiple objects, background,
ground plane
```

**Meshy settings:** use the low-poly / target-polycount option where available. Turn off
PBR/detail maps if offered (we only want base color). Symmetry on for characters and vehicles.
For best consistency, make one "style reference" image and use image-to-3D with it, or
reuse the exact text prompt above.
Record the exact art style and settings used here once chosen, so we never drift:
- Art style: _TBD_
- Target polycount: see budgets below
- Topology: _TBD_ (quad or triangle)

### Machinery note
Forestry machines and trucks must use **our own fictional brand and color scheme**.
Never prompt real brands (e.g. no "John Deere", "Ponsse", "Komatsu", "Tigercat",
"Kenworth"), and remove any brand-like markings during cleanup. Our machine
livery: _TBD with producer_ (proposal: warm orange-yellow body, dark charcoal chassis).

## Palette (draft — tune once first assets exist)
| Use | Hex |
|---|---|
| Bark dark | `#4A3426` |
| Bark light | `#7A5A40` |
| Fresh wood (cut face) | `#E8C48A` |
| Heartwood | `#C98F4F` |
| Foliage dark | `#2F5A3A` |
| Foliage light | `#5E8C4A` |
| Ground / dirt | `#6B5A44` |
| Grass | `#7A9A52` |
| Machine body | `#E0A030` |
| Machine chassis | `#2E2E33` |
| UI accent | `#F2B544` |

## Asset specs
- Format: `.glb`, one asset per file.
- Scale: **1 unit = 1 meter**, real-world sizes.
- Orientation: Y up, front faces -Z (Godot forward). Claude fixes this in cleanup.
- Pivot: bottom center (tools: at the grip; vehicles: ground level, center).
- One material per asset where possible; textures 1024² (large machines/buildings up to 2048²).

| Asset type | Triangle budget |
|---|---|
| Small prop | 50 – 800 |
| Hand tool (axe, chainsaw) | 300 – 1,500 |
| Character | 3,000 – 8,000 |
| Small vehicle | 5,000 – 15,000 |
| Large machine | 10,000 – 25,000 |
| Building | 2,000 – 10,000 |

## Pipeline
1. Producer generates in Meshy with the style prompt → commits the raw `.glb` to `art_source/meshy/<category>/`.
2. Claude runs Blender cleanup (headless, scripted):
   - apply transforms, fix scale, orientation and pivot
   - merge duplicate vertices, recalculate normals, remove loose/hidden geometry
   - decimate to the triangle budget, generate LODs for large assets
   - fix materials and texture sizes
   - render preview images for review
3. Cleaned asset goes to `assets/models/<category>/` for Godot to import.
4. Claude reports anything scripted cleanup can't fix (bad hands, broken rigs, melted details) so the producer can regenerate.

## Trees
Procedurally generated in code (not Meshy) so they can be notched, split, felled,
limbed and bucked, with variety and cheap distant versions. See `CHOPPING.md`.
