using System;
using System.Collections.Generic;
using System.Numerics;

namespace EnsembleLights {
    // All points are stage-local metres; the view places them in the world.
    internal interface IStageView {
        Vector3 Eye { get; }
        // How far behind the scenery a pixel may be and still show.
        float Tolerance { get; set; }
        // Width of one screen pixel at a point.
        float PixelAt(Vector3 point);
        void Face(Vector3 a, Vector3 b, Vector3 c, uint colorA, uint colorB, uint colorC);
    }

    // Everything the rig needs from the show and the operator for one frame.
    internal sealed class Cue {
        public Look Look;
        public bool MotionPaused, VerticalWave;
        public float TrussSpeed = 1;
        public Formation Formation;
        public BarMode BarMode;
        public HashSet<int> Disabled = new HashSet<int>();
        public float Brightness = 1.3f, Reach = 1.25f;
        // Truss rows in use, from the lowest up.
        public int Rows = Design.Rows;
        // Metres added to the height of everything that hangs.
        public float Height;
        public bool Trusses = true, HideUnlit, Calm;
    }

    // Geometry is expressed in stage-local metres. +Z faces the audience, +X is audience right.
    // Faces are culled by their outward normal; the frame is right-handed, as FFXIV's world is.
    //
    // Layout, after Phish's touring rig: a high fixed mother grid, and under it twelve independent truss sticks on hoists
    // in three rows of four. Each stick carries three wash heads (the 3 x 12 chromatic grid, one row per octave, C to B
    // left to right) and one tilting pixel bar. Six beam spots stand on the deck in the wings and four flash blocks sit on
    // the downstage sticks.
    internal sealed class StageRig {
        private readonly IStageView view;
        internal StageRig(IStageView view) { this.view = view; }
        public int Faces;

        public static readonly float[] RowHeight = { 3.4f, 4.6f, 5.8f }, RowDepth = { -1.8f, -2.6f, -3.4f };
        public const float StickHalf = 1.45f, StickPitch = 3.1f, MotherHeight = 8.6f, HeadSpacing = .95f;
        public static readonly float[] SpotX = { -7.1f, -6.0f, -4.9f, 4.9f, 6.0f, 7.1f };
        public const float SpotDepth = -2.4f;

        private static readonly Vector3 Up = Vector3.UnitY, Right = Vector3.UnitX, Front = Vector3.UnitZ;
        private static readonly Vector3 Key = Vector3.Normalize(new Vector3(.35f, .8f, .55f));
        private static readonly Vector3 Steel = new Vector3(.42f, .45f, .48f);
        private static readonly Vector3 Body = new Vector3(.10f, .105f, .12f);

        // Live state: stick height offset and roll, bar tilt and pan. Exposed for the operator's map.
        public readonly float[] StickRise = new float[Design.Sticks], StickRoll = new float[Design.Sticks];
        private readonly float[] barTilt = new float[Design.Sticks], barPan = new float[Design.Sticks];
        public readonly Vector3[] LiveColor = new Vector3[Design.FixtureCount];
        public readonly float[] LiveLevel = new float[Design.FixtureCount];
        private float phase, spin, lift;
        private bool lifted;
        public float MotionFan { get; private set; }
        private Cue cue;

        public static float StickX(int stick) { return (stick % Design.SticksPerRow - 1.5f) * StickPitch; }

