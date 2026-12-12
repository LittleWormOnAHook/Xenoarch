using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Scenes;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using DMI.Xenoarch.Vehicles;
using DMI.Xenoarch.World;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Recall a parked shuttle to the bay, return the player to the mothership while leaving it parked,
    /// and pick a clear auto-land pad near it (Anthony, 4 Dec 2026: t1051s4557, both options).
    /// </summary>
    public sealed partial class ShuttleFlight
    {
        bool _recalling, _returning;
        GameObject _recallFlyer;
        bool _sParkedOut, _sHasParkedPlayerPose, _sParkedSeated;
        string _sParkedBodyId, _sParkedPlaceId;

        public static bool Recalling => Instance != null && Instance._recalling;
        public static bool IsFlownCraft => Instance != null && Instance._active && Instance._useShuttleModel;

        public static bool TryGetParkedWorldPose(out Vector3 world, out Quaternion rot, out string bodyId)
        {
            world = default; rot = Quaternion.identity; bodyId = null;
            // t1052u: on foot beside the shuttle the moon is posed into the ship scene: the stand-in IS the parked shuttle's world pose.
            var me = Instance;
            if (me != null && me._surfaceStandIn != null)
            {
                world = me._surfaceStandIn.transform.position;
                rot = me._surfaceStandIn.transform.rotation;
                var mm = me.Mission;
                bodyId = mm != null ? (!string.IsNullOrEmpty(mm.parkedBodyId) ? mm.parkedBodyId : mm.bodyId) : null;
                return true;
            }
            if (!TryGetParkedSpacePose(out var space, out rot, out bodyId)) return false;
            var o = D != null ? D.Origin : null;
            if (o == null) return false;
            world = o.ToWorld(space);
            return true;
        }

        public static bool TryGetParkedSpacePose(out SpaceVector3d space, out Quaternion rot, out string bodyId)
        {
            space = default; rot = Quaternion.identity; bodyId = null;
            var m = Instance != null ? Instance.Mission : XenoarchRuntime.Session?.Exploration?.Ship?.shuttleMission;
            if (m == null || !m.parkedOut) return false;
            bodyId = !string.IsNullOrEmpty(m.parkedBodyId) ? m.parkedBodyId : m.bodyId;
            var o = D != null ? D.Origin : null;
            if (m.parkedBodyLocal && PlacedWorldDirector.TryBody(out var body, out var col)
                && (string.IsNullOrEmpty(bodyId) || body == bodyId))
            {
                bodyId = body;
                var world = col.Frame.TransformPoint(m.parkedLocalPosition);
                rot = col.Frame.rotation * m.parkedLocalRotation;
                if (o != null) { space = o.ToSpace(world); return true; }
            }
            space = new SpaceVector3d(m.parkedX, m.parkedY, m.parkedZ);
            rot = m.parkedRotation;
            return true;
        }

        /// <summary>Mothership world position for the flight HUD / compass while the shuttle is out. In the space view this is the held-orbit copy; on the posed surface it is a far point along the mothership bearing so the compass can point at it.</summary>
        public static bool TryGetMothershipWorldPose(out Vector3 world, out string name)
        {
            world = default; name = MothershipName;
            var me = Instance;
            if (me == null || !me._active) return false;
            if (me._mother != null && !TonysMoonLandedFrame.IsAttached)
            {
                world = me._mother.transform.position;
                return true;
            }
            var m = me.Mission;
            var d = D;
            if (m == null || d == null || d.Builder == null) return false;
            string bid = !string.IsNullOrEmpty(m.bodyId) ? m.bodyId : TonysMoonIds.BodyId;
            if (!d.Builder.TryGetBodyPosition(bid, out var centre, out _)) return false;
            var mother = me.MothershipPosition;
            var land = (m.parkedX != 0d || m.parkedY != 0d || m.parkedZ != 0d)
                ? new SpaceVector3d(m.parkedX, m.parkedY, m.parkedZ)
                : (d.Origin != null ? d.Origin.Focus : mother);
            var L = (land - centre).Normalized.ToVector3();
            var Mv = (mother - centre).Normalized.ToVector3();
            if (L.sqrMagnitude < 1e-6f || Mv.sqrMagnitude < 1e-6f) return false;
            if (!TonysMoonLandedFrame.IsAttached)
            {
                if (me._mother != null) { world = me._mother.transform.position; return true; }
                return false;
            }
            var up = TonysMoonLandedFrame.UpWorld;
            var dir = Quaternion.FromToRotation(L, up) * Mv;
            if (dir.sqrMagnitude < 1e-6f) dir = up;
            dir.Normalize();
            var origin = TonysMoonLandedFrame.ShipContactWorld;
            world = origin + dir * 10000f;
            return true;
        }

        public static bool ParkedOutOn(string bodyId)
        {
            var m = Instance != null ? Instance.Mission : XenoarchRuntime.Session?.Exploration?.Ship?.shuttleMission;
            if (m == null || !m.parkedOut) return false;
            string id = !string.IsNullOrEmpty(m.parkedBodyId) ? m.parkedBodyId : m.bodyId;
            return !string.IsNullOrEmpty(bodyId) && id == bodyId;
        }


        public static bool ShouldLandNear(string bodyId)
        {
            if (IsFlownCraft || !ParkedOutOn(bodyId)) return false;
            if (!TryGetParkedSpacePose(out var parked, out _, out _)) return false;
            var o = D != null ? D.Origin : null;
            if (o == null) return false;
            float search = S != null && S.shuttle != null ? Mathf.Max(50f, S.shuttle.landNearSearchMeters) : 2500f;
            return SpaceVector3d.Distance(o.Focus, parked) <= search;
        }

        public static bool PlayerOnFootNearParked(float meters = 25f)
        {
            if (!TryGetParkedWorldPose(out var pos, out _, out _)) return false;
            var player = PlayerRigLocator.Find();
            if (player == null) return false;
            if (!TonysMoonVisit.IsActive && !TonysMoonLanding.IsOnSurface && !SeamlessSurface.PlayerOutside)
                return false;
            return Vector3.Distance(player.Root.position, pos) <= Mathf.Max(4f, meters);
        }

        void TickRecallInput()
        {
            if (_busy || _recalling || _returning) return;
            if (UIState.BlocksGameplay || UIState.ConsoleCursor) return;
            var s = S;
            if (s == null || s.keys.recallShuttle == Key.None) return;
            var kb = Keyboard.current;
            if (kb == null || !kb[s.keys.recallShuttle].wasPressedThisFrame) return;
            TryRecall(out var msg);
            if (!string.IsNullOrEmpty(msg)) Toast.Show(msg, 4f);
        }

        public static bool CanRecall(out string shortWhy)
        {
            shortWhy = null;
            var me = Instance;
            var s = S;
            if (s == null || s.shuttle == null || !s.shuttle.recallEnabled) { shortWhy = "off"; return false; }
            if (me == null) { shortWhy = "unavailable"; return false; }
            if (me._recalling || me._returning) { shortWhy = "already returning"; return false; }
            if (RoverShuttleRefuel.Busy) { shortWhy = "refueling"; return false; }
            if (me._busy) { shortWhy = "busy"; return false; }
            var m = me.Mission;
            if (m == null || !m.parkedOut) { shortWhy = "not parked out"; return false; }
            if (IsFlownCraft && (InSeat || TonysMoonLanding.ShuttleTouchedDown) && !TonysMoonVisit.IsActive)
            { shortWhy = "you're in the shuttle"; return false; }
            if (PlayerOnFootNearParked()) { shortWhy = "board it (E)"; return false; }
            var x = X;
            string here = x != null ? x.Ship.currentBodyId : null;
            string parked = !string.IsNullOrEmpty(m.parkedBodyId) ? m.parkedBodyId : m.bodyId;
            if (string.IsNullOrEmpty(here) || here != parked) { shortWhy = "ship is not at this body"; return false; }
            float need = me.EstimateRecallFuel();
            if (need > 0.05f && ShuttleTanks.Main + ShuttleTanks.Reserve < need)
            { shortWhy = "not enough fuel"; return false; }
            return true;
        }

        public static bool TryRecall(out string message)
        {
            message = null;
            var me = Instance;
            if (me == null) { message = "Couldn't recall the shuttle."; return false; }
            if (!CanRecall(out var why))
            {
                if (why == "not enough fuel")
                    message = "Shuttle main tank is too low to recall. Call Emergency Fuel from Inventory.";
                else if (why == "board it (E)")
                    message = "You're next to the shuttle. Aim at it and press E to board.";
                else if (why == "you're in the shuttle")
                    message = "You're in the shuttle. Press Space to take off, or dock it at the ship.";
                else if (why == "refueling")
                    message = "Can't recall the shuttle while Grasshopper Refuel is running.";
                else
                    message = string.IsNullOrEmpty(why) ? "Can't recall the shuttle." : $"Can't recall the shuttle ({why}).";
                return false;
            }
            float need = me.EstimateRecallFuel();
            if (need > ShuttleTanks.Main + 0.05f)
            {
                float got = ShuttleTanks.TransferReserveToMain(need - ShuttleTanks.Main);
                if (got > 0.05f) Toast.Show($"Transferred {got:0.#} u from the reserve to the main tank.", 3.5f);
            }
            if (need > ShuttleTanks.Main + 0.05f)
            {
                message = "Shuttle main tank is too low to recall. Call Emergency Fuel from Inventory.";
                return false;
            }
            me._busy = true;
            me._recalling = true;
            me.StartCoroutine(me.RecallRoutine());
            message = "Shuttle recalled. It's climbing back to the bay.";
            return true;
        }

        public static bool CanReturnToMothership(out string shortWhy)
        {
            shortWhy = null;
            var me = Instance;
            if (me == null) { shortWhy = "unavailable"; return false; }
            if (me._recalling || me._returning || me._busy) { shortWhy = "busy"; return false; }
            if (RoverShuttleRefuel.Busy) { shortWhy = "refueling"; return false; }
            if (IsFlownCraft) { shortWhy = "in the shuttle"; return false; }   // t1069u: leave-shuttle is on foot only; seated uses Instant Dock
            var m = me.Mission;
            if (m == null || !m.parkedOut) { shortWhy = "shuttle not parked out"; return false; }
            var session = XenoarchRuntime.Session;
            bool aboard = session != null && session.AboardShip && !SeamlessSurface.PlayerOutside && !TonysMoonVisit.IsActive && !TonysMoonLanding.IsOnSurface;
            if (aboard) { shortWhy = "already aboard"; return false; }
            if (TonysMoonLanding.IsTouchedDown) { shortWhy = "the ship is landed here: walk back aboard"; return false; }   // the mothership's own landing, not the shuttle's
            if (!IsFlownCraft && !TonysMoonVisit.IsActive && !PlayerOnFootNearParked(80f))
            { shortWhy = "not at the shuttle"; return false; }
            return true;
        }

        public static bool TryReturnToMothership(out string message)
        {
            message = null;
            var me = Instance;
            if (me == null) { message = "Couldn't return to the ship."; return false; }
            if (!CanReturnToMothership(out var why))
            {
                message = string.IsNullOrEmpty(why) ? "Can't return to the ship." : $"Can't return to the ship ({why}).";
                return false;
            }
            me._busy = true;
            me._returning = true;
            me.StartCoroutine(me.ReturnToMothershipRoutine());
            message = "Returning to the mothership. The shuttle stays where you left it.";
            return true;
        }

        /// <summary>Inventory > Return to Ship while seated in the shuttle (flying or landed): fade, dock into the bay, place the player at the bay/airlock. Always allowed even if the main tank is empty (safe fallback). Denied during Grasshopper Refuel.</summary>
        public static bool CanInstantDock(out string shortWhy)
        {
            shortWhy = null;
            var me = Instance;
            if (me == null) { shortWhy = "unavailable"; return false; }
            if (!IsFlownCraft) { shortWhy = "not in the shuttle"; return false; }
            if (me._recalling || me._returning || me._busy || me._exiting || me._boarding) { shortWhy = "busy"; return false; }
            if (RoverShuttleRefuel.Busy) { shortWhy = "refueling"; return false; }
            if (me.CurrentPhase == Phase.Docking || me.CurrentPhase == Phase.Launching) { shortWhy = "busy"; return false; }
            return true;
        }

        public static bool TryInstantDock(out string message)
        {
            message = null;
            var me = Instance;
            if (me == null) { message = "Couldn't return to the ship."; return false; }
            if (!CanInstantDock(out var why))
            {
                if (why == "refueling") message = "Can't return to the ship while Grasshopper Refuel is running.";
                else message = string.IsNullOrEmpty(why) ? "Can't return to the ship." : $"Can't return to the ship ({why}).";
                return false;
            }
            me._busy = true;
            me._returning = true;
            me.StartCoroutine(me.InstantDockRoutine());
            message = "Returning to the mothership.";
            return true;
        }

        float EstimateFlightFuelToShip()
        {
            var cfg = S != null ? S.shuttle : null;
            float burn = cfg != null ? Mathf.Max(0f, cfg.mainBurnPerMinute) : 2f;
            if (burn <= 0.0001f) return 0f;
            var d = D;
            if (d == null || d.Origin == null) return EstimateRecallFuel();
            double dist = SpaceVector3d.Distance(d.Origin.Focus, MothershipPosition);
            float climbSpeed = cfg != null ? Mathf.Max(1f, cfg.recallClimbSpeed) : 40f;
            float cruiseSpeed = cfg != null ? Mathf.Max(1f, cfg.recallCruiseSpeed) : 80f;
            float climbM = cfg != null ? Mathf.Max(10f, cfg.recallClimbMeters) : 400f;
            double climb = System.Math.Min(climbM, System.Math.Max(20.0, dist * 0.25));
            double cruise = System.Math.Max(0.0, dist - climb);
            double seconds = climb / climbSpeed + cruise / cruiseSpeed;
            return burn * (float)(seconds / 60.0);
        }

        IEnumerator InstantDockRoutine()
        {
            var d = D; var m = Mission; var cfg = S != null ? S.shuttle : null;
            Debug.Log($"[Shuttle] Quick transfer: docking into the {MothershipName} bay (fade, no load screen).");
            if (m != null) m.phase = (int)Phase.Docking;
            var inv = Object.FindAnyObjectByType<InventoryWindow>();
            if (inv != null && inv.IsOpen) inv.Close();
            yield return FadeScreen(1f);
            float frac = cfg != null ? Mathf.Clamp(cfg.instantDockFuelFraction, 0f, 2f) : 0f;
            float cost = frac > 0.0001f ? EstimateFlightFuelToShip() * frac : 0f;
            if (cost > 0.001f)
            {
                float taken = ShuttleTanks.BurnMain(cost);
                Debug.Log($"[Shuttle] Quick transfer fuel: charged {taken:0.##} / {cost:0.##} u from the main tank (fraction {frac:0.##}).");
            }
            if (d != null && d.Pilot != null) { d.Pilot.HaltMotion(); d.Pilot.ReleaseControls(); }
            var player = PlayerRigLocator.Find() as FirstPersonController;
            var seat = FindHelmSeat();
            if (seat != null && seat.IsOccupied && !seat.Transitioning) seat.Stand();
            for (float t = 0f; (CockpitSeat.Occupied != null || (seat != null && seat.Transitioning)) && t < 3f; t += Time.unscaledDeltaTime) yield return null;
            if (CockpitSeat.Occupied != null && player != null && player.Seated) player.EndSeat();
            if (TonysMoonLandedFrame.IsShuttleMode) TonysMoonLandedFrame.End();
            DestroyStandInInternal();
            DMI.Xenoarch.Ship.ShipInteriorSleeper.Wake("quick transfer dock");
            RestoreMothership(d);
            if (m != null && S != null && S.shuttle.refillOnDock) m.oxygen01 = 1f;
            ShuttleTanks.RefillFromShip("quick transfer dock", toast: false);
            ReturnPlayer(player, ShipTravel.ShipSpawnShuttleBay);
            EndMission(d);
            yield return null;
            yield return FadeScreen(0f);
            DMI.Xenoarch.Ship.ShipInteriorSleeper.ClearForceAwake();
            Toast.Show($"Docked at the {MothershipName} shuttle bay.", 5f);
        }

        public static bool TryShiftLandingNearParked(string bodyId, SpaceVector3d centre, SpaceVector3d ship, Quaternion shipRot, out SpaceVector3d hover, out string toast)
        {
            hover = ship; toast = null;
            if (IsFlownCraft) return false;
            if (!ParkedOutOn(bodyId)) return false;
            if (!TryGetParkedSpacePose(out var parked, out _, out var bid) || bid != bodyId) return false;
            var cfg = S != null ? S.shuttle : null;
            float minD = cfg != null ? Mathf.Max(10f, cfg.landNearMinMeters) : 40f;
            float maxD = cfg != null ? Mathf.Max(minD + 1f, cfg.landNearMaxMeters) : 80f;
            float search = cfg != null ? Mathf.Max(maxD, cfg.landNearSearchMeters) : 2500f;
            double dist = SpaceVector3d.Distance(ship, parked);
            if (dist > search) return false;

            var up = (parked - centre).Normalized.ToVector3();
            if (up.sqrMagnitude < 1e-6f) up = Vector3.up;
            var toShip = (ship - parked).ToVector3();
            var lateral = Vector3.ProjectOnPlane(toShip, up);
            float flat = lateral.magnitude;
            if (flat >= minD && flat <= maxD && ClearOfRover(ship, centre, 15f))
                return false;

            Vector3 dirLat = lateral.sqrMagnitude > 1f
                ? lateral.normalized
                : Vector3.ProjectOnPlane(shipRot * Vector3.forward, up);
            if (dirLat.sqrMagnitude < 1e-4f) dirLat = Vector3.ProjectOnPlane(shipRot * Vector3.right, up);
            if (dirLat.sqrMagnitude < 1e-4f) dirLat = Vector3.Cross(up, Vector3.right);
            dirLat.Normalize();

            float prefer = flat < minD ? 0.5f * (minD + maxD) : Mathf.Clamp(flat, minD, maxD);
            if (flat > maxD) prefer = 0.5f * (minD + maxD);
            double shipR = (ship - centre).Magnitude;
            var roverAvoid = 15f;
            float[] dists = { prefer, minD, maxD, (minD + maxD) * 0.5f, minD + 5f, maxD - 5f };
            float[] angs = { 0f, 30f, -30f, 60f, -60f, 90f, -90f, 120f, -120f, 150f, -150f, 180f };
            for (int i = 0; i < dists.Length; i++)
            {
                float d = dists[i];
                if (d < minD - 0.5f || d > maxD + 0.5f) continue;
                for (int a = 0; a < angs.Length; a++)
                {
                    var offset = Quaternion.AngleAxis(angs[a], up) * dirLat * d;
                    var candDir = (parked + SpaceVector3d.From(offset) - centre).Normalized;
                    if (candDir.SqrMagnitude < 1e-8) continue;
                    var cand = centre + candDir * shipR;
                    if (SpaceVector3d.Distance(cand, parked) < minD - 1f) continue;
                    if (!ClearOfRover(cand, centre, roverAvoid)) continue;
                    hover = cand;
                    toast = "Landing near the parked shuttle.";
                    return true;
                }
            }
            return false;
        }

        static bool ClearOfRover(SpaceVector3d at, SpaceVector3d centre, float minMeters)
        {
            var rover = RoverDirector.Instance != null ? RoverDirector.Instance.Current : null;
            if (rover == null) return true;
            var o = D != null ? D.Origin : null;
            if (o == null) return true;
            var roverSpace = o.ToSpace(rover.transform.position);
            var up = (at - centre).Normalized.ToVector3();
            var delta = (roverSpace - at).ToVector3();
            var flat = Vector3.ProjectOnPlane(delta, up);
            return flat.magnitude >= minMeters;
        }

        float EstimateRecallFuel()
        {
            var cfg = S != null ? S.shuttle : null;
            float burn = cfg != null ? Mathf.Max(0f, cfg.mainBurnPerMinute) : 2f;
            if (burn <= 0.0001f) return 0f;
            if (!TryGetParkedSpacePose(out var from, out _, out _)) return 0.5f;
            var d = D;
            if (d == null || d.Origin == null) return 0.5f;
            var mother = d.Origin.Focus;
            float climbSpeed = cfg != null ? Mathf.Max(1f, cfg.recallClimbSpeed) : 40f;
            float cruiseSpeed = cfg != null ? Mathf.Max(1f, cfg.recallCruiseSpeed) : 80f;
            float climbM = cfg != null ? Mathf.Max(10f, cfg.recallClimbMeters) : 400f;
            double climb = System.Math.Min(climbM, System.Math.Max(20.0, SpaceVector3d.Distance(from, mother) * 0.25));
            double cruise = System.Math.Max(0.0, SpaceVector3d.Distance(from, mother) - climb);
            float seconds = (float)(climb / climbSpeed + cruise / cruiseSpeed) + (cfg != null ? cfg.recallFadeSeconds : 0.6f);
            return (seconds / 60f) * burn * 1.1f;
        }

        IEnumerator RecallRoutine()
        {
            var d = D; var m = Mission; var cfg = S != null ? S.shuttle : null;
            if (d == null || d.Origin == null || m == null)
            {
                FailRecall("flight systems offline");
                yield break;
            }
            if (!d.SpaceViewShown) d.ShowSpaceView();
            yield return null;
            if (!TryGetParkedSpacePose(out var from, out var fromRot, out _))
            {
                FailRecall("couldn't find the parked shuttle");
                yield break;
            }
            if (!string.IsNullOrEmpty(m.parkedPlaceId))
            {
                XenoarchRuntime.Session?.World?.Unplace(m.parkedPlaceId);
                m.parkedPlaceId = null;
            }

            var o = d.Origin;
            var flyer = BuildParkedCopy(d.SpaceScene, o.ToWorld(from), fromRot);
            if (flyer == null)
            {
                FailRecall("couldn't spawn the shuttle");
                yield break;
            }
            _recallFlyer = flyer;
            SetRecallGear(flyer.transform, false);
            BindRecallThrusters(flyer.transform, true);
            ShuttleWings.Bind(flyer.transform, forceVertical: false);
            ShuttleDashDisplays.Bind(flyer.transform);

            SpaceVector3d centre = o.Focus;
            bool haveCentre = d.Builder != null && !string.IsNullOrEmpty(m.parkedBodyId)
                && d.Builder.TryGetBodyPosition(m.parkedBodyId, out centre, out _);
            if (!haveCentre && d.Builder != null && !string.IsNullOrEmpty(m.bodyId))
                haveCentre = d.Builder.TryGetBodyPosition(m.bodyId, out centre, out _);
            var up = haveCentre ? (from - centre).Normalized : new SpaceVector3d(0, 1, 0);
            var mother = o.Focus;
            var motherUp = haveCentre ? (mother - centre).Normalized : up;
            float climbM = cfg != null ? Mathf.Max(10f, cfg.recallClimbMeters) : 400f;
            float climbSpeed = cfg != null ? Mathf.Max(1f, cfg.recallClimbSpeed) : 40f;
            float cruiseSpeed = cfg != null ? Mathf.Max(1f, cfg.recallCruiseSpeed) : 80f;
            float dockRange = cfg != null ? Mathf.Max(1f, cfg.recallDockRange) : 25f;
            float fade = cfg != null ? Mathf.Max(0f, cfg.recallFadeSeconds) : 0.6f;
            double fromR = haveCentre ? (from - centre).Magnitude : 0.0;
            double motherR = haveCentre ? (mother - centre).Magnitude : SpaceVector3d.Distance(from, mother);
            double climbR = fromR + climbM;
            if (haveCentre && motherR > fromR + 30.0) climbR = System.Math.Min(climbR, motherR - 30.0);
            if (climbR < fromR + 15.0) climbR = fromR + 15.0;
            var climbPos = haveCentre ? centre + up * climbR : from + up * climbM;
            float motherRad = d.Builder != null ? Mathf.Max(10f, d.Builder.ShipModelRadius) : Mathf.Max(10f, _motherRadius);
            double approachR = haveCentre ? System.Math.Max(fromR + 20.0, motherR - (motherRad + dockRange + 15.0)) : 0.0;
            var approach = haveCentre
                ? centre + motherUp * approachR
                : mother - SpaceVector3d.From((mother - from).Normalized.ToVector3() * (motherRad + dockRange));
            var dockPos = haveCentre
                ? centre + motherUp * System.Math.Max(fromR + 10.0, motherR - motherRad * 0.35)
                : mother;

            Quaternion climbRot = LookAlong((climbPos - from).ToVector3(), up.ToVector3(), fromRot);
            Quaternion approachRot = LookAlong((approach - climbPos).ToVector3(), motherUp.ToVector3(), climbRot);
            Quaternion dockRot = LookAlong((dockPos - approach).ToVector3(), motherUp.ToVector3(), approachRot);

            float climbSec = (float)(SpaceVector3d.Distance(from, climbPos) / climbSpeed);
            float cruiseSec = (float)(SpaceVector3d.Distance(climbPos, approach) / cruiseSpeed);
            float dockSec = (float)(SpaceVector3d.Distance(approach, dockPos) / Mathf.Max(10f, cruiseSpeed * 0.6f));
            yield return FlyFlyer(flyer.transform, o, from, fromRot, climbPos, climbRot, Mathf.Max(0.4f, climbSec));
            yield return FlyFlyer(flyer.transform, o, climbPos, climbRot, approach, approachRot, Mathf.Max(0.4f, cruiseSec));
            yield return FlyFlyer(flyer.transform, o, approach, approachRot, dockPos, dockRot, Mathf.Max(0.3f, dockSec));

            bool faded = false;
            var loader = XenoarchRuntime.Scenes;
            if (fade > 0.05f && loader != null)
            {
                float saved = loader.fadeDuration;
                loader.fadeDuration = fade;
                yield return loader.FadeTo(1f);
                FinishRecallDock();
                faded = true;
                yield return loader.FadeTo(0f);
                loader.fadeDuration = saved;
            }
            if (!faded) FinishRecallDock();
        }

        IEnumerator FlyFlyer(Transform flyer, SpaceFloatingOrigin o, SpaceVector3d a, Quaternion ra, SpaceVector3d b, Quaternion rb, float seconds)
        {
            float burn = S != null && S.shuttle != null ? Mathf.Max(0f, S.shuttle.mainBurnPerMinute) / 60f : 0f;
            float t = 0f;
            seconds = Mathf.Max(0.05f, seconds);
            while (t < 1f)
            {
                t += Time.deltaTime / seconds;
                float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t));
                var p = SpaceVector3d.Lerp(a, b, k);
                var r = Quaternion.Slerp(ra, rb, k);
                if (flyer != null && o != null)
                {
                    flyer.position = o.ToWorld(p);
                    flyer.rotation = r;
                }
                if (burn > 0f) ShuttleTanks.BurnMain(burn * Time.deltaTime);
                yield return null;
            }
            if (flyer != null && o != null)
            {
                flyer.position = o.ToWorld(b);
                flyer.rotation = rb;
            }
        }

        static Quaternion LookAlong(Vector3 fwd, Vector3 up, Quaternion fallback)
        {
            if (fwd.sqrMagnitude < 1e-6f) return fallback;
            var u = up.sqrMagnitude > 1e-6f ? up : Vector3.up;
            var f = Vector3.ProjectOnPlane(fwd, u);
            if (f.sqrMagnitude < 1e-6f) f = fwd;
            return Quaternion.LookRotation(f.normalized, u);
        }

        void FinishRecallDock()
        {
            DestroyRecallFlyer();
            var d = D;
            if (d != null && d.Pilot != null) { d.Pilot.HaltMotion(); }
            if (S != null && S.shuttle != null && S.shuttle.refillOnDock && Mission != null) Mission.oxygen01 = 1f;
            ShuttleTanks.RefillFromShip("recall dock");
            HideBay(false);
            EndMission(d);
            _recalling = false;
            _busy = false;
            Toast.Show("Shuttle is back in the bay.", 4f);
        }

        void FailRecall(string why)
        {
            Debug.LogWarning("[Shuttle] Recall failed: " + why);
            DestroyRecallFlyer();
            _recalling = false;
            _busy = false;
            var m = Mission;
            if (m != null && m.parkedOut) UpsertParkedEntry(m);
            Toast.Show("Couldn't recall the shuttle (" + why + ").", 5f);
        }

        void DestroyRecallFlyer()
        {
            BindRecallThrusters(_recallFlyer != null ? _recallFlyer.transform : null, false);
            if (_recallFlyer != null) Object.Destroy(_recallFlyer);
            _recallFlyer = null;
        }

        static void SetRecallGear(Transform root, bool deployed)
        {
            if (root == null) return;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t == null || t == root) continue;
                var n = t.name;
                if (string.IsNullOrEmpty(n)) continue;
                if (n.IndexOf("LandingGear", System.StringComparison.OrdinalIgnoreCase) < 0
                    && n.IndexOf("landing_gear", System.StringComparison.OrdinalIgnoreCase) < 0
                    && n.IndexOf("GearArm", System.StringComparison.OrdinalIgnoreCase) < 0
                    && n.IndexOf("GearDoor", System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                t.gameObject.SetActive(deployed);
            }
        }

        static void BindRecallThrusters(Transform root, bool on)
        {
            if (root == null) return;
            var fx = root.GetComponent<SpaceThrusterFx>();
            if (!on)
            {
                if (fx != null) fx.enabled = false;
                return;
            }
            var s = S;
            if (s == null || s.shuttle == null || !s.shuttle.thrusterFx) return;
            if (fx == null) fx = root.gameObject.AddComponent<SpaceThrusterFx>();
            fx.Bind(root.gameObject, s.thrusters, "Afterburner", Mathf.Max(0.05f, s.shuttle.thrusterSizeScale));
        }

        void RestoreMothershipFromRecord(SpaceFlightDirector d)
        {
            var x = X; var m = Mission;
            if (x == null || m == null) return;
            if (!string.IsNullOrEmpty(m.bodyId)) x.Ship.currentBodyId = m.bodyId;
            if (x.Ship.landed || x.Ship.docked) x.SetLanded(false, false);
            var pos = new SpaceVector3d(m.motherX, m.motherY, m.motherZ);
            if (d != null && d.Origin != null)
            {
                d.Origin.ResetTo(pos);
                d.Origin.FocusRotation = m.motherRotation;
                d.StoreShipPose(true);
            }
            else
            {
                x.Ship.spacePosX = m.motherX; x.Ship.spacePosY = m.motherY; x.Ship.spacePosZ = m.motherZ;
                x.Ship.spaceRotation = m.motherRotation;
            }
            x.Ship.hasSpacePose = m.motherHadSpacePose;
            if (d != null)
            {
                if (d.Mode != SpaceFlightMode.Parked) d.SetMode(SpaceFlightMode.Parked);
                d.SetDrive(SpaceDrive.Ion);
            }
        }

        IEnumerator ReturnToMothershipRoutine()
        {
            var d = D; var m = Mission;
            var player = PlayerRigLocator.Find() as FirstPersonController;
            if (d == null || d.Origin == null || m == null || player == null)
            {
                _returning = false; _busy = false;
                Toast.Show("Couldn't return to the ship.", 4f);
                yield break;
            }
            if (_useShuttleModel) CaptureParkedPose();
            else UpsertParkedEntry(m);

            float fade = S != null && S.shuttle != null ? Mathf.Max(0f, S.shuttle.recallFadeSeconds) : 0.6f;
            var loader = XenoarchRuntime.Scenes;
            float saved = 0f;
            bool fadeOk = fade > 0.05f && loader != null;
            if (fadeOk)
            {
                saved = loader.fadeDuration;
                loader.fadeDuration = fade;
                yield return loader.FadeTo(1f);
            }

            if (TonysMoonVisit.IsActive) TonysMoonVisit.Active.Leave(silent: true, teleport: false);
            if (d.Pilot != null) { d.Pilot.HaltMotion(); d.Pilot.ReleaseControls(); }
            if (CockpitSeat.Occupied != null)
            {
                var fpc = player;
                fpc.EndSeat();
            }
            TonysMoonLanding.ClearTouchedDown();
            _active = false;
            _useShuttleModel = false;
            if (d.Builder != null) d.Builder.DiscardShipModel();
            DestroyMother();
            RestoreMothershipFromRecord(d);
            HideBay(true);
            if (d.SpaceViewShown) d.HideSpaceView();
            DMI.Xenoarch.Ship.ShipInteriorSleeper.Wake("return to ship, leave shuttle");
            ReturnPlayer(player, ShipTravel.ShipSpawnShuttleBay);
            _motherStored = false;
            _returning = false;
            _busy = false;
            X?.NotifyChanged();

            if (fadeOk)
            {
                yield return loader.FadeTo(0f);
                loader.fadeDuration = saved;
            }
            Toast.Show("Back aboard the mothership. The shuttle is still on the surface. Recall it from Inventory, or land near it.", 6f);
        }
    }
}
