using System.Collections.Generic;
using UnityEditor;
using PiDev.WorldFlow.Editor.UI;
using UnityEngine;
using Preset=PiDev.WorldFlow.Editor.TerrainBrushPalette.Preset;

namespace PiDev.WorldFlow.Editor
{
    static partial class TerrainSculpt
    {
        static readonly List<Preset> builtins=TerrainBrushPalette.Defaults();
        static readonly List<Preset> choices=new();
        static readonly List<GUIContent> labels=new();
        static TerrainBrushPalette palette;
        static Preset selectedBrush=builtins[1];
        static bool paletteLoaded,brushDetails;
        static bool inspectorBrushes=true,panelBrushes=true;
        static Vector2 inspectorScroll,panelScroll;
        static string brushName="New brush";
        static string PaletteKey => "WorldFlow.BrushPalette."+Application.dataPath;

        static void UsePalette(TerrainBrushPalette asset)
        {
            palette=asset;
            SelectBrush(asset!=null && asset.brushes.Count>0 && asset.brushes[0]!=null ? asset.brushes[0] : builtins[1]);
            EditorPrefs.SetString(PaletteKey,asset!=null ?
                AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset)) : string.Empty);
        }

        static void SelectBrush(Preset preset)
        {
            selectedBrush=preset;
            brush.texture=preset.unityBrush!=null ? terrainTexture.GetValue(preset.unityBrush) as Texture2D : preset.texture;
            brush.alpha=preset.alpha;
            brush.graph=preset.graph;
            source=brush.graph!=null ? Source.NoiseFlow : brush.texture!=null ? Source.Image : Source.Spheroid;
            hardness=preset.hardness;
            turbulence=preset.turbulence;
            spacing=preset.spacing;
            aspect=preset.aspect;
            snap=preset.snap;
        }

        const int PreviewPixels=64;
        static readonly Dictionary<float,Texture2D> brushPreviews=new();

        static void ClearBrushPreviews()
        {
            foreach (var tex in brushPreviews.Values)
                if (tex!=null) Object.DestroyImmediate(tex);
            brushPreviews.Clear();
        }

        static Texture2D RoundPreview(float edge)
        {
            if (brushPreviews.TryGetValue(edge,out var tex) && tex!=null) return tex;
            tex=new Texture2D(PreviewPixels,PreviewPixels,TextureFormat.RGBA32,false,true)
                {hideFlags=HideFlags.HideAndDontSave};
            for (int y=0;y<PreviewPixels;y++)
            for (int x=0;x<PreviewPixels;x++)
            {
                var q=new Vector2(x+.5f,y+.5f)*(2f/PreviewPixels)-Vector2.one;
                float t=Mathf.Clamp01((1-q.magnitude)/Mathf.Max(.0001f,1-edge));
                tex.SetPixel(x,y,Color.Lerp(Color.black,Color.white,t*t*(3-2*t)));
            }
            tex.Apply(false,true);
            brushPreviews[edge]=tex;
            return tex;
        }

        static void DrawBrushPalette(bool volume,bool inspector)
        {
            ref bool expanded=ref (inspector ? ref inspectorBrushes : ref panelBrushes);
            expanded=EditorGUILayout.Foldout(expanded,"Brushes",true,EditorStyles.foldoutHeader);
            if (expanded) DrawBrushGrid(volume,inspector);
            if (inspector) return;
            brushDetails=EditorGUILayout.Foldout(brushDetails,"Brush settings",true);
            if (brushDetails) DrawBrushSource(volume);
        }

        static void DrawBrushGrid(bool volume,bool inspector)
        {
            if (!paletteLoaded)
            {
                paletteLoaded=true;
                overrides=JsonUtility.FromJson<PaletteOverrides>(EditorPrefs.GetString(PaletteKey+".masks","{}")) ?? new PaletteOverrides();
                overrides.added ??= new();
                overrides.hidden ??= new();
                var guid=EditorPrefs.GetString(PaletteKey,string.Empty);
                if (guid.Length>0) palette=AssetDatabase.LoadAssetAtPath<TerrainBrushPalette>(AssetDatabase.GUIDToAssetPath(guid));
            }
            if (inspector)
            using (new EditorGUILayout.HorizontalScope())
            {
                var asset=(TerrainBrushPalette)EditorGUILayout.ObjectField("Global palette",palette,typeof(TerrainBrushPalette),false);
                if (asset!=palette) UsePalette(asset);
                if (GUILayout.Button(Label("New","Create a brush palette asset"),EditorStyles.miniButton,GUILayout.Width(FieldWidth)))
                {
                    var path=EditorUtility.SaveFilePanelInProject("Brush palette","Terrain Brushes","asset","Choose a location");
                    if (path.Length>0 && AssetDatabase.LoadMainAssetAtPath(path)==null)
                    {
                        asset=ScriptableObject.CreateInstance<TerrainBrushPalette>();
                        AssetDatabase.CreateAsset(asset,path);
                        UsePalette(asset);
                    }
                }
            }
            if (palette==null) LoadUnityBrushes();
            choices.Clear();
            labels.Clear();
            if (palette==null)
            {
                foreach (var preset in builtins)
                {
                    preset.key="round."+preset.name;
                    Include(preset);
                }
                foreach (var preset in terrainBrushes) Include(preset);
            }
            else foreach (var preset in palette.brushes) Include(preset);

            void Include(Preset preset)
            {
                if (preset==null || (!volume && preset.graph!=null) ||
                    (palette==null && overrides.hidden.Contains(preset.key))) return;
                if (selectedBrush!=null && preset.key!=null && preset.key==selectedBrush.key && preset!=selectedBrush)
                    SelectBrush(preset);
                choices.Add(preset);
                var preview=preset.unityBrush!=null ? terrainThumbnail.GetValue(preset.unityBrush) as Texture2D : preset.texture;
                labels.Add(preset.graph!=null ? Label(preset.name,preset.name) :
                    new GUIContent(preview!=null ? preview : RoundPreview(preset.hardness),preset.name));
            }

            int current=choices.IndexOf(selectedBrush);
            ref Vector2 scroll=ref (inspector ? ref inspectorScroll : ref panelScroll);
            int next=WfBrushGrid.Draw(labels,current,inspector,ref scroll,out int remove,out var add);
            if (remove>=0) RemoveBrush(choices[remove]);
            else if (add.width>0) PopupWindow.Show(add,new AddMaskPopup());
            else if (next>=0 && next!=current) SelectBrush(choices[next]);
            if (inspector)
            {
                if (palette!=null)
                {
                    using var row=new EditorGUILayout.HorizontalScope();
                    brushName=EditorGUILayout.TextField(brushName);
                    if (GUILayout.Button(Label("Save as new","Save the current brush settings"),EditorStyles.miniButton))
                    {
                        Undo.RecordObject(palette,"Add terrain brush");
                        var preset=new Preset {
                            name=brushName,texture=!volume || source==Source.Image ? brush.texture : null,
                            alpha=brush.alpha,graph=volume && source==Source.NoiseFlow ? brush.graph : null,
                            hardness=hardness,turbulence=turbulence,aspect=aspect,spacing=spacing,snap=snap
                        };
                        palette.brushes.Add(preset);
                        SelectBrush(preset);
                        EditorUtility.SetDirty(palette);
                    }
                }
                if (palette==null && overrides.hidden.Count>0 && GUILayout.Button("Restore hidden brushes"))
                {
                    overrides.hidden.Clear();
                    SaveOverrides();
                }
            }
        }
    }
}
