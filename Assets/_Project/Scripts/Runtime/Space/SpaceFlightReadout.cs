using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Ship;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// One live snapshot for the flight HUD, cockpit console screens, and other ship readouts.
    /// Fields with no game system yet (hull, power allocation, stardate, swirl, energy)
    /// are exposed as <see cref="NA"/> rather than a fabricated number. Shields and core temperature
    /// come from the star-heat / shield-hazard system when it is live.
    /// </summary>
    public struct SpaceFlightReadout
    {
        public const string NA = "--";

        public float headingDeg, speedMps, throttle01, boost, fuel, fuelCap, fuel01, fuelCommit, spool01, etaSec;
        public float coreTempC, coreTemp01, shield, shieldCap, shield01, hull, hullCap, hull01;
        public bool sublight, ftl, cruiseLocked, hasTarget, hasPose, hasCoreTemp, hasShields, hasHull;
        public string cruiseTarget, driveLabel, speedText, speedUnit, coordsText, etaText, targetName, coreTempText, coreTempSub, shieldText, hullText;
        public Vector3 galactic;
        public SpaceVector3d heliocentric;

        public static SpaceFlightReadout Capture()
        {
            var r = new SpaceFlightReadout();
            var d = SpaceFlightDirector.Instance;
            var s = SpaceFlightSettings.Active;
            var p = d != null ? d.Pilot : null;
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            var seq = ShipFtlSequence.Active;
            r.ftl = seq != null && seq.Running && (seq.CurrentPhase == ShipFtlSequence.Phase.Jump || seq.CurrentPhase == ShipFtlSequence.Phase.Drop);
            bool spooling = seq != null && seq.Running && seq.CurrentPhase == ShipFtlSequence.Phase.Spool;

            if (d != null && d.Origin != null)
            {
                r.hasPose = true;
                var q = d.Origin.FocusRotation;
                var fwd = q * Vector3.forward;
                r.headingDeg = Mathf.Repeat(Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg, 360f);
                r.heliocentric = d.Origin.Focus;
            }

            if (p != null)
            {
                r.sublight = p.SublightEngaged || p.SublightLevel > 0.02f;
                r.speedMps = p.SublightEngaged || p.SublightSpeed > 1f ? p.SublightSpeed : p.ForwardSpeed;
                r.throttle01 = Mathf.Clamp01(Mathf.Abs(p.Thrust.z));
                if (p.Boost > 0.05f) r.throttle01 = Mathf.Max(r.throttle01, p.Boost);
                r.boost = p.Boost;
                r.spool01 = Mathf.Clamp01(p.SublightCharge);
                if (p.SublightEngaged && p.SublightLevel > r.spool01) r.spool01 = Mathf.Clamp01(p.SublightLevel);
                r.cruiseLocked = p.CruiseLocked;
                r.cruiseTarget = p.SublightTargetName;
                if (p.SublightEta >= 0f) r.etaSec = p.SublightEta;
            }

            if (x != null)
            {
                if (ShuttleFlight.IsFlownCraft)
                {
                    // While flying the shuttle, the gauge is the shuttle main tank (t1007u low-fuel warn).
                    r.fuel = ShuttleTanks.Main;
                    r.fuelCap = ShuttleTanks.MainCapacity;
                    r.fuel01 = Mathf.Clamp01(r.fuel / Mathf.Max(0.001f, r.fuelCap));
                }
                else
                {
                    float tank = Mathf.Max(0.001f, x.Ship.fuelCapacity);
                    r.fuel = x.Ship.fuel;
                    r.fuelCap = x.Ship.fuelCapacity;
                    r.fuel01 = Mathf.Clamp01(r.fuel / tank);
                }
                var plotted = x.PlottedBody;
                if (seq != null && seq.Running) r.fuelCommit = seq.ReservedFuel;
                else if (plotted != null) r.fuelCommit = x.FuelCost(plotted);
                var hereSys = x.CurrentSystem;
                r.galactic = hereSys != null ? hereSys.galacticPosition : Vector3.zero;
            }

            if (seq != null && seq.Running)
            {
                float totalLy = seq.InterstellarJump ? seq.DistanceLy : seq.DistanceAU * (1f / 63241f);
                float seconds = Mathf.Max(0.001f, seq.JumpDuration);
                if (seq.CurrentPhase == ShipFtlSequence.Phase.Jump)
                    r.etaSec = Mathf.Max(0f, seq.JumpDuration - seq.JumpElapsed);
                else if (seq.CurrentPhase == ShipFtlSequence.Phase.Spool) r.etaSec = seq.JumpDuration;
                else r.etaSec = 0f;
                if (r.ftl)
                {
                    float lyPerSec = totalLy / seconds;
                    r.speedText = FormatC(lyPerSec * (365.25f * 24f * 3600f));
                    r.speedUnit = $"{lyPerSec * 3600f:0.0}  ly/hr";
                }
                float prog = seq.CurrentPhase == ShipFtlSequence.Phase.Jump ? seq.JumpProgress
                    : seq.CurrentPhase == ShipFtlSequence.Phase.Drop ? 1f : 0f;
                var o = seq.OriginSystem != null ? seq.OriginSystem.galacticPosition : r.galactic;
                var dest = seq.DestinationSystem != null ? seq.DestinationSystem.galacticPosition : r.galactic;
                r.galactic = Vector3.Lerp(o, dest, prog);
            }

            if (string.IsNullOrEmpty(r.speedText))
                FormatSpeed(r.speedMps, r.sublight, out r.speedText, out r.speedUnit);
            if (spooling && !r.ftl) { r.speedText = "SPINNING UP"; r.speedUnit = "drive spool"; }

            if (r.cruiseLocked)
                r.driveLabel = string.IsNullOrEmpty(r.cruiseTarget) ? "CRUISE" : "CRUISE → " + r.cruiseTarget;
            else if (r.ftl) r.driveLabel = "FTL";
            else if (spooling) r.driveLabel = "FTL SPOOL";
            else if (r.sublight)
                r.driveLabel = r.spool01 >= 0.99f && Mathf.Abs(r.speedMps) > 1f ? "SUBLIGHT CRUISE" : "SUBLIGHT SPOOL";
            else r.driveLabel = r.boost > 0.05f ? "ION BOOST" : "ION CRUISE";

            var tg = d != null ? d.Targeting : null;
            var target = tg != null ? (tg.Locked ?? tg.TaggedTarget()) : null;
            if (target == null && x != null && x.PlottedBody != null)
            {
                r.hasTarget = true;
                r.targetName = x.PlottedBody.displayName;
            }
            else if (target != null)
            {
                r.hasTarget = true;
                r.targetName = target.name;
            }

            r.etaText = r.ftl || spooling ? FormatEta(r.etaSec) : (r.etaSec > 0f ? FormatEta(r.etaSec) : (r.hasTarget ? "READY" : NA));

            float mAU = Mathf.Max(1f, s != null ? s.scale.metersPerAU : 2e6f);
            if (r.ftl || spooling)
                r.coordsText = $"X  {FmtAxis(r.galactic.x)}       Y  {FmtAxis(r.galactic.y)}       Z  {FmtAxis(r.galactic.z)}";
            else if (r.hasPose)
            {
                var h = r.heliocentric;
                r.coordsText = $"X  {FmtAu(h.x / mAU)}       Y  {FmtAu(h.y / mAU)}       Z  {FmtAu(h.z / mAU)}";
            }
            else if (x != null && x.CurrentSystem != null)
                r.coordsText = $"X  {FmtAxis(r.galactic.x)}       Y  {FmtAxis(r.galactic.y)}       Z  {FmtAxis(r.galactic.z)}";
            else r.coordsText = NA;

            // Shields / hull: ShipState damage vs capacity. Temp: live star-heat when flying.
            if (s != null && s.shields != null && x != null && x.Ship != null)
            {
                r.shieldCap = Mathf.Max(1f, s.shields.capacity);
                r.shield = Mathf.Max(0f, r.shieldCap - Mathf.Max(0f, x.Ship.shieldDamage));
                r.shield01 = Mathf.Clamp01(r.shield / r.shieldCap);
                r.hasShields = true;
                r.shieldText = $"{r.shield:0}/{r.shieldCap:0}";
            }
            if (s != null && s.hull != null && x != null && x.Ship != null)
            {
                r.hullCap = Mathf.Max(1f, s.hull.capacity);
                r.hull = Mathf.Max(0f, r.hullCap - Mathf.Max(0f, x.Ship.hullDamage));
                r.hull01 = Mathf.Clamp01(r.hull / r.hullCap);
                r.hasHull = true;
                r.hullText = $"{r.hull:0}/{r.hullCap:0}";
            }
            var heat = SpaceSolarHeat.Instance;
            if (heat != null && (heat.InWarning || heat.InDanger || heat.Heat01 > 0.02f))
            {
                r.hasCoreTemp = true;
                r.coreTempC = heat.HullTempC;
                r.coreTemp01 = heat.Heat01;
                r.coreTempText = r.coreTempC >= 100f ? $"{r.coreTempC:0} C" : $"{r.coreTempC:0.0} C";
                r.coreTempSub = heat.InDanger ? "CRITICAL" : (heat.InWarning ? "WARNING" : "NOMINAL");
            }

            return r;
        }

        public static void FormatSpeed(float mps, bool sublight, out string speed, out string unit)
        {
            float a = Mathf.Abs(mps);
            if (a >= 10000f) { speed = $"{a / 1000f:0.0}k"; unit = sublight ? "m/s" : "m/s"; }
            else if (a >= 1000f) { speed = $"{a / 1000f:0.0}k"; unit = "m/s"; }
            else { speed = $"{a:0}"; unit = "m/s"; }
            if (mps < -0.5f) speed = "\u2212" + speed;
        }

        public static string FormatHeading(float deg) => $"{deg:000.00}\u00b0";
        public static string FormatEta(float seconds)
        {
            seconds = Mathf.Max(0f, seconds);
            int m = Mathf.FloorToInt(seconds / 60f);
            float sec = seconds - m * 60f;
            return m > 0 ? $"{m}m {sec:00.0}s" : $"{sec:0.0}s";
        }

        static string FormatC(float c)
        {
            if (c >= 1000f) return $"{c:N0} c";
            if (c >= 10f) return $"{c:0.0} c";
            return $"{c:0.00} c";
        }

        static string FmtAxis(float v) => v < 0f ? $"\u2212{Mathf.Abs(v):0.000}" : $"{v:0.000}";
        static string FmtAu(double v)
        {
            double a = System.Math.Abs(v);
            string n = a >= 10.0 ? a.ToString("0.00") : a.ToString("0.000");
            return (v < 0.0 ? "\u2212" : "") + n + " AU";
        }
    }
}
