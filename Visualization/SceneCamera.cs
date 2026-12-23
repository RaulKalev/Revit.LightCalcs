using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Visualization
{
    /// <summary>Where a <see cref="SurfaceScene"/> is seen from. Angles in degrees: yaw from +X counter-clockwise, pitch up from the horizon.</summary>
    public sealed class SceneCamera
    {
        public Vec3 Eye { get; set; }
        public double YawDeg { get; set; }
        public double PitchDeg { get; set; }
        /// <summary>Angle of view of the picture's height.</summary>
        public double FieldOfViewDeg { get; set; } = 35;
        /// <summary>Distance to the point the view turns about; 0 = the observer stands still and looks around.</summary>
        public double OrbitM { get; set; }

        public bool IsInside => OrbitM <= 0;

        /// <summary>Eye height of a person standing in a room, metres.</summary>
        public const double StandingEyeM = 1.6;

        public Vec3 Forward
        {
            get
            {
                double y = YawDeg * Math.PI / 180, p = PitchDeg * Math.PI / 180;
                return new Vec3(Math.Cos(p) * Math.Cos(y), Math.Cos(p) * Math.Sin(y), Math.Sin(p));
            }
        }

        public Vec3 Right { get { double y = YawDeg * Math.PI / 180; return new Vec3(Math.Sin(y), -Math.Cos(y), 0); } }
        public Vec3 Up => Vec3.Cross(Right, Forward);

        public SceneCamera Clone() => (SceneCamera)MemberwiseClone();

        // ------------------------------------------------------------------ moving

        /// <summary>The point in the middle of the picture that the view turns about when no other is chosen.</summary>
        public Vec3 Target => Eye + Forward * OrbitM;

        /// <summary>
        /// Turns the view: from outside about a point (null = <see cref="Target"/>), which keeps its place in the picture; inside a room
        /// about the observer. The picture stays upright.
        /// </summary>
        public void Turn(double yawDeg, double pitchDeg, Vec3? about = null)
        {
            Vec3 centre = IsInside ? Eye : about ?? Target, d = centre - Eye;
            double right = Vec3.Dot(d, Right), up = Vec3.Dot(d, Up), ahead = Vec3.Dot(d, Forward);
            double steepest = IsInside ? 85 : 89;
            YawDeg = (YawDeg + yawDeg) % 360;
            PitchDeg = Math.Max(-steepest, Math.Min(steepest, PitchDeg + pitchDeg));
            Eye = centre - Right * right - Up * up - Forward * ahead;
        }

        /// <summary>
        /// Moves sideways and up, in shares of the picture's height. What is <paramref name="depth"/> metres ahead moves exactly so much in the
        /// picture: what the hand took hold of stays under it.
        /// </summary>
        public void Pan(double right, double up, double depth = 0)
        {
            double size = 2 * Math.Tan(FieldOfViewDeg * Math.PI / 360) * (depth > 0 ? depth : IsInside ? 2 : OrbitM);
            Eye += Right * (right * size) + (IsInside ? Vec3.UnitZ : Up) * (up * size);
        }

        /// <summary>
        /// Goes closer (<paramref name="factor"/> below 1) to a point or further from it (null = the middle of the picture); the point keeps its
        /// place in the picture. Inside a room, walks on the level towards it or back.
        /// </summary>
        public void Zoom(double factor, Vec3? to = null)
        {
            if (IsInside)
            {
                Vec3 f = to is Vec3 there ? there - Eye : Forward;
                Eye += new Vec3(f.X, f.Y, 0).Normalized() * (Math.Log(1 / factor) * 2);
                return;
            }
            Vec3 at = to ?? Target;
            double orbit = Math.Max(0.3, Math.Min(2000, OrbitM * factor));
            Eye = at + (Eye - at) * (orbit / OrbitM);
            OrbitM = orbit;
        }

        /// <summary>The direction through a place in a picture of this size; its share along <see cref="Forward"/> is 1.</summary>
        public Vec3 Ray(double x, double y, double width, double height)
        {
            double scale = 2 * Math.Tan(FieldOfViewDeg * Math.PI / 360) / Math.Max(1, height);
            return Forward + Right * ((x - width * 0.5) * scale) + Up * ((height * 0.5 - y) * scale);
        }

        // ------------------------------------------------------------------ ready views

        /// <summary>The whole scene, or one <paramref name="room"/> of it, from above at an angle, across its longer side. The walls in front are not drawn.</summary>
        public static SceneCamera Overview(SurfaceScene scene, double aspect, double pitchDeg = -48, int room = -1)
        {
            List<Vec3> points = Corners(scene, room);
            if (points.Count == 0) points = Corners(scene);
            var c = new SceneCamera { PitchDeg = pitchDeg };
            if (points.Count == 0) return c;
            bool wide = points.Max(p => p.X) - points.Min(p => p.X) >= points.Max(p => p.Y) - points.Min(p => p.Y);
            c.YawDeg = wide ? 65 : 155;
            c.Fit(points, aspect);
            return c;
        }

        /// <summary>The plan, straight from above.</summary>
        public static SceneCamera Top(SurfaceScene scene, double aspect)
        {
            var c = new SceneCamera { PitchDeg = -89, YawDeg = 90 };
            List<Vec3> points = Corners(scene);
            if (points.Count > 0) c.Fit(points, aspect);
            return c;
        }

        /// <summary>From the corner of a room with the longest view, at a standing person's eyes; null when no place is found.</summary>
        public static SceneCamera Inside(SurfaceScene scene, int room)
        {
            if (room < 0 || room >= scene.Rooms.Count) return null;
            RoomPolygon r = scene.Rooms[room];
            int n = r.Vertices.Count;
            Vec2 at = Vec2.Zero, to = Vec2.Zero;
            double longest = 0;
            for (int i = 0; i < n; i++)
            {
                Vec2 v = r.Vertices[i], a = r.Vertices[(i + n - 1) % n] - v, b = r.Vertices[(i + 1) % n] - v;
                if (a.Length < 0.2 || b.Length < 0.2) continue;
                double inset = Math.Min(0.45, 0.3 * Math.Min(a.Length, b.Length));
                Vec2 place = v + (a * (1 / a.Length) + b * (1 / b.Length)) * inset;
                if (!r.ContainsPoint(place)) continue;
                if (LongestView(r, place) is Vec2 far && Vec2.Distance(place, far) > longest) { longest = Vec2.Distance(place, far); at = place; to = far; }
            }
            if (longest <= 0) return null;
            double height = room < scene.CeilingHeights.Length ? scene.CeilingHeights[room] : RoomPolygon.DefaultCeilingHeightM;
            return Standing(new Vec3(at.X, at.Y, r.FloorElevationM + Math.Min(StandingEyeM, 0.6 * height)), Yaw(at, to));
        }

        /// <summary>A person at a place on a room's floor who looks the longest way the room allows, not at the nearest wall.</summary>
        public static SceneCamera StandingOn(SurfaceScene scene, int room, Vec3 place)
        {
            RoomPolygon r = scene.Rooms[room];
            var at = new Vec2(place.X, place.Y);
            double height = room < scene.CeilingHeights.Length ? scene.CeilingHeights[room] : RoomPolygon.DefaultCeilingHeightM;
            return Standing(new Vec3(at.X, at.Y, r.FloorElevationM + Math.Min(StandingEyeM, 0.6 * height)), LongestView(r, at) is Vec2 far ? Yaw(at, far) : 0);
        }

        static double Yaw(Vec2 from, Vec2 to) => Math.Atan2(to.Y - from.Y, to.X - from.X) * 180 / Math.PI;

        /// <summary>The farthest corner of the room seen from a place in it.</summary>
        static Vec2? LongestView(RoomPolygon r, Vec2 from)
        {
            Vec2? best = null;
            double longest = 0;
            foreach (Vec2 far in r.Vertices)
            {
                double d = Vec2.Distance(from, far);
                if (d <= longest || !Enumerable.Range(1, 19).All(k => r.ContainsPoint(from + (far - from) * (k / 20.0)))) continue;
                longest = d; best = far;
            }
            return best;
        }

        /// <summary>A person at a place who looks in a direction.</summary>
        public static SceneCamera Standing(Vec3 eye, double yawDeg) => new SceneCamera { Eye = eye, YawDeg = yawDeg, PitchDeg = -4, FieldOfViewDeg = 62, OrbitM = 0 };

        static List<Vec3> Corners(SurfaceScene scene, int room = -1)
        {
            var used = new HashSet<int>(scene.Pieces.Select(p => p.Room));
            var points = new List<Vec3>();
            for (int i = 0; i < scene.Rooms.Count; i++)
                if (used.Contains(i) && (room < 0 || room == i))
                    foreach (Vec2 v in scene.Rooms[i].Vertices)
                    {
                        double z = scene.Rooms[i].FloorElevationM;
                        points.Add(new Vec3(v.X, v.Y, z));
                        points.Add(new Vec3(v.X, v.Y, z + scene.CeilingHeights[i]));
                    }
            return points;
        }

        /// <summary>Moves back until every point is in the picture, with a margin.</summary>
        void Fit(List<Vec3> points, double aspect)
        {
            double tv = Math.Tan(FieldOfViewDeg * Math.PI / 360) * 0.94, th = tv * Math.Max(0.1, aspect);
            Vec3 f = Forward, r = Right, u = Up;
            Vec3 centre = points.Aggregate(Vec3.Zero, (a, p) => a + p) / points.Count;
            double d = 1;
            for (int round = 0; round < 12; round++)
            {
                d = Math.Max(0.5, points.Max(p => Math.Max(Math.Abs(Vec3.Dot(p - centre, r)) / th, Math.Abs(Vec3.Dot(p - centre, u)) / tv) - Vec3.Dot(p - centre, f)));
                double[] x = points.Select(p => Vec3.Dot(p - centre, r) / (Vec3.Dot(p - centre, f) + d)).ToArray();
                double[] y = points.Select(p => Vec3.Dot(p - centre, u) / (Vec3.Dot(p - centre, f) + d)).ToArray();
                centre += r * ((x.Max() + x.Min()) / 2 * d) + u * ((y.Max() + y.Min()) / 2 * d);
            }
            OrbitM = points.Max(p => Math.Max(Math.Abs(Vec3.Dot(p - centre, r)) / th, Math.Abs(Vec3.Dot(p - centre, u)) / tv) - Vec3.Dot(p - centre, f));
            Eye = centre - f * OrbitM;
        }
    }
}
