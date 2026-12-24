# WorldFlow Terrain Layer Blend Modes

Layers compose in hierarchy order. `A` is the accumulated underlying field, `B` is the current layer value, and `m` is spatial influence (0…1), `t` is an operation-specific blend weight (0…1), and `w = m * t` where interpolation is applicable. Outside a layer's influence, preserve `A`.

## Heightfield

Heights are scalar elevations in the domain's height units. Blend before meshing.

| Mode | Operation | Purpose |
|---|---|---|
| Replace | `lerp(A, B, w)` | Absolute elevation, flattening, heightmap replacement. |
| Add | `A + B * w` | Hills, noise, displacement. |
| Subtract | `A - B * w` | Valleys, excavation. |
| Multiply | `lerp(A, A * B, w)` | Elevation modulation; B is a dimensionless factor. |
| Divide | `lerp(A, A / B, w)` | Inverse modulation; guard against zero divisors. |
| Min | `lerp(A, min(A, B), w)` | Lower terrain to a target elevation. |
| Max | `lerp(A, max(A, B), w)` | Raise terrain to a target elevation. |
| SmoothMin | `lerp(A, smin(A, B, k), w)` | Rounded transitions when lowering terrain. |
| SmoothMax | `lerp(A, smax(A, B, k), w)` | Rounded transitions when raising terrain. |
| Difference | `lerp(A, abs(A - B), w)` | Absolute elevation difference, procedural effects. |

`k` is the smoothing width in height units. Height scale and offset may transform the layer before blending. Erosion, terracing, neighborhood smoothing and slope-dependent modification are layer processors rather than pointwise blend modes.

Heightfield layers use one stored `alpha` for Replace, Add, Subtract, Multiply, Divide, Min, Max and Difference. It interpolates toward the result for result-interpolation modes and scales the contribution for Add and Subtract. SmoothMin and SmoothMax use `smoothness` as their primary blend parameter; their spatial influence is `m`.

## Density field

Density is normalized to -1…1 with a fixed zero isosurface. The formulas below assume positive means solid; confirm the framework's sign convention and reverse CSG min/max operations if negative means solid. Normalized density is not necessarily a signed distance.

### CSG modes

The table defines the full-strength result `R`. The density layer's `alpha` has one meaning across modes: it controls how much of the selected operation contributes. Let `w = alpha * m`. Replace and all CSG modes use `lerp(A, R, w)`. For hard CSG, alpha 1 at full spatial influence gives the full Boolean field result; alpha below 1 or a fractional spatial influence interpolates the field and is not exact Boolean geometry. Smooth CSG uses `k` as its independent transition-width control, then applies the same alpha and spatial influence interpolation.

| Mode | Full-strength result R | Purpose |
|---|---|---|
| Replace | `B` | Replace the underlying density. |
| Union | `max(A, B)` | Combine solids. |
| Intersection | `min(A, B)` | Retain overlapping solids. |
| Difference | `min(A, -B)` | Carve B from A. |
| ExclusiveOr | `max(min(A, -B), min(-A, B))` | Retain non-overlapping solid regions. |
| SmoothUnion | `smax(A, B, k)` | Rounded solid merging. |
| SmoothIntersection | `smin(A, B, k)` | Rounded intersections. |
| SmoothDifference | `smin(A, -B, k)` | Rounded excavation. |

### Arithmetic modes

| Mode | Operation | Purpose |
|---|---|---|
| Add | `A + B * alpha * m` | Density accumulation and sculpting. |
| Subtract | `A - B * alpha * m` | Density reduction and sculpting. |
| Multiply | `lerp(A, A * B, alpha * m)` | Procedural modulation; signed factors can invert occupancy. |

For Replace, `alpha` interpolates from `A` to `B`. For Union, Intersection, Difference and ExclusiveOr, it interpolates from `A` to the corresponding full-strength result `R`. For SmoothUnion, SmoothIntersection and SmoothDifference, it interpolates from `A` to the smooth result; `smoothness` remains a separate `k` value. Add and Subtract scale the signed contribution by alpha. Multiply interpolates from `A` to `A * B`.

Clamp composed density to -1…1. A smoothing width `k` operates in density units unless the underlying fields preserve distance semantics; it is not automatically a world-space radius.

## Dual Contouring / Hermite data

Hermite data contains surface intersections and normals, with occupancy/sign information required for connectivity. Do not treat Hermite samples as scalar densities or blindly interpolate unrelated intersections.

| Mode | Semantics |
|---|---|
| Replace | Replace underlying surface constraints and occupancy within the layer's influence. |
| Union | Combine solid regions and retain valid boundary intersections. |
| Intersection | Retain the boundary of overlapping solid regions. |
| Difference | Carve the layer volume; reverse normals on contributing cavity surfaces. |
| ExclusiveOr | Retain boundaries of non-overlapping solid regions. |
| SmoothUnion | Compose smooth implicit fields and regenerate Hermite intersections and normals. |
| SmoothIntersection | Compose smooth implicit fields and regenerate Hermite intersections and normals. |
| SmoothDifference | Compose smooth implicit fields and regenerate Hermite intersections and normals. |
| MergeConstraints | Combine compatible Hermite constraints for weighted QEF solving. Does not perform CSG or resolve topology. |

