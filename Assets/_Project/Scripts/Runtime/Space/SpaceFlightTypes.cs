using System;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>What the ship is doing in space. Saved as an int on ShipState.spaceMode (0 = Parked, so older saves are parked).</summary>
    public enum SpaceFlightMode
    {
        Parked = 0,        // in orbit of / landed on / docked at ShipState.currentBodyId (today's behaviour)
        Flying = 1,        // pilot has the controls, ion drive
        SublightCruise = 2,
        FtlSpool = 3,
        FtlJump = 4,
        Coasting = 5,      // empty FTL tank, deep space
        Docking = 6,       // automatic approach to a LandingX pad / Port
        Docked = 7,
    }

    public enum SpaceDrive { Ion = 0, Sublight = 1, Ftl = 2 }

    /// <summary>Galaxy-map route colour (F6). Green = FTL in range with fuel, Gold = sublight (slow), Red = out of reach.</summary>
    public enum RouteReach { Red = 0, Gold = 1, Green = 2 }

    /// <summary>Double-precision position (system-local metres). JsonUtility-friendly; no Unity.Mathematics dependency.</summary>
    [Serializable]
    public struct SpaceVector3d : IEquatable<SpaceVector3d>
    {
        public double x, y, z;
        public SpaceVector3d(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }
        public static readonly SpaceVector3d Zero = new SpaceVector3d(0, 0, 0);
        public double SqrMagnitude => x * x + y * y + z * z;
        public double Magnitude => Math.Sqrt(SqrMagnitude);
        public SpaceVector3d Normalized { get { double m = Magnitude; return m > 1e-12 ? new SpaceVector3d(x / m, y / m, z / m) : Zero; } }
        public Vector3 ToVector3() => new Vector3((float)x, (float)y, (float)z);
        public static SpaceVector3d From(Vector3 v) => new SpaceVector3d(v.x, v.y, v.z);
        public static double Dot(SpaceVector3d a, SpaceVector3d b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static SpaceVector3d operator +(SpaceVector3d a, SpaceVector3d b) => new SpaceVector3d(a.x + b.x, a.y + b.y, a.z + b.z);
        public static SpaceVector3d operator -(SpaceVector3d a, SpaceVector3d b) => new SpaceVector3d(a.x - b.x, a.y - b.y, a.z - b.z);
        public static SpaceVector3d operator *(SpaceVector3d a, double k) => new SpaceVector3d(a.x * k, a.y * k, a.z * k);
        public static SpaceVector3d operator /(SpaceVector3d a, double k) => new SpaceVector3d(a.x / k, a.y / k, a.z / k);
        public static SpaceVector3d Lerp(SpaceVector3d a, SpaceVector3d b, double t) => a + (b - a) * t;
        public static double Distance(SpaceVector3d a, SpaceVector3d b) => (a - b).Magnitude;
        public bool Equals(SpaceVector3d o) => x == o.x && y == o.y && z == o.z;
        public override bool Equals(object obj) => obj is SpaceVector3d o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(x, y, z);
        public override string ToString() => $"({x:0.###}, {y:0.###}, {z:0.###})";
    }
}