        private static uint Color(Vector3 rgb, float alpha) {
            rgb = Vector3.Clamp(rgb, Vector3.Zero, Vector3.One);
            return (uint)(rgb.X * 255) | (uint)(rgb.Y * 255) << 8 | (uint)(rgb.Z * 255) << 16 | (uint)(Math.Min(1, Math.Max(0, alpha)) * 255) << 24;
        }
        private static Vector3 Shade(Vector3 normal, Vector3 color) { return color * (.45f + .85f * Math.Max(0, Vector3.Dot(normal, Key))); }
        private static float Clamp01(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

        // ---- primitives ----
        private void Tri(Vector3 a, Vector3 b, Vector3 c, uint color) { view.Face(a, b, c, color, color, color); Faces++; }
        // A flat ribbon turned toward the camera, never thinner than a pixel or so.
        private void Line(Vector3 a, Vector3 b, uint color, float metres) {
            var side = Vector3.Cross(b - a, view.Eye - (a + b) * .5f);
            if (side.LengthSquared() < 1e-10f) return;
            side = Vector3.Normalize(side);
            var sa = side * (.5f * Math.Max(metres, 1.3f * view.PixelAt(a)));
            var sb = side * (.5f * Math.Max(metres, 1.3f * view.PixelAt(b)));
            Tri(a - sa, a + sa, b + sb, color); Tri(a - sa, b + sb, b - sb, color);
        }
        private bool Away(Vector3 point, Vector3 normal) { return Vector3.Dot(normal, view.Eye - point) <= 0; }
        private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, uint color, bool cull) {
            if (cull && Away(a, Vector3.Cross(b - a, d - a))) return;
            Tri(a, b, c, color); Tri(a, c, d, color);
        }
        // x, y, z must be right-handed (x × y along z).
        private void Box(Vector3 center, Vector3 x, Vector3 y, Vector3 z, Vector3 color) {
            BoxFace(center + z, x, y, color); BoxFace(center - z, -x, y, color);
            BoxFace(center + x, -z, y, color); BoxFace(center - x, z, y, color);
            BoxFace(center + y, x, -z, color); BoxFace(center - y, x, z, color);
        }
        private void BoxFace(Vector3 c, Vector3 x, Vector3 y, Vector3 color) {
            var n = Vector3.Cross(x, y);
            if (n.LengthSquared() < 1e-12f) return;
            Quad(c - x - y, c + x - y, c + x + y, c - x + y, Color(Shade(Vector3.Normalize(n), color), 1), true);
        }
        private void Can(Vector3 center, Vector3 axis, Vector3 x, Vector3 y, float radius, float back, float front, Vector3 color) {
            const int sides = 10;
            var b = center - axis * back; var f = center + axis * front;
            for (int j = 0; j < sides; j++) {
                double a0 = j * 2 * Math.PI / sides, a1 = (j + 1) * 2 * Math.PI / sides;
                var u0 = x * (float)Math.Cos(a0) + y * (float)Math.Sin(a0);
                var u1 = x * (float)Math.Cos(a1) + y * (float)Math.Sin(a1);
                Quad(b + u0 * radius, b + u1 * radius, f + u1 * radius, f + u0 * radius, Color(Shade(Vector3.Normalize(u0 + u1), color), 1), true);
            }
            Disc(b, y * radius, x * radius, Shade(-axis, color), 1, true, sides);
        }
        private void Disc(Vector3 center, Vector3 x, Vector3 y, Vector3 color, float opacity, bool cull, int sides = 12) {
            if (opacity <= .004f) return;
            if (cull && Away(center, Vector3.Cross(x, y))) return;
            uint tint = Color(color, opacity);
            var prev = center + x;
            for (int i = 1; i <= sides; i++) {
                double a = i * 2 * Math.PI / sides;
                var point = center + x * (float)Math.Cos(a) + y * (float)Math.Sin(a);
                Tri(center, prev, point, tint); prev = point;
            }
        }
        // A soft round glow turned toward the camera, fading to nothing at its edge.
        private void Glow(Vector3 center, Vector3 facing, float radius, Vector3 color, float level) {
            if (level <= .03f) return;
            var toEye = view.Eye - center;
            if (toEye.LengthSquared() < .01f) return;
            toEye = Vector3.Normalize(toEye);
            var x = Vector3.Cross(Up, toEye);
            x = x.LengthSquared() < .0025f ? Right : Vector3.Normalize(x);
            var y = Vector3.Cross(toEye, x);
            // Brighter when the lens points toward the audience side of the stage.
            float facingAudience = .35f + .65f * Math.Max(0, Vector3.Dot(Vector3.Normalize(facing), Front));
            radius *= 2.2f + 2.5f * level;
            // Float in front of the fixture, so its own body does not slice the glow in half.
            center += toEye * Math.Min(.35f, Math.Min(radius, .5f * Vector3.Distance(center, view.Eye)));
            var rgb = Vector3.Lerp(color, Vector3.One, .35f);
            uint middle = Color(rgb, Math.Min(1, level * facingAudience * .8f * cue.Brightness)), edge = Color(rgb, 0);
            const int sides = 14;
            var prev = center + x * radius;
            for (int i = 1; i <= sides; i++) {
                double a = i * 2 * Math.PI / sides;
                var point = center + (x * (float)Math.Cos(a) + y * (float)Math.Sin(a)) * radius;
                view.Face(center, prev, point, middle, edge, edge); Faces++; prev = point;
            }
        }
        private void Truss(Vector3 a, Vector3 b, Vector3 u, Vector3 v, int bays, float shade) {
            uint rail = Color(Steel * shade, 1), brace = Color(Steel * (.72f * shade), 1);
            for (int side = 0; side < 4; side++) {
                Vector3 edge = side == 0 ? u + v : side == 1 ? -u + v : side == 2 ? -u - v : u - v;
                Vector3 next = side == 0 ? -u + v : side == 1 ? -u - v : side == 2 ? u - v : u + v;
                Line(a + edge, b + edge, rail, .045f);
                for (int i = 0; i < bays; i++) {
                    var p = Vector3.Lerp(a, b, (float)i / bays);
                    var q = Vector3.Lerp(a, b, (float)(i + 1) / bays);
                    Line(p + (i % 2 == 0 ? edge : next), q + (i % 2 == 0 ? next : edge), brace, .022f);
                }
            }
        }
        // A light shaft: a soft haze cone around a brighter core, both fading with distance.
        private void Shaft(Vector3 origin, Vector3 direction, float length, float start, float end, Vector3 color, float level, int sides, int segments, bool haze) {
            level *= cue.Brightness;
            if (level <= .01f || length <= .05f) return;
            var dir = Vector3.Normalize(direction);
            var x = Vector3.Cross(Up, dir);
            x = x.LengthSquared() < .0025f ? Right : Vector3.Normalize(x);
            var y = Vector3.Cross(dir, x);
            for (int layer = haze ? 0 : 1; layer < 2; layer++) {
                float widen = layer == 0 ? 2.1f : .75f, alpha = layer == 0 ? .07f : .24f;
                for (int seg = 0; seg < segments; seg++) {
                    float t = (float)seg / segments, t2 = (float)(seg + 1) / segments;
                    Vector3 p = origin + dir * (length * t), q = origin + dir * (length * t2);
                    float r = (start + (end - start) * t) * widen, s = (start + (end - start) * t2) * widen;
                    uint tint = Color(Vector3.Lerp(color, Vector3.One, layer == 1 ? .25f : 0), level * (1 - t * .85f) * alpha);
                    for (int j = 0; j < sides; j++) {
                        double a = j * 2 * Math.PI / sides, b = (j + 1) * 2 * Math.PI / sides;
                        var u = x * (float)Math.Cos(a) + y * (float)Math.Sin(a);
                        var v = x * (float)Math.Cos(b) + y * (float)Math.Sin(b);
                        Quad(p + u * r, p + v * r, q + v * s, q + u * s, tint, false);
                    }
                }
            }
        }

