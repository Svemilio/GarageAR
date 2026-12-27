using System;
using System.Collections.Generic;
using System.Numerics;

namespace GarageAR
{
    /// <summary>
    /// 2D geometry of a part: outline of the mask, regular resampling, triangulation with interior
    /// vertices. Plain C#, no UnityEngine, so it can be tested outside the editor.
    /// </summary>
    public static class ShapeBuilder
    {
        /// <summary>
        /// Longest closed zero-level line of a field sampled at cell centres (marching squares).
        /// Points are 0..1 with the origin at the TOP-left. Null when there is no area.
        /// Holes are ignored: a part is a filled outline.
        /// </summary>
        public static List<Vector2> Outline(float[] field, int w, int h)
        {
            // One ring of padding outside the grid, so parts cut by the frame still close.
            float At(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? -0.5f : field[y * w + x];
            // Crossing points are identified by the grid edge they sit on: (cell, 0 = towards +x, 1 = towards +y).
            int Key(int x, int y, int dir) => ((y + 1) * (w + 2) + x + 1) * 2 + dir;
            Vector2 Point(int key)
            {
                int cell = key >> 1, x = cell % (w + 2) - 1, y = cell / (w + 2) - 1;
                bool alongX = (key & 1) == 0;
                float a = At(x, y), b = alongX ? At(x + 1, y) : At(x, y + 1);
                float t = a / (a - b);
                return new Vector2((x + 0.5f + (alongX ? t : 0f)) / w, (y + 0.5f + (alongX ? 0f : t)) / h);
            }

            var next = new Dictionary<int, int>();
            for (int y = -1; y < h; y++)
                for (int x = -1; x < w; x++)
                {
                    bool a = At(x, y) > 0f, b = At(x + 1, y) > 0f, c = At(x + 1, y + 1) > 0f, d = At(x, y + 1) > 0f;
                    int top = Key(x, y, 0), right = Key(x + 1, y, 1), bottom = Key(x, y + 1, 0), left = Key(x, y, 1);
                    // Each segment keeps the inside on the same hand, so segments chain into loops.
                    // Walking the square a-b-c-d, a line enters where inside starts and leaves where it ends.
                    int start0 = -1, start1 = -1, end0 = -1, end1 = -1;
                    void Side(bool from, bool to, int key)
                    {
                        if (from == to) return;
                        if (to) { if (start0 < 0) start0 = key; else start1 = key; }
                        else { if (end0 < 0) end0 = key; else end1 = key; }
                    }
                    Side(a, b, top); Side(b, c, right); Side(c, d, bottom); Side(d, a, left);
                    if (start0 < 0) continue;
                    if (start1 < 0) { next[start0] = end0; continue; }
                    // Saddle: keep the two inside corners separate.
                    if (a) { next[left] = top; next[right] = bottom; }
                    else { next[top] = right; next[bottom] = left; }
                }

            List<Vector2> best = null;
            float bestArea = 0f;
            var seen = new HashSet<int>();
            foreach (int first in next.Keys)
            {
                if (seen.Contains(first)) continue;
                var loop = new List<Vector2>();
                int key = first;
                while (seen.Add(key)) { loop.Add(Point(key)); if (!next.TryGetValue(key, out key)) break; }
                float area = Math.Abs(SignedArea(loop));
                if (loop.Count > 2 && area > bestArea) { bestArea = area; best = loop; }
            }
            return best;
        }

        public static float SignedArea(IReadOnlyList<Vector2> p)
        {
            double s = 0;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) s += (double)p[j].X * p[i].Y - (double)p[i].X * p[j].Y;
            return (float)(s * 0.5);
        }

        /// <summary>Longest distance between two points.</summary>
        public static float Diameter(IReadOnlyList<Vector2> p)
        {
            float best = 0f;
            for (int i = 0; i < p.Count; i++)
                for (int j = i + 1; j < p.Count; j++) best = Math.Max(best, Vector2.DistanceSquared(p[i], p[j]));
            return (float)Math.Sqrt(best);
        }

        /// <summary>Removes the grid staircase without shrinking the shape (Taubin smoothing).</summary>
        public static void Smooth(List<Vector2> p, int rounds)
        {
            if (p.Count < 5) return;
            var q = new Vector2[p.Count];
            for (int r = 0; r < rounds * 2; r++)
            {
                float k = (r & 1) == 0 ? 0.5f : -0.52f;
                for (int i = 0; i < q.Length; i++)
                {
                    var mid = (p[(i + q.Length - 1) % q.Length] + p[(i + 1) % q.Length]) * 0.5f;
                    q[i] = p[i] + (mid - p[i]) * k;
                }
                for (int i = 0; i < q.Length; i++) p[i] = q[i];
            }
        }

