using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;

namespace DMI.Xenoarch.Core
{
    /// <summary>
    /// Phase 2 M4: which requirement gates (Resources/Gates) apply to which body, by body id. Gate ids follow the body's last
    /// id segment: gate.land.io, gate.eva.io, ...; unknown gate ids pass, so a body with no gate asset is simply open.
    /// Call sites: ship landing, shuttle descent / disembark, plotting a course, deploying the rover.
    /// Every method returns the hint text when blocked (null = open) and, with <c>show</c>, pops it as a toast.
    /// </summary>
    public static class BodyGates
    {
        /// <summary>Jupiter and beyond: soft-gated behind the outer-system drive.</summary>
        static readonly HashSet<string> Outer = new HashSet<string>
        {
            "jupiter", "io", "europa", "ganymede", "callisto", "saturn", "titan", "enceladus", "uranus", "miranda", "neptune", "triton", "pluto",
        };
        /// <summary>Cryogenic worlds: the rover needs its heater.</summary>
        static readonly HashSet<string> Cryo = new HashSet<string> { "europa", "titan", "enceladus", "pluto", "triton", "miranda" };

        public static string Segment(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId)) return "";
            int i = bodyId.LastIndexOf('.');
            return i >= 0 ? bodyId.Substring(i + 1) : bodyId;
        }

        static bool InSol(string bodyId) => bodyId != null && bodyId.StartsWith("body.sol.");

        public static string Check(GameSession s, string gateId, bool show)
        {
            if (s == null || s.Gates == null) return null;
            var r = s.Gates.Check(gateId);
            if (r.passed) return null;
            if (show) s.Gates.ShowHint(r);
            return r.hint;
        }

        /// <summary>Landing on / descending to a body: its landing gate (ship module), then its walk-out gate (suit).</summary>
        public static string LandingBlock(GameSession s, CelestialBodyDefinition b, bool show = true)
        {
            if (b == null) return null;
            string seg = Segment(b.Id);
            return Check(s, "gate.land." + seg, show) ?? Check(s, "gate.eva." + seg, show);
        }

        /// <summary>Plotting or flying a course: outer-system drive for Jupiter and beyond, navigation drive for jumps.</summary>
        public static string TravelBlock(GameSession s, CelestialBodyDefinition to, bool interstellar, bool show = true)
        {
            if (to == null) return null;
            if (interstellar) return Check(s, "gate.travel.interstellar", show);
            if (InSol(to.Id) && Outer.Contains(Segment(to.Id))) return Check(s, "gate.travel.outer_sol", show);
            return null;
        }

        /// <summary>Deploying / driving the rover on the current body.</summary>
        public static string RoverBlock(GameSession s, CelestialBodyDefinition b, bool show = true)
        {
            if (b == null || !InSol(b.Id) || !Cryo.Contains(Segment(b.Id))) return null;
            return Check(s, "gate.rover.cryo", show);
        }
    }
}

