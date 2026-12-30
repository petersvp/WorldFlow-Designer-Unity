using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    // Unity records one bit. The page versions remain outside Unity's serializer.
    class TerrainStrokeUndo : ScriptableObject
    {
        const long HistoryBudget=64L*1024*1024;
        static readonly List<TerrainStrokeUndo> history=new();
        static long retained;
        [SerializeField] bool applied;
        [NonSerialized] bool current;
        [NonSerialized] CanvasLayer layer;
        [NonSerialized] TerrainFieldObject owner;
        [NonSerialized] SculptVolume.StrokeDelta delta;
        [NonSerialized] Bounds[] regions;
        [NonSerialized] bool color;

        internal static void Record(CanvasLayer layer,TerrainFieldObject owner,SculptVolume.StrokeDelta delta,
            List<Bounds> regions,bool color)
        {
            if (delta==null || delta.PageCount==0 || layer==null || owner==null) return;
            for (int i=history.Count-1;i>=0;i--)
                if (!history[i].applied || history[i].layer==null) Forget(i);
            while (history.Count!=0 && retained+delta.Bytes>HistoryBudget) Forget(0);
            var entry=CreateInstance<TerrainStrokeUndo>();
            entry.layer=layer;
            entry.owner=owner;
            entry.delta=delta;
            entry.regions=regions.ToArray();
            entry.color=color;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(SculptVolume.StrokeUndoName);
            Undo.RegisterCompleteObjectUndo(entry,SculptVolume.StrokeUndoName);
            entry.current=entry.applied=true;
            Undo.IncrementCurrentGroup();
            history.Add(entry);
            retained+=delta.Bytes;
            EditorUtility.SetDirty(layer);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(owner.gameObject.scene);
            BakeTrace.Log($"Stroke undo pages={delta.PageCount} retainedBytes={retained}");
        }

        internal static void Restore()
        {
            // Unity can move several groups at once. Undo in reverse and redo in order.
            for (int i=history.Count-1;i>=0;i--)
                if (!history[i].applied && history[i].current) history[i].Swap();
            foreach (var entry in history)
                if (entry.applied && !entry.current) entry.Swap();
        }

        void Swap()
        {
            current=applied;
            if (owner==null || layer==null) return;
            var data=layer is PaintDensityFieldLayer density ? density.paint : ((PaintHermiteLayer)layer).paint;
            delta.Swap(data);
            EditorUtility.SetDirty(layer);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(owner.gameObject.scene);
            TerrainSculpt.RestoreStroke(owner,layer,regions,color);
        }

        static void Forget(int index)
        {
            var entry=history[index];
            history.RemoveAt(index);
            retained-=entry.delta.Bytes;
            Undo.ClearUndo(entry);
            DestroyImmediate(entry);
        }

        internal static void ClearHistory()
        {
            while (history.Count>0) Forget(history.Count-1);
        }
    }
}
