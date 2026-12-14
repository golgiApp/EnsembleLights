using System;
using System.Linq;
using System.Numerics;

namespace EnsembleLights {
    // The game camera maps stage-local points to the screen by one projective transform (view-projection, viewport, stage placement).
    // Each frame this solves that 3x4 transform from a few exact projections, verifies it, and then projects thousands of rig
    // vertices with a few multiplies instead of one game call each. If too few reference points are in front of the camera or the fit
    // is not exact to a fraction of a pixel, the caller falls back to exact per-point projection for that frame.
    internal sealed class Projector {
        public delegate bool Exact(Vector3 local, out Vector2 screen);
        // Candidate reference points on a 3x3x3 grid around the rig; those in front of the camera are used.
        private static readonly Vector3[] Grid = BuildGrid();
        private static Vector3[] BuildGrid() {
            var g = new Vector3[27]; int n = 0;
            foreach (float x in new[] { -8f, 0f, 8f }) foreach (float y in new[] { 0f, 4.5f, 9f }) foreach (float z in new[] { -5f, -1f, 3f }) g[n++] = new Vector3(x, y, z);
            return g;
        }
        private static readonly Vector3 Check = new Vector3(2.3f, 4.1f, -1.7f);
        private Vector3 anchor;
        private readonly double[] m = new double[11];
        private double su = 1, sv = 1, mu, mv;
        private readonly Vector3[] used = new Vector3[27];
        private readonly Vector2[] seen = new Vector2[27];
        public bool Valid { get; private set; }
        public double Error { get; private set; }
        public int Points { get; private set; }

        public bool Calibrate(Exact exact) {
            Valid = false;
            int count = 0;
            bool[] xs = new bool[3], ys = new bool[3], zs = new bool[3];
            for (int i = 0; i < Grid.Length; i++) {
                Vector2 s;
                if (!exact(Grid[i], out s)) continue;
                used[count] = Grid[i]; seen[count] = s; count++;
                xs[i / 9] = true; ys[i / 3 % 3] = true; zs[i % 3] = true;
            }
            Points = count;
            // Need points spread in all three directions, or the fit is not determined.
            if (count < 8 || xs.Count(b => b) < 2 || ys.Count(b => b) < 2 || zs.Count(b => b) < 2) return false;
            var Reference = used; var uv = seen;
            // Depth is normalised at the centroid of the visible reference points. Depth is affine in position, so the
            // centroid of points in front of the camera is itself in front, and w > 0 then means "in front" for every point.
            anchor = Vector3.Zero;
            for (int i = 0; i < count; i++) anchor += Reference[i];
            anchor /= count;
            mu = 0; mv = 0;
            for (int i = 0; i < count; i++) { mu += uv[i].X; mv += uv[i].Y; }
            mu /= count; mv /= count;
            su = 0; for (int i = 0; i < count; i++) su = Math.Max(su, Math.Max(Math.Abs(uv[i].X - mu), Math.Abs(uv[i].Y - mv)));
            if (su < 1) return false;
            sv = su;
            // Least squares on u(c.X + 1) = a.X + a4 and v(c.X + 1) = b.X + b4, eleven unknowns.
            var ata = new double[11, 12];
            var row = new double[11];
            for (int i = 0; i < count; i++) {
                Vector3 X = Reference[i] - anchor;
                Vector2 s = uv[i];
                double u = (s.X - mu) / su, v = (s.Y - mv) / sv;
                for (int eq = 0; eq < 2; eq++) {
                    Array.Clear(row, 0, 11);
                    double rhs = eq == 0 ? u : v;
                    int b = eq == 0 ? 0 : 4;
                    row[b] = X.X; row[b + 1] = X.Y; row[b + 2] = X.Z; row[b + 3] = 1;
                    row[8] = -rhs * X.X; row[9] = -rhs * X.Y; row[10] = -rhs * X.Z;
                    for (int r = 0; r < 11; r++) {
                        if (row[r] == 0) continue;
                        for (int c = 0; c < 11; c++) ata[r, c] += row[r] * row[c];
                        ata[r, 11] += row[r] * rhs;
                    }
                }
            }
            if (!Solve(ata, m)) return false;
            Valid = true;
            Vector2 check, fit;
            Error = 0;
            for (int i = 0; i < count; i++) { if (!Project(Reference[i], out fit)) { Valid = false; return false; } Error = Math.Max(Error, Vector2.Distance(fit, uv[i])); }
            if (exact(Check, out check)) { if (!Project(Check, out fit)) { Valid = false; return false; } Error = Math.Max(Error, Vector2.Distance(fit, check)); }
            Valid = Error < .75;
            return Valid;
        }

        public bool Project(Vector3 p, out Vector2 screen) {
            p -= anchor;
            double w = m[8] * p.X + m[9] * p.Y + m[10] * p.Z + 1;
            if (w <= 1e-4) { screen = new Vector2(float.NaN); return false; }
            double u = (m[0] * p.X + m[1] * p.Y + m[2] * p.Z + m[3]) / w, v = (m[4] * p.X + m[5] * p.Y + m[6] * p.Z + m[7]) / w;
            screen = new Vector2((float)(u * su + mu), (float)(v * sv + mv));
            return true;
        }

        private static bool Solve(double[,] a, double[] x) {
            int n = 11;
            for (int c = 0; c < n; c++) {
                int pivot = c;
                for (int r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[pivot, c])) pivot = r;
                if (Math.Abs(a[pivot, c]) < 1e-12) return false;
                if (pivot != c) for (int k = 0; k <= n; k++) { double t = a[c, k]; a[c, k] = a[pivot, k]; a[pivot, k] = t; }
                for (int r = 0; r < n; r++) {
                    if (r == c) continue;
                    double f = a[r, c] / a[c, c];
                    if (f == 0) continue;
                    for (int k = c; k <= n; k++) a[r, k] -= f * a[c, k];
                }
            }
            for (int r = 0; r < n; r++) x[r] = a[r, n] / a[r, r];
            return true;
        }
    }
}
