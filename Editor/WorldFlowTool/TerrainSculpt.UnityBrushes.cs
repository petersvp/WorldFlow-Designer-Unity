using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Preset=PiDev.WorldFlow.Editor.TerrainBrushPalette.Preset;

namespace PiDev.WorldFlow.Editor
{
    static partial class TerrainSculpt
    {
        // UnityEditor.Brush is internal. Borrow Unity's generated texture and thumbnail
        // so brush curves, scale and remapping match the Terrain inspector.
        static readonly List<Preset> terrainBrushes=new();
        static PropertyInfo terrainTexture,terrainThumbnail;
        static bool brushesLoaded;

        [System.Serializable]
        class PaletteOverrides
        {
            public List<string> hidden=new();
            public List<string> added=new();
        }
        static PaletteOverrides overrides;
        static void SaveOverrides() => EditorPrefs.SetString(PaletteKey+".masks",JsonUtility.ToJson(overrides));

        static void RefreshBrushes()
        {
            brushesLoaded=false;
            terrainBrushes.Clear();
        }

        static void LoadUnityBrushes()
        {
            if (brushesLoaded) return;
            brushesLoaded=true;
            var type=System.Type.GetType("UnityEditor.Brush, UnityEditor.TerrainModule");
            if (type==null)
                foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
                {
                    type=assembly.GetType("UnityEditor.Brush");
                    if (type!=null) break;
                }
            if (type!=null)
            {
                terrainTexture=type.GetProperty("texture");
                terrainThumbnail=type.GetProperty("thumbnail");
                var resources=typeof(EditorGUIUtility).Assembly.GetType("UnityEditor.Experimental.EditorResources");
                var path=resources?.GetProperty("brushesPath",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(null) as string;
                if (terrainTexture!=null && terrainThumbnail!=null)
                {
                    if (!string.IsNullOrEmpty(path))
                        for (int i=1;;i++)
                        {
                            string key=path+"builtin_brush_"+i+".brush";
                            var asset=EditorGUIUtility.Load(key);
                            if (asset==null || !type.IsInstanceOfType(asset)) break;
                            Register(asset,key);
                        }
                    foreach (var guid in AssetDatabase.FindAssets("t:Brush"))
                    {
                        var asset=AssetDatabase.LoadAssetAtPath(AssetDatabase.GUIDToAssetPath(guid),type);
                        if (asset!=null) Register(asset,guid);
                    }
                }
            }
            for (int i=0;;i++)
            {
                string key="brush_"+i+".png";
                var mask=EditorGUIUtility.FindTexture(key);
                if (mask==null) break;
                terrainBrushes.Add(new Preset {name=mask.name,texture=mask,hardness=1,key=key,alpha=mask.format==TextureFormat.Alpha8});
            }
            foreach (var guid in overrides.added)
            {
                var image=AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(guid));
                if (image!=null) terrainBrushes.Add(ImagePreset(image,guid));
            }
        }

        static void Register(Object asset,string key)
        {
            terrainBrushes.Add(new Preset {name=asset.name,unityBrush=asset,key=key,hardness=1});
        }

        static Preset ImagePreset(Texture2D image,string guid) => new()
        {
            name=image.name,texture=image,key=guid,hardness=1,alpha=image.format==TextureFormat.Alpha8
        };

        static void AddMask(Texture2D image)
        {
            if (image==null) return;
            string guid=AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(image));
            if (string.IsNullOrEmpty(guid)) return;
            var preset=ImagePreset(image,guid);
            if (palette!=null)
            {
                Undo.RecordObject(palette,"Add brush mask");
                palette.brushes.Add(preset);
                EditorUtility.SetDirty(palette);
            }
            else
            {
                if (!overrides.added.Contains(guid)) overrides.added.Add(guid);
                overrides.hidden.Remove(guid);
                SaveOverrides();
                RefreshBrushes();
            }
            SelectBrush(preset);
            WorldFlowSubToolOverlay.ShowBrush();
        }

        static void RemoveBrush(Preset preset)
        {
            if (palette!=null && palette.brushes.Contains(preset))
            {
                Undo.RecordObject(palette,"Remove brush mask");
                palette.brushes.Remove(preset);
                EditorUtility.SetDirty(palette);
            }
            else
            {
                if (!overrides.added.Remove(preset.key)) overrides.hidden.Add(preset.key);
                SaveOverrides();
                RefreshBrushes();
            }
            if (preset==selectedBrush) SelectBrush(builtins[1]);
        }

        class AddMaskPopup : PopupWindowContent
        {
            Texture2D image;
            public override Vector2 GetWindowSize() => new(240,100);
            public override void OnGUI(Rect rect)
            {
                image=(Texture2D)EditorGUILayout.ObjectField("Mask",image,typeof(Texture2D),false);
                using var disabled=new EditorGUI.DisabledScope(image==null);
                if (!GUILayout.Button("Add mask")) return;
                AddMask(image);
                editorWindow.Close();
            }
        }
    }
}
