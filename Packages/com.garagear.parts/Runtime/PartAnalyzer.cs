using System;

namespace GarageAR
{
    /// <summary>
    /// Turns the network output into what the overlay shader needs: smoothed per-class
    /// probabilities, the part being pointed at, and a local frame to anchor the mesh to it.
    /// Plain C#, no UnityEngine, so it can be tested outside the editor.
    /// Coordinates are 0..1 with the origin at the TOP-left; textures are written bottom row first.
    /// </summary>
    public sealed class PartAnalyzer
    {
        public const int ClassCount = 13;

        public static readonly string[] Names =
        {
            "", "Cofano", "Porta anteriore", "Porta posteriore", "Paraurti anteriore",
            "Paraurti posteriore", "Faro anteriore", "Fanale posteriore", "Parabrezza",
            "Lunotto", "Specchietto", "Ruota", "Bagagliaio"
        };

        const int MinCells = 10;          // smaller blobs are noise
        const int FramesToSwitch = 2;     // consecutive frames before the focus moves
        const int FramesToLose = 6;
        const float SmoothingTime = 0.07f;

        public readonly int Width, Height;
        /// <summary>Three RGBA32 textures: classes 1-4, 5-8, 9-12.</summary>
        public readonly byte[][] Probabilities;
        /// <summary>R8 mask of the focused component, slightly dilated.</summary>
        public readonly byte[] FocusMask;

        public int FocusClass { get; private set; }
        public float FocusAge { get; private set; }
        public float FocusConfidence { get; private set; }
        // Local frame of the focused part: centre, unit axis (aspect-corrected space) and half length.
        public float CenterX { get; private set; }
        public float CenterY { get; private set; }
        public float AxisX { get; private set; } = 1f;
        public float AxisY { get; private set; }
        public float Extent { get; private set; } = 0.1f;
        /// <summary>Top edge of the focused part, for the name tag.</summary>
        public float Top { get; private set; }

        readonly float[] _smooth;
        readonly byte[] _label;
        readonly int[] _component, _stack;
        readonly bool[] _focusCells, _focusExact; // dilated and exact footprint of the focused component
        bool _started;
        int _pendingClass, _pendingFrames, _lostFrames;

        public PartAnalyzer(int width, int height)
        {
            Width = width; Height = height;
            int n = width * height;
            Probabilities = new[] { new byte[n * 4], new byte[n * 4], new byte[n * 4] };
            FocusMask = new byte[n];
            _smooth = new float[n * ClassCount];
            _label = new byte[n];
            _component = new int[n];
            _stack = new int[n];
            _focusCells = new bool[n];
            _focusExact = new bool[n];
        }

        /// <summary>True when the point (0..1, top-left origin) is on the highlighted part.</summary>
        public bool HitsFocus(float x, float y)
        {
            if (FocusClass == 0 || !(x >= 0f && y >= 0f && x < 1f && y < 1f)) return false;
            return _focusCells[(int)(y * Height) * Width + (int)(x * Width)];
        }

        /// <summary>
        /// Signed field of the highlighted component, row 0 = top: positive inside, zero where the part
        /// and its strongest rival are equally likely. Its zero level is the outline, finer than the grid.
        /// </summary>
        public float[] FocusField()
        {
            int n = Width * Height;
            var field = new float[n];
            for (int i = 0; i < n; i++)
            {
                float own = _smooth[FocusClass * n + i], rival = 0f;
                for (int c = 0; c < ClassCount; c++)
                    if (c != FocusClass) rival = Math.Max(rival, _smooth[c * n + i]);
                field[i] = own - rival;
                // Cells of another blob of the same class must not join this outline.
                if (!_focusExact[i]) field[i] = Math.Min(field[i], -0.02f);
            }
            return field;
        }