        // ---- fixtures ----
        // A moving head hung from (or standing on) a mount; mount points from the base toward the yoke.
        private struct Aim { public Vector3 Pivot, Dir, X, Y; }
        private static Aim Point(Vector3 basePoint, Vector3 mount, Vector3 dir) {
            var aim = new Aim { Pivot = basePoint + mount * .40f, Dir = Vector3.Normalize(dir) };
            var x = Vector3.Cross(mount, aim.Dir);
            aim.X = x.LengthSquared() < .0025f ? Vector3.Normalize(Vector3.Cross(mount, Front)) : Vector3.Normalize(x);
            aim.Y = Vector3.Cross(aim.Dir, aim.X);
            return aim;
        }
        private void HeadBody(Vector3 basePoint, Vector3 mount, Vector3 along, Vector3 dir, Vector3 color, float level, bool wash, bool on) {
            var a = Point(basePoint, mount, dir);
            var depth = Vector3.Normalize(Vector3.Cross(along, mount));
            Box(basePoint + mount * .05f, along * .25f, mount * .05f, depth * .2f, Body);
            var side = Vector3.Cross(mount, a.Dir);
            var yokeSide = side.LengthSquared() < .0025f ? along : Vector3.Normalize(side);
            var yokeDepth = Vector3.Normalize(Vector3.Cross(yokeSide, mount));
            for (int s = -1; s <= 1; s += 2)
                Box(basePoint + mount * .27f + yokeSide * (s * .23f), yokeSide * .028f, mount * .16f, yokeDepth * .06f, Body * 1.1f);
            Can(a.Pivot, a.Dir, a.X, a.Y, wash ? .18f : .15f, .2f, .17f, Body);
            var lens = a.Pivot + a.Dir * .172f;
            Disc(lens, a.X * (wash ? .17f : .14f), a.Y * (wash ? .17f : .14f), new Vector3(.03f), 1, true);
            var glass = Vector3.Lerp(new Vector3(.07f, .08f, .10f), color, on ? .06f + .94f * level : 0);
            var hot = Vector3.Lerp(color, Vector3.One, .55f);
            if (!wash) {
                Disc(lens + a.Dir * .002f, a.X * .12f, a.Y * .12f, glass, 1, true);
                if (on) Disc(lens + a.Dir * .004f, a.X * .055f, a.Y * .055f, hot, level, true, 10);
            } else {
                // Spiider-style: a ring of LED cells around a centre cell.
                for (int n = -1; n < 6; n++) {
                    var c = lens + a.Dir * .002f;
                    if (n >= 0) { double ang = n * Math.PI / 3; c += (a.X * (float)Math.Cos(ang) + a.Y * (float)Math.Sin(ang)) * .095f; }
                    Disc(c, a.X * .042f, a.Y * .042f, glass, 1, true, 8);
                    if (on && level > .05f) Disc(c + a.Dir * .002f, a.X * .02f, a.Y * .02f, hot, level, true, 6);
                }
            }
            if (on) Glow(lens, a.Dir, wash ? .17f : .12f, color, level);
        }
        private static Vector3 HeadLens(Vector3 basePoint, Vector3 mount, Vector3 dir) { var a = Point(basePoint, mount, dir); return a.Pivot + a.Dir * .18f; }

