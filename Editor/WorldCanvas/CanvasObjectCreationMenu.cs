using System;
using UnityEditor;
using UnityEngine;
using PiDev.WorldFlow;
using PiDev.WorldFlow.CSG;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.FloorPlan;
using PiDev.WorldFlow.Terrain;
using PiDev.WorldFlow.TileVox;
using PiDev.WorldFlow.Canvas.CSG;
using PiDev.WorldFlow.Canvas.FloorPlan;
using PiDev.WorldFlow.Canvas.Luminator;
using PiDev.WorldFlow.Editor.TileVox;
using PiDev.WorldFlow.Luminator;

namespace PiDev.WorldFlow.Editor
{
    internal static class CanvasObjectCreationMenu
    {
        internal enum GroupId
        {
            Terrain,
            Architectural
        }

        internal class GroupDefinition
        {
            internal readonly GroupId id;
            internal readonly string icon;
            internal readonly string title;
            internal readonly string subtitle;
            internal readonly SectionDefinition[] sections;
            internal readonly EntryDefinition[] leadingEntries;

            internal GroupDefinition(GroupId id, string icon, string title, string subtitle,
                SectionDefinition[] sections, EntryDefinition[] leadingEntries = null)
            {
                this.id = id;
                this.icon = icon;
                this.title = title;
                this.subtitle = subtitle;
                this.sections = sections;
                this.leadingEntries = leadingEntries ?? Array.Empty<EntryDefinition>();
            }
        }

        internal class SectionDefinition
        {
            internal readonly string title;
            internal readonly EntryDefinition[] entries;

            internal SectionDefinition(string title, params EntryDefinition[] entries)
            {
                this.title = title;
                this.entries = entries;
            }
        }

        internal class LayerDefinition
        {
            internal readonly string icon;
            internal readonly string name;
            internal readonly string subtitle;
            internal readonly Type type;

            internal LayerDefinition(string icon, string name, string subtitle, Type type)
            {
                this.icon = icon;
                this.name = name;
                this.subtitle = subtitle;
                this.type = type;
            }
        }

        internal class EntryDefinition
        {
            internal readonly string icon;
            internal readonly string title;
            internal readonly string subtitle;
            internal readonly LayerDefinition[] layerOptions;
            readonly string objectName;
            readonly Type canvasObjectType;
            readonly string objectTag;
            readonly bool createsCanvasObject;
            readonly Action action;

            internal EntryDefinition(string icon, string title, string subtitle, string objectName = null,
                Type canvasObjectType = null,
                string objectTag = null, bool createsCanvasObject = true, Action action = null,
                params LayerDefinition[] layerOptions)
            {
                this.icon = icon;
                this.title = title;
                this.subtitle = subtitle;
                this.objectName = objectName;
                this.canvasObjectType = canvasObjectType;
                this.objectTag = objectTag;
                this.createsCanvasObject = createsCanvasObject;
                this.action = action;
                this.layerOptions = BuildLayerOptions(layerOptions, createsCanvasObject && action == null);
            }

            internal bool Execute(WorldFlowCanvas canvas, bool selectCreatedObject)
            {
                if (action != null)
                {
                    action();
                    return true;
                }

                if (!createsCanvasObject) return false;
                CanvasObject canvasObject = WorldFlowCanvasEditor.CreateCanvasObject(
                    canvas, objectName, canvasObjectType, selectCreatedObject, objectTag);
                LayerDefinition automaticLayer = GetAutomaticLayer();
                if (automaticLayer != null)
                {
                    WorldFlowCanvasEditor.CreateCanvasLayer(canvasObject, automaticLayer.name, automaticLayer.type);
                }
                else if (layerOptions.Length > 1)
                {
                    Rect screenAnchor;
                    if (!selectCreatedObject)
                    {
                        const float mouseAnchorSize = 1f;
                        Vector2 mousePosition = Event.current.mousePosition;
                        screenAnchor = GUIUtility.GUIToScreenRect(new Rect(
                            mousePosition.x, mousePosition.y, mouseAnchorSize, mouseAnchorSize));
                    }
                    else if (WorldFlowOverlay.HasOpenCreatePopups)
                    {
                        screenAnchor = WorldFlowOverlay.CreatePopupScreenAnchor;
                    }
                    else
                    {
                        Rect anchor = GUILayoutUtility.GetLastRect();
                        anchor.y += PopupOffset;
                        screenAnchor = GUIUtility.GUIToScreenRect(anchor);
                    }

                    EditorApplication.delayCall += () =>
                    {
                        if (canvasObject != null)
                        {
                            WorldFlowOverlay.CloseCreatePopups();
                            LayerChoiceWindow.OpenAtAnchor(canvasObject, layerOptions, screenAnchor);
                        }
                    };
                }
                return true;
            }

