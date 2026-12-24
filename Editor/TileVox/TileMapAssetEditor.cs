using PiDev.TileVox;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor.TileVox
{
    [CustomEditor(typeof(TileMapAsset))]
    public class TileMapAssetEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            TileMapAsset map = (TileMapAsset)target;
            TilemapEditor.InitializeAppearanceTheme(map);
            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck()) TilemapEditor.RefreshPreviewMaterials(map);

            if (!GUILayout.Button("Set Colors from Theme")) return;
            Undo.RecordObject(map, "Set Tile Map Colors from Theme");
            if (map.appearanceSettings == null)
                map.appearanceSettings = new TileMapAsset.AppearanceSettings();
            TilemapEditor.SetThemeColors(map.appearanceSettings);
            map.appearanceSettings.themeColorsInitialized = true;
            EditorUtility.SetDirty(map);
            TilemapEditor.RefreshPreviewMaterials(map);
        }
    }

    [CanEditMultipleObjects]
    [CustomEditor(typeof(Tile))]
    public class TileAssetEditor : UnityEditor.Editor
    {
        public override Texture2D RenderStaticPreview(string assetPath, Object[] subAssets, int width, int height)
        {
            return TilemapEditor.GetTileAssetPreview((Tile)target, width, height);
        }
    }
}
