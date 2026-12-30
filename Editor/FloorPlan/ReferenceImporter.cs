using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using PiDev.WorldFlow.FloorPlan;
using UnityEngine;
using SvgPathProperties;
using Cad=ACadSharp.Entities;
using ACadSharp.IO;

namespace PiDev.WorldFlow.Editor
{
    static class ReferenceImporter
    {
        const int CircleSteps=48, CurveSteps=16, BlockDepth=16;
        static readonly Regex Numbers=new(@"[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?");
        static float[] Values(string value)=>Numbers.Matches(value).Cast<Match>()
            .Select(m=>float.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();

        public static List<DwgReferenceDrawing> Read(string path)
        {
            var drawings=new List<DwgReferenceDrawing>();
            void Add(IEnumerable<Vector2> points,bool closed)
            {
                var line=new DwgReferenceDrawing { source=Path.GetFileName(path),entity=Guid.NewGuid().ToString("N"),closed=closed };
                foreach (var p in points) if (line.points.Count==0 || line.points[^1]!=p) line.points.Add(p);
                if (line.points.Count<2) return;
                if (line.points[0]==line.points[^1]) { line.closed=true; line.points.RemoveAt(line.points.Count-1); }
                drawings.Add(line);
            }

            string extension=Path.GetExtension(path).ToLowerInvariant();
            if (extension==".svg")
            {
                using var reader=XmlReader.Create(path,new XmlReaderSettings { DtdProcessing=DtdProcessing.Ignore,XmlResolver=null });
                Visit(XDocument.Load(reader).Root,Matrix4x4.Scale(new Vector3(1,-1,1)));
            }
            else
            {
                var doc=extension==".dwg"?DwgReader.Read(path):DxfReader.Read(path);
                foreach (var entity in doc.Entities) CadEntity(entity,0);
            }
            if (drawings.Count==0) throw new InvalidDataException("No supported drawing geometry was found.");
            return drawings;

            void CadEntity(Cad.Entity entity,int depth)
            {
                Vector2 XY(CSMath.XYZ p)=>new((float)p.X,(float)p.Y);
                switch (entity)
                {
                    case Cad.Line line: Add(new[]{XY(line.StartPoint),XY(line.EndPoint)},false); break;
                    case Cad.Circle c: Add(c.PolygonalVertexes(CircleSteps).Select(XY),c is not Cad.Arc); break;
                    case Cad.Ellipse ellipse: Add(ellipse.PolygonalVertexes(CircleSteps).Select(XY),ellipse.IsFullEllipse); break;
                    case Cad.Spline spline: Add(spline.PolygonalVertexes(CircleSteps).Select(XY),spline.IsClosed); break;
                    case Cad.IPolyline poly:
                        var vertices=poly.Vertices.ToList();
                        var points=new List<Vector2>();
                        Vector2 At(int i)=>new((float)vertices[i].Location[0],(float)vertices[i].Location[1]);
                        for (int i=0;i<vertices.Count;i++)
                        {
                            Vector2 a=At(i);
                            points.Add(a);
                            float bulge=(float)vertices[i].Bulge;
                            if (bulge==0 || i==vertices.Count-1 && !poly.IsClosed) continue;
                            Vector2 b=At((i+1)%vertices.Count);
                            Vector2 center=(a+b)/2+Vector2.Perpendicular(b-a)*((1-bulge*bulge)/(4*bulge));
                            float angle=4*Mathf.Atan(bulge)*Mathf.Rad2Deg;
                            for (int j=1;j<CurveSteps;j++)
                                points.Add(center+(Vector2)(Quaternion.AngleAxis(angle*j/CurveSteps,Vector3.forward)*(Vector3)(a-center)));
                        }
                        Add(points,poly.IsClosed);
                        break;
                    case Cad.Insert insert when depth<BlockDepth:
                        foreach (var child in insert.Explode()) CadEntity(child,depth+1);
                        break;
                }
            }

            void Visit(XElement node,Matrix4x4 matrix)
            {
                string kind=node.Name.LocalName;
                if (kind is "defs" or "clipPath" or "symbol" or "mask") return;
                string A(string key)=>(string)node.Attribute(key)??"";
                float N(string key)=>Values(A(key)).FirstOrDefault();
                foreach (Match m in Regex.Matches(A("transform"),@"(\w+)\s*\(([^)]*)\)"))
                {
                    float[] v=Values(m.Groups[2].Value);
                    if (v.Length==0) continue;
                    switch (m.Groups[1].Value)
                    {
                        case "translate": matrix*=Matrix4x4.Translate(new Vector3(v[0],v.Length>1?v[1]:0)); break;
                        case "scale": matrix*=Matrix4x4.Scale(new Vector3(v[0],v.Length>1?v[1]:v[0],1)); break;
                        case "rotate":
                            Vector3 pivot=v.Length==3?new Vector3(v[1],v[2]):Vector3.zero;
                            matrix*=Matrix4x4.TRS(pivot,Quaternion.AngleAxis(v[0],Vector3.forward),Vector3.one)*Matrix4x4.Translate(-pivot);
                            break;
                        case "matrix" when v.Length==6:
                            var t=Matrix4x4.identity;
                            t.SetRow(0,new Vector4(v[0],v[2],0,v[4]));
                            t.SetRow(1,new Vector4(v[1],v[3],0,v[5]));
                            matrix*=t;
                            break;
                    }
                }
                Vector2 P(double x,double y)=>matrix.MultiplyPoint3x4(new Vector3((float)x,(float)y));
                switch (kind)
                {
                    case "line": Add(new[]{P(N("x1"),N("y1")),P(N("x2"),N("y2"))},false); break;
                    case "rect":
                        float x=N("x"),y=N("y"),w=N("width"),h=N("height");
                        Add(new[]{P(x,y),P(x+w,y),P(x+w,y+h),P(x,y+h)},true);
                        break;
                    case "circle": case "ellipse":
                        float rx=kind=="circle"?N("r"):N("rx"),ry=kind=="circle"?rx:N("ry");
                        float cx=N("cx"),cy=N("cy");
                        Add(Enumerable.Range(0,CircleSteps).Select(i=>P(cx+rx*Math.Cos(2*Math.PI*i/CircleSteps),cy+ry*Math.Sin(2*Math.PI*i/CircleSteps))),true);
                        break;
                    case "polygon": case "polyline":
                        var values=Values(A("points"));
                        Add(Enumerable.Range(0,values.Length/2).Select(i=>P(values[i*2],values[i*2+1])),kind=="polygon");
                        break;
                    case "path":
                        var pathPoints=new List<Vector2>();
                        foreach (var part in new SvgPath(A("d")).GetParts())
                        {
                            Vector2 first=P(part.Start.X,part.Start.Y);
                            if (pathPoints.Count>0 && pathPoints[^1]!=first) { Add(pathPoints,false); pathPoints.Clear(); }
                            pathPoints.Add(first);
                            if (part.Properties is not LineCommand)
                                for (int j=1;j<CurveSteps;j++)
                                {
                                    var q=part.Properties.GetPointAtLength(part.Length*j/CurveSteps);
                                    pathPoints.Add(P(q.X,q.Y));
                                }
                            pathPoints.Add(P(part.End.X,part.End.Y));
                        }
                        Add(pathPoints,false);
                        break;
                }
                foreach (var child in node.Elements()) Visit(child,matrix);
            }
        }
    }
}