        /// <param name="probs">1 x 13 x H x W, softmax, first row = top.</param>
        /// <param name="aspect">Width / height of the camera frame.</param>
        public void Process(ReadOnlySpan<float> probs, float aimX, float aimY, float aspect, float dt)
        {
            int n = Width * Height;
            float k = _started ? 1f - (float)Math.Exp(-dt / SmoothingTime) : 1f;
            _started = true;
            for (int i = 0; i < _smooth.Length; i++) _smooth[i] += (probs[i] - _smooth[i]) * k;

            for (int i = 0; i < n; i++)
            {
                int best = 0; float bp = _smooth[i];
                for (int c = 1; c < ClassCount; c++)
                {
                    float p = _smooth[c * n + i];
                    if (p > bp) { bp = p; best = c; }
                }
                _label[i] = (byte)best;
            }
            WriteProbabilities();
            LabelComponents();
            UpdateFocus(aimX, aimY, aspect, dt);
        }

        void WriteProbabilities()
        {
            int n = Width * Height;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    int src = y * Width + x, dst = ((Height - 1 - y) * Width + x) * 4;
                    for (int c = 0; c < 12; c++)
                        Probabilities[c >> 2][dst + (c & 3)] = (byte)(_smooth[(c + 1) * n + src] * 255f + 0.5f);
                }
        }

        void LabelComponents()
        {
            Array.Clear(_component, 0, _component.Length);
            int next = 0;
            for (int s = 0; s < _label.Length; s++)
            {
                if (_label[s] == 0 || _component[s] != 0) continue;
                int id = ++next, count = 0, sp = 0; byte cls = _label[s];
                _component[s] = id; _stack[sp++] = s;
                while (sp > 0)
                {
                    int i = _stack[--sp], x = i % Width, y = i / Width; count++;
                    if (x > 0) Visit(i - 1); if (x < Width - 1) Visit(i + 1);
                    if (y > 0) Visit(i - Width); if (y < Height - 1) Visit(i + Width);
                }
                if (count >= MinCells) continue;
                for (int i = 0; i < _component.Length; i++) if (_component[i] == id) _component[i] = -1;

                void Visit(int j)
                {
                    if (_component[j] != 0 || _label[j] != cls) return;
                    _component[j] = id; _stack[sp++] = j;
                }
            }
        }

        void UpdateFocus(float aimX, float aimY, float aspect, float dt)
        {
            int id = 0;
            int aimed = ComponentAt(aimX, aimY);
            if (aimed != 0 && IsFocused(aimed)) { id = aimed; _pendingFrames = 0; }
            else if (aimed != 0)
            {
                int cls = ClassOf(aimed);
                _pendingFrames = cls == _pendingClass ? _pendingFrames + 1 : 1;
                _pendingClass = cls;
                if (_pendingFrames >= FramesToSwitch || FocusClass == 0)
                {
                    FocusClass = cls; FocusAge = 0f; _pendingFrames = 0;
                    Array.Clear(FocusMask, 0, FocusMask.Length);
                    Measure(aimed, aspect, 1f);
                    Paint(aimed);
                    _lostFrames = 0;
                    return;
                }
                id = FollowFocused();
            }
            else _pendingFrames = 0;

            if (FocusClass == 0) return;
            FocusAge += dt;
            if (id != 0)
            {
                _lostFrames = 0;
                Measure(id, aspect, 1f - (float)Math.Exp(-dt / 0.08f));
                Paint(id);
            }
            else if (++_lostFrames > FramesToLose)
            {
                FocusClass = 0; FocusConfidence = 0f;
                Array.Clear(FocusMask, 0, FocusMask.Length);
                Array.Clear(_focusCells, 0, _focusCells.Length);
                Array.Clear(_focusExact, 0, _focusExact.Length);
            }
        }

        int ClassOf(int component) => _label[Array.IndexOf(_component, component)];

