using System;
using System.Collections.Generic;
using System.Numerics;

namespace GarageAR
{
    public enum DepthSource
    {
        /// <summary>Plane fitted to points tracked on the part: distance and tilt are measured.</summary>
        Plane,
        /// <summary>Few points: measured distance, part assumed to face the camera.</summary>
        Distance,
        /// <summary>No usable points: distance guessed from the usual size of that part.</summary>
        TypicalSize
    }

    /// <summary>
    /// Places a part in depth without a depth sensor. Works in camera space with rays (x, y, 1):
    /// on a plane 1/z = A x + B y + C, which is linear and can be fitted directly.
    /// Plain C#, no UnityEngine.
    /// </summary>
    public readonly struct DepthFit
    {
        public readonly struct Sample
        {
            public readonly Vector2 Ray; public readonly float Depth, Weight;
            public Sample(Vector2 ray, float depth, float weight) { Ray = ray; Depth = depth; Weight = weight; }
        }

        const float Tolerance = 0.05f;    // relative depth error of a point that agrees with the plane
        const float MaxTilt = 0.42f;      // cosine, about 65 degrees: beyond this the plane is not credible
        const int MinPlanePoints = 8, MinDistancePoints = 3, Rounds = 160;

        // Usual longest side in metres, indexed like PartAnalyzer.Names.
        static readonly float[] TypicalSize = { 1f, 1.4f, 1.15f, 1.05f, 1.7f, 1.7f, 0.45f, 0.4f, 1.35f, 1.2f, 0.25f, 0.65f, 1.2f };

        public readonly float A, B, C;
        public readonly DepthSource Source;
        public readonly int Points;

        DepthFit(float a, float b, float c, DepthSource source, int points) { A = a; B = b; C = c; Source = source; Points = points; }

        /// <summary>Distance along the camera axis for a ray (x, y, 1).</summary>
        public float Depth(Vector2 ray) => 1f / (A * ray.X + B * ray.Y + C);

        /// <param name="outline">Outline of the part as camera rays (x, y, 1).</param>
        public static DepthFit Solve(IReadOnlyList<Vector2> outline, int partClass, IReadOnlyList<Sample> samples)
        {
            var centre = Vector2.Zero;
            foreach (var p in outline) centre += p;
            centre /= outline.Count;
            float size = ShapeBuilder.Diameter(outline);
            float guess = TypicalSize[partClass] / Math.Max(size, 1e-3f);

            // A part can be cut by the frame, so the guess only rejects what is clearly something else (floor, wall).
            var near = new List<Sample>();
            foreach (var s in samples)
                if (s.Depth > guess * 0.3f && s.Depth < guess * 2.5f && s.Depth > 0.05f) near.Add(s);

            if (near.Count >= MinPlanePoints && FitPlane(near, centre, size, outline, out var plane)) return plane;
            if (near.Count >= MinDistancePoints)
            {
                near.Sort((p, q) => p.Depth.CompareTo(q.Depth));
                float half = 0f, sum = 0f;
                foreach (var s in near) half += s.Weight * 0.5f;
                foreach (var s in near) { sum += s.Weight; if (sum >= half) return Facing(centre, s.Depth, DepthSource.Distance, near.Count); }
            }
            return Facing(centre, guess, DepthSource.TypicalSize, 0);
        }

        // Plane through the centre of the part, perpendicular to the line of sight.
        static DepthFit Facing(Vector2 centre, float depth, DepthSource source, int points)
        {
            float k = 1f / (depth * (centre.LengthSquared() + 1f));
            return new DepthFit(centre.X * k, centre.Y * k, k, source, points);
        }

        static bool FitPlane(List<Sample> s, Vector2 centre, float size, IReadOnlyList<Vector2> outline, out DepthFit fit)
        {
            fit = default;
            var random = new Random(12345); // same points, same result
            float bestScore = 0f, total = 0f;
            Vector3 best = default;
            foreach (var p in s) total += p.Weight;
            for (int r = 0; r < Rounds; r++)
            {
                int i = random.Next(s.Count), j = random.Next(s.Count), k = random.Next(s.Count);
                if (i == j || j == k || i == k || !Through(s[i], s[j], s[k], centre, size, out var m)) continue;
                float score = 0f;
                foreach (var p in s) if (Agrees(m, p, centre)) score += p.Weight;
                if (score > bestScore) { bestScore = score; best = m; }
            }
            if (bestScore < total * 0.4f) return false;

            for (int pass = 0; pass < 3; pass++)
                if (!LeastSquares(s, centre, size, ref best)) return false;

            int count = 0;
            Vector2 mean = Vector2.Zero, sq = Vector2.Zero; float cross = 0f;
            foreach (var p in s)
                if (Agrees(best, p, centre))
                {
                    var d = (p.Ray - centre) / size;
                    count++; mean += d; sq += d * d; cross += d.X * d.Y;
                }
            if (count < MinPlanePoints) return false;
            mean /= count; sq = sq / count - mean * mean; cross = cross / count - mean.X * mean.Y;
            // The points must cover the part in both directions, or the tilt is noise.
            float half = (sq.X + sq.Y) * 0.5f;
            float narrow = half - (float)Math.Sqrt((sq.X - sq.Y) * (sq.X - sq.Y) * 0.25f + cross * cross);
            if (narrow < 0.07f * 0.07f) return false;

            float c = best.Z - best.X * centre.X - best.Y * centre.Y;
            var normal = new Vector3(best.X, best.Y, c);
            var sight = new Vector3(centre, 1f);
            if (Vector3.Dot(normal, sight) < MaxTilt * normal.Length() * sight.Length()) return false;
            foreach (var p in outline)
                if (best.X * p.X + best.Y * p.Y + c < best.Z * 0.2f) return false; // runs off towards the horizon
            fit = new DepthFit(best.X, best.Y, c, DepthSource.Plane, count);
            return true;
        }

        // m = (A, B, value at the centre)
        static bool Agrees(Vector3 m, Sample p, Vector2 centre)
        {
            var d = p.Ray - centre;
            return Math.Abs((m.X * d.X + m.Y * d.Y + m.Z) * p.Depth - 1f) < Tolerance;
        }

        static bool Through(Sample p, Sample q, Sample r, Vector2 centre, float size, out Vector3 m)
        {
            Vector2 u = q.Ray - p.Ray, v = r.Ray - p.Ray;
            float det = u.X * v.Y - u.Y * v.X;
            m = default;
            if (Math.Abs(det) < size * size * 0.01f) return false;
            float ip = 1f / p.Depth, du = 1f / q.Depth - ip, dv = 1f / r.Depth - ip;
            float a = (du * v.Y - dv * u.Y) / det, b = (dv * u.X - du * v.X) / det;
            m = new Vector3(a, b, ip + a * (centre.X - p.Ray.X) + b * (centre.Y - p.Ray.Y));
            return m.Z > 0f;
        }

        static bool LeastSquares(List<Sample> s, Vector2 centre, float size, ref Vector3 m)
        {
            // Normal equations on the agreeing points. The small ridge pulls weakly defined tilts to zero.
            double xx = 0, xy = 0, yy = 0, x1 = 0, y1 = 0, n = 0, xz = 0, yz = 0, z1 = 0;
            foreach (var p in s)
            {
                if (!Agrees(m, p, centre)) continue;
                double w = p.Weight * p.Depth * p.Depth; // the error that matters is relative depth
                double x = (p.Ray.X - centre.X) / size, y = (p.Ray.Y - centre.Y) / size, z = 1.0 / p.Depth;
                xx += w * x * x; xy += w * x * y; yy += w * y * y; x1 += w * x; y1 += w * y; n += w;
                xz += w * x * z; yz += w * y * z; z1 += w * z;
            }
            if (n <= 0) return false;
            double ridge = n * 1e-3;
            xx += ridge; yy += ridge;
            double det = xx * (yy * n - y1 * y1) - xy * (xy * n - y1 * x1) + x1 * (xy * y1 - yy * x1);
            if (Math.Abs(det) < 1e-12) return false;
            double a = (xz * (yy * n - y1 * y1) - xy * (yz * n - y1 * z1) + x1 * (yz * y1 - yy * z1)) / det;
            double b = (xx * (yz * n - y1 * z1) - xz * (xy * n - y1 * x1) + x1 * (xy * z1 - yz * x1)) / det;
            double c = (xx * (yy * z1 - yz * y1) - xy * (xy * z1 - yz * x1) + xz * (xy * y1 - yy * x1)) / det;
            m = new Vector3((float)(a / size), (float)(b / size), (float)c);
            return c > 0;
        }
    }
}
