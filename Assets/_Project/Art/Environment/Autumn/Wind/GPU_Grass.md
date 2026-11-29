# Autumn GPU grass

Editor menu: **ShadowTan → Setup → Art → GPU Grass → Build From Current Grass**.
Use **Toggle GPU Grass** (or disable `Autumn_GPU_Grass/AutumnGpuGrass`) to compare
with the retained `DenseGrass_Root`. No Tripo calls, credits, texture downloads or
third-party assets are required.

## Rendering

- `AutumnGpuGrassSetup.cs` extracts roots from the **current active LOD0 meshes**,
  not the obsolete 2.3 m trail constants. Existing inactive patches stay excluded.
  A deterministic 0.34 m occupancy grid avoids overlapping roots; shuffled roots
  preserve spatial coverage when density decreases. Tufts within 1.3 m of the trail
  edge stay lower (tiger-eye lane, Fix Pass step 2). `Fringe_L/R_NN` patches give a
  ragged edge that spills 0.12–0.45 m onto the trail, lower towards its centre.
- Tuft roots keep ≥ 0.22 m from every bamboo culm surface (culm roots from the
  bamboo meshes via `AutumnTrailStemColliders.Stems`) and are narrower within 0.7 m;
  roots that cannot be nudged clear are dropped.
- Each near tuft is a reusable mesh with fourteen curved, twisted, tapered blades
  (most arch over and hang their tips) and sparse geometric seed heads. Blade edge
  normals lean outwards, so a flat strip shades like a rounded blade. LODs use
  6/3/2 segments and 14/9/5 blades; LOD prefixes share roots and shapes.
- **UV0 is a Vector4**: `x` = blade id + across-blade coordinate, `y` = root-to-tip,
  `zw` = the blade's own root (object XZ). The generated graph widens both custom
  function UV inputs to Vector4 (`WidenUvInputs`).
- `AutumnGpuGrass` submits `Graphics.RenderMeshInstanced` batches of at most 511
  matrices. CPU patch/frustum culling and distance LOD, **not compute/indirect
  GPU culling**. Placement and matrices are cached, not regenerated every frame.
  It renders in Game and Scene views, but skips preview/reflection cameras.
- HDRP Lit Shader Graph, two-sided geometry, real shadows, colored transmission,
  procedural root-to-tip albedo with per-blade tone, midrib, veins and dry blotches.
  No alpha cards or emissive brightening. The generated graph derives from the
  existing `DenseGrassWind.shadergraph`; rebuild after changing the scaffold.
  Shader sources remain in `AutumnGpuGrass.hlsl`.

## Wind

A travelling gust (global `AutumnWind` parameters) leans each tuft downwind; every
blade additionally sways on its own frequency and phase (hashed from its root) and
its tip flutters across the wind, so neighbouring blades never move in lockstep.
Baihu impulses (`AutumnBambooImpulse`) still apply.

## Interaction

- Pushers: the bound `Heroine` and, when active, the tiger (`Baihu`). Each blade is
  rotated around **its own root** away from the pusher and along its travel
  direction, so the grass parts and lies down instead of whole tufts sliding.
- Trail: `TrailSize` = 24 global samples (`_AutumnGrassPushers`,
  `_AutumnGrassPusherForces`; must match `AUTUMN_GRASS_TRAIL`). A sample is left
  every `trailSpacing` metres; its strength holds at `trailHold`, decays with
  `recoverTime` and overshoots like a spring (`springOvershoot`, `springFrequency`)
  as blades stand back up. The oldest samples fade before they are overwritten.
- Interaction only runs in Play Mode and only for tufts within 40 m of the camera.
- Tuning lives on the data asset `Autumn_GPU_Grass` → *Interaction* (all `[Tbd]`).
- Unity caches global array sizes per editor session: after changing `TrailSize`,
  rename the properties or restart the editor.

## Ownership / rollback

Generated mesh, shader, material and placement assets are in
`Location/Generated/GpuGrass/`. The scene owns one new `Autumn_GPU_Grass` object.
The old grass is hidden using temporary `Renderer.forceRenderingOff` overrides;
disabling the component restores their previous values. Source meshes, existing
LOD groups, terrain, bamboo, colliders and other art passes are not rewritten.
Hardware/shader failure leaves the old grass visible.

## Known limits

Tuft topology is shared; variations come from planting, scale, yaw, per-blade
height and shader phase. The trail holds 24 samples (about 19 m at the default
spacing); a long sprint through grass recovers from the far end first. LOD geometry
changes are discrete (no cross-dither). Motion vectors track the camera, not the
previous-frame blade deformation; check temporal shimmer and GPU frame time on
target hardware before increasing density. Instancing must remain enabled on the
generated material.