        /// <summary>Component under the reticle, or the closest one within a few cells.</summary>
        int ComponentAt(float ax, float ay)
        {
            int cx = Math.Clamp((int)(ax * Width), 0, Width - 1), cy = Math.Clamp((int)(ay * Height), 0, Height - 1);
            int best = 0, bestD = 10;
            for (int dy = -3; dy <= 3; dy++)
                for (int dx = -3; dx <= 3; dx++)
                {
                    int x = cx + dx, y = cy + dy, d = dx * dx + dy * dy;
                    if (d >= bestD || x < 0 || y < 0 || x >= Width || y >= Height) continue;
                    int id = _component[y * Width + x];
                    if (id > 0) { best = id; bestD = d; }
                }
            return best;
        }

        bool IsFocused(int component)
        {
            if (FocusClass == 0) return false;
            for (int i = 0; i < _component.Length; i++)
                if (_component[i] == component && _focusCells[i] && _label[i] == FocusClass) return true;
            return false;
        }

        /// <summary>Same-class component that overlaps the previous mask the most.</summary>
        int FollowFocused()
        {
            if (FocusClass == 0) return 0;
            int best = 0, bestCount = 0;
            Array.Clear(_stack, 0, _stack.Length); // reused as a histogram by component id
            for (int i = 0; i < _component.Length; i++)
            {
                int id = _component[i];
                if (id <= 0 || !_focusCells[i] || _label[i] != FocusClass) continue;
                if (++_stack[id] > bestCount) { bestCount = _stack[id]; best = id; }
            }
            return best;
        }

        void Measure(int id, float aspect, float k)
        {
            int n = Width * Height, count = 0, top = Height;
            double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, conf = 0;
            for (int i = 0; i < n; i++)
            {
                if (_component[i] != id) continue;
                int row = i / Width;
                double x = (i % Width + 0.5) / Width * aspect, y = (row + 0.5) / Height;
                count++; sx += x; sy += y; sxx += x * x; syy += y * y; sxy += x * y;
                conf += _smooth[FocusClass * n + i];
                if (row < top) top = row;
            }
            double mx = sx / count, my = sy / count;
            double vx = sxx / count - mx * mx, vy = syy / count - my * my, vxy = sxy / count - mx * my;
            double root = Math.Sqrt((vx - vy) * (vx - vy) + 4 * vxy * vxy);
            // Nearly round parts (wheels) have no stable axis: keep the mesh upright.
            double angle = root < 0.35 * (vx + vy) ? 0 : 0.5 * Math.Atan2(2 * vxy, vx - vy);
            float ax = (float)Math.Cos(angle), ay = (float)Math.Sin(angle);
            if (k < 1f && ax * AxisX + ay * AxisY < 0) { ax = -ax; ay = -ay; }

            CenterX += ((float)(mx / aspect) - CenterX) * k;
            CenterY += ((float)my - CenterY) * k;
            Extent += ((float)(2.0 * Math.Sqrt((vx + vy + root) * 0.5)) - Extent) * k;
            Top += ((float)top / Height - Top) * k;
            FocusConfidence += ((float)(conf / count) - FocusConfidence) * k;
            float nx = AxisX + (ax - AxisX) * k, ny = AxisY + (ay - AxisY) * k;
            float len = (float)Math.Sqrt(nx * nx + ny * ny);
            if (len > 1e-4f) { AxisX = nx / len; AxisY = ny / len; }
        }

        void Paint(int id)
        {
            // Dilated by two cells: the shader cuts the exact edge using the class probabilities.
            Array.Clear(_focusCells, 0, _focusCells.Length);
            for (int i = 0; i < _component.Length; i++)
            {
                _focusExact[i] = _component[i] == id;
                if (!_focusExact[i]) continue;
                int x = i % Width, y = i / Width;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int u = x + dx, v = y + dy;
                        if (u >= 0 && v >= 0 && u < Width && v < Height) _focusCells[v * Width + u] = true;
                    }
            }
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    FocusMask[(Height - 1 - y) * Width + x] = _focusCells[y * Width + x] ? (byte)255 : (byte)0;
        }
    }
}