        private struct Stick { public Vector3 Center, Along, Normal; public int Row, Index; }
        private Stick StickAt(int g) {
            int row = g / Design.SticksPerRow;
            float x = StickX(g), th = StickRoll[g];
            var along = new Vector3((float)Math.Cos(th), (float)Math.Sin(th), 0);
            return new Stick { Row = row, Index = g, Along = along, Normal = new Vector3(-along.Y, along.X, 0),
                Center = new Vector3(x, RowHeight[row] + StickRise[g] + lift, RowDepth[row]) };
        }

        private static float Toward(float value, float target, float maxStep) {
            float d = target - value;
            return Math.Abs(d) <= maxStep ? target : value + Math.Sign(d) * maxStep;
        }
        private void Move(Formation f, BarMode mode, float fan, float seconds, bool live) {
            // Manual formations can be positioned before playback.
            // Helicopter spin only while chosen by hand; kept within one turn so leaving it never unwinds.
            spin = (spin + seconds * 4f) % (2 * (float)Math.PI);
            for (int g = 0; g < Design.Sticks; g++) {
                int r = g / Design.SticksPerRow, s = g % Design.SticksPerRow;
                float x = StickX(g), home = RowHeight[r], rise = 0, roll = 0;
                const float k = .30f;
                switch (f) {
                    case Formation.V: rise = k * Math.Abs(x) - .5f; roll = (float)Math.Atan(k) * Math.Sign(x); break;
                    case Formation.Rooftop: rise = 1.0f - k * Math.Abs(x); roll = -(float)Math.Atan(k) * Math.Sign(x); break;
                    case Formation.Smile: rise = .055f * x * x - .5f; roll = (float)Math.Atan(.11f * x); break;
                    case Formation.Frown: rise = 1.0f - .055f * x * x; roll = (float)Math.Atan(-.11f * x); break;
                    case Formation.X:
                        if (r == 0) { rise = 4.6f - home + k * x; roll = (float)Math.Atan(k); }
                        else if (r == 2) { rise = 4.6f - home - k * x; roll = -(float)Math.Atan(k); }
                        break;
                    case Formation.Stagger: rise = (r == 0 ? 2.6f : r == 1 ? .6f : -1.4f) + (s % 2 == 0 ? .2f : -.2f); break;
                    case Formation.Wave:
                        double w = phase * .7 + x * .55 + r * .9;
                        rise = .55f * (float)Math.Sin(w); roll = (float)Math.Atan(.3 * Math.Cos(w)); break;
                }
                if (cue.VerticalWave && f != Formation.Wave)
                    rise += .42f * (float)Math.Sin(phase * .7 + x * .55 + r * .9);
                rise = Math.Max(2.7f - home, Math.Min(7.8f - home, rise));
                // Hoist speed: about 1.2 m/s and 35 degrees per second, so shapes move like real truss.
                StickRise[g] = Toward(StickRise[g], rise, 1.2f * seconds * cue.TrussSpeed);
                StickRoll[g] = Toward(StickRoll[g], roll, .61f * seconds * cue.TrussSpeed);

                float tilt = -.12f, pan = 0;
                switch (mode) {
                    case BarMode.Fan: tilt = (r - 1) * .25f - .05f; pan = Math.Sign(x) * (.15f + .35f * Math.Abs(x) / 4.65f) * (.5f + fan); break;
                    case BarMode.Zigzag: tilt = (s + r) % 2 == 0 ? .45f : -.45f; break;
                    case BarMode.Ripple: tilt = .25f * (float)Math.Sin(phase * 1.2 - Math.Abs(x) * .7 + r * .6); break;
                    case BarMode.Spin: tilt = spin + s * .5f; break;
                }
                if (mode == BarMode.Spin) barTilt[g] = tilt;
                else {
                    // Come back from a spin by the short way round: at most half a turn.
                    float d = (barTilt[g] - tilt) % (2 * (float)Math.PI);
                    if (d > Math.PI) d -= 2 * (float)Math.PI; else if (d < -Math.PI) d += 2 * (float)Math.PI;
                    barTilt[g] = Toward(tilt + d, tilt, (cue.Calm ? .25f : 3f) * seconds);
                }
                barPan[g] = Toward(barPan[g], pan, (cue.Calm ? .25f : 3f) * seconds);
            }
        }

