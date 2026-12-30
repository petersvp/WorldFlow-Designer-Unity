# WorldFlow Terrain3D handover

This note comes from conversation history alone. It records source changes and user observations. Check current source before editing because the user also edits the project. Follow the project AGENTS.md. Keep the next pass source-only unless explicitly asked to run something. The user handles Unity compilation and testing.

## What the artist should experience

**Edit the terrain and see the result immediately.** WorldFlow is primarily an edit-time tool. Bake and Live are temporary debugging controls. Neither belongs in the finished artist-facing toolbar. The artist should never have to select a rendering path, start a bake, or stop a preview to see changes. Generated MeshFilters still matter for persistent output.

The next task is to make that interaction fast and automatic. Removing the buttons alone would leave the underlying problem unsolved.

## Repro and evidence

- Move a single ImageHeightfieldLayer on a Geometry Clipmaps terrain without pressing Bake. The user saw Background Tasks applying individual chunks and reaching only 2% while they wrote a message. Earlier clipmap generation had felt instant.
- The original editor path submitted one chunk, waited for vertices, then waited for indices. A later pass grouped heightfield chunks and started transfers together. The user still found it too slow after batching.
- The latest change raised the estimated terrain GPU working budget to 1 GiB. No performance result was reported after that change. The previous 128 MiB cap applied only to Live. Heightfield baking had a separate 256K sample limit and density had a 64 MiB output retry threshold.
- The 1 GiB target is per working set, not a global memory ceiling. It does not bound CPU readback copies, retained Unity meshes or concurrent terrain objects. Larger batches can increase time to first visible change. Avoid another blind budget increase.

## Current paths to inspect first

Paths are relative to Packages/com.pidev.worldflow.

| File | Relevant behavior from this thread |
|---|---|
| Editor/Terrain3D/TerrainBakeQueue.cs | EditorApplication.update drives an iterator on the main thread. A 5 ms application budget is checked between steps. A GPU wait yields until another tick. Edit and camera delays, Undo, asset changes, old/new layer footprints and camera tracking live here. |
| Terrain3D/TerrainFieldObject.cs and TerrainFieldObject.Chunks.cs | RequestMeshing records global or local dirtiness. BakeSteps owns chunk output and cancellation. DrawPreview uses a separate resident mesher. |
| Editor/Terrain3D/TerrainLivePreview.cs and Editor/WorldFlowTool/WorldFlowOverlay.cs | Temporary Live and Bake UI. Live uses the active SceneView camera, hides baked renderers during that camera's draw and defers automatic baking until preview exit. It is selection-dependent. |
| Terrain3D/UniformGridMesher.cs and UniformGridMesher.Clipmaps.cs | Layout, full-invalidation conditions, patch scheduling, field evaluation, resident drawing and clipmap sample reuse. Check whether camera motion or changed origin promotes local edits to full rebuilds. |
| Terrain3D/HeightfieldChunkBake.cs | Groups patches by output key, prioritizes camera/brush, batches GPU work, reads vertices and indices, applies each MeshFilter. ADT refinement remains separate. |
| Terrain3D/UniformGrid.shader | WorldFlowHeightDisplacement tag. Eligible single-material, fixed-topology local edits update a per-chunk height/normal texture after vertex readback. This still incurs GPU-to-CPU traffic. |
| Terrain3D/DensityLayout.cs, DensityBatches.cs, DensityMesher.cs, TerrainMesher.Scheduling.cs | Deferred volume traversal, window-local LODs, count/emit, output retries, async transfers and incremental vertex welding on a worker. |
| Terrain3D/TerrainFieldObject.Dynamic.cs | Runtime Dynamic input tracking. Keep runtime behavior separate from automatic editor feedback. |

## Suggested next pass

1. Trace one image move from old/new footprint through RequestMeshing, Generate, Schedule and display. Record why a full rebuild occurred, how many keys were requested, dispatched and applied, readback bytes, main-thread costs and time to first visible update. Separate GPU waiting from CPU work. Keep diagnostics out of the artist UI.
2. Use the existing resident Uniform Grid and Geometry Clipmaps path automatically where supported. Refresh visible dirty patches immediately and reuse clean samples and topology. Avoid a full GPU readback and Unity mesh conversion on the interaction path. Keep a working fallback for incompatible materials, clipping, Camera Arc and nonresident modes.
3. Coalesce edits while dragging. Preserve the union of old and new affected areas plus normal/seam halos. Give the newest edit priority and prevent older in-flight results from overwriting newer geometry. Camera movement should not continuously restart unrelated work.
4. Reconcile persistent MeshFilters automatically in the background. Separate display latency from completion of all outputs. Keep existing geometry visible until its replacement is ready. Ensure cancellation, reload, Undo, scene changes and play transitions restore visibility and release owned resources.
5. Once automatic feedback and persistence work together, remove the public Bake and Live controls. Preserve internal debugging entry points if useful.

The iterator is a scheduler, not a worker thread. Pure data processing can run on workers. Keep Unity object creation, renderer changes and GPU submission on their supported thread. Investigate actual waits before introducing more threads.

## Constraints and other outstanding work

- Exact local terrain bounds and hard clipping. No visible chunk-window domain. MeshFilter output belongs under [Meshes]/C(x,y,z), with fractional Cs names for subdivisions. Preserve localized updates and neighbor seams.
- Active SceneView or focused Game camera drives priority. Respect pinned transforms and pinned cameras. Camera Arc currently relies on clipped bakes. Live currently supports only compatible Uniform Grid and Geometry Clipmaps configurations.
- Verify QuadTree and CBT on D3D11. Earlier failures included invalid buffer views, zero indices and a misplaced Bisector dependency. Source fixes were made. Successful Unity results were not confirmed in this thread.
- Check dense volume memory and seams, exact cuts, brush edits during regeneration, displacement persistence and preview cleanup. A single unusually complex output can still be expensive.
- Lower priority items include automatic POI-based LOD maps, TileVox image/noise layers and partial face matching. See TERRAIN3D-PLAN.txt for the broader checklist. [OK] records implementation, not user verification.

Keep progress reports short. After a checklist pass, state what changed, what remains uncertain and what is likely next. The user is conserving usage.
