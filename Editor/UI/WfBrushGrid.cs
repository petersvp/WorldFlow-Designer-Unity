using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor.UI
{
    internal static class WfBrushGrid
    {
        const float Small=38, Large=54, Gap=3, Border=2, RemoveSize=18;
        const int PanelColumns=6, PanelRows=3, InspectorRows=4;
        const float InspectorMargins=44;
        static readonly Color Highlight=new(.23f,.55f,1f);

        public static int Draw(List<GUIContent> items,int current,bool inspector,ref Vector2 scroll,out int remove,out Rect add)
        {
            remove=-1;
            add=default;
            float side=inspector ? Large : Small;
            int columns=inspector ? Mathf.Max(1,Mathf.FloorToInt((EditorGUIUtility.currentViewWidth-InspectorMargins)/(side+Gap))) : PanelColumns;
            int rows=items.Count/columns+1;
            float height=rows*(side+Gap);
            float visible=Mathf.Min(height,(inspector ? InspectorRows : PanelRows)*(side+Gap));
            Rect viewport=GUILayoutUtility.GetRect(0,visible,GUILayout.ExpandWidth(true));
            scroll=GUI.BeginScrollView(viewport,scroll,new Rect(0,0,columns*(side+Gap),height));

            for (int i=0;i<=items.Count;i++)
            {
                Rect tile=new((i%columns)*(side+Gap),(i/columns)*(side+Gap),side,side);
                if (i==items.Count)
                {
                    if (GUI.Button(tile,new GUIContent("+","Add a mask texture"))) add=tile;
                    continue;
                }
                if (Event.current.type==EventType.Repaint)
                {
                    EditorGUI.DrawRect(tile,i==current ? Highlight : Color.black);
                    DrawImage(new Rect(tile.x+Border,tile.y+Border,side-2*Border,side-2*Border),items[i]);
                }
                if (inspector)
                {
                    var close=new Rect(tile.xMax-RemoveSize,tile.y,RemoveSize,RemoveSize);
                    if (Event.current.type==EventType.Repaint)
                    {
                        EditorGUI.DrawRect(close,close.Contains(Event.current.mousePosition) ? Color.red : Color.black);
                        GUI.Label(close,"×",CloseLabel);
                    }
                    if (GUI.Button(close,new GUIContent(string.Empty,"Remove from WorldFlow palette"),GUIStyle.none))
                        remove=i;
                }
                if (GUI.Button(tile,new GUIContent(string.Empty,items[i].tooltip),GUIStyle.none)) current=i;
            }
            GUI.EndScrollView();
            if (add.width>0) add.position+=viewport.position-scroll;
            return current;
        }

        static readonly GUIStyle CloseLabel=new(GUIStyle.none)
        {
            alignment=TextAnchor.MiddleCenter, fontSize=(int)RemoveSize, normal={textColor=Color.white}
        };

        static void DrawImage(Rect rect,GUIContent content)
        {
            EditorGUI.DrawRect(rect,Color.black);
            if (content.image!=null) GUI.DrawTexture(rect,content.image,ScaleMode.ScaleToFit);
            else GUI.Label(rect,content,EditorStyles.whiteMiniLabel);
        }
    }
}
