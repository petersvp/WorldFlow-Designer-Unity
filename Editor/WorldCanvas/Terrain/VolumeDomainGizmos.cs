using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    static class VolumeDomainGizmos
    {
        [DrawGizmo(GizmoType.Selected | GizmoType.Active)]
        static void DrawDensity(DensityFieldObject owner, GizmoType type) =>
            Draw(owner.transform, owner.densityFieldSettings);

        [DrawGizmo(GizmoType.Selected | GizmoType.Active)]
        static void DrawContour(DualContouringObject owner, GizmoType type) =>
            Draw(owner.transform, owner.dualContouringSettings);

        static void Draw(Transform terrain, VolumeFieldSettings settings)
        {
            if (settings == null) return;
            using (new Handles.DrawingScope(Color.yellow, terrain.localToWorldMatrix))
                Handles.DrawWireCube(settings.terrainBounds.center, settings.terrainBounds.size);
        }
    }
}