        private static Vector3 Mix(Vector3 a, Vector3 flash, float amount) { return Vector3.Lerp(a, flash, Clamp01(amount)); }

        public void Draw(Show show, Cue cue, double clock, float seconds) {
            this.cue = cue;
            Faces = 0;
            seconds = Math.Min(.1f, Math.Max(0, seconds));
            // The hoists take a moment to reach a new height.
            lift = lifted ? Toward(lift, cue.Height, (cue.Calm ? 1f : 4f) * seconds) : cue.Height; lifted = true;
            float mother = MotherHeight + lift;
            bool live = clock >= 0;
            var look = cue.Look;
            if (!cue.MotionPaused) {
                phase += seconds * (cue.Calm ? .06f + .1f * show.Ensemble : .15f + .6f * show.Ensemble);
                MotionFan = Toward(MotionFan, show.Fan, (cue.Calm ? .1f : 2f) * seconds);
                Move(cue.Formation, cue.BarMode, MotionFan, seconds, live);
            }
            float fan = MotionFan, reach = cue.Reach;
            float open = live ? Clamp01(show.BigFlash + show.Hit * .5f) : 0;

            // Levels and colours for every fixture.
            for (int row = 0; row < Design.Rows; row++)
                for (int key = 0; key < Design.Keys; key++) {
                    int id = Design.HeadId(row, key);
                    float note = live ? show.Note[row * Design.Keys + key] : 0;
                    float wash = live ? show.WashHold * .42f + show.WashPulse * .18f : 0;
                    var noteColor = look.ByNote ? Design.NoteHue(key) : look.Notes;
                    var c = Vector3.Lerp(look.Wash, noteColor, note / (note + wash + .001f));
                    LiveColor[id] = Mix(c, look.Flash, open);
                    LiveLevel[id] = Clamp01(Math.Max(note, wash) + open);
                }
            for (int g = 0; g < Design.Sticks; g++) {
                int id = Design.BarId(g);
                LiveColor[id] = Mix(look.Bars, look.Flash, live ? open + show.UnisonFlash * .6f : 0);
                LiveLevel[id] = live ? Clamp01(show.BarHold * .3f + show.UnisonFlash * .8f + open) : 0;
            }
            for (int i = 0; i < Design.Spots; i++) {
                int id = Design.SpotId(i);
                LiveColor[id] = Mix(look.Spots, look.Flash, open);
                LiveLevel[id] = live ? Clamp01(show.Spot[i] + show.SpotHold * .45f + show.Hit * .6f + show.BigFlash) : 0;
            }
            for (int i = 0; i < Design.Blocks; i++) {
                int id = Design.BlockId(i);
                LiveColor[id] = look.Flash;
                LiveLevel[id] = live ? Clamp01(Math.Max(Math.Max(show.Flash, show.UnisonFlash), Math.Max(show.BigFlash, show.Hit * .7f))) : 0;
            }
            for (int id = 0; id < Design.FixtureCount; id++) if (cue.Disabled.Contains(id)) LiveLevel[id] = 0;

            int rows = Math.Max(1, Math.Min(Design.Rows, cue.Rows));
            for (int row = rows; row < Design.Rows; row++) {
                for (int key = 0; key < Design.Keys; key++) LiveLevel[Design.HeadId(row, key)] = 0;
                for (int s = 0; s < Design.SticksPerRow; s++) LiveLevel[Design.BarId(row * Design.SticksPerRow + s)] = 0;
            }

            var sticks = new Stick[Design.Sticks];
            for (int g = 0; g < Design.Sticks; g++) sticks[g] = StickAt(g);

            // 1. Light in the air, back rows first.
            if (live) {
                for (int g = rows * Design.SticksPerRow - 1; g >= 0; g--) {
                    var st = sticks[g];
                    for (int h = 0; h < Design.HeadsPerStick; h++) {
                        int key = (g % Design.SticksPerRow) * Design.HeadsPerStick + h, id = Design.HeadId(st.Row, key);
                        float level = LiveLevel[id];
                        if (level <= .01f) continue;
                        Vector3 basePoint, dir; HeadPose(st, h, fan, out basePoint, out dir);
                        var lens = HeadLens(basePoint, -st.Normal, dir);
                        dir = Vector3.Normalize(dir);
                        float full = 7.5f * reach, length = full;
                        if (dir.Y < -.05f) length = Math.Min(length, lens.Y / -dir.Y);
                        Shaft(lens, dir, length, .14f, .75f + .35f * fan, LiveColor[id], level, 6, 3, true);
                        if (length < full) {
                            var floor = lens + dir * length;
                            // Pools of light lie on the ground, which is rarely perfectly flat.
                            float tolerance = view.Tolerance; view.Tolerance = .4f;
                            Disc(new Vector3(floor.X, .03f, floor.Z), Front * .55f, Right * .55f, LiveColor[id], level * .08f * cue.Brightness, false, 12);
                            view.Tolerance = tolerance;
                        }
                    }
                    int bar = Design.BarId(g);
                    if (cue.Disabled.Contains(bar)) continue;
                    Vector3 bc, along, beam; BarPose(st, out bc, out along, out beam);
                    for (int p = 0; p < Design.BarPixels; p++) {
                        float v = PixelLevel(show, g, p) + LiveLevel[bar];
                        if (v < .04f) continue;
                        var lens = bc + along * ((p - 3.5f) * .3f) + beam * .075f;
                        Shaft(lens, beam, 8f * reach, .045f, .22f, LiveColor[bar], Clamp01(v), 4, 2, false);
                    }
                }
                for (int i = 0; i < Design.Spots; i++) {
                    int id = Design.SpotId(i);
                    if (LiveLevel[id] <= .01f) continue;
                    Vector3 basePoint, dir; SpotPose(i, fan, out basePoint, out dir);
                    Shaft(HeadLens(basePoint, Up, dir), dir, 18f * reach, .1f, .45f, LiveColor[id], LiveLevel[id], 8, 4, true);
                }
            }

            // 2. Hardware, back to front: mother grid and hoists, then each row of sticks with its fixtures, then the deck.
            for (int row = rows - 1; row >= 0; row--) {
                float z = RowDepth[row], shade = .8f + .1f * (2 - row);
                if (cue.Trusses) Truss(new Vector3(-7f, mother, z), new Vector3(7f, mother, z), Up * .2f, Front * .2f, 14, shade * .85f);
                for (int s = 0; s < Design.SticksPerRow; s++) {
                    var st = sticks[row * Design.SticksPerRow + s];
                    for (int e = -1; e <= 1 && cue.Trusses; e += 2) {
                        var end = st.Center + st.Along * (e * 1.2f);
                        Line(end + st.Normal * .15f, new Vector3(end.X, mother - .3f, z), Color(new Vector3(.25f, .26f, .28f), 1), .016f);
                        Box(new Vector3(end.X, mother - .3f, z), Right * .12f, Up * .1f, Front * .12f, Body * 1.3f);
                    }
                    if (cue.Trusses) Truss(st.Center - st.Along * StickHalf, st.Center + st.Along * StickHalf, st.Normal * .15f, Front * .15f, 6, shade);
                    for (int h = 0; h < Design.HeadsPerStick; h++) {
                        int key = s * Design.HeadsPerStick + h, id = Design.HeadId(row, key);
                        if (cue.HideUnlit && LiveLevel[id] <= .03f) continue;
                        Vector3 basePoint, dir; HeadPose(st, h, fan, out basePoint, out dir);
                        HeadBody(basePoint, -st.Normal, st.Along, dir, LiveColor[id], LiveLevel[id], true, live && !cue.Disabled.Contains(id));
                    }
                    DrawBar(st, show, live);
                    if (row == 0) DrawBlock(st, s);
                }
            }
            for (int i = 0; i < Design.Spots; i++) {
                int id = Design.SpotId(i);
                if (cue.HideUnlit && LiveLevel[id] <= .03f) continue;
                Vector3 basePoint, dir; SpotPose(i, fan, out basePoint, out dir);
                HeadBody(basePoint, Up, Right, dir, LiveColor[id], LiveLevel[id], false, live && !cue.Disabled.Contains(id));
            }
        }

