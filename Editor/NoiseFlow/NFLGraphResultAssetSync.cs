using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using PiDev.WorldFlow.Noise.Graph;

namespace PiDev.WorldFlow.Noise.Graph.Editor
{
    internal static class NFLGraphResultAssetSync
    {
        public static void Synchronize(NFLGraph graph)
        {
            if (graph == null) return;
            string assetPath = AssetDatabase.GetAssetPath(graph);
            if (string.IsNullOrEmpty(assetPath)) return;

            bool changed = false;
            if (graph.exposedResults == null)
            {
                graph.exposedResults = new List<NFLGraphNodeResult>();
                changed = true;
            }

            var exposedNodeIds = new HashSet<string>(StringComparer.Ordinal);
            var seenNodeIds = new HashSet<string>(StringComparer.Ordinal);
            var retainedResultIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < graph.NodeCount; i++)
            {
                NFLGraphNodes.NFLGraphNode model = graph.GetNode(i)?.model as NFLGraphNodes.NFLGraphNode;
                if (model == null || model is NFLGraphNodes.VariableNode) continue;
                if (string.IsNullOrEmpty(model.nodeId) || !seenNodeIds.Add(model.nodeId))
                {
                    model.nodeId = Guid.NewGuid().ToString("N");
                    seenNodeIds.Add(model.nodeId);
                    changed = true;
                }
                if (model.exposeResult) exposedNodeIds.Add(model.nodeId);
            }

            foreach (UnityEngine.Object assetObject in AssetDatabase.LoadAllAssetsAtPath(assetPath))
            {
                NFLGraphNodeResult result = assetObject as NFLGraphNodeResult;
                if (result != null && !graph.exposedResults.Contains(result))
                {
                    graph.exposedResults.Add(result);
                    changed = true;
                }
            }

            for (int i = graph.exposedResults.Count - 1; i >= 0; i--)
            {
                NFLGraphNodeResult result = graph.exposedResults[i];
                if (result != null && exposedNodeIds.Contains(result.NodeId) &&
                    retainedResultIds.Add(result.NodeId)) continue;
                graph.exposedResults.RemoveAt(i);
                if (result != null) RemoveSubasset(result, assetPath);
                changed = true;
            }

            foreach (string nodeId in exposedNodeIds)
            {
                NFLGraphNodeResult result = graph.GetExposedResult(nodeId);
                if (result == null)
                {
                    result = ScriptableObject.CreateInstance<NFLGraphNodeResult>();
                    result.SetSource(graph, nodeId);
                    Undo.RegisterCreatedObjectUndo(result, "Expose NoiseFlow Node Result");
                    AssetDatabase.AddObjectToAsset(result, graph);
                    graph.exposedResults.Add(result);
                    changed = true;
                }

                int nodeIndex = graph.FindNodeIndex(nodeId);
                string resultName = nodeIndex >= 0 ? graph.GetNode(nodeIndex).title : "Node Result";
                if (result.Graph != graph || !string.Equals(result.NodeId, nodeId, StringComparison.Ordinal) ||
                    result.name != resultName)
                {
                    result.SetSource(graph, nodeId);
                    result.name = resultName;
                    EditorUtility.SetDirty(result);
                    changed = true;
                }
            }

            if (!changed) return;
            EditorUtility.SetDirty(graph);
            EditorApplication.RepaintProjectWindow();
        }

        private static void RemoveSubasset(NFLGraphNodeResult result, string assetPath)
        {
            string resultPath = AssetDatabase.GetAssetPath(result);
            if (resultPath == assetPath)
            {
                AssetDatabase.RemoveObjectFromAsset(result);
                UnityEngine.Object.DestroyImmediate(result);
            }
            else if (string.IsNullOrEmpty(resultPath))
            {
                UnityEngine.Object.DestroyImmediate(result);
            }
        }
    }
}