        /// <summary>Same closed line with points at a regular distance.</summary>
        public static List<Vector2> Resample(IReadOnlyList<Vector2> p, float step)
        {
            float total = 0f;
            for (int i = 0; i < p.Count; i++) total += Vector2.Distance(p[i], p[(i + 1) % p.Count]);
            int n = Math.Max(3, (int)Math.Round(total / step));
            float gap = total / n, walked = 0f;
            var r = new List<Vector2>(n);
            for (int i = 0; i < p.Count && r.Count < n; i++)
            {
                Vector2 a = p[i], b = p[(i + 1) % p.Count];
                float len = Vector2.Distance(a, b);
                while (r.Count < n && r.Count * gap <= walked + len)
                    r.Add(len > 0f ? Vector2.Lerp(a, b, (r.Count * gap - walked) / len) : a);
                walked += len;
            }
            return r;
        }

        public static bool Contains(IReadOnlyList<Vector2> poly, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if (poly[i].Y > p.Y != poly[j].Y > p.Y &&
                    p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) inside = !inside;
            return inside;
        }

        static float DistanceToEdge(IReadOnlyList<Vector2> poly, Vector2 p)
        {
            float best = float.MaxValue;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                Vector2 e = poly[i] - poly[j], d = p - poly[j];
                float t = Math.Clamp(Vector2.Dot(d, e) / Math.Max(e.LengthSquared(), 1e-12f), 0f, 1f);
                best = Math.Min(best, (d - e * t).LengthSquared());
            }
            return (float)Math.Sqrt(best);
        }

        /// <summary>
        /// Fills an outline with evenly sized triangles. The first vertices are the outline itself,
        /// the others are interior points on a triangular grid. Triangles are clockwise seen with y up.
        /// </summary>
        public static void Triangulate(IReadOnlyList<Vector2> outline, float step, List<Vector2> vertices, List<int> triangles)
        {
            vertices.Clear(); triangles.Clear();
            vertices.AddRange(outline);
            Vector2 min = outline[0], max = outline[0];
            foreach (var p in outline) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            float rowStep = step * 0.8660254f;
            int row = 0;
            for (float y = min.Y + rowStep * 0.5f; y < max.Y; y += rowStep, row++)
                for (float x = min.X + ((row & 1) == 0 ? 0.25f : 0.75f) * step; x < max.X; x += step)
                {
                    var p = new Vector2(x, y);
                    if (Contains(outline, p) && DistanceToEdge(outline, p) > step * 0.55f) vertices.Add(p);
                }

            Delaunay(vertices, min, max, triangles);
            // Delaunay fills the convex hull: drop what falls outside the outline.
            for (int t = triangles.Count - 3; t >= 0; t -= 3)
            {
                Vector2 a = vertices[triangles[t]], b = vertices[triangles[t + 1]], c = vertices[triangles[t + 2]];
                float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                if (Math.Abs(area) < step * step * 1e-3f || !Contains(outline, (a + b + c) / 3f)) triangles.RemoveRange(t, 3);
                else if (area > 0f) (triangles[t + 1], triangles[t + 2]) = (triangles[t + 2], triangles[t + 1]);
            }
        }

        // Bowyer-Watson. A part has a few hundred points, so the simple version is fast enough.
        static void Delaunay(List<Vector2> pts, Vector2 min, Vector2 max, List<int> triangles)
        {
            int n = pts.Count;
            Vector2 mid = (min + max) * 0.5f;
            float r = Math.Max(max.X - min.X, max.Y - min.Y) * 20f;
            var all = new List<Vector2>(pts) { mid + new Vector2(-r, -r), mid + new Vector2(r, -r), mid + new Vector2(0f, r) };
            var tris = new List<(int a, int b, int c, double x, double y, double rr)> { Circle(all, n, n + 1, n + 2) };
            var border = new Dictionary<(int, int), (int a, int b)>();
            for (int i = 0; i < n; i++)
            {
                border.Clear();
                for (int t = tris.Count - 1; t >= 0; t--)
                {
                    var k = tris[t];
                    double dx = all[i].X - k.x, dy = all[i].Y - k.y;
                    if (dx * dx + dy * dy >= k.rr) continue;
                    Edge(k.a, k.b); Edge(k.b, k.c); Edge(k.c, k.a);
                    tris[t] = tris[^1]; tris.RemoveAt(tris.Count - 1);
                }
                foreach (var e in border.Values) tris.Add(Circle(all, e.a, e.b, i));
            }
            foreach (var k in tris)
                if (k.a < n && k.b < n && k.c < n) { triangles.Add(k.a); triangles.Add(k.b); triangles.Add(k.c); }

            void Edge(int a, int b)
            {
                var key = a < b ? (a, b) : (b, a);
                if (!border.Remove(key)) border.Add(key, (a, b)); // shared by two removed triangles
            }
        }

        static (int, int, int, double, double, double) Circle(List<Vector2> p, int a, int b, int c)
        {
            double ax = p[a].X, ay = p[a].Y, bx = p[b].X - ax, by = p[b].Y - ay, cx = p[c].X - ax, cy = p[c].Y - ay;
            double d = 2.0 * (bx * cy - by * cx);
            if (Math.Abs(d) < 1e-18) return (a, b, c, ax, ay, double.MaxValue); // flat: replaced by the next point
            double b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
            double ux = (cy * b2 - by * c2) / d, uy = (bx * c2 - cx * b2) / d;
            return (a, b, c, ax + ux, ay + uy, ux * ux + uy * uy);
        }
    }
}