            internal bool Matches(CanvasObject canvasObject)
            {
                if (!createsCanvasObject || canvasObject == null) return false;
                Type expectedType = canvasObjectType == null ? typeof(CanvasObject) : canvasObjectType;
                return canvasObject.GetType() == expectedType;
            }

            LayerDefinition GetAutomaticLayer()
            {
                if (layerOptions.Length == 1) return layerOptions[0];
                if (layerOptions.Length != 2) return null;

                bool firstIsGeneric = layerOptions[0].type == typeof(GenericLayer);
                bool secondIsGeneric = layerOptions[1].type == typeof(GenericLayer);
                if (firstIsGeneric == secondIsGeneric) return null;
                return firstIsGeneric ? layerOptions[1] : layerOptions[0];
            }

            static LayerDefinition[] BuildLayerOptions(LayerDefinition[] specificLayers, bool includeGeneric)
            {
                if (!includeGeneric) return Array.Empty<LayerDefinition>();
                specificLayers = specificLayers ?? Array.Empty<LayerDefinition>();

                bool hasGeneric = false;
                for (int i = 0; i < specificLayers.Length; i++)
                    if (specificLayers[i].type == typeof(GenericLayer)) hasGeneric = true;

                if (hasGeneric) return specificLayers;

                LayerDefinition[] options = new LayerDefinition[specificLayers.Length + 1];
                Array.Copy(specificLayers, options, specificLayers.Length);
                options[options.Length - 1] = genericLayer;
                return options;
            }
        }

        internal const float RowHeight = 52f;
        internal const float HeadingHeight = 20f;
        internal const float EntryTextLeft = 48f;
        internal const float EntryTextRight = 8f;
        internal const float EntryButtonLeftInset = 1f;
        internal const float PopupOffset = 26f;
        static readonly EntryDefinition emptyCanvas = new EntryDefinition(
            "wfFCanvas", "Empty Canvas", "Create an empty WorldFlow canvas",
            createsCanvasObject: false, action: CreateEmptyCanvas);
        static readonly LayerDefinition[] heightfieldLayers =
        {
            new LayerDefinition("wfNoiseFunc", "Noise Graph Heightfield", "Height and biome outputs from noise graphs.", typeof(NoiseGraphHeightfieldLayer)),
            new LayerDefinition("wfSurface", "Image Heightfield", "Height from an image; alpha influences the result.", typeof(ImageHeightfieldLayer)),
            new LayerDefinition("wfLayers", "Heightfield Paint", "Paint heightfield data.", typeof(HeightfieldPaintLayer))
        };
        static readonly LayerDefinition[] densityLayers =
        {
            new LayerDefinition("wfNoiseFunc", "Noise Graph Density Volume", "Generate density in heightmap or volume mode.", typeof(NoiseGraphDensityFieldLayer)),
            new LayerDefinition("wfSurface", "Heightmap Density Volume", "Build density from a heightmap texture.", typeof(HeightmapDensityFieldLayer)),
            new LayerDefinition("wfLayers", "Density Volume Paint", "Paint density data.", typeof(PaintDensityFieldLayer))
        };
        static readonly LayerDefinition[] hermiteLayers =
        {
            new LayerDefinition("wfNoiseFunc", "Noise Graph Dual Contouring", "Generate Hermite terrain data from a noise graph.", typeof(NoiseGraphHermiteLayer)),
            new LayerDefinition("wfTerrain", "Heightfield Dual Contouring", "Build Hermite data from heightfield input.", typeof(HeightFieldHermiteLayer)),
            new LayerDefinition("wfLayers", "Dual Contouring Paint", "Paint Hermite data.", typeof(PaintHermiteLayer))
        };
        static readonly LayerDefinition[] terrainIntegratorLayers = CombineLayerOptions(
            heightfieldLayers, densityLayers, hermiteLayers);
        static readonly LayerDefinition[] tileVoxLayers =
        {
            new LayerDefinition("wfNoiseFunc", "Noise Graph Tilemap Volume", "Generate TileVox data in 2D or 3D with biome support.", typeof(NoiseGraphTileVoxLayer)),
            new LayerDefinition("wfSurface", "Image Tilemap Volume", "Build TileVox data from an image.", typeof(ImageTileVoxLayer)),
            new LayerDefinition("wfLayers", "Tilemap Build Volume", "Build TileVox tiles manually.", typeof(PaintTileVoxLayer))
        };
        static readonly LayerDefinition[] csgLayers =
        {
            new LayerDefinition("wfShape", "CSG Brushes", "Build with convex brushes.", typeof(CSGBrushLayer)),
            new LayerDefinition("wfTileMap", "TileVox CSG", "Build CSG geometry from TileVox data.", typeof(TileVoxCSGLayer))
        };
        static readonly LayerDefinition[] buildingLayers =
        {
            new LayerDefinition("wfFloorPlan", "Building", "Draw and edit a building plan.", typeof(BuildingLayer))
        };
        static readonly LayerDefinition[] luminatorLayers =
        {
            new LayerDefinition("wfLuminator", "Luminator Volume", "Define a Luminator zone and its resolution.", typeof(LuminatorVolumeLayer))
        };
        static readonly LayerDefinition genericLayer = new LayerDefinition(
            "wfLayers", "Generic", "Core layer without a preset meshing algorithm.", typeof(GenericLayer));
        static readonly LayerDefinition[] genericLayerOptions = { genericLayer };

