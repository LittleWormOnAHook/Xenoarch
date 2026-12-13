using DMI.Xenoarch.Core;
using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.Excavation
{
    public enum SonicToolKind { None, Excavator, Brush, Burster }
    public enum SonicHead { Sphere, Disc, Cube, Cone }
    public enum SonicPower { Low, Med, High }
    public enum SonicFocus { Wide, Mid, Tight, Fine }

    /// <summary>
    /// Sonic dig tools (Docs/Design/SonicDigTools.md): the shovel item is the Sonic Excavator (head shape, size, reach,
    /// Power and Focus dials; Focus Fine is the old precision tool), the brush is the Ultrasonic Brush. This holds the
    /// session dial settings, turns them into the effective <see cref="DigToolSpec"/> for a stroke, and runs the shared
    /// suit energy pool plus per-tool heat. The cell grid stays the gameplay truth; this only shapes the stroke.
    /// </summary>
    public static class SonicTools
    {
        public const string ExcavatorId = "item.tool.excavation_shovel";
        public const string LegacyPrecisionId = "item.tool.precision_tool";   // merged into Focus Fine; still honoured in old saves
        public const string BrushId = "item.tool.brush";
        public const string BursterId = "item.tool.powered_drill";
        public const string PowerCellId = "item.consumable.power_cell";
        public const float CellEnergy = 60f;
        public const string UpgradeExcavator = "sonic.excavator", UpgradeBrush = "sonic.brush", UpgradeBurster = "sonic.burster";

        public const float SizeMin = 0.15f, SizeMax = 0.8f, ReachMin = 1.2f, ReachMax = 3f, SpreadMin = 0.25f, SpreadMax = 0.7f;
        public const float EnergyMax = 100f;

        // Head shape per tool slot (1 excavator, 2 brush, 3 burster, 4 excavator Fine focus). Q cycles the active tool's head where the tool allows it.
        static readonly SonicHead[] _heads = { SonicHead.Sphere, SonicHead.Sphere, SonicHead.Sphere, SonicHead.Cone, SonicHead.Sphere };
        // Reach per tool slot (SHIFT+WHEEL), clamped to the tool's own range in DigToolProfiles.
        static readonly float[] _reach = { 3f, 3f, 2.4f, 3f, 2.4f };
        public static SonicHead Head { get => HeadFor(ActiveKind); set => _heads[DigToolProfiles.Slot(ActiveKind)] = value; }
        public static SonicHead HeadFor(SonicToolKind k) => k == SonicToolKind.None ? SonicHead.Sphere : _heads[DigToolProfiles.Slot(k)];
        public static SonicPower Power = SonicPower.Med;
        public static SonicFocus Focus = SonicFocus.Wide;
        public static float Size = 0.45f, Spread = 0.45f;
        /// <summary>The sonic tool most recently equipped (HUD Mk read-out).</summary>
        public static SonicToolKind ActiveKind = SonicToolKind.Excavator;
        public static string MkText => Roman(Mk(ActiveKind));
        static string Roman(int n) => n <= 1 ? "I" : n == 2 ? "II" : n == 3 ? "III" : "IV";

        public static string UpgradeIdFor(SonicToolKind k) => k == SonicToolKind.Excavator ? UpgradeExcavator : k == SonicToolKind.Brush ? UpgradeBrush : UpgradeBurster;
        /// <summary>Mk 1-4 of a sonic tool (upgrade level + 1).</summary>
        public static int Mk(SonicToolKind k)
        {
            var s = XenoarchRuntime.Session;
            return s == null || k == SonicToolKind.None ? 1 : 1 + Mathf.Clamp(s.UpgradeLevel(UpgradeIdFor(k)), 0, 3);
        }
        static float Eff(SonicToolKind k) => 1f - 0.1f * (Mk(k) - 1);                    // energy and heat saved per Mk
        public static float SizeMaxNow => SizeMax + 0.15f * (Mk(SonicToolKind.Excavator) - 1);
        public static float SpreadMaxNow => SpreadMax + 0.1f * (Mk(SonicToolKind.Brush) - 1);
        public static float ReachMaxNow(SonicToolKind k) => DigToolProfiles.For(k).reachMax + 0.4f * (Mk(k) - 1);
        /// <summary>The reach actually used: the dial, capped by the tool's Mk.</summary>
        public static float ReachFor(SonicToolKind k) => k == SonicToolKind.None ? ReachMin : Mathf.Clamp(_reach[DigToolProfiles.Slot(k)], ReachMin, ReachMaxNow(k));

        // Suit energy (shared by all sonic tools) and per-tool heat (0..100).
        public static float Energy = EnergyMax;
        static readonly float[] _heat = new float[4];
        static readonly bool[] _locked = new bool[4];
        static float _lastSpendAt = -10f;
        static float _lastDrainAt = -10f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            for (int i = 1; i < DigToolProfiles.Slots; i++) { _heads[i] = DigToolProfiles.ForSlot(i).defaultHead; _reach[i] = DigToolProfiles.ForSlot(i).reachDefault; }
            Power = SonicPower.Med; Focus = SonicFocus.Wide;
            Size = 0.45f; Spread = 0.45f; Energy = EnergyMax; _lastSpendAt = -10f; _lastDrainAt = -10f;
            for (int i = 0; i < 4; i++) { _heat[i] = 0f; _locked[i] = false; }
        }

        public static SonicToolKind KindOf(string itemId) => itemId switch
        {
            ExcavatorId => SonicToolKind.Excavator,
            LegacyPrecisionId => SonicToolKind.Excavator,
            BrushId => SonicToolKind.Brush,
            BursterId => SonicToolKind.Burster,
            _ => SonicToolKind.None
        };

        /// <summary>Fine (precision) mode: a wave of fine lines from a point instead of a chisel head.</summary>
        public static bool IsFine(SonicToolKind k) => k == SonicToolKind.Brush || (k == SonicToolKind.Excavator && Focus == SonicFocus.Fine);

        public static float Heat(SonicToolKind k) => _heat[(int)k];
        public static float Heat01(SonicToolKind k) => Mathf.Clamp01(_heat[(int)k] / 100f);
        public static bool Locked(SonicToolKind k) => _locked[(int)k];
        public static float Energy01 => Mathf.Clamp01(Energy / EnergyMax);

        // ---- dials ----
        public static void CycleHead() { if (DigToolProfiles.CanSwapHead(ActiveKind)) Head = (SonicHead)(((int)Head + 1) % 4); }
        public static void CyclePower() => Power = (SonicPower)(((int)Power + 1) % 3);
        public static void CycleFocus() => Focus = (SonicFocus)(((int)Focus + 1) % 4);
        public static void SetFocus(SonicFocus f) => Focus = f;
        public static void AdjustSize(int dir) => Size = Mathf.Clamp(Mathf.Round((Size + dir * 0.05f) * 100f) / 100f, SizeMin, SizeMaxNow);
        public static void AdjustReach(int dir) { int s = DigToolProfiles.Slot(ActiveKind); _reach[s] = Mathf.Clamp(Mathf.Round((_reach[s] + dir * 0.2f) * 10f) / 10f, ReachMin, ReachMaxNow(ActiveKind)); }
        public static void AdjustSpread(int dir) => Spread = Mathf.Clamp(Mathf.Round((Spread + dir * 0.05f) * 100f) / 100f, SpreadMin, SpreadMaxNow);

        static float PowerFactor => Power == SonicPower.Low ? 0.65f : Power == SonicPower.High ? 1.5f : 1f;

        public static ExcavationBrush BrushFor(SonicHead h) => h switch
        {
            SonicHead.Disc => ExcavationBrush.Disc,
            SonicHead.Cube => ExcavationBrush.Cube,
            SonicHead.Cone => ExcavationBrush.Cone,
            _ => ExcavationBrush.Sphere
        };

        /// <summary>The stroke spec for the equipped sonic tool; other tools pass through unchanged.</summary>
        public static DigToolSpec Effective(DigToolSpec t)
        {
            var kind = KindOf(t.itemId);
            if (kind == SonicToolKind.None) return t;
            float pw = PowerFactor;
            if (kind == SonicToolKind.Burster)
            {
                // Focused shock cone for ice and rock: narrow, deep, hard-cutting.
                t.removal *= pw;
                t.damage *= pw;
                t.maxHardness = (Power == SonicPower.High ? t.maxHardness + 1f : Power == SonicPower.Low ? t.maxHardness - 0.5f : t.maxHardness) + 0.5f * (Mk(kind) - 1);
                t.brush = BrushFor(HeadFor(kind));        // Cone by default; Q swaps it
                return t;
            }
            if (kind == SonicToolKind.Brush)
            {
                t.radius = Mathf.Min(Spread, SpreadMaxNow);
                t.brush = BrushFor(HeadFor(kind));
                t.removal *= 0.7f + 0.3f * pw;
                return t;
            }
            if (Focus == SonicFocus.Fine)
            {
                // The old precision tool: small shallow controlled bites that never damage a find.
                var p = DigTools.Precision;
                t.radius = Mathf.Clamp(Size * 0.3f, 0.08f, 0.22f);
                t.removal = p.removal * pw;
                t.maxHardness = pw > 1f ? 3f : p.maxHardness;
                t.damage = 0f; t.crude = false; t.rate = p.rate; t.cells = 1; t.minBite = p.minBite;
                t.brush = BrushFor(HeadFor(kind));
                return t;
            }
            float f = Focus == SonicFocus.Wide ? 1f : Focus == SonicFocus.Mid ? 0.5f : 0.22f;       // chunk size / risk
            float rf = Focus == SonicFocus.Wide ? 1f : Focus == SonicFocus.Mid ? 0.8f : 0.6f;       // head tightening
            t.radius = Mathf.Max(0.12f, Mathf.Min(Size, SizeMaxNow) * rf);
            t.removal = t.removal * pw * f;
            t.damage = t.damage * pw * f;
            t.maxHardness = Power == SonicPower.High ? t.maxHardness + 1f : Power == SonicPower.Low ? t.maxHardness - 0.5f : t.maxHardness;
            t.brush = BrushFor(HeadFor(kind));
            return t;
        }

        // ---- energy and heat ----
        public static void StrokeCost(SonicToolKind k, out float energy, out float heat)
        {
            BaseCost(k, out energy, out heat);
            float e = Eff(k);
            energy *= e; heat *= e;
        }

        static void BaseCost(SonicToolKind k, out float energy, out float heat)
        {
            float pw = PowerFactor, hp = Power == SonicPower.Low ? 0.55f : Power == SonicPower.High ? 1.8f : 1f;
            if (k == SonicToolKind.Burster) { energy = 1.1f * pw; heat = 1.6f * hp; return; }
            if (k == SonicToolKind.Brush) { energy = 0.12f; heat = 0.18f; return; }
            if (Focus == SonicFocus.Fine) { energy = 0.22f * pw; heat = 0.4f * hp; return; }
            float sz = 0.6f + Size * 0.9f;
            energy = 0.5f * pw * sz; heat = 0.85f * hp * sz;
        }

        /// <summary>Null when the tool can fire, else the reason (shown on the HUD).</summary>
        public static string Blocked(SonicToolKind k)
        {
            if (_locked[(int)k]) return "Emitter overheated: cooling down. Ease off or lower Power (R).";
            if (Energy <= 0.05f) return "Suit power is empty. A Power Cell (or the ship) recharges it.";
            return null;
        }

        public static void Spend(SonicToolKind k)
        {
            StrokeCost(k, out float e, out float h);
            Energy = Mathf.Max(0f, Energy - e);
            _heat[(int)k] = Mathf.Min(100f, _heat[(int)k] + h);
            if (_heat[(int)k] >= 99.9f) _locked[(int)k] = true;
            _lastSpendAt = Time.time;
        }

        /// <summary>True while the suit has charge for the lights.</summary>
        public static bool HasPower => Energy > 0.05f;

        /// <summary>Continuous draw (the player lights): takes <paramref name="amount"/> from the suit pool and pauses the small
        /// field trickle while it is draining, so a light really runs the pool down. Returns false once the pool is empty.</summary>
        public static bool DrainEnergy(float amount)
        {
            if (amount > 0f) { Energy = Mathf.Max(0f, Energy - amount); _lastDrainAt = Time.time; }
            return Energy > 0.05f;
        }

        public static void AddEnergy(float amount) => Energy = Mathf.Clamp(Energy + amount, 0f, EnergyMax);

        public static int Cells => XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Inventory.Count(PowerCellId) : 0;

        /// <summary>Field recharge: burns one Power Cell for CellEnergy. False when none or the suit is already full.</summary>
        public static bool UseCell()
        {
            var s = XenoarchRuntime.Session;
            if (s == null || Energy > EnergyMax - 5f || s.Inventory.Count(PowerCellId) < 1) return false;
            if (s.Inventory.Remove(PowerCellId, 1) < 1) return false;
            AddEnergy(CellEnergy);
            return true;
        }

        /// <summary>Cooling and recharge, every frame (also while holstered).</summary>
        public static void Advance(float dt)
        {
            bool active = Time.time - _lastSpendAt < 0.3f;
            float cool = active ? 4f : 9f;
            for (int i = 1; i < 4; i++)
            {
                if (_heat[i] > 0f) _heat[i] = Mathf.Max(0f, _heat[i] - cool * dt);
                if (_locked[i] && _heat[i] <= 60f) _locked[i] = false;
            }
            if (!active)
            {
                var s = XenoarchRuntime.Session;
                bool ship = s != null && s.AboardShip;
                bool lightsDraining = !ship && Time.time - _lastDrainAt < 0.3f;     // no field trickle while a light is draining the pool
                if (!lightsDraining) Energy = Mathf.Min(EnergyMax, Energy + (ship ? 25f : 0.5f) * dt);   // small field trickle so the suit never soft-locks
            }
            SonicBlueprints.Archive();
        }
    }

    /// <summary>
    /// Blueprints are inventory items (found in valuable caches, later earned or researched) until the player is aboard the
    /// ship, where they are archived into the Discovery Journal: the item is consumed, its fact is published and the
    /// matching Mk IV upgrade recipe unlocks.
    /// </summary>
    public static class SonicBlueprints
    {
        public static readonly (string itemId, string fact, string name)[] All =
        {
            ("item.blueprint.excavator_mk4", "blueprint.sonic.excavator_mk4", "Sonic Excavator Mk IV"),
            ("item.blueprint.brush_mk4", "blueprint.sonic.brush_mk4", "Ultrasonic Brush Mk IV"),
            ("item.blueprint.burster_mk4", "blueprint.sonic.burster_mk4", "Sonic Burster Mk IV"),
        };
        static float _next;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _next = 0f; }

        public static void Archive()
        {
            if (Time.time < _next) return;
            _next = Time.time + 2f;
            var s = XenoarchRuntime.Session;
            if (s == null || !s.AboardShip) return;
            foreach (var b in All)
            {
                int n = s.Inventory.Count(b.itemId);
                if (n < 1) continue;
                s.Inventory.Remove(b.itemId, n);
                s.Discovery.Publish(b.fact);
                s.Discovery.Record("blueprints", b.fact, $"Blueprint archived: {b.name}. Its upgrade can now be crafted aboard the ship.");
                Toast.Show($"Blueprint archived: {b.name}. See the Discovery Journal.", 4f);
            }
        }
    }
}
