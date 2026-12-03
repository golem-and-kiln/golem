---
dewey_code: "321"
game_id: "shared"
shelf_tier: "300"
doc_kind: "engine_spec"
domain_id: "scene_renderer"
title: "321 — Silden Argon Engine DirectX 9 Renderer, Shadow Cascades, Deferred Projectors & FXC Shaders"
summary: "Complete rendering specification across Argon 5 and Argon 5.1: ERenderer frame passes, 4-cascade shadow mapping & dof.fxc <29m cutoff, Light Pre-Pass deferred spotlight shadows, volumetric light cones, and decoupled world/weapon Hor+ FOV."
tags:
  - "Silden"
  - "Argon-Engine"
  - "Argon-5"
  - "Argon-5.1"
  - "Direct3D-9"
  - "HLSL-FXC"
  - "#shadow-cascade-texel-snap"
  - "#deferred-projector-shadow"
  - "#decoupled-viewmodel-fov"
---

# 321 — Silden Argon Engine DirectX 9 Renderer, Shadow Cascades & Shader Pipeline

## Chapter 1 — Frame Dispatch, Frustum & Decoupled World vs. Viewmodel Projection

`ERenderer::RenderFrame` drives multi-pass Direct3D 9 rendering across `ED3DDeviceMgr`, `EShaderMgr`, `CMeshEffectMgr`, and `CPostProcessHDR`:
- **Aspect Ratio & Viewmodel Clipping Contract**: Vanilla `CCamera` couples horizontal/vertical projection and shares `znear` across world geometry and first-person `!bronie` weapon meshes. Decoupling world Hor+ FOV from first-person weapon projection (with clamped viewmodel `znear`) prevents wide-FOV barrel stretching and wall clipping.

## Chapter 2 — 4-Cascade Directional Sun Shadows & `fx\dof.fxc` Sphere Contract

- `EShadowMapMgr` (`UpdateCascadeLightViewProjMatrices`) + `EScene::RenderShadowMapSlice` render 4 orthographic directional shadow cascades.
- **Shader Cutoff Invariant**: `fx\dof.fxc` samples Cascade 0 strictly inside `< 29.0m` (`Cascade0_Sphere = 58m`). Sizing Cascade 0 to `68m` (`~1.66 cm/texel`), snapping light-space origins to exact shadow-texel increments (eliminating sub-texel swimming during camera translation), centering the light vector on `CameraPos`, and invalidating cached shadow slices when `CObjectMgr` streams props eliminates shadow pop-in and shimmer.

## Chapter 3 — Argon 5.1 Light Pre-Pass Deferred Projectors, Volumetrics & Post-Process

In *Chernobyl Underground* (`Argon 5.1`), Silden expanded `CMeshEffectMgr` and `CPostProcessHDR`:
- **4 Dynamic Shadow-Casting Projectors**: `SelectActiveShadowProjectors` (`0x00426F26`, refreshed every `0.2s` after `GatherProjectorShadowCasters` `0x00426D66`) renders `ProjShadow` + `ProjSkinMeshShadow` via `Depth.fxc` into 4 depth targets (`RenderProjectorShadowMap` `0x00428707`), composited in `CPostProcessHDR::RenderDeferredProjectorsAndShadows` (`0x004B69F0`).
- **64 Volumetric Light Cones**: `BuildProjectorLightTrailVB` (`0x00427106`) + `RenderProjectorVolumetricLightTrails` (`0x00427775`) render `RayOfLight` spotlight shafts alongside separable auto-focus DoF (`0x004B9A0E` / `0x004BA2E6`) and `FinalCombine` SSAO (`0x004BC902`).
