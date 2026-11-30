using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Economy;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Anytime emergency fuel call: a Sol freighter is placed with a ProceduralGalaxy.Stream,
    /// flies at emergencyFuel.freighterSpeedMps, and delivers a paid refill (costMultiplier times
    /// the normal station fuel price). A compact HUD timer shows ETA until arrival.
    /// </summary>
    [DefaultExecutionOrder(170)]
    public sealed class SpaceEmergencyFuel : MonoBehaviour
    {
        public static SpaceEmergencyFuel Instance { get; private set; }

        VisualElement _root, _card;
        Label _title, _eta, _dist, _hint;
        bool _built;

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;
        static GameSession Session => XenoarchRuntime.Session;
        static ExplorationService X => Session?.Exploration;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Instance = null;

        void OnEnable() => Instance = this;
        void OnDisable() { if (Instance == this) Instance = null; }

        void Update()
        {
            TickPending();
            HandleInput();
            RefreshUi();
        }

        void HandleInput()
        {
            var s = S;
            var kb = Keyboard.current;
            if (s == null || kb == null || s.keys.emergencyFuel == Key.None) return;
            if (UIState.BlocksGameplay) return;
            if (!kb[s.keys.emergencyFuel].wasPressedThisFrame) return;
            
            if (SpaceStarMapHud.IsOpen) return;
            if (!TryCall(out var msg)) Toast.Show(msg ?? "Can't call emergency fuel.", 3.5f);
            else Toast.Show(msg, 4f);
        }

        void TickPending()
        {
            var x = X;
            if (x == null || x.Ship == null || !x.Ship.emergencyFuelPending) return;
            float now = Clock(x);
            if (now + 0.01f < x.Ship.emergencyFuelArriveAt) return;
            Deliver(x);
        }

        public static float Clock(ExplorationService x)
        {
            if (x != null && x.Clock != null) return x.Clock();
            return Session != null ? Session.PlaySeconds : Time.time;
        }

        public static float PricePerUnit()
        {
            float fallback = S != null ? Mathf.Max(0f, S.emergencyFuel.fallbackPricePerUnit) : 4f;
            float refuel = 0f, any = 0f;
            foreach (var v in VendorDefinition.All())
            {
                if (v == null || v.fuelPricePerUnit <= 0f) continue;
                if (v.kind == VendorKind.Refuelling && refuel <= 0f) refuel = v.fuelPricePerUnit;
                if (any <= 0f) any = v.fuelPricePerUnit;
            }
            float p = refuel > 0f ? refuel : any;
            return p > 0f ? p : fallback;
        }

        public static float UnitsToDeliver()
        {
            var x = X;
            if (x == null || x.Ship == null) return 0f;
            float cap = Mathf.Max(0f, x.Ship.fuelCapacity);
            float room = Mathf.Max(0f, cap - x.Ship.fuel);
            float set = S != null ? S.emergencyFuel.units : 0f;
            if (set > 0f) room = Mathf.Min(room, set);
            return room;
        }

        public static int CostFor(float units)
        {
            float mul = S != null ? Mathf.Max(0.01f, S.emergencyFuel.costMultiplier) : 2f;
            return Mathf.CeilToInt(Mathf.Max(0f, units) * PricePerUnit() * mul);
        }

        public static bool CanCall(out string reason)
        {
            reason = null;
            var x = X;
            var eco = Session?.Economy;
            if (x == null || x.Ship == null) { reason = "No ship."; return false; }
            if (x.Ship.emergencyFuelPending) { reason = "Emergency fuel is already inbound."; return false; }
            float units = UnitsToDeliver();
            if (units < 0.5f) { reason = "Tank is full."; return false; }
            int cost = CostFor(units);
            if (eco == null) { reason = "No accounts."; return false; }
            if (!eco.CanAfford(cost)) { reason = $"Not enough credits ({cost} needed)"; return false; }
            return true;
        }

        public static bool TryCall(out string message)
        {
            message = null;
            if (!CanCall(out var why)) { message = why; return false; }
            var x = X;
            var s = S;
            var eco = Session.Economy;
            float units = UnitsToDeliver();
            int cost = CostFor(units);
            if (!eco.Spend(cost, "emergency.fuel", "freighter.sol", "fuel", Mathf.Max(1, Mathf.RoundToInt(units))))
            {
                message = $"Not enough credits ({cost} needed)";
                return false;
            }

            if (!TryPlaceFreighter(x, s, out var pos, out float distM, out string placeWhy))
            {
                eco.Earn(cost, "emergency.fuel.refund", "freighter.sol", "fuel");
                message = placeWhy ?? "Couldn't locate a freighter.";
                return false;
            }

            float speed = Mathf.Max(1f, s.emergencyFuel.freighterSpeedMps);
            float eta = distM / speed;
            var ship = x.Ship;
            ship.emergencyFuelCallSerial++;
            ship.emergencyFuelPending = true;
            ship.emergencyFuelX = pos.x;
            ship.emergencyFuelY = pos.y;
            ship.emergencyFuelZ = pos.z;
            ship.emergencyFuelArriveAt = Clock(x) + eta;
            ship.emergencyFuelUnits = units;
            ship.emergencyFuelCost = cost;
            x.NotifyChanged();

            message = $"Emergency fuel called · {cost} cr · ETA {FmtEta(eta)} · {FmtDist(distM, s)} out.";
            return true;
        }

        static bool TryPlaceFreighter(ExplorationService x, SpaceFlightSettings s, out SpaceVector3d pos, out float distM, out string why)
        {
            pos = default; distM = 0f; why = null;
            var gal = x.Galaxy;
            var sol = gal != null ? gal.FindSystem("sys.sol") : null;
            if (sol == null) { why = "Sol system data is missing."; return false; }

            var ef = s.emergencyFuel;
            float minAU = Mathf.Min(ef.minSpawnAU, ef.maxSpawnAU);
            float maxAU = Mathf.Max(ef.minSpawnAU, ef.maxSpawnAU);
            var rng = ProceduralGalaxy.Stream($"call.{x.Ship.emergencyFuelCallSerial + 1}", "emergencyFuel.sol", gal.seed);
            float au = minAU + (float)rng.NextDouble() * Mathf.Max(0.01f, maxAU - minAU);
            float ang = (float)(rng.NextDouble() * System.Math.PI * 2.0);

            var helio = new List<SpaceOrbitLayout.Helio>(16);
            SpaceOrbitLayout.BuildHelio(sol, s.scale.metersPerAU, SpaceOrbitLayout.Spacing(s), helio);
            double worldR = SpaceOrbitLayout.RealAUToWorldRadius(helio, au);
            if (worldR <= 1.0) worldR = au * s.scale.metersPerAU;
            pos = new SpaceVector3d(System.Math.Sin(ang) * worldR, 0.0, System.Math.Cos(ang) * worldR);

            var dest = PlayerSolWorld(x, s, sol, helio);
            distM = (float)(pos - dest).Magnitude;
            double minM = 0.25 * s.scale.metersPerAU;
            if (distM < minM)
            {
                ang += Mathf.PI;
                pos = new SpaceVector3d(System.Math.Sin(ang) * worldR, 0.0, System.Math.Cos(ang) * worldR);
                distM = (float)(pos - dest).Magnitude;
            }
            distM = Mathf.Max(distM, 1000f);
            return true;
        }

        static SpaceVector3d PlayerSolWorld(ExplorationService x, SpaceFlightSettings s, StarSystemDefinition sol,
            List<SpaceOrbitLayout.Helio> helio)
        {
            var d = D;
            bool inSol = x.CurrentSystem != null && x.CurrentSystem.Id == "sys.sol";
            if (inSol && d != null && d.Origin != null && (x.Ship.hasSpacePose || (d.Pilot != null && d.Pilot.Controlling)))
                return d.Origin.Focus;
            if (inSol && d != null && d.Builder != null && x.CurrentBody != null &&
                d.Builder.TryGetBodyPosition(x.CurrentBody.Id, out var bp, out _))
                return bp;
            // Outside Sol, or parked with no builder: aim at Earth's real-AU ring, or 1 AU.
            float au = 1f;
            var earth = sol.FindBody("body.sol.earth");
            if (earth != null && earth.orbitAU > 0f) au = earth.orbitAU;
            else if (SpaceOrbitLayout.TryGet(helio, "body.sol.earth", out var h) && h.orbitAU > 0f) au = h.orbitAU;
            double r = SpaceOrbitLayout.RealAUToWorldRadius(helio, au);
            if (r <= 1.0) r = au * s.scale.metersPerAU;
            return new SpaceVector3d(r, 0.0, 0.0);
        }

        static void Deliver(ExplorationService x)
        {
            float units = x.Ship.emergencyFuelUnits;
            if (units < 0.01f) units = UnitsToDeliver();
            if (units > 0f) x.Refuel(units);
            x.Ship.emergencyFuelPending = false;
            x.Ship.emergencyFuelUnits = 0f;
            x.Ship.emergencyFuelArriveAt = 0f;
            x.NotifyChanged();
            Toast.Show(units > 0f ? $"Emergency fuel delivered ({units:0.#} units)." : "Emergency fuel arrived.", 4f);
        }

        public static float RemainingSeconds()
        {
            var x = X;
            if (x == null || x.Ship == null || !x.Ship.emergencyFuelPending) return 0f;
            return Mathf.Max(0f, x.Ship.emergencyFuelArriveAt - Clock(x));
        }

        public static float RemainingMetres()
        {
            var s = S;
            float speed = s != null ? Mathf.Max(1f, s.emergencyFuel.freighterSpeedMps) : 100000f;
            return RemainingSeconds() * speed;
        }

        static string FmtEta(float sec)
        {
            int t = Mathf.Max(0, Mathf.CeilToInt(sec));
            int h = t / 3600; t %= 3600;
            int m = t / 60; int s = t % 60;
            return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
        }

        static string FmtDist(float metres, SpaceFlightSettings s)
        {
            float mAU = s != null ? Mathf.Max(1f, s.scale.metersPerAU) : 2e6f;
            float au = metres / mAU;
            if (au >= 0.1f) return $"{au:0.00} AU";
            if (metres >= 1000f) return $"{metres / 1000f:0.0} km";
            return $"{metres:0} m";
        }

        void RefreshUi()
        {
            EnsureUi();
            if (_card == null) return;
            var x = X;
            var s = S;
            bool pending = x != null && x.Ship != null && x.Ship.emergencyFuelPending;
            bool piloting = D != null && D.Pilot != null && D.Pilot.Controlling && !UIState.BlocksGameplay;
            if (pending)
            {
                XenoarchUI.Show(_card, true);
                _title.text = "EMERGENCY FUEL";
                _eta.text = "ETA  " + FmtEta(RemainingSeconds());
                _dist.text = FmtDist(RemainingMetres(), s) + " out";
                _hint.text = "";
                XenoarchUI.Show(_hint, false);
                XenoarchUI.Show(_eta, true);
                XenoarchUI.Show(_dist, true);
            }
            else if (piloting)
            {
                float units = UnitsToDeliver();
                int cost = CostFor(units);
                string key = s != null ? s.keys.emergencyFuel.ToString() : "H";
                XenoarchUI.Show(_card, units >= 0.5f);
                _title.text = "EMERGENCY FUEL";
                _eta.text = "";
                _dist.text = "";
                _hint.text = units >= 0.5f ? $"{key}  Call  ·  {cost} cr" : "";
                XenoarchUI.Show(_hint, units >= 0.5f);
                XenoarchUI.Show(_eta, false);
                XenoarchUI.Show(_dist, false);
            }
            else
            {
                XenoarchUI.Show(_card, false);
            }
        }

        void EnsureUi()
        {
            if (_built) return;
            _built = true;
            var doc = gameObject.GetComponent<UIDocument>();
            if (doc == null) doc = gameObject.AddComponent<UIDocument>();
            doc.panelSettings = XenoarchUI.LoadPanelSettings();
            doc.sortingOrder = 50;
            var host = doc.rootVisualElement;
            if (host == null) { _built = false; return; }
            XenoarchUI.FillRoot(host);
            host.pickingMode = PickingMode.Ignore;

            _root = new VisualElement { pickingMode = PickingMode.Ignore };
            _root.style.position = Position.Absolute;
            _root.style.left = 0; _root.style.top = 0; _root.style.right = 0; _root.style.bottom = 0;
            host.Add(_root);

            _card = new VisualElement { pickingMode = PickingMode.Ignore };
            _card.style.position = Position.Absolute;
            _card.style.right = 24;
            _card.style.top = 96;
            _card.style.minWidth = 220;
            _card.style.maxWidth = 280;
            _card.style.paddingLeft = 12;
            _card.style.paddingRight = 12;
            _card.style.paddingTop = 8;
            _card.style.paddingBottom = 8;
            _card.style.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.82f);
            _card.style.borderTopWidth = _card.style.borderBottomWidth = 1;
            _card.style.borderLeftWidth = _card.style.borderRightWidth = 1;
            var frame = XenoarchPalette.A(XenoarchPalette.Frame, 0.85f);
            _card.style.borderTopColor = _card.style.borderBottomColor = frame;
            _card.style.borderLeftColor = _card.style.borderRightColor = frame;
            _card.style.borderTopLeftRadius = _card.style.borderTopRightRadius = 8;
            _card.style.borderBottomLeftRadius = _card.style.borderBottomRightRadius = 8;
            _root.Add(_card);

            _title = Lab(11, XenoarchPalette.Primary, true);
            _eta = Lab(18, XenoarchPalette.Highlight, true);
            _dist = Lab(12, XenoarchPalette.Text, false);
            _hint = Lab(12, XenoarchPalette.Text, true);
            _card.Add(_title);
            _card.Add(_eta);
            _card.Add(_dist);
            _card.Add(_hint);
            XenoarchUI.Show(_card, false);
        }

        static Label Lab(float size, Color col, bool bold)
        {
            var l = new Label { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size;
            l.style.color = col;
            l.style.unityFontStyleAndWeight = bold ? FontStyle.Bold : FontStyle.Normal;
            l.style.marginTop = 0; l.style.marginBottom = 1;
            l.style.unityTextAlign = TextAnchor.MiddleLeft;
            return l;
        }
    }
}