        private static float PixelLevel(Show show, int stick, int pixel) {
            // Columns run left to right across the stage; every row shows the same ripple column.
            return show.Pixel[(stick % Design.SticksPerRow) * Design.BarPixels + pixel];
        }
        private static void HeadPose(Stick st, int h, float fan, out Vector3 basePoint, out Vector3 dir) {
            float off = (h - 1) * HeadSpacing;
            basePoint = st.Center + st.Along * off - st.Normal * .17f;
            // Heads hang square to their stick, so the truss shape carries into the beams; the fan splays them outward.
            dir = -st.Normal + Front * (.55f + .25f * fan) + Right * (basePoint.X / 6.2f) * (.12f + .45f * fan);
        }
        private void BarPose(Stick st, out Vector3 center, out Vector3 along, out Vector3 beam) {
            int g = st.Index;
            center = st.Center + Front * .24f + st.Normal * .02f;
            along = st.Along;
            float t = barTilt[g], p = barPan[g];
            var dir = Front * (float)Math.Cos(t) + st.Normal * (float)Math.Sin(t);
            beam = Vector3.Normalize(dir * (float)Math.Cos(p) + along * (float)Math.Sin(p));
        }
        private void DrawBar(Stick st, Show show, bool live) {
            int id = Design.BarId(st.Index);
            if (cue.HideUnlit) {
                float top = LiveLevel[id];
                if (live && !cue.Disabled.Contains(id)) for (int p = 0; p < Design.BarPixels; p++) top = Math.Max(top, PixelLevel(show, st.Index, p));
                if (top <= .04f) return;
            }
            Vector3 center, along, beam; BarPose(st, out center, out along, out beam);
            var tiltNormal = Vector3.Normalize(Vector3.Cross(beam, along));
            var face = Vector3.Normalize(Vector3.Cross(along, tiltNormal));
            Box(center, along * 1.25f, tiltNormal * .06f, face * .065f, Body);
            bool on = live && !cue.Disabled.Contains(id);
            for (int p = 0; p < Design.BarPixels; p++) {
                float v = on ? Clamp01(PixelLevel(show, st.Index, p) + LiveLevel[id]) : 0;
                var lens = center + along * ((p - 3.5f) * .3f) + face * .066f;
                var tint = Color(Vector3.Lerp(new Vector3(.06f, .065f, .075f), LiveColor[id], .04f + .96f * v), 1);
                Quad(lens - along * .12f - tiltNormal * .045f, lens + along * .12f - tiltNormal * .045f, lens + along * .12f + tiltNormal * .045f, lens - along * .12f + tiltNormal * .045f, tint, true);
                if (v > .05f) Glow(lens, face, .08f, LiveColor[id], v);
            }
        }
        private void DrawBlock(Stick st, int s) {
            int id = Design.BlockId(s);
            if (cue.HideUnlit && LiveLevel[id] <= .03f) return;
            var c = st.Center + st.Normal * .27f + Front * .05f;
            Box(c, st.Along * .34f, st.Normal * .11f, Front * .09f, Body);
            float v = LiveLevel[id];
            var tint = Color(Vector3.Lerp(new Vector3(.08f, .08f, .09f), LiveColor[id], .05f + .95f * v), 1);
            var f = c + Front * .092f;
            Quad(f - st.Along * .3f - st.Normal * .08f, f + st.Along * .3f - st.Normal * .08f, f + st.Along * .3f + st.Normal * .08f, f - st.Along * .3f + st.Normal * .08f, tint, true);
            if (v > .05f) Glow(f, Front, .3f, LiveColor[id], v);
        }
        private void SpotPose(int i, float fan, out Vector3 basePoint, out Vector3 dir) {
            float side = SpotX[i] < 0 ? -1 : 1;
            int k = i < 3 ? 2 - i : i - 3; // 0 inner .. 2 outer
            basePoint = new Vector3(SpotX[i], 0, SpotDepth);
            dir = new Vector3(side * (.12f + .1f * k + .45f * fan + .08f * (float)Math.Sin(phase + k)), 1, .3f + .25f * fan);
        }
    }
}