        static readonly GroupDefinition[] groups =
        {
            new GroupDefinition(GroupId.Terrain, "wfTerrain", "Terrain", "Create terrain objects",
                new[]
                {
                    new SectionDefinition("Heightfield terrains",
                        new EntryDefinition("wfTerrain", "Unity Terrain Effector", "Allows altering Unity terrain data",
                            "Unity Terrain Effector", typeof(UnityTerrainEffector),
                            layerOptions: heightfieldLayers),
                        new EntryDefinition("wfTerrain", "WorldFlow Terrain", "Optimized rendering, tessellation and displacement",
                            "Heightmap Terrain", typeof(HeightfieldObject),
                            layerOptions: heightfieldLayers)),
                    new SectionDefinition("Volumetric terrains",
                        new EntryDefinition("wfTerrain", "Density Voxel Terrain", "Marching Cubes, Caves, cliffs and overhangs",
                            "Density Voxel Terrain", typeof(DensityFieldObject),
                            layerOptions: densityLayers),
                        new EntryDefinition("wfTerrain", "Dual Contouring Terrain", "Hermite Data, Caves, cliffs, overhangs and hard features",
                            "Dual Contouring", typeof(DualContouringObject),
                            layerOptions: hermiteLayers),
                        new EntryDefinition("wfTileMap", "Tile map terrain", "TileVox terrain from 3D tile assets",
                            "Tilemap Terrain", typeof(TileVoxObject),
                            layerOptions: tileVoxLayers))
                },
                new[]
                {
                    new EntryDefinition("wfTerrain", "Terrain Integrator",
                        "Combine terrain representations in one layered object.",
                        "Terrain Integrator", typeof(TerrainIntegrator),
                        layerOptions: terrainIntegratorLayers)
                }),
            new GroupDefinition(GroupId.Architectural, "wfFloorPlan", "Architectural", "Create architectural objects",
                new[]
                {
                    new SectionDefinition("TileVox - 3D Voxel Tile maps",
                        new EntryDefinition("wfTileMap", "New Voxel Tilemap Object", "Create a voxel tilemap",
                            "Voxel Tilemap", typeof(TileVoxObject),
                            layerOptions: tileVoxLayers),
                        new EntryDefinition("wfTileMap", "Existing Tilemap Asset", "Place an existing tilemap asset",
                            createsCanvasObject: false),
                        new EntryDefinition("wfFTile", "Define TileVox shapes", "Create and edit TileVox shapes",
                            createsCanvasObject: false, action: TilemapEditor.CreateNewMapAssetAndOpen)),
                    new SectionDefinition("FloorPlan - Architectural Buildings",
                        new EntryDefinition("wfFloorPlan", "FloorPlan Building", "Create a FloorPlan building",
                            "FloorPlan", typeof(FloorPlanObject),
                            layerOptions: buildingLayers)),
                    new SectionDefinition("Constructive Solids",
                        new EntryDefinition("wfShape", "New CSG Volume", "Build geometry with additive and subtractive operations",
                            "CSG Volume", typeof(ConstructiveSolidObject),
                            layerOptions: csgLayers),
                        new EntryDefinition("wfShape", "Place CSG Asset", "Place an existing CSG asset",
                            "CSG Brushes", typeof(ConstructiveSolidObject),
                            layerOptions: csgLayers),
                        new EntryDefinition("wfShape", "Import CSG Data", "Import constructive solids data",
                            "CSG Brushes", typeof(ConstructiveSolidObject),
                            layerOptions: csgLayers)),
                    new SectionDefinition("Helpers",
                        new EntryDefinition("wfQuad", "Reference Plane", "Place a reference plane",
                            "Reference Plane", objectTag: "EditorOnly",
                            layerOptions: new[]
                            {
                                new LayerDefinition("wfLayers", "Reference", "Generic layer for reference-plane data.", typeof(GenericLayer))
                            }),
                        new EntryDefinition("wfLuminator", "Luminator Volume", "Create a Luminator volume",
                            "Luminator Volume", typeof(LuminatorObject),
                            layerOptions: luminatorLayers))
                })
        };

