using Unity.Mathematics;
using DMI.Xenoarch.Excavation;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Tool effects on the test moon (10 Dec 2026). A thin bridge that drives the main game's own sonic tool effects without an ExcavationSite: the beam / line fans / head ghost
    /// (<see cref="SonicBeam"/>, already on the player's DigTool), dust and chunks (<see cref="SonicDebris"/> with <see cref="DigToolProfiles"/> counts and styles), the beam / fan loop
    /// and the overheat / empty clicks (<see cref="SonicAudio"/>), and the suit energy and heat (<see cref="SonicTools.Spend"/> / <see cref="SonicTools.Blocked"/>). Read only against those
    /// classes. Per-tool choices (dust only, line fans, effect size) are data on <see cref="VoxelToolProfile.TuningFor"/>.
    /// </summary>
    public sealed class VoxelPatchToolFx
    {
        SonicBeam _beam; SonicAudio _sfx;
        float _nextBurst, _lockAt;
        int _lastClass = VoxelPatchGeology.Regolith;

        /// <summary>The main game's sonic tool that stands in for a dig field tool (None = no effects: free dig, depth probe, surface tool).</summary>
        public static SonicToolKind SonicKindOf(VoxelToolKind k) =>
            k == VoxelToolKind.Excavator || k == VoxelToolKind.FineFocus ? SonicToolKind.Excavator : k == VoxelToolKind.Brush ? SonicToolKind.Brush : k == VoxelToolKind.Burster ? SonicToolKind.Burster : SonicToolKind.None;

        /// <summary>Debris colour per geology class (the main game's layer tints: loose, compacted, rock).</summary>
        public static Color TintOf(int cls)
        {
            switch (cls)
            {
                case VoxelPatchGeology.Spoil: return new Color(0.56f, 0.47f, 0.38f);
                case VoxelPatchGeology.Regolith: return new Color(0.62f, 0.50f, 0.38f);
                case VoxelPatchGeology.Sediment: return new Color(0.50f, 0.40f, 0.32f);
                case VoxelPatchGeology.Basalt: return new Color(0.45f, 0.43f, 0.42f);
                case VoxelPatchGeology.IronOre: return new Color(0.55f, 0.30f, 0.22f);
                default: return new Color(0.5f, 0.45f, 0.4f);
            }
        }

        /// <summary>Picks up the components the player's DigTool already owns (beam, audio) and warms the shared FX materials.</summary>
        public bool Bind(Transform playerRoot)
        {
            if (playerRoot == null) return false;
            _beam = playerRoot.GetComponent<SonicBeam>(); _sfx = playerRoot.GetComponent<SonicAudio>();
            if (_beam == null) return false;
            SonicDebris.Bind(playerRoot);
            SonicFxAssets.Prewarm();
            return true;
        }

        /// <summary>Null when the tool can fire, else why not (overheated or out of suit power). Always null for tools without effects.</summary>
        public string Blocked(in VoxelToolProfile tool)
        {
            var sk = SonicKindOf(tool.kind);
            return sk == SonicToolKind.None ? null : SonicTools.Blocked(sk);
        }

        /// <summary>Overheat / empty click while the player holds fire against a block (once per 1.5 s, as the main game does).</summary>
        public void NoteBlocked(in VoxelToolProfile tool, string why, bool held)
        {
            if (why == null || !held || _sfx == null || Time.time - _lockAt < 1.5f) return;
            _lockAt = Time.time;
            var sk = SonicKindOf(tool.kind);
            _sfx.Shot(SonicTools.Locked(sk) ? SonicSfx.Overheat : SonicSfx.Empty);
        }

        /// <summary>Every frame (LateUpdate, after the DigTool's own idle tick): beam / fans / head ghost and the loop, in the firing state.</summary>
        public void Frame(in VoxelToolProfile tool, bool aimed, bool inReach, bool firing, bool locked, Vector3 point, Vector3 normal, float radius, Camera cam, float strength01 = 1f)
        {
            var sk = SonicKindOf(tool.kind);
            if (sk == SonicToolKind.None || _beam == null) return;
            _beam.Strength01 = Mathf.Clamp01(strength01);   // head ghost / fan fade with the Ctrl+wheel amount
            var tn = VoxelToolProfile.TuningFor(tool.kind);
            var beamKind = tn.fanBeam ? SonicToolKind.Brush : sk;   // the fan of fine lines (the brush's look) for tools that are set to line fans
            _beam.Tick(new SonicBeam.Frame
            {
                kind = beamKind, aimed = aimed, inReach = inReach, firing = firing && !locked, nearFind = false, locked = locked,
                point = point, normal = normal, radius = radius, spread = radius, cam = cam, head = SonicTools.HeadFor(sk)
            });
            if (_sfx != null)
            {
                float pitch = SonicTools.Power == SonicPower.Low ? 0.9f : SonicTools.Power == SonicPower.High ? 1.15f : 1f;
                _sfx.SetLoop(firing && !locked, tn.fanBeam || SonicTools.IsFine(sk) ? SonicSfx.FanLoop : SonicSfx.BeamLoop, pitch);
            }
        }

        /// <summary>Holster / swap (10 Dec 2026): hide the beam, head ghost and line fans and stop the loop of the tool that was in hand.</summary>
        public void HideAll()
        {
            if (_beam != null) { _beam.Hide(); _beam.Strength01 = 1f; }
            if (_sfx != null) _sfx.StopLoops();
        }
        /// <summary>After an applied dig stroke at <paramref name="at"/>: suit energy and heat, dust and chunks tinted by the class cut.</summary>
        public void OnStroke(in VoxelToolProfile tool, VoxelPatch patch, Transform patchRoot, Vector3 at, Vector3 normal, float radius, float strokesPerSecond, bool energy)
        {
            var sk = SonicKindOf(tool.kind);
            if (sk == SonicToolKind.None) return;
            // The moon digs faster than the game's stroke rate: spend on that share of strokes so energy and heat per second match the main game.
            if (energy && UnityEngine.Random.value < Mathf.Clamp01(tool.rate / Mathf.Max(1f, strokesPerSecond))) SonicTools.Spend(sk);
            if (Time.time < _nextBurst) return;
            _nextBurst = Time.time + 0.1f;   // at most 10 bursts a second
            if (patch != null && patch.Idle)
            {
                float vs = patch.Config.voxelSize;
                var l = (patchRoot.InverseTransformPoint(at) - patchRoot.InverseTransformDirection(normal) * (0.6f * vs)) / vs;
                int c = patch.ClassAtVoxel(new int3((int)math.floor(l.x), (int)math.floor(l.y), (int)math.floor(l.z)));
                if (c >= 0) _lastClass = c;
            }
            var tn = VoxelToolProfile.TuningFor(tool.kind);
            float rr = radius * tn.fxRadius;
            int dust = DigToolProfiles.DustCount(sk, rr);
            int chunks = Mathf.RoundToInt(DigToolProfiles.ChunkCount(sk) * tn.chunkScale);
            var style = DigToolProfiles.Debris(sk, SonicTools.HeadFor(sk), rr);
            SonicDebris.Burst(at, normal, TintOf(_lastClass), rr, dust, chunks, style);
        }
    }
}