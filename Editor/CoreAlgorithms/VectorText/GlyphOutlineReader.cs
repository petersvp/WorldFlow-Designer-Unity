using System;
using System.Collections.Generic;
using System.IO;
using PiDev.WorldFlow.Core;
using UnityEditor;
using UnityEngine;
using WaterTrans.GlyphLoader;
using WaterTrans.GlyphLoader.Geometry;

namespace PiDev.WorldFlow.Editor
{
    public static class GlyphOutlineReader
    {
        static Typeface cached;
        static string cachedPath;
        static Hash128 cachedHash;

        static Dictionary<string,double> cachedValues;

        public static void Update(SerializedProperty target,Font font,string text)
        {
            var data=new VectorText { font=font,text=text,glyphs=new(),axes=new() };
            try
            {
                if (font!=null)
                {
                    var values=new Dictionary<string,double>();
                    if (target.FindPropertyRelative("font").objectReferenceValue as Font==font)
                    {
                        var axes=target.FindPropertyRelative("axes");
                        for (int i=0;i<axes.arraySize;i++)
                        {
                            var axis=axes.GetArrayElementAtIndex(i);
                            values[axis.FindPropertyRelative("tag").stringValue]=axis.FindPropertyRelative("value").floatValue;
                        }
                    }
                    Read(ref data,values);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                data.glyphs.Clear();
                data.message="Cannot read font outlines. "+ex.Message;
            }
            target.boxedValue=data;
        }

        static void Read(ref VectorText data,Dictionary<string,double> values)
        {
            string path=AssetDatabase.GetAssetPath(data.font);
            string file=path;
            if (path.StartsWith("Packages/",StringComparison.Ordinal))
            {
                var package=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
                if (package!=null) file=Path.Combine(package.resolvedPath,path.Substring(package.assetPath.Length+1));
            }
            if (!File.Exists(file)) throw new ArgumentException("Choose a project TTF or OTF font with accessible source data.");
            var hash=AssetDatabase.GetAssetDependencyHash(path);
            bool same=cached!=null && cachedPath==path && cachedHash==hash && cachedValues.Count==values.Count;
            if (same)
                foreach (var pair in values)
                    if (!cachedValues.TryGetValue(pair.Key,out var value) || value!=pair.Value) { same=false; break; }
            if (!same)
            {
                using var stream=File.OpenRead(file);
                cached=new Typeface(stream,0,values);
                cachedValues=values;
                cachedPath=path;
                cachedHash=hash;
            }
            foreach (var axis in cached.VariationAxes)
            {
                float min=(float)axis.Minimum,max=(float)axis.Maximum;
                float value=values.TryGetValue(axis.Tag,out var v)?Mathf.Clamp((float)v,min,max):(float)axis.DefaultValue;
                data.axes.Add(new VectorText.Axis { tag=axis.Tag,minimum=min,maximum=max,defaultValue=(float)axis.DefaultValue,value=value });
                cachedValues[axis.Tag]=value;
            }
            if (string.IsNullOrEmpty(data.text)) return;

            // GlyphLoader returns Y down. Store Y up, normalized to one em.
            Vector2 PointOf(Point p)=>new((float)p.X,-(float)p.Y);
            var seen=new HashSet<int>();
            for (int i=0;i<data.text.Length;i++)
            {
                int code=char.ConvertToUtf32(data.text,i);
                if (char.IsHighSurrogate(data.text[i])) i++;
                if (!seen.Add(code)) continue;
                if (!cached.CharacterToGlyphMap.TryGetValue(code,out ushort index) || index==0)
                    throw new ArgumentException($"Missing glyph U+{code:X4} in {data.font.name}.");
                var glyph=new VectorText.Glyph { code=code,advance=(float)cached.AdvanceWidths[index],commands=new() };
                var geometry=cached.GetGlyphOutline(index,1);
                foreach (var figure in geometry.Figures)
                {
                    glyph.commands.Add(new VectorText.Command { end=PointOf(figure.StartPoint) });
                    foreach (var segment in figure.Segments)
                    {
                        glyph.commands.Add(segment switch
                        {
                            LineSegment line=>new VectorText.Command { degree=1,end=PointOf(line.Point) },
                            QuadraticBezierSegment q=>new VectorText.Command { degree=2,a=PointOf(q.Point1),end=PointOf(q.Point2) },
                            BezierSegment c=>new VectorText.Command { degree=3,a=PointOf(c.Point1),b=PointOf(c.Point2),end=PointOf(c.Point3) },
                            _=>throw new ArgumentException("Unsupported glyph curve in "+data.font.name)
                        });
                    }
                }
                if (glyph.commands.Count==0 && !char.IsWhiteSpace(data.text,i))
                    throw new ArgumentException($"No vector outline for U+{code:X4}. Use a TrueType, CFF or CFF2 font.");
                data.glyphs.Add(glyph);
            }
        }
    }
}
