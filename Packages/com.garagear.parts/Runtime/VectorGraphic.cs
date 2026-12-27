using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace GarageAR
{
    /// <summary>Small line icon drawn with vertices: no textures, sharp at any size.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class LineIcon : MaskableGraphic
    {
        /// <summary>Pairs of points, -1..1.</summary>
        public Vector2[] Lines { set { _lines = value; SetVerticesDirty(); } }
        Vector2[] _lines = new Vector2[0];
        const float Width = 0.17f;

        public static readonly Vector2[] Scan = Corners();
        public static readonly Vector2[] Mesh = Triangles();

        static Vector2[] Corners()
        {
            var l = new List<Vector2>();
            foreach (var s in new[] { new Vector2(-1, -1), new Vector2(-1, 1), new Vector2(1, 1), new Vector2(1, -1) })
            {
                Vector2 c = s * 0.8f;
                l.Add(c); l.Add(c - new Vector2(s.x * 0.55f, 0f));
                l.Add(c); l.Add(c - new Vector2(0f, s.y * 0.55f));
            }
            l.Add(new Vector2(-0.3f, 0f)); l.Add(new Vector2(0.3f, 0f));
            return l.ToArray();
        }

        static Vector2[] Triangles()
        {
            Vector2 t = new Vector2(0f, 0.8f), l = new Vector2(-0.9f, -0.7f), r = new Vector2(0.9f, -0.7f);
            Vector2 a = (t + l) * 0.5f, b = (t + r) * 0.5f, c = (l + r) * 0.5f;
            return new[] { t, l, l, r, r, t, a, b, b, c, c, a };
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            float k = Mathf.Min(r.width, r.height) * 0.5f, w = Width * 0.5f * k;
            for (int i = 0; i + 1 < _lines.Length; i += 2)
            {
                Vector2 a = r.center + _lines[i] * k, b = r.center + _lines[i + 1] * k;
                Vector2 d = (b - a).normalized * w, n = new Vector2(-d.y, d.x);
                int v = vh.currentVertCount;
                vh.AddVert(a - d - n, color, Vector4.zero); vh.AddVert(a - d + n, color, Vector4.zero);
                vh.AddVert(b + d + n, color, Vector4.zero); vh.AddVert(b + d - n, color, Vector4.zero);
                vh.AddTriangle(v, v + 1, v + 2); vh.AddTriangle(v + 2, v + 3, v);
            }
        }
    }

    /// <summary>Flat preview of a part mesh for its card.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class MeshThumb : MaskableGraphic
    {
        PartMesh _part;
        public void Show(PartMesh part) { _part = part; SetVerticesDirty(); }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (_part == null) return;
            Rect r = rectTransform.rect;
            var b = _part.LocalBounds;
            float k = Mathf.Min(r.width / Mathf.Max(b.size.x, 1e-4f), r.height / Mathf.Max(b.size.y, 1e-4f));
            var v = _part.Vertices; var t = _part.Triangles;
            for (int i = 0; i < t.Length; i += 3)
            {
                Color c = color * _part.Color;
                c.a *= 0.45f + 0.5f * PartMesh.Tone(i / 3);
                for (int j = 0; j < 3; j++)
                    vh.AddVert(r.center + (Vector2)(v[t[i + j]] - b.center) * k, c, Vector4.zero);
                vh.AddTriangle(i, i + 1, i + 2);
            }
        }
    }
}
