using UnityEngine;

namespace DMI.Xenoarch.Excavation
{
    /// <summary>How a dig tool throws debris (sizes in metres, longest side).</summary>
    public struct DebrisStyle
    {
        public float chunkMin, chunkMax, speedMin, speedMax, life;
        public SonicHead head;
    }

    /// <summary>One dig tool as data: reach and width limits, head-swap support and debris. The per-stroke removal stays in the
    /// DigToolSpec assets (fixed per tool; the player only adjusts range: reach and width).
    /// Tool slots follow the dig ladder, most material per stroke first: Excavator (Wide head) > Burster (deep but narrow)
    /// > Excavator Mid > Tight > Fine focus > Ultrasonic Brush.</summary>
    public struct DigToolProfile
    {
        public string label;
        public float reachMin, reachMax, reachDefault;
        public bool headSwap;
        public SonicHead defaultHead;
        public float chunkMin, chunkMax, speedMin, speedMax, life;
        public int chunksMin, chunksMax;
        public float chunkChance;
        public int dustBase; public float dustPerRadius;
    }

    public static class DigToolProfiles
    {
        /// <summary>Hard cap for any debris chunk (longest side, m): the Sonic Burster's old maximum (0.12 m x 1.25 axis jitter = 0.15 m, clamped here).</summary>
        public const float MaxChunk = 0.14f;
        /// <summary>Slot used for per-tool state: the tool kind (1 excavator, 2 brush, 3 burster) or 4 for the excavator's Fine focus.</summary>
        public const int Slots = 5;
        public const int FineSlot = 4;

        static readonly DigToolProfile[] _p =
        {
            default,
            // Sonic Excavator (the shovel item): the most material per stroke, mid-size chunks.
            new DigToolProfile { label = "Sonic Excavator", reachMin = 1.2f, reachMax = 3f, reachDefault = 3f, headSwap = true, defaultHead = SonicHead.Sphere,
                chunkMin = 0.04f, chunkMax = 0.10f, speedMin = 1.6f, speedMax = 3.2f, life = 1f, chunksMin = 1, chunksMax = 2, chunkChance = 1f, dustBase = 4, dustPerRadius = 14f },
            // Ultrasonic Brush: skims dust; grit only.
            new DigToolProfile { label = "Ultrasonic Brush", reachMin = 1.2f, reachMax = 2.4f, reachDefault = 2.4f, headSwap = false, defaultHead = SonicHead.Sphere,
                chunkMin = 0.008f, chunkMax = 0.02f, speedMin = 0.6f, speedMax = 1.4f, life = 0.6f, chunksMin = 1, chunksMax = 2, chunkChance = 0.5f, dustBase = 2, dustPerRadius = 0f },
            // Sonic Burster (powered drill item): deep shock cone, the largest chunks (the cap).
            new DigToolProfile { label = "Sonic Burster", reachMin = 1.2f, reachMax = 3f, reachDefault = 3f, headSwap = true, defaultHead = SonicHead.Cone,
                chunkMin = 0.06f, chunkMax = MaxChunk, speedMin = 2f, speedMax = 3.8f, life = 1f, chunksMin = 2, chunksMax = 3, chunkChance = 1f, dustBase = 4, dustPerRadius = 14f },
            // Excavator in Fine focus (the precision tool): small bites, small chips.
            new DigToolProfile { label = "Fine focus", reachMin = 1.2f, reachMax = 2.4f, reachDefault = 2.4f, headSwap = true, defaultHead = SonicHead.Sphere,
                chunkMin = 0.015f, chunkMax = 0.035f, speedMin = 1f, speedMax = 2f, life = 0.7f, chunksMin = 1, chunksMax = 1, chunkChance = 0.7f, dustBase = 2, dustPerRadius = 0f },
        };

        public static int Slot(SonicToolKind k) => k == SonicToolKind.Excavator && SonicTools.Focus == SonicFocus.Fine ? FineSlot : (int)k;
        public static DigToolProfile For(SonicToolKind k) => k == SonicToolKind.None ? default : _p[Slot(k)];
        public static DigToolProfile ForSlot(int slot) => _p[Mathf.Clamp(slot, 1, Slots - 1)];
        public static bool CanSwapHead(SonicToolKind k) => k != SonicToolKind.None && For(k).headSwap;

        /// <summary>Debris look for a stroke: the tool's chunk size range (scaled by its current width and, for the excavator, its
        /// Focus), always at or below <see cref="MaxChunk"/>.</summary>
        public static DebrisStyle Debris(SonicToolKind k, SonicHead head, float strokeRadius)
        {
            var p = For(k);
            float s = 1f;
            if (k == SonicToolKind.Excavator && !SonicTools.IsFine(k))
            {
                float w = Mathf.InverseLerp(SonicTools.SizeMin, SonicTools.SizeMax, strokeRadius);
                s = Mathf.Lerp(0.7f, 1f, w) * (SonicTools.Focus == SonicFocus.Wide ? 1f : SonicTools.Focus == SonicFocus.Mid ? 0.75f : 0.5f);
            }
            return new DebrisStyle
            {
                chunkMin = Mathf.Min(p.chunkMin * s, MaxChunk), chunkMax = Mathf.Min(p.chunkMax * s, MaxChunk),
                speedMin = p.speedMin, speedMax = p.speedMax, life = p.life, head = head,
            };
        }

        /// <summary>Chunks to throw this stroke (0 = none).</summary>
        public static int ChunkCount(SonicToolKind k)
        {
            var p = For(k);
            if (p.chunkChance < 1f && Random.value > p.chunkChance) return 0;
            int n = Random.Range(p.chunksMin, p.chunksMax + 1);
            if (p.chunkMax >= 0.1f && SonicTools.Power == SonicPower.High) n++;     // only the heavy tools throw more on High power
            return n;
        }

        public static int DustCount(SonicToolKind k, float strokeRadius)
        {
            var p = For(k);
            return Mathf.RoundToInt(p.dustBase + strokeRadius * p.dustPerRadius);
        }
    }
}