For implicit-field layers, compose the scalar field first, then derive Hermite edge intersections and normals from the composed field. Native Hermite layers may supply explicit feature constraints; direct Boolean composition requires sufficient occupancy and intersection information. If that information is unavailable, do not pretend QEF merging implements CSG.

## Shared HLSL smooth operators

One suitable polynomial smooth minimum/maximum implementation:

```hlsl
float SmoothMin(float a, float b, float k)
{
    if (k <= 0.0) return min(a, b);
    float h = saturate(0.5 + 0.5 * (b - a) / k);
    return lerp(b, a, h) - k * h * (1.0 - h);
}

float SmoothMax(float a, float b, float k)
{
    return -SmoothMin(-a, -b, k);
}
```

## Inspector and layer API

The Canvas tree header exposes a blend-mode selector and one context-sensitive primary-parameter control for the selected layer. Its compact control is presented as Alpha, but maps to the backing field relevant to that mode: Heightfield alpha except smooth modes, DensityField alpha except smooth CSG modes, and Hermite smoothness or constraint weight for those respective modes. Smoothness remains a separate stored field and is preserved when another mode is selected. Hermite hard CSG and Replace have no scalar control.

| Representation / mode | Inspector control | Parameter semantics | Suggested default |
|---|---|---|---|
| Heightfield Replace, Multiply, Divide, Min, Max, Difference | Alpha | `t` in 0…1; interpolate toward the operation result | 1 |
| Heightfield Add, Subtract | Alpha | `t` in 0…1; scale elevation contribution | 1 |
| Heightfield SmoothMin, SmoothMax | Smoothness | `k >= 0`, elevation units; use `w = m` | 0 |
| Density Replace | Alpha | Interpolation from A to B by `alpha * m` | 1 |
| Density Union, Intersection, Difference, ExclusiveOr | Alpha | Interpolation from A to the full-strength CSG result by `alpha * m`; lower alpha is field interpolation, not exact Boolean geometry | 1 |
| Density Add, Subtract | Alpha | Scale the signed contribution by `alpha * m` | 1 |
| Density Multiply | Alpha | Interpolation from A to `A * B` by `alpha * m` | 1 |
| Density SmoothUnion, SmoothIntersection, SmoothDifference | Alpha and Smoothness | Alpha interpolates to the smooth result by `alpha * m`; `k >= 0` is the smoothing width in density units unless distance semantics are guaranteed | Alpha 1, smoothness 0 |
| Implicit Hermite hard CSG | None | Exact Boolean at full spatial influence | — |
| Implicit Hermite smooth CSG | Smoothness | `k >= 0`, density units unless distance semantics are guaranteed | 0 |
| Native Hermite Replace | None | Replace valid constraints and occupancy; no arbitrary interpolation | — |
| Native Hermite MergeConstraints | Constraint Weight | Nonnegative relative QEF contribution | 1 |

Defaults and slider limits are proposed UI defaults, not algorithmic limits. Smoothness zero gives the corresponding hard operation. Use an editable numeric field where a meaningful finite slider maximum is not established. Height scale/offset are layer data transforms, not blend controls. Spatial masks/falloff remain independent of the selected mode. For native Hermite CSG, expose only operations supported by the available occupancy/intersection contract; fractional masks require an implicit representation or an explicitly defined native operation.

## Mesher contract

- Evaluate layers in the existing hierarchy order, using the same composition semantics for standalone terrain objects and TerrainIntegrator.
- Distinguish missing coverage from a valid zero sample. Missing coverage and zero spatial influence preserve A. Initialize the stack explicitly; no single initial scalar is neutral for every operation.
- Apply layer transforms before composition. Clamp density after each layer composition to -1…1; do not clamp heights. Use a consistent guarded Divide policy (preserve A when the divisor is near zero).
- For heightfield smooth modes use `w = m`; for density modes, including smooth CSG, use the operation-specific alpha semantics above and apply alpha only once.
- Evaluate the composed field before extracting geometry. Use consistent coordinates, layer order, masks and sampling across chunks and LODs, for both GPU-resident rendering and mesh readback.
- Derive normals from the composed field, not by blindly blending source normals. For implicit Hermite extraction, derive edge crossings and normals after composition.
- For native Hermite constraint merging, weight each squared plane residual by its nonnegative constraint weight (equivalently scale the least-squares row and right-hand side by the square root of the weight). Merge only compatible constraints; preserve occupancy and connectivity separately.
- Share volumetric CSG semantics between DensityField and DualContouring. Keep arithmetic density and native Hermite constraint modes representation-specific.
- A fractional mask on scalar CSG interpolates the field and can move the zero surface; it is not geometric Boolean clipping. Keep this distinct from terrain clipping settings.

Confirm the existing sign convention, layer initialization, hierarchy ordering and native Hermite contracts against the project. Positive-inside is assumed in this document. Reuse existing APIs; this specification does not require redesigning field infrastructure or prescribe implementation order.