        internal static GroupDefinition[] Groups => groups;
        internal static EntryDefinition EmptyCanvas => emptyCanvas;

        static LayerDefinition[] CombineLayerOptions(params LayerDefinition[][] layerGroups)
        {
            int totalCount = 0;
            for (int groupIndex = 0; groupIndex < layerGroups.Length; groupIndex++)
                totalCount += layerGroups[groupIndex].Length;

            LayerDefinition[] combined = new LayerDefinition[totalCount];
            int writeIndex = 0;
            for (int groupIndex = 0; groupIndex < layerGroups.Length; groupIndex++)
            {
                LayerDefinition[] layers = layerGroups[groupIndex];
                Array.Copy(layers, 0, combined, writeIndex, layers.Length);
                writeIndex += layers.Length;
            }

            return combined;
        }

        internal static GroupDefinition GetGroup(GroupId id)
        {
            for (int i = 0; i < groups.Length; i++)
                if (groups[i].id == id) return groups[i];
            return null;
        }

        internal static LayerDefinition[] GetLayerOptions(CanvasObject canvasObject)
        {
            for (int groupIndex = 0; groupIndex < groups.Length; groupIndex++)
            {
                EntryDefinition[] leadingEntries = groups[groupIndex].leadingEntries;
                for (int entryIndex = 0; entryIndex < leadingEntries.Length; entryIndex++)
                {
                    EntryDefinition entry = leadingEntries[entryIndex];
                    if (entry.Matches(canvasObject)) return entry.layerOptions;
                }

                SectionDefinition[] sections = groups[groupIndex].sections;
                for (int sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
                {
                    EntryDefinition[] entries = sections[sectionIndex].entries;
                    for (int entryIndex = 0; entryIndex < entries.Length; entryIndex++)
                    {
                        EntryDefinition entry = entries[entryIndex];
                        if (entry.Matches(canvasObject)) return entry.layerOptions;
                    }
                }
            }

            return genericLayerOptions;
        }

        internal static bool DrawEntry(EntryDefinition entry, WorldFlowCanvas canvas, bool selectCreatedObject)
        {
            if (!DrawRow(entry.icon, entry.title, entry.subtitle)) return false;
            return entry.Execute(canvas, selectCreatedObject);
        }

        internal static bool DrawAction(string icon, string title, string subtitle, Action action)
        {
            if (!DrawRow(icon, title, subtitle) || action == null) return false;
            action();
            return true;
        }

        internal class LayerChoiceWindow : EditorWindow
        {
            const float popupHorizontalPadding = EntryTextLeft + EntryTextRight + EntryButtonLeftInset;
            const float popupVerticalPadding = 8f;

            CanvasObject canvasObject;
            LayerDefinition[] layerOptions;

            internal static void OpenAtAnchor(CanvasObject canvasObject, LayerDefinition[] layerOptions, Rect screenAnchor)
            {
                LayerChoiceWindow window = CreateInstance<LayerChoiceWindow>();
                window.canvasObject = canvasObject;
                window.layerOptions = layerOptions;

                float contentWidth = 0f;
                for (int i = 0; i < layerOptions.Length; i++)
                {
                    LayerDefinition option = layerOptions[i];
                    contentWidth = Mathf.Max(contentWidth, EditorStyles.boldLabel.CalcSize(new GUIContent(option.name)).x);
                    contentWidth = Mathf.Max(contentWidth, EditorStyles.miniLabel.CalcSize(new GUIContent(option.subtitle)).x);
                }

                Vector2 popupSize = new Vector2(contentWidth + popupHorizontalPadding,
                    RowHeight * layerOptions.Length + popupVerticalPadding);
                window.ShowAsDropDown(screenAnchor, popupSize);
            }

            void OnGUI()
            {
                if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
                {
                    Event.current.Use();
                    Close();
                    return;
                }

                if (canvasObject == null)
                {
                    Close();
                    return;
                }

                for (int i = 0; i < layerOptions.Length; i++)
                {
                    LayerDefinition option = layerOptions[i];
                    if (!DrawRow(option.icon, option.name, option.subtitle)) continue;
                    WorldFlowCanvasEditor.CreateCanvasLayer(canvasObject, option.name, option.type);
                    Close();
                    return;
                }
            }
        }

        internal static GUIContent GetObjectIcon(CanvasObject canvasObject)
        {
            for (int groupIndex = 0; groupIndex < groups.Length; groupIndex++)
            {
                EntryDefinition[] leadingEntries = groups[groupIndex].leadingEntries;
                for (int entryIndex = 0; entryIndex < leadingEntries.Length; entryIndex++)
                {
                    EntryDefinition entry = leadingEntries[entryIndex];
                    if (!entry.Matches(canvasObject)) continue;

                    GUIContent icon = WorldFlowIcons.Get(entry.icon, entry.title, entry.subtitle, ContentType.Icon);
                    if (icon.image != null) return icon;
                    break;
                }

                SectionDefinition[] sections = groups[groupIndex].sections;
                for (int sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
                {
                    EntryDefinition[] entries = sections[sectionIndex].entries;
                    for (int entryIndex = 0; entryIndex < entries.Length; entryIndex++)
                    {
                        EntryDefinition entry = entries[entryIndex];
                        if (entry.Matches(canvasObject))
                        {
                            GUIContent icon = WorldFlowIcons.Get(entry.icon, entry.title, entry.subtitle, ContentType.Icon);
                            if (icon.image != null) return icon;
                            break;
                        }
                    }
                }
            }

            return EditorGUIUtility.ObjectContent(canvasObject.gameObject, canvasObject.GetType());
        }

        static void CreateEmptyCanvas()
        {
            WorldFlowCanvasEditor.CreateEmptyCanvas();
        }

        static bool DrawRow(string icon, string title, string subtitle)
        {
            const float iconSize = 32f;
            const float iconLeft = 8f;
            const float iconTop = 10f;
            const float textLeft = EntryTextLeft;
            const float textRight = EntryTextRight;
            const float titleTop = 6f;
            const float subtitleTop = 27f;
            const float subtitleHeight = 18f;
            const float leftInset = EntryButtonLeftInset;

            Rect row = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
            row.x += leftInset;
            row.width -= leftInset;
            GUIStyle rowStyle = new GUIStyle(EditorStyles.toolbarButton) { fixedHeight = 0f, stretchHeight = true };
            bool clicked = GUI.Button(row, GUIContent.none, rowStyle);
            GUI.Label(new Rect(row.x + iconLeft, row.y + iconTop, iconSize, iconSize),
                WorldFlowIcons.Get(icon, title, subtitle, ContentType.Icon));
            GUI.Label(new Rect(row.x + textLeft, row.y + titleTop, row.width - textLeft - textRight, HeadingHeight),
                title, EditorStyles.boldLabel);
            GUI.Label(new Rect(row.x + textLeft, row.y + subtitleTop, row.width - textLeft - textRight, subtitleHeight),
                subtitle, EditorStyles.miniLabel);
            return clicked;
        }
    }
}
