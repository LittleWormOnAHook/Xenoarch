using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F1: builds the Space_System scene at runtime from a <see cref="StarSystemDefinition"/> (authored and generated
    /// bodies): the star with its light, planets / moons as spheres (orbit-view planet materials when the body has one),
    /// belts as asteroid fields, authored stations, plus seeded random trade stations (Prefabs/Space Stations) between
    /// neighbouring orbits and large landable asteroids (a big project rock). Positions come from data (orbitAU, radiusKm,
    /// parentId) on the compressed visual scale in <see cref="SpaceFlightSettings.ScaleSettings"/>. Nothing is authored
    /// in a scene file and no prefab is modified: instances only.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public sealed class SpaceSystemBuilder : MonoBehaviour
    {
        public StarSystemDefinition StarSystem { get; private set; }
        public readonly Dictionary<string, SpaceAnchor> Bodies = new Dictionary<string, SpaceAnchor>();
        public readonly List<SpaceDockPoints> Stations = new List<SpaceDockPoints>();
        public readonly List<SpaceAnchor> AsteroidFields = new List<SpaceAnchor>();
        public readonly List<SpaceAnchor> LandableAsteroids = new List<SpaceAnchor>();
        /// <summary>Dock points of the landable asteroids (their LandingX_Asteroid pad).</summary>
        public readonly List<SpaceDockPoints> LandableDocks = new List<SpaceDockPoints>();
        public SpaceAnchor Star { get; private set; }
        public Light StarLight { get; private set; }
        // Phase 3 (2026-12-14): per-system lighting profile (LightingProfiles). Live edits re-apply colour and intensity.
        string _lightSystemId, _lightStellarClass;
        int _lightVer;

        readonly Dictionary<string, SpaceVector3d> _pos = new Dictionary<string, SpaceVector3d>();
        readonly Dictionary<string, (CelestialBodyDefinition parent, double radius, double angle0, double periodSec)> _orbits =
            new Dictionary<string, (CelestialBodyDefinition, double, double, double)>();
        static Mesh _sphereMesh; // unused; planets use SpacePlanetMesh (kept so existing serialized refs are harmless)
        static Shader _lit, _unlit;
        readonly List<SpaceAnchor> _sphericalAlbedoQueue = new List<SpaceAnchor>();
        int _layer;
        /// <summary>URP rendering layer bit used so the space star directional cannot light cabin renderers (bit 0).</summary>
        public const int SpaceLitRenderingLayer = 1 << 5;

        // ---------------------------------------------------------------- build

        public static SpaceSystemBuilder Create(Scene scene, StarSystemDefinition sys, SpaceFlightSettings s)
        {
            var go = new GameObject("[Space System] " + (sys != null ? sys.displayName : "none"));
            SceneManager.MoveGameObjectToScene(go, scene);
            var b = go.AddComponent<SpaceSystemBuilder>();
            b.Build(sys, s);
            return b;
        }

        void Build(StarSystemDefinition sys, SpaceFlightSettings s)
        {
            StarSystem = sys;
            _layer = s.general.spaceLayer;
            gameObject.layer = _layer;
            if (sys == null) return;
            _lightSystemId = sys.Id; _lightStellarClass = sys.stellarClass; _lightVer = DMI.Xenoarch.Galaxy.LightingProfiles.Version;
            var sc = s.scale;
            int sysSeed = sys.seed != 0 ? sys.seed : SpaceFlightMath.StableHash(sys.Id);

            // Star (always one, at the system origin; a Star-kind body supplies name / radius when authored).
            CelestialBodyDefinition starBody = null;
            foreach (var b in sys.AllBodies) if (b.kind == CelestialKind.Star) { starBody = b; break; }
            double starR = starBody != null && starBody.radiusKm > 0f ? starBody.radiusKm * 1000.0 : (sys.starRadiusSolar > 0f ? sys.starRadiusSolar : 1f) * 696000.0 * 1000.0;
            starR = System.Math.Max(sc.minBodyRadius, starR * sc.starScale);
            var starColor = DMI.Xenoarch.Galaxy.LightingProfiles.StarColor(sys.Id, StarColor(sys.stellarClass));
            Star = MakeSphereAnchor(starBody != null ? starBody.Id : sys.Id + ".star", starBody != null ? starBody.displayName : sys.displayName,
                SpaceAnchor.Kind.Star, SpaceVector3d.Zero, (float)starR, StarMaterial(sys.stellarClass), null, 1f);
            SpaceStarVisual.Attach(Star, starColor);
            if (starBody != null) { Bodies[starBody.Id] = Star; _pos[starBody.Id] = SpaceVector3d.Zero; }
            var lightGo = new GameObject("Star Light");
            lightGo.transform.SetParent(transform, false);
            lightGo.layer = _layer;
            StarLight = lightGo.AddComponent<Light>();
            StarLight.type = LightType.Directional;
            StarLight.color = starColor;
            StarLight.intensity = DMI.Xenoarch.Galaxy.LightingProfiles.SpaceStarLight(sys.Id); // 1.6 unless the lighting profile says otherwise
            // t1188u/t1208u: the 3P copy is on the SpaceLit layer and is lit by this star (N.L shading changes as the ship turns).
            // In 3P LateUpdate makes this the main light. Exterior star shadows are not wanted (cost), so none here; the cabin
            // gets the star's direction and real shadows through the cabin [Sun Light] (SyncCabinSun).
            StarLight.shadows = LightShadows.None;
            // Space-layer + SpaceLit rendering layer only, so it can never light cabin meshes.
            StarLight.cullingMask = 1 << _layer;
            // moonlight2 2026-12-09: also the default rendering layer (1). The Planet Forge / SGT close-up moon is drawn with
            // Graphics.RenderMeshPrimitives (SgtLandscape.DrawTriangles), whose RenderParams use the default rendering layer;
            // there is no Renderer to put on SpaceLit, so a SpaceLit-only star left the approach moon unlit. Star Light still
            // only reaches the space layer (cullingMask above), so the cabin is unaffected.
            SetLightLayers(StarLight, SpaceLitRenderingLayer | 1);
            if (RenderSettings.sun == StarLight) RenderSettings.sun = null;

            // Orbits from the shared layout (same phase + heliocentric radius as the system map).
            var helio = new List<CelestialBodyDefinition>();
            var children = new List<CelestialBodyDefinition>();
            SpaceOrbitLayout.SplitBodies(sys, helio, children, out float maxAU, out int ringCount, out _);
            var layout = new List<SpaceOrbitLayout.Helio>();
            SpaceOrbitLayout.ComputeHelio(helio, maxAU, ringCount, SpaceOrbitLayout.Spacing(s), sc.metersPerAU, layout);
            foreach (var b in sys.AllBodies)
            {
                if (b == null || b.kind == CelestialKind.Star) continue;
                var parent = string.IsNullOrEmpty(b.parentId) ? null : sys.FindBody(b.parentId);
                double r, angle0;
                if (parent == null || parent.kind == CelestialKind.Star)
                {
                    if (SpaceOrbitLayout.TryGet(layout, b.Id, out var h))
                    {
                        r = h.worldRadius;
                        angle0 = h.angleRad;
                    }
                    else
                    {
                        r = System.Math.Max(0.0, b.orbitAU) * sc.metersPerAU;
                        angle0 = (SpaceOrbitLayout.SeedOf(b) & 0xFFFF) / 65535.0 * System.Math.PI * 2.0;
                    }
                }
                else
                {
                    r = SpaceOrbitLayout.MoonWorldRadius(b, parent, sc, BodyRadius(parent, sc), BodyRadius(b, sc));
                    angle0 = SpaceOrbitLayout.ChildAngleRad(SpaceOrbitLayout.ChildIndex(children, b));
                }
                if (parent == null && r < starR * 2.0) r = starR * 2.0 + BodyRadius(b, sc);
                double period = b.orbitPeriodDays > 0f ? b.orbitPeriodDays * 86400.0 : 0.0;
                _orbits[b.Id] = (parent != null && parent.kind != CelestialKind.Star ? parent : null, r, angle0, period);
            }
            UpdateOrbitPositions(0.0);

            foreach (var b in sys.AllBodies)
            {
                if (b == null || b.kind == CelestialKind.Star) continue;
                var p = _pos.TryGetValue(b.Id, out var v) ? v : SpaceVector3d.Zero;
                switch (b.kind)
                {
                    case CelestialKind.Belt:
                        AsteroidFields.Add(MakeAsteroidField(b.Id, b.displayName, p, s, new System.Random(sysSeed ^ SpaceFlightMath.StableHash(b.Id))));
                        break;
                    case CelestialKind.Station:
                    {
                        var st = MakeStation(b.Id, b.displayName, p, s, new System.Random(sysSeed ^ SpaceFlightMath.StableHash(b.Id)), b);
                        if (st != null) Bodies[b.Id] = st.GetComponent<SpaceAnchor>();
                        break;
                    }
                    default:
                    {
                        var ov = b.orbitView;
                        var mat = ov != null && ov.planetMaterial != null ? ov.planetMaterial : BodyMaterial(b.mapColor);
                        var atmosphere = AtmosphereEntryCatalog.VisualShell(b, ov != null ? ov.atmosphereMaterial : null);
                        var a = MakeSphereAnchor(b.Id, b.displayName, SpaceAnchor.Kind.Body, p, (float)BodyRadius(b, sc), mat,
                            atmosphere, 1.12f);
                        if (ov != null) a.transform.GetChild(0).localRotation = Quaternion.Euler(0f, 0f, ov.tiltDeg);
                        if (b.Id == "body.sol.moon") ApplyTonysMoonFarAlbedo(a);
                        else if (b.Id != ProtoB2130.BodyId && SphericalBodyProfile.TryCreate(b, out _)) _sphericalAlbedoQueue.Add(a);
                        if (b.Id == ProtoB2130.BodyId)
                        {
                            ApplyProtoFarAlbedo(a);
                            ProtoCloudShell.AttachWater(a.transform, a.radius + ProtoB2130.Settings.maxReliefMeters * 0.05f);
                            ProtoCloudShell.Attach(a.transform, a.radius, ProtoB2130.Settings.cloudLayerAltitudeMeters);
                        }
                        else if (b.Id == "body.sol.earth")
                        {
                            float earthRelief = Mathf.Clamp(a.radius / 300f, 160f, 240f);
                            ProtoCloudShell.AttachWater(a.transform, a.radius + earthRelief * 0.05f);
                            ProtoCloudShell.Attach(a.transform, a.radius);
                        }
                        PlanetRingBuilder.TryAttach(a, b, ov, s, _layer); // rings + debris for ringed planets (RingSystemDefinition)
                        Bodies[b.Id] = a;
                        break;
                    }
                }
            }

            if (_sphericalAlbedoQueue.Count > 0) StartCoroutine(PrepareSphericalAlbedos());

            // Random trade stations between neighbouring orbits, extra asteroid fields, landable asteroids.
            var rng = new System.Random(sysSeed ^ 0x5A17);
            var orbitsSorted = new List<SpaceVector3d>();
            var top = new List<CelestialBodyDefinition>();
            foreach (var b in sys.AllBodies)
                if (b != null && string.IsNullOrEmpty(b.parentId) && (b.kind == CelestialKind.Planet || b.kind == CelestialKind.DwarfPlanet)) top.Add(b);
            top.Sort((a, c) => a.orbitAU.CompareTo(c.orbitAU));
            foreach (var b in top) orbitsSorted.Add(_pos[b.Id]);

            int nStations = rng.Next(s.stations.stationsPerSystemMin, s.stations.stationsPerSystemMax + 1);
            for (int i = 0; i < nStations; i++)
                MakeStation($"{sys.Id}.station.{i}", $"Station {sys.displayName} {(char)('A' + i % 26)}", RandomBetweenOrbits(orbitsSorted, rng, s), s, rng);
            int extraFields = Mathf.Max(0, s.asteroids.fieldsPerSystem - AsteroidFields.Count);
            for (int i = 0; i < extraFields; i++)
                AsteroidFields.Add(MakeAsteroidField($"{sys.Id}.field.{i}", $"Asteroid field {i + 1}", RandomBetweenOrbits(orbitsSorted, rng, s), s, rng));
            for (int i = 0; i < s.asteroids.landableAsteroidsPerSystem; i++)
            {
                var near = AsteroidFields.Count > 0 ? AsteroidFields[rng.Next(AsteroidFields.Count)].position + RandomOffset(rng, s.asteroids.fieldRadius) : RandomBetweenOrbits(orbitsSorted, rng, s);
                var la = MakeLandableAsteroid($"{sys.Id}.asteroid.{i}", $"Asteroid {sys.displayName}-{i + 1}", near, s, rng);
                if (la != null) LandableAsteroids.Add(la);
            }

            if (s.general.verboseLog)
                Debug.Log($"[Space] Built {sys.displayName}: {Bodies.Count} bodies, {Stations.Count} stations, {AsteroidFields.Count} asteroid fields, {LandableAsteroids.Count} landable asteroids (1 AU = {sc.metersPerAU:0} m)");
        }

        // ---------------------------------------------------------------- per frame

        /// <summary>Moves the bodies to their current orbit positions (per frame; also called before a hidden prebuilt
        /// system is shown, so Park() uses up-to-date positions).</summary>
        public void RefreshOrbitPositions()
        {
            var s = SpaceFlightSettings.Active;
            if (s.scale.orbitTimeScale <= 0f) return;
            var session = DMI.Xenoarch.Core.XenoarchRuntime.Session;
            UpdateOrbitPositions((session != null ? session.PlaySeconds : Time.time) * (double)s.scale.orbitTimeScale);
            foreach (var kv in Bodies) if (kv.Value != null && kv.Value != Star && _pos.TryGetValue(kv.Key, out var p)) kv.Value.position = p;
        }

        /// <summary>Phase 3: re-applies the star colour and in-system light when the lighting profile changed (Studio edits, live in Play).</summary>
        void ApplyLightingProfile()
        {
            if (_lightVer == DMI.Xenoarch.Galaxy.LightingProfiles.Version || StarLight == null || string.IsNullOrEmpty(_lightSystemId)) return;
            _lightVer = DMI.Xenoarch.Galaxy.LightingProfiles.Version;
            var c = DMI.Xenoarch.Galaxy.LightingProfiles.StarColor(_lightSystemId, StarColor(_lightStellarClass));
            StarLight.color = c;
            StarLight.intensity = DMI.Xenoarch.Galaxy.LightingProfiles.SpaceStarLight(_lightSystemId);
            if (Star != null) SpaceStarVisual.Attach(Star, c);
        }

        void LateUpdate()
        {
            var s = SpaceFlightSettings.Active;
            ApplyLightingProfile();
            RefreshOrbitPositions();
            var o = SpaceFloatingOrigin.Instance;
            if (StarLight != null && o != null && Star != null)
            {
                var dir = (o.Focus - Star.position).Normalized.ToVector3();
                if (dir.sqrMagnitude > 0.5f) StarLight.transform.rotation = Quaternion.LookRotation(dir);
            }
            PublishStarDirection();
            SyncCabinSun();
            TickExteriorLighting(s);
        }

        /// <summary>t1208u: while flying, the cabin [Sun Light] points where the system star really is relative to the ship
        /// (space-world star direction mapped into the interior with the camera rig's inverse, same mapping the Tony's Moon landed frame
        /// uses), so sunlight and its shadows move through the windows as the ship turns, in every system. Direction only: colour and
        /// intensity already come from SunDirector's per-system physics. Orbit view (art-directed sun offset) and the moon visits keep
        /// their own sun. Directional light only, so the shadow budget (spots / points) is not involved.</summary>
        static readonly int XenoStarDirId = Shader.PropertyToID("_XenoStarDir");

        /// <summary>ZEN-194: the planet shader lights from the real star direction (space-world frame), not the URP main light. In 1P the main light is the cabin sun, whose rotation SyncCabinSun expresses in the INTERIOR frame, so planets were lit relative to the ship and the terminator swung / snapped as the ship or camera turned. Orbit-view sun offset and the moon visit keep their own sun (w = 0 falls back to the main light).</summary>
        void PublishStarDirection()
        {
            var d = SpaceFlightDirector.Instance;
            bool ok = StarLight != null && d != null && d.Builder == this && !DMI.Xenoarch.Galaxy.OrbitViewDirector.HasSunOffset && !TonysMoonVisit.IsActive && !TonysMoonLandedFrame.IsActive;
            if (ok) { var t = -StarLight.transform.forward; Shader.SetGlobalVector(XenoStarDirId, new Vector4(t.x, t.y, t.z, 1f)); }
            else Shader.SetGlobalVector(XenoStarDirId, Vector4.zero);
        }

        void SyncCabinSun()
        {
            var sd = DMI.Xenoarch.Galaxy.SunDirector.Instance;
            var l = sd != null ? sd.SunLight : null;
            var d = SpaceFlightDirector.Instance;
            var o = SpaceFloatingOrigin.Instance;
            bool can = l != null && sd.OwnsLight && StarLight != null && d != null && d.Builder == this && d.CameraRig != null && d.CameraRig.Bound
                       && o != null && !DMI.Xenoarch.Galaxy.OrbitViewDirector.HasSunOffset && !TonysMoonVisit.IsActive && !TonysMoonLandedFrame.IsActive;
            if (can)
            {
                var toInterior = Quaternion.Inverse(o.FocusRotation * d.CameraRig.InteriorBasisInverse);
                l.transform.rotation = toInterior * StarLight.transform.rotation;
                _cabinSunTracked = true;
            }
            else if (_cabinSunTracked)
            {
                _cabinSunTracked = false;
                if (sd != null) sd.ResetCabinSunDirection();
            }
        }

        void UpdateOrbitPositions(double t)
        {
            _pos.Clear();
            if (Star != null && Star.id != null) _pos[Star.id] = SpaceVector3d.Zero;
            foreach (var id in _orbits.Keys) Resolve(id, t, 0);
        }

        SpaceVector3d Resolve(string id, double t, int depth)
        {
            if (_pos.TryGetValue(id, out var p)) return p;
            if (!_orbits.TryGetValue(id, out var o) || depth > 8) return SpaceVector3d.Zero;
            var center = o.parent != null ? Resolve(o.parent.Id, t, depth + 1) : SpaceVector3d.Zero;
            double a = o.angle0 + (o.periodSec > 0 ? t / o.periodSec * System.Math.PI * 2.0 : 0.0);
            p = center + new SpaceVector3d(System.Math.Cos(a) * o.radius, 0, System.Math.Sin(a) * o.radius);
            _pos[id] = p;
            return p;
        }

        public bool TryGetBodyPosition(string bodyId, out SpaceVector3d p, out float radius)
        {
            p = SpaceVector3d.Zero; radius = 0f;
            if (string.IsNullOrEmpty(bodyId) || !Bodies.TryGetValue(bodyId, out var a) || a == null) return false;
            p = a.position; radius = a.radius; return true;
        }

        // ---------------------------------------------------------------- helpers

        public static double BodyRadius(CelestialBodyDefinition b, SpaceFlightSettings.ScaleSettings sc)
        {
            if (b != null && b.Id == ProtoB2130.BodyId) return Mathf.Max(100f, ProtoB2130.Settings.radiusMeters);
            if (b != null && TonysMoonIds.IsBody(b))
            {
                // Far impostor and Planet Forge close-up share this radius so the NMS swap has zero size jump.
                var s = SpaceFlightSettings.Active;
                float km = s != null && s.approachScale != null ? s.approachScale.closeUpRadiusKm : 60f;
                return System.Math.Max(sc != null ? sc.minBodyRadius : 200.0, km * 1000.0);
            }
            if (SphericalBodyProfile.TryCreate(b, out var profile)) return profile.radiusMeters;
            return System.Math.Max(sc.minBodyRadius, b.radiusKm * 1000.0 * sc.planetScale);
        }

        static void ApplyTonysMoonFarAlbedo(SpaceAnchor a)
        {
            if (a == null || TonysMoonPlanetForgeHook.ApplyMoonAlbedo == null) return;
            var renderers = a.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var mr = renderers[i];
                if (mr == null || mr.sharedMaterial == null) continue;
                if (mr.name.IndexOf("Atmosphere", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var inst = new Material(mr.sharedMaterial);
                inst.name = "Tony's Moon Far (runtime)";
                inst.hideFlags = HideFlags.HideAndDontSave;
                TonysMoonPlanetForgeHook.ApplyMoonAlbedo(inst);
                mr.sharedMaterial = inst;
            }
        }

        static void ApplyProtoFarAlbedo(SpaceAnchor a)
        {
            var texture = TonysMoonPlanetForgeHook.LoadProtoFarAlbedo?.Invoke() ?? TonysMoonPlanetForgeHook.LoadProtoAlbedo?.Invoke();
            if (a == null || texture == null) return;
            var sphere = a.transform.Find("Sphere");
            var lod = sphere != null ? sphere.GetComponent<SpacePlanetLod>() : null;
            if (lod != null) lod.UseProtoGeography();
            foreach (var renderer in a.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer == null || renderer.sharedMaterial == null || renderer.name.IndexOf("Atmosphere", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var mat = new Material(renderer.sharedMaterial) { name = "Proto B2130 orbital (runtime)", hideFlags = HideFlags.HideAndDontSave };
                foreach (var property in new[] { "_BaseMap", "_MainTex", "_Albedo", "_BaseColorMap" }) if (mat.HasProperty(property)) mat.SetTexture(property, texture);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                renderer.sharedMaterial = mat;
            }
        }

        System.Collections.IEnumerator PrepareSphericalAlbedos()
        {
            foreach (var anchor in _sphericalAlbedoQueue)
            {
                yield return null; // Limit coarse map creation to one body per frame.
                if (anchor == null) continue;
                var texture = TonysMoonPlanetForgeHook.LoadBodyAlbedo?.Invoke(anchor.id);
                if (texture == null) continue;
                foreach (var renderer in anchor.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (renderer == null || renderer.sharedMaterial == null || renderer.name.IndexOf("Atmosphere", System.StringComparison.OrdinalIgnoreCase) >= 0 || renderer.name.IndexOf("shell", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var material = new Material(renderer.sharedMaterial) { name = anchor.id + " orbital (runtime)", hideFlags = HideFlags.HideAndDontSave };
                    foreach (var property in new[] { "_BaseMap", "_MainTex", "_Albedo", "_BaseColorMap" }) if (material.HasProperty(property)) material.SetTexture(property, texture);
                    if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
                    if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
                    renderer.sharedMaterial = material;
                }
            }
            _sphericalAlbedoQueue.Clear();
        }

        SpaceVector3d RandomBetweenOrbits(List<SpaceVector3d> orbits, System.Random rng, SpaceFlightSettings s)
        {
            var sc = s.scale;
            if (orbits.Count >= 2)
            {
                int i = rng.Next(orbits.Count - 1);
                double t = Mathf.Lerp(s.stations.betweenOrbitsT.x, s.stations.betweenOrbitsT.y, (float)rng.NextDouble());
                var p = SpaceVector3d.Lerp(orbits[i], orbits[i + 1], t);
                return p + RandomOffset(rng, SpaceVector3d.Distance(orbits[i], orbits[i + 1]) * 0.05);
            }
            double r = (0.5 + rng.NextDouble() * 2.5) * sc.metersPerAU, a = rng.NextDouble() * System.Math.PI * 2.0;
            return new SpaceVector3d(System.Math.Cos(a) * r, 0, System.Math.Sin(a) * r);
        }

        static SpaceVector3d RandomOffset(System.Random rng, double radius)
        {
            double a = rng.NextDouble() * System.Math.PI * 2.0, r = System.Math.Sqrt(rng.NextDouble()) * radius;
            return new SpaceVector3d(System.Math.Cos(a) * r, (rng.NextDouble() - 0.5) * radius * 0.2, System.Math.Sin(a) * r);
        }

        SpaceAnchor NewAnchor(string id, string name, SpaceAnchor.Kind kind, SpaceVector3d pos, float radius)
        {
            var go = new GameObject(name ?? id);
            go.layer = _layer;
            go.transform.SetParent(transform, false);
            var a = go.AddComponent<SpaceAnchor>();
            a.id = id; a.displayName = name; a.kind = kind; a.position = pos; a.radius = radius;
            return a;
        }

        SpaceAnchor MakeSphereAnchor(string id, string name, SpaceAnchor.Kind kind, SpaceVector3d pos, float radius, Material mat, Material atmo, float atmoScale)
        {
            var a = NewAnchor(id, name, kind, pos, radius);
            a.baseScale = 1f;
            var sphere = MakeSphere("Sphere", mat, radius * 2f, a.transform);
            if (atmo != null) MakeSphere("Atmosphere", atmo, radius * 2f * atmoScale, sphere.transform).transform.localScale = Vector3.one * atmoScale;
            return a;
        }

        public static void MarkSpaceLit(GameObject go)
        {
            if (go == null) return;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                r.renderingLayerMask |= SpaceLitRenderingLayer;
        }

        GameObject MakeSphere(string name, Material mat, float diameter, Transform parent)
        {
            var s = SpaceFlightSettings.Active;
            int res = s != null && s.planetMesh != null ? s.planetMesh.resolution : 72;
            var go = new GameObject(name);
            go.layer = _layer;
            go.transform.SetParent(parent, false);
            go.transform.localScale = Vector3.one * diameter;
            go.AddComponent<MeshFilter>().sharedMesh = SpacePlanetMesh.Get(res);
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            MarkSpaceLit(go);
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var lod = go.AddComponent<SpacePlanetLod>();
            if (lod != null && (name == "Atmosphere" || name == "Sphere")) lod.closeUpResolution = 192;
            var bodyAnchor = parent != null ? parent.GetComponentInParent<SpaceAnchor>() : null;
            if (lod != null && bodyAnchor != null && bodyAnchor.id == DMI.Xenoarch.Galaxy.TonysMoonIds.BodyId)
                lod.closeUpResolution = 384;
            return go;
        }

        /// <summary>Instantiates a prefab under an inactive holder (so its scripts do not wake up yet), strips cameras,
        /// audio and listeners, moves it onto the space layer, then activates it. The prefab asset is never touched.
        /// <paramref name="stripScripts"/>: All = every MonoBehaviour except URP light data (a pure visual copy);
        /// Project = only the game's own DMI.Xenoarch scripts (helms, seats, FTL, terminals must never run twice).</summary>
        public GameObject SpawnPrefab(GameObject prefab, Transform parent, Vector3 localPos, Quaternion localRot, float scale, StripScripts stripScripts = StripScripts.Project, bool stripColliders = false)
        {
            if (prefab == null) return null;
            var holder = new GameObject("_spawn");
            holder.SetActive(false);
            holder.transform.SetParent(parent, false);
            var inst = Instantiate(prefab, holder.transform);
            inst.name = prefab.name;
            foreach (var c in inst.GetComponentsInChildren<Camera>(true)) c.enabled = false;
            foreach (var l in inst.GetComponentsInChildren<AudioListener>(true)) l.enabled = false;
            foreach (var au in inst.GetComponentsInChildren<AudioSource>(true)) { au.playOnAwake = false; au.enabled = false; }
            foreach (var li in inst.GetComponentsInChildren<Light>(true))
            {
                li.cullingMask = 1 << _layer;
                // Station / asteroid / copy lights must reach SpaceLit receivers (the 3P ship). They stay off the cabin
                // because their culling mask is the space layer only.
                SetLightLayers(li, SpaceLitRenderingLayer);
            }
            foreach (var t in inst.GetComponentsInChildren<Transform>(true))
            {
                t.gameObject.layer = _layer;
                MarkSpaceLit(t.gameObject);
            }
            if (stripScripts != StripScripts.None) StripBehaviours(inst, stripScripts);
            if (stripColliders)
            {
                foreach (var col in inst.GetComponentsInChildren<Collider>(true)) DestroyImmediate(col);
                foreach (var rb in inst.GetComponentsInChildren<Rigidbody>(true)) DestroyImmediate(rb);
            }
            DisableLegacyInputScripts(inst);
            inst.transform.SetParent(parent, false);
            inst.transform.localPosition = localPos;
            inst.transform.localRotation = localRot;
            inst.transform.localScale = prefab.transform.localScale * scale;
            Destroy(holder);
            return inst;
        }

        public enum StripScripts { None, Project, All }

        /// <summary>Vendor (Creepy Cat) scripts that read the legacy UnityEngine.Input class; the project uses the Input System
        /// only, so they throw InvalidOperationException every frame (e.g. TurretLookAt on station turrets). Removed from every copy.</summary>
        static readonly HashSet<string> LegacyInputScripts = new HashSet<string>
        {
            "TurretLookAt", "LaserShoot", "MouseLook", "PhysicAddForce", "RoverControler_A", "RoverPilotHead", "RoverWheelDrive",
            "CreepyCatTest", "Infinity_Example_Keys_01", "Infinity_Joystick_01", "Container_Example_Keys_01", "Crate_Open_Close",
            "Walkyrie_Example_Keys_01",
        };

        internal static void DisableLegacyInputScripts(GameObject inst)
        {
            for (int pass = 0; pass < 3; pass++)
            {
                bool progress = false;
                foreach (var mb in inst.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null || !LegacyInputScripts.Contains(mb.GetType().Name)) continue;
                    mb.enabled = false;
                    if (!IsRequiredByOther(mb)) { DestroyImmediate(mb); progress = true; }
                }
                if (!progress) break;
            }
        }

        /// <summary>Removes MonoBehaviours from an inactive instance (Awake would still run on merely disabled ones),
        /// in dependency order so [RequireComponent] never blocks a removal.</summary>
        internal static void StripBehaviours(GameObject inst, StripScripts mode)
        {
            bool Doomed(MonoBehaviour mb)
            {
                if (mb == null) return false;
                var ns = mb.GetType().Namespace ?? "";
                if (ns.StartsWith("UnityEngine.Rendering")) return false;   // URP light / camera data
                return mode == StripScripts.All || ns.StartsWith("DMI.Xenoarch");
            }
            for (int pass = 0; pass < 6; pass++)
            {
                bool any = false, progress = false;
                foreach (var mb in inst.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (!Doomed(mb)) continue;
                    any = true;
                    if (IsRequiredByOther(mb)) continue;
                    DestroyImmediate(mb);
                    progress = true;
                }
                if (!any || !progress) break;
            }
        }

        static bool IsRequiredByOther(Component c)
        {
            var type = c.GetType();
            foreach (var other in c.GetComponents<Component>())
            {
                if (other == null || other == c) continue;
                foreach (RequireComponent rc in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                    if ((rc.m_Type0 != null && rc.m_Type0.IsAssignableFrom(type)) || (rc.m_Type1 != null && rc.m_Type1.IsAssignableFrom(type)) || (rc.m_Type2 != null && rc.m_Type2.IsAssignableFrom(type)))
                        return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- F2: 3P ship model

        /// <summary>The 3P exterior (a stripped visual copy of settings.cameras.thirdPersonShipPrefab; the prefab is never edited).</summary>
        public Transform ShipModel { get; private set; }
        /// <summary>Bounds centre of the ship model in its root's local space, and its radius (m).</summary>
        public Vector3 ShipModelCenter { get; private set; }
        public float ShipModelRadius { get; private set; } = 10f;
        /// <summary>Visible exterior-hull centre / radius (m), measured after cabin strip. The chase camera uses these
        /// so a stale or inflated full-prefab bounds cannot park the ship in a distant corner of the frame.</summary>
        public Vector3 ShipViewCenter { get; private set; }
        public float ShipViewRadius { get; private set; } = 10f;
        /// <summary>Distance (m) from the ship root down to the model's belly, and its half width (F3).</summary>
        public float ShipModelBottom { get; private set; } = 5f;
        public float ShipModelHalfWidth { get; private set; } = 10f;
        /// <summary>Measured exterior model bounds in the ship root's local frame.</summary>
        public Bounds ShipModelBounds { get; private set; }
        /// <summary>Visible exterior-hull bounds in the ship root's local frame (measured after the cabin strip, see ApplyVisibleHullBounds).
        /// The low-altitude hull guard uses these: ShipModelBounds is the full pre-strip prefab and is ~860 m in radius for Mark_1.</summary>
        public Bounds ShipViewBounds { get; private set; }
        Transform _shipVisual, _shipInst;
        Light _fillLight;
        Light _sunBefore;
        bool _sunSwapped;
        MaterialPropertyBlock _fillBlock;
        System.Collections.Generic.List<SphericalHarmonicsL2> _shList;
        bool _diagLogged;
        int _diagFrames;
        Renderer[] _fillRenderers;
        /// <summary>True while 3P has made the system star the URP main light. SunDirector must not overwrite it.</summary>
        public static bool ExteriorSunHeld { get; private set; }
        bool _cabinSunTracked;

        /// <summary>World position of a point given in the flown prefab's own (authored, unscaled) space, at the model's current pose.
        /// The shuttle cockpit eye uses it.</summary>
        public Vector3 ShipModelWorldPoint(Vector3 prefabLocal)
            => _shipInst != null ? _shipInst.TransformPoint(prefabLocal) : (ShipModel != null ? ShipModel.position : Vector3.zero);

        /// <summary>Spawns the 3P ship model on first use (hidden until <see cref="ShowShipModel"/>).</summary>
        public Transform EnsureShipModel(SpaceFlightSettings s)
        {
            if (ShipModel != null) return ShipModel;
            // Flyable bay shuttle: the flown exterior is the shuttle while a mission is out (ShuttleFlight).
            var prefab = s.cameras.thirdPersonShipPrefab;
            float modelScale = s.cameras.thirdPersonShipScale, modelYaw = s.cameras.thirdPersonShipYawOffset;
            if (ShuttleFlight.FlownPrefab(s, out var shuttlePrefab, out var shuttleScale, out var shuttleYaw))
            { prefab = shuttlePrefab; modelScale = shuttleScale; modelYaw = shuttleYaw; }
            if (prefab == null) return null;
            var root = new GameObject("[Ship Exterior]");
            root.layer = _layer;
            root.transform.SetParent(transform, false);
            // root = ship pose; visual = cosmetic bank / pitch; inst = the prefab copy with its nose offset
            var visual = new GameObject("Visual");
            visual.layer = _layer;
            visual.transform.SetParent(root.transform, false);
            var inst = SpawnPrefab(prefab, visual.transform, Vector3.zero, Quaternion.Euler(0f, modelYaw, 0f),
                modelScale, StripScripts.All, stripColliders: true);
            foreach (var r in inst.GetComponentsInChildren<Renderer>(true))
            {
                // t1188u: the copy must both receive the star's shadows and cast them (self-shadow on the hull).
                // Planets still have shadows off; they are too large for a 50-400 m cascade.
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                r.receiveShadows = true;
            }
            var b = MeasureBounds(inst, meshOnly: true);
            if (prefab != s.cameras.thirdPersonShipPrefab && inst != null)
            {
                // Shuttle: the Mark_2 mesh sits off its root (about -0.1, -5, -32 m); centre it so the craft turns about its middle.
                inst.transform.localPosition -= root.transform.InverseTransformPoint(b.center);
                b = MeasureBounds(inst, meshOnly: true);
            }
            ShipModelCenter = root.transform.InverseTransformPoint(b.center);
            ShipModelBounds = new Bounds(ShipModelCenter, b.size);
            ShipModelRadius = Mathf.Max(1f, b.extents.magnitude);
            // Root is at identity here, so world bounds are root-local: belly depth and half width for F3 landing / docking.
            ShipModelBottom = Mathf.Max(0f, root.transform.position.y - b.min.y);
            ShipModelHalfWidth = Mathf.Max(1f, b.extents.x + Mathf.Abs(b.center.x - root.transform.position.x));
            ShipModel = root.transform;
            _shipVisual = visual.transform;
            _shipInst = inst.transform;
            // Foundation Phase 1B: the 3P copy is an exterior view; drop its cabin subtrees (bounds above are measured first,
            // so landing / docking geometry is unchanged). Thruster FX subtrees are always kept.
            // Shuttle copy: its engines are the prefab's "Afterburner" nozzles (landing jets, pointing down), not the Mark_1 Particle_Afterburner set.
            bool shuttleCopy = prefab != s.cameras.thirdPersonShipPrefab && s.shuttle != null;
            string fxName = shuttleCopy ? ShuttleFlight.NozzleName : null;
            // t1062u: AimNozzlesAft set Afterburner world rotations and left one pod tipped with FX firing straight up. Exhaust stays parented to each nozzle; ShuttleWings will drive the pods.
            if (shuttleCopy && s.shuttle.thrusterFx && s.shuttle.aimNozzlesAft) { /* neutralized: do not rotate nozzles independently */ }
            if (StripThirdPersonInterior) StripCabin(inst, fxName ?? (s.thrusters != null ? s.thrusters.nameContains : null), s.general.verboseLog);
            // Always, including when StripCabin is skipped: the 3P copy must never carry a cloned baked probe.
            StripReflectionProbes(inst, s.general.verboseLog);
            IsolateFromHostLighting(inst, s.general.verboseLog);
            AttachExteriorFill(root.transform, s);
            ApplyVisibleHullBounds(inst, root.transform);
            // Leftover hull lights (Point Light 17/18 on the body, etc.) must not fill the additional-light shadow atlas; the sun is the shadow caster in space.
            if (inst != null)
            {
                foreach (var l in inst.GetComponentsInChildren<Light>(true))
                    if (l != null && l.type != LightType.Directional) l.shadows = LightShadows.None;
            }
            if (!shuttleCopy || s.shuttle.thrusterFx)
                root.AddComponent<SpaceThrusterFx>().Bind(inst, s.thrusters, fxName, shuttleCopy ? Mathf.Max(0.05f, s.shuttle.thrusterSizeScale) : 1f);   // on the wrapper, so the copy itself stays script-free
            if (shuttleCopy)
            {
                ShuttleWings.Bind(root.transform, forceVertical: false);
                ShuttleDashDisplays.Bind(root.transform);
            }
            root.SetActive(false);
            Debug.Log($"[Space] 3P ship model {prefab.name}: landing radius {ShipModelRadius:0.#} m, view radius {ShipViewRadius:0.#} m, view centre {ShipViewCenter}, chase {ShipViewRadius * 1.3f:0.#}–{Mathf.Max(ShipViewRadius * 8f, 1f):0.#} m");
            return ShipModel;
        }

        /// <summary>Turns the named nozzle objects so their exhaust (local +Z) leaves toward the model's tail. The model's own +Z is its tail
        /// when its authored nose is -Z (Mark_2 shuttle), which is why <paramref name="inst"/>.forward is aft after the nose-yaw correction.</summary>
        static void AimNozzlesAft(Transform inst, string nozzleName)
        {
            if (inst == null || string.IsNullOrEmpty(nozzleName)) return;
            var aft = Quaternion.LookRotation(inst.forward, inst.up);
            foreach (var t in inst.GetComponentsInChildren<Transform>(true))
                if (t != inst && t.name == nozzleName) t.rotation = aft;
        }

        /// <summary>Foundation Phase 1B: strip the cabin (<see cref="ThirdPersonCabinRoots"/>) from the 3P exterior copy. Off = full copy, as before.</summary>
        public static bool StripThirdPersonInterior = true;
        /// <summary>Direct children of the 3P copy that hold only cabin content (Mark_1: 970 of 987 renderers, 40 of 59 lights).</summary>
        public static readonly string[] ThirdPersonCabinRoots = { "_Interior", "_Props" };

        public static void StripCabin(GameObject inst, string keepNameContains, bool log)
        {
            if (inst == null) return;
            var t = inst.transform;
            int renderers = 0, lights = 0, roots = 0;
            for (int i = t.childCount - 1; i >= 0; i--)
            {
                var c = t.GetChild(i);
                if (System.Array.IndexOf(ThirdPersonCabinRoots, c.name) < 0) continue;
                if (!string.IsNullOrEmpty(keepNameContains) && HasDescendantNamed(c, keepNameContains)) continue;   // never strip engine FX
                renderers += c.GetComponentsInChildren<Renderer>(true).Length;
                lights += c.GetComponentsInChildren<Light>(true).Length;
                roots++;
                c.gameObject.SetActive(false);
                Destroy(c.gameObject);
            }
            int keptR = 0, keptL = 0;
            foreach (var r in inst.GetComponentsInChildren<Renderer>(true)) if (r.gameObject.activeInHierarchy) keptR++;
            foreach (var l in inst.GetComponentsInChildren<Light>(true)) if (l.gameObject.activeInHierarchy) keptL++;
            if (log || roots > 0) Debug.Log($"[Space] 3P ship copy: stripped {roots} cabin root(s), {renderers} renderer(s), {lights} light(s); exterior keeps {keptR} renderer(s), {keptL} light(s).");
            StripReflectionProbes(inst, log);
        }

        /// <summary>
        /// The 3P / mothership copies are exterior views. A cloned baked <see cref="ReflectionProbe"/> can crash
        /// Unity when <c>TickRealtimeProbes</c> runs against a probe list that just changed. Strip at clone time
        /// (LateUpdate / spawn), never from a render callback, and use DestroyImmediate so the probe is gone
        /// before this frame renders.
        /// </summary>
        public static void StripReflectionProbes(GameObject inst, bool log)
        {
            if (inst == null) return;
            var probes = inst.GetComponentsInChildren<ReflectionProbe>(true);
            int n = 0;
            for (int i = 0; i < probes.Length; i++)
            {
                var p = probes[i];
                if (p == null) continue;
                p.enabled = false;
                Object.DestroyImmediate(p);
                n++;
            }
            if (n > 0) Debug.Log($"[Space] 3P ship copy: removed {n} reflection probe(s).");
        }

        /// <summary>
        /// Speed-flash fix (t1182u). The 3P copy rides the floating origin, so after every origin shift it sits on world (0,0,0), exactly
        /// where the live Ship_Starter ship (its remaining hull / alert lights and its 90 baked reflection probes) lives, for a frame.
        /// That frame was lit and reflected by the real ship: a flash every shift (2.5 Hz at 5 km/s). The copy now receives only the star
        /// (and its own lights) via the SpaceLit rendering layer and samples no scene reflection probes. The live ship's lights keep
        /// rendering layer 0 only, so they cannot reach the copy.
        /// </summary>
        public static void IsolateFromHostLighting(GameObject inst, bool log)
        {
            if (inst == null) return;
            int nr = 0, nl = 0;
            foreach (var rd in inst.GetComponentsInChildren<Renderer>(true))
            {
                if (rd == null) continue;
                rd.renderingLayerMask = (uint)SpaceLitRenderingLayer;
                rd.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                rd.lightProbeUsage = LightProbeUsage.CustomProvided;   // space has no probe group; BlendProbes was sampling black
                rd.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;   // t1208u: no exterior star shadows
                rd.receiveShadows = false;
                nr++;
            }
            foreach (var li in inst.GetComponentsInChildren<Light>(true))
            {
                if (li == null) continue;
                SetLightLayers(li, SpaceLitRenderingLayer);
                nl++;
            }
            if (log) Debug.Log($"[Space] 3P copy isolated from the live ship's lighting: {nr} renderer(s) on the SpaceLit layer with probes off, {nl} light(s) on the SpaceLit layer.");
        }


        /// <summary>Soft, non-shadowing fill on the 3P copy only (t1188u / t1195u). A point light, not a second
        /// directional: URP only shades one directional (the main light), so a directional fill never showed and
        /// Inspector intensity changes did nothing. SpaceLit + space-layer culling, so it cannot reach the live ship
        /// or the cabin. Parented to the copy root so it follows pose and dies with the copy.</summary>
        void AttachExteriorFill(Transform root, SpaceFlightSettings s)
        {
            if (root == null) return;
            var go = new GameObject("Exterior Fill Light");
            go.layer = _layer;
            go.transform.SetParent(root, false);
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.shadows = LightShadows.None;
            l.cullingMask = 1 << _layer;
            SetLightLayers(l, SpaceLitRenderingLayer);
            var cam = s != null ? s.cameras : null;
            l.color = cam != null ? cam.exteriorFillColor : new Color(0.85f, 0.92f, 1f, 1f);
            l.enabled = cam == null || cam.exteriorFillEnabled;
            _fillLight = l;
            _fillRenderers = null;
            ApplyFillSettings(cam);
        }

        /// <summary>Applies fill / ambient every frame from SpaceFlightSettings (Play-mode Inspector edits show immediately).
        /// In 3P the system star is held as the URP main light so its light and shadows reach the copy; the cabin sun
        /// excludes the space layer, and SunDirector is told not to steal the sun back mid-frame (t1196u).</summary>
        void TickExteriorLighting(SpaceFlightSettings s)
        {
            var dir = SpaceFlightDirector.Instance;
            var rig = dir != null ? dir.CameraRig : null;
            bool third = rig != null && rig.ThirdPerson && ShipModel != null && ShipModel.gameObject.activeInHierarchy;
            var cam = s != null ? s.cameras : null;

            if (_fillLight != null)
            {
                bool on = third && cam != null && cam.exteriorFillEnabled;
                _fillLight.enabled = on;
                if (on) ApplyFillSettings(cam, rig);
            }
            ApplyExteriorAmbient(third, cam);
            if (cam != null && cam.mainShadowRangeEnabled) MainShadowRange.Apply(cam.mainShadowUseExtreme ? cam.mainShadowDistanceExtreme : cam.mainShadowDistance);
            else MainShadowRange.Restore();

            // t1201u: log the lighting facts once per 3P entry (after ~1.5 s) so a dark / shadowless hull has evidence.
            if (third) { if (!_diagLogged && ++_diagFrames > 90) { _diagLogged = true; LogExteriorLightingFacts(rig, cam); } }
            else { _diagFrames = 0; _diagLogged = false; }

            if (third && StarLight != null)
            {
                if (!_sunSwapped)
                {
                    _sunBefore = RenderSettings.sun;
                    _sunSwapped = true;
                }
                ExteriorSunHeld = true;
                if (RenderSettings.sun != StarLight) RenderSettings.sun = StarLight;
            }
            else
            {
                RestoreExteriorMainLight();
            }
        }

        /// <summary>Point-light intensity is set so the illuminance at the hull matches <paramref name="cam"/>'s
        /// fill intensity (same scale as the directional star, typically 1.6). Positioned on the shaded side.</summary>
        void ApplyFillSettings(SpaceFlightSettings.CameraSettings cam, SpaceCameraRig rig = null)
        {
            if (_fillLight == null || cam == null || ShipModel == null) return;
            float intensity = cam.exteriorFillUseExtreme ? cam.exteriorFillIntensityExtreme : cam.exteriorFillIntensity;
            _fillLight.color = cam.exteriorFillColor;
            Vector3 fillFrom = StarLight != null ? StarLight.transform.forward : Vector3.forward; // dark side
            if (cam.exteriorFillAimAtCamera > 0.001f && rig != null && rig.SpaceCamera != null)
            {
                var fromCam = ShipModel.position - rig.SpaceCamera.transform.position;
                if (fromCam.sqrMagnitude > 0.01f)
                    fillFrom = Vector3.Slerp(fillFrom, fromCam.normalized, cam.exteriorFillAimAtCamera);
            }
            float radius = Mathf.Max(20f, ShipViewRadius > 0.1f ? ShipViewRadius : ShipModelRadius);
            float dist = Mathf.Max(20f, radius * 1.1f);
            if (fillFrom.sqrMagnitude > 0.01f)
                _fillLight.transform.position = ShipModel.position + fillFrom.normalized * dist;
            else
                _fillLight.transform.position = ShipModel.position + Vector3.up * dist;
            float range = dist + radius * 2f + 50f;
            _fillLight.range = range;
            // Inverse-square: I / dist^2 ~= directional lux. Intensity 0.35 at ~40 m is a soft fill; 2.0 is obvious.
            _fillLight.intensity = Mathf.Max(0f, intensity) * dist * dist;
        }

        void ApplyExteriorAmbient(bool third, SpaceFlightSettings.CameraSettings cam)
        {
            if (_shipInst == null) return;
            float boost = 0f;
            Color color = new Color(0.85f, 0.92f, 1f, 1f);
            if (third && cam != null)
            {
                boost = cam.exteriorFillUseExtreme ? cam.exteriorAmbientBoostExtreme : cam.exteriorAmbientBoost;
                color = cam.exteriorFillColor;
            }
            if (_fillRenderers == null) _fillRenderers = _shipInst.GetComponentsInChildren<Renderer>(true);
            if (_fillBlock == null) _fillBlock = new MaterialPropertyBlock();
            var sh = default(SphericalHarmonicsL2);
            if (boost > 0.001f) sh.AddAmbientLight(color * boost);
            if (_shList == null) _shList = new System.Collections.Generic.List<SphericalHarmonicsL2>(1) { sh };
            _shList[0] = sh;
            var list = _shList;
            for (int i = 0; i < _fillRenderers.Length; i++)
            {
                var r = _fillRenderers[i];
                if (r == null) continue;
                r.lightProbeUsage = LightProbeUsage.CustomProvided;
                r.GetPropertyBlock(_fillBlock);
                _fillBlock.CopySHCoefficientArraysFrom(list);
                r.SetPropertyBlock(_fillBlock);
            }
        }


        /// <summary>Puts a light on exactly these URP rendering layers. URP 17 lights a mesh from <c>UniversalAdditionalLightData.renderingLayers</c>
        /// (default = layer 0), NOT from <c>Light.renderingLayerMask</c>, so setting only the Light left the star, the fill and the copy's own
        /// lights on layer 0: none of them reached the SpaceLit 3P copy and only the custom ambient did (t1201u / t1208u root cause).
        /// Setting the data also writes Light.renderingLayerMask (shadow layers follow when no custom shadow layers are used).</summary>
        public static void SetLightLayers(Light l, int mask)
        {
            if (l == null) return;
            var ld = l.GetUniversalAdditionalLightData();
            if (ld != null) ld.renderingLayers = (uint)mask;
            l.renderingLayerMask = mask;
        }

        static string RendererModeName(object r)
        {
            if (r == null) return "?";
            foreach (var n in new[] { "renderingModeRequested", "renderingMode", "actualRenderingMode" })
            {
                var pi = r.GetType().GetProperty(n);
                if (pi != null) { try { return n + "=" + pi.GetValue(r); } catch { } }
            }
            return "?";
        }

        static string Lt(Light l)
        {
            if (l == null) return "null";
            var ldata = l.GetUniversalAdditionalLightData();
            return $"'{l.name}' urpLightLayers=0x{(ldata != null ? (uint)ldata.renderingLayers : 0u):X} type={l.type} enabled={l.enabled} active={l.gameObject.activeInHierarchy} intensity={l.intensity:0.###} color={l.color} shadows={l.shadows} strength={l.shadowStrength:0.##} " +
                   $"renderingLayerMask=0x{l.renderingLayerMask:X} cullingMask=0x{l.cullingMask:X} goLayer={l.gameObject.layer} bake={l.bakingOutput.lightmapBakeType} euler={l.transform.rotation.eulerAngles}";
        }

        /// <summary>One-shot read-only dump (t1201u): which light is the URP main light, the space camera and URP asset state, and how the 3P copy's
        /// renderers / materials are set up for light and shadows. Logged once per 3P entry; look for "[ExteriorLightDiag]" in the Editor log.</summary>
        void LogExteriorLightingFacts(SpaceCameraRig rig, SpaceFlightSettings.CameraSettings cam)
        {
            try
            {
                var sb = new System.Text.StringBuilder(4096);
                sb.AppendLine("[ExteriorLightDiag] 3P lighting facts");
                var sun = RenderSettings.sun;
                sb.AppendLine($"  RenderSettings.sun = {Lt(sun)}  isStarLight={sun == StarLight} ExteriorSunHeld={ExteriorSunHeld}");
                sb.AppendLine($"  StarLight = {Lt(StarLight)}");
                foreach (var l in FindObjectsByType<Light>(FindObjectsInactive.Exclude))
                    if (l != null && l.type == LightType.Directional && l.isActiveAndEnabled) sb.AppendLine("  active directional: " + Lt(l));
                var sc = rig != null ? rig.SpaceCamera : null;
                if (sc != null)
                {
                    var d = sc.GetUniversalAdditionalCameraData();
                    sb.AppendLine($"  SpaceCamera '{sc.name}' enabled={sc.enabled} cullingMask=0x{sc.cullingMask:X} far={sc.farClipPlane:0} renderType={d.renderType} renderShadows={d.renderShadows} stack={d.cameraStack.Count} starLayer={(StarLight != null ? StarLight.gameObject.layer : -1)} spaceLayer={_layer}");
                }
                var asset = QualitySettings.renderPipeline as UniversalRenderPipelineAsset ?? GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
                if (asset != null)
                {
                    var ur = asset.scriptableRenderer as UniversalRenderer;
                    sb.AppendLine($"  URP asset '{asset.name}' quality={QualitySettings.GetQualityLevel()} renderer={(asset.scriptableRenderer != null ? asset.scriptableRenderer.GetType().Name : "null")} renderingMode={RendererModeName(ur)} " +
                                  $"mainShadows={asset.supportsMainLightShadows} res={asset.mainLightShadowmapResolution} cascades={asset.shadowCascadeCount} shadowDistance={asset.shadowDistance:0} softShadows={asset.supportsSoftShadows} addLights={asset.additionalLightsRenderingMode} perObj={asset.maxAdditionalLightsCount}");
                    foreach (var pn in new[] { "useRenderingLayers", "supportsLightLayers", "lightLayerCount" })
                    {
                        var pi = asset.GetType().GetProperty(pn);
                        if (pi != null) { try { sb.AppendLine($"  URP asset.{pn} = {pi.GetValue(asset)}"); } catch { } }
                    }
                }
                else sb.AppendLine("  URP asset: null (built-in pipeline?)");
                if (_shipInst != null)
                {
                    var rs = _shipInst.GetComponentsInChildren<Renderer>(true);
                    int on = 0, forceOff = 0, noRecv = 0, noCast = 0, lightmapped = 0, visible = 0, mats = 0, matNoRecv = 0, unlit = 0;
                    var masks = new System.Collections.Generic.Dictionary<uint, int>();
                    var shaders = new System.Collections.Generic.Dictionary<string, int>();
                    foreach (var r in rs)
                    {
                        if (r == null) continue;
                        if (r.enabled && r.gameObject.activeInHierarchy) on++;
                        if (r.forceRenderingOff) forceOff++;
                        if (!r.receiveShadows) noRecv++;
                        if (r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off) noCast++;
                        if (r.lightmapIndex >= 0 && r.lightmapIndex < 65534) lightmapped++;
                        if (r.isVisible) visible++;
                        masks.TryGetValue(r.renderingLayerMask, out int mc); masks[r.renderingLayerMask] = mc + 1;
                        foreach (var m in r.sharedMaterials)
                        {
                            if (m == null || m.shader == null) continue;
                            mats++;
                            shaders.TryGetValue(m.shader.name, out int sc2); shaders[m.shader.name] = sc2 + 1;
                            if (m.IsKeywordEnabled("_RECEIVE_SHADOWS_OFF")) matNoRecv++;
                            if (m.shader.name.Contains("Unlit")) unlit++;
                        }
                    }
                    sb.AppendLine($"  copy renderers={rs.Length} enabled+active={on} visibleNow={visible} forceRenderingOff={forceOff} receiveShadows=false:{noRecv} castShadows=off:{noCast} lightmapped={lightmapped}");
                    sb.Append("  copy renderingLayerMask histogram: ");
                    foreach (var kv in masks) sb.Append($"0x{kv.Key:X}x{kv.Value} ");
                    sb.AppendLine();
                    sb.AppendLine($"  copy materials={mats} with _RECEIVE_SHADOWS_OFF={matNoRecv} unlit={unlit}");
                    sb.Append("  copy shaders: ");
                    foreach (var kv in shaders) sb.Append($"{kv.Key}x{kv.Value}; ");
                    sb.AppendLine();
                    sb.AppendLine($"  copy root world pos={ShipModel.position} scale={_shipInst.lossyScale} bounds radius={ShipViewRadius:0.#}");
                }
                else sb.AppendLine("  copy: null");
                sb.AppendLine($"  fill: {Lt(_fillLight)} range={(_fillLight != null ? _fillLight.range : 0f):0.#} pos={(_fillLight != null ? _fillLight.transform.position : Vector3.zero)}");
                if (cam != null) sb.AppendLine($"  settings: fillEnabled={cam.exteriorFillEnabled} fill={cam.exteriorFillIntensity} extreme={cam.exteriorFillIntensityExtreme} useExtreme={cam.exteriorFillUseExtreme} ambient={cam.exteriorAmbientBoost}/{cam.exteriorAmbientBoostExtreme}");
                Debug.Log(sb.ToString());
            }
            catch (System.Exception e) { Debug.LogWarning("[ExteriorLightDiag] failed: " + e.Message); }
        }

        void RestoreExteriorMainLight()
        {
            ExteriorSunHeld = false;
            if (!_sunSwapped) return;
            if (RenderSettings.sun == StarLight) RenderSettings.sun = _sunBefore;
            _sunSwapped = false;
            _sunBefore = null;
        }

        void OnDestroy()
        {
            Shader.SetGlobalVector(XenoStarDirId, Vector4.zero);
            RestoreExteriorMainLight();
            MainShadowRange.Restore();
        }

        static bool HasDescendantNamed(Transform root, string part)
        {
            foreach (var x in root.GetComponentsInChildren<Transform>(true)) if (x.name.Contains(part)) return true;
            return false;
        }

        /// <summary>Drops the 3P model so the next <see cref="EnsureShipModel"/> rebuilds it (shuttle launch / dock swaps the flown craft).</summary>
        public void DiscardShipModel()
        {
            if (ShipModel != null) Destroy(ShipModel.gameObject);
            ShipModel = null; _shipVisual = null; _shipInst = null; _fillLight = null; _fillRenderers = null;
            ExteriorSunHeld = false;
            RestoreExteriorMainLight();
            ShipModelCenter = Vector3.zero; ShipModelRadius = 10f; ShipModelBottom = 5f; ShipModelHalfWidth = 10f;
            ShipModelBounds = default; ShipViewBounds = default;
            ShipViewCenter = Vector3.zero; ShipViewRadius = 10f;
        }

        public void ShowShipModel(bool show) { if (ShipModel != null && ShipModel.gameObject.activeSelf != show) ShipModel.gameObject.SetActive(show); }

        public void PoseShipModel(Vector3 position, Quaternion rotation, Quaternion cosmetic)
        {
            if (ShipModel == null) return;
            ShipModel.SetPositionAndRotation(position, rotation);
            if (_shipVisual != null) _shipVisual.localRotation = cosmetic;
        }

        SpaceDockPoints MakeStation(string id, string name, SpaceVector3d pos, SpaceFlightSettings s, System.Random rng, CelestialBodyDefinition authored = null)
        {
            var list = s.stations.stationPrefabs;
            // t493u: an authored station body (TradeHub Sol) always uses its assigned prefab, never a random pick.
            var prefab = authored != null ? AuthoredStationPrefab(authored.Id, s) : null;
            if (prefab == null)
            {
                if (list == null || list.Count == 0) return null;
                prefab = list[rng.Next(list.Count)];
            }
            if (prefab == null) return null;
            var a = NewAnchor(id, name, SpaceAnchor.Kind.Station, pos, 0f);
            // Fix 5a: the space copy is visual only (docking reads transforms; the space scene's physics isn't simulated),
            // so colliders are stripped while the copy is still inactive: no convex cooking for Ptolemy's ~1,600 colliders.
            var inst = SpawnPrefab(prefab, a.transform, Vector3.zero, Quaternion.Euler(0f, (float)(rng.NextDouble() * 360.0), 0f), s.stations.stationScale, stripColliders: true);
            a.radius = MeasureBounds(inst).extents.magnitude;
            AddDistanceLods(inst, s.stations);
            var dock = a.gameObject.AddComponent<SpaceDockPoints>();
            dock.stationId = id; dock.displayName = name;
            dock.sourcePrefab = prefab; dock.instanceRoot = inst != null ? inst.transform : null;
            dock.hasVendors = rng.NextDouble() < s.stations.vendorChance;
            dock.hasFuel = rng.NextDouble() < s.stations.fuelChance;
            dock.hasAgxa = rng.NextDouble() < s.stations.agxaChance;
            if (authored != null) AuthoredServices(authored, dock);
            dock.Scan(s);
            Stations.Add(dock);
            if (s.general.verboseLog) Debug.Log($"[Space]   station {prefab.name} → {dock.Summary()}");
            return dock;
        }

        /// <summary>The prefab assigned to an authored station body (settings: stations.authoredStations, matched by prefab
        /// name in stationPrefabs). Null = not assigned / not found (falls back to the seeded random pick).</summary>
        public static GameObject AuthoredStationPrefab(string bodyId, SpaceFlightSettings s)
        {
            var st = s != null ? s.stations : null;
            if (st == null || st.authoredStations == null || string.IsNullOrEmpty(bodyId)) return null;
            foreach (var e in st.authoredStations)
            {
                if (e == null || e.bodyId != bodyId) continue;
                if (e.prefab != null) return e.prefab;
                if (string.IsNullOrEmpty(e.prefabName) || st.stationPrefabs == null) return null;
                foreach (var p in st.stationPrefabs) if (p != null && string.Equals(p.name, e.prefabName, System.StringComparison.OrdinalIgnoreCase)) return p;
                return null;
            }
            return null;
        }

        /// <summary>Authored stations take their services from data instead of random rolls: vendors = a vendor is
        /// placed in the body's scene (Resources/Vendors), fuel = one of them refuels, AGXA = none authored yet.</summary>
        public static void AuthoredServices(CelestialBodyDefinition body, SpaceDockPoints dock)
        {
            bool vendors = false, fuel = false;
            if (body != null && !string.IsNullOrEmpty(body.sceneName))
                foreach (var v in DMI.Xenoarch.Economy.VendorDefinition.All())
                {
                    if (v == null || v.sceneName != body.sceneName) continue;
                    vendors = true;
                    if (v.fuelPricePerUnit > 0f || v.kind == DMI.Xenoarch.Economy.VendorKind.Refuelling) fuel = true;
                }
            dock.hasVendors = vendors; dock.hasFuel = fuel; dock.hasAgxa = false;
            dock.vendorScene = vendors ? body.sceneName : null;
        }

        static readonly List<Renderer> s_lodRenderers = new List<Renderer>();

        /// <summary>Fix 5c: runtime LODGroup on a station's space copy: LOD0 = everything, LOD1 = the largest renderers
        /// only (a low stand-in with the station's own look), culled when it shrinks below a couple of pixels. Impostor
        /// scaling shrinks size and distance together, so the screen-height thresholds hold at any range.</summary>
        static void AddDistanceLods(GameObject inst, SpaceFlightSettings.StationSettings st)
        {
            if (inst == null || st == null || !st.lodEnabled) return;
            if (inst.GetComponentInChildren<LODGroup>(true) != null) return;   // authored LODs win
            inst.GetComponentsInChildren(false, s_lodRenderers);
            var all = new List<Renderer>(s_lodRenderers.Count);
            foreach (var r in s_lodRenderers) if (r is MeshRenderer || r is SkinnedMeshRenderer) all.Add(r);
            s_lodRenderers.Clear();
            if (all.Count < 2) return;
            var big = new List<Renderer>(all);
            big.Sort((x, y) => y.bounds.size.sqrMagnitude.CompareTo(x.bounds.size.sqrMagnitude));
            int keep = Mathf.Clamp(Mathf.CeilToInt(all.Count * st.lodStandInFraction), 1, Mathf.Max(1, st.lodStandInMax));
            if (keep < big.Count) big.RemoveRange(keep, big.Count - keep);
            float full = Mathf.Max(st.lodFullDetailScreenHeight, st.lodStandInScreenHeight + 0.0001f);
            var g = inst.AddComponent<LODGroup>();
            g.fadeMode = LODFadeMode.None;
            g.SetLODs(new[] { new LOD(full, all.ToArray()), new LOD(st.lodStandInScreenHeight, big.ToArray()) });
            g.RecalculateBounds();
        }

        SpaceAnchor MakeAsteroidField(string id, string name, SpaceVector3d pos, SpaceFlightSettings s, System.Random rng)
        {
            var ast = s.asteroids;
            var a = NewAnchor(id, name, SpaceAnchor.Kind.AsteroidField, pos, ast.fieldRadius);
            if (ast.asteroidPrefabs == null || ast.asteroidPrefabs.Count == 0) return a;
            for (int i = 0; i < ast.asteroidsPerField; i++)
            {
                var prefab = ast.asteroidPrefabs[rng.Next(ast.asteroidPrefabs.Count)];
                var off = RandomOffset(rng, ast.fieldRadius).ToVector3();
                float k = Mathf.Lerp(ast.asteroidScale.x, ast.asteroidScale.y, Mathf.Pow((float)rng.NextDouble(), 2f));
                SpawnPrefab(prefab, a.transform, off, RandomRotation(rng), k, stripColliders: true);   // decoration only (fix 5a)
            }
            return a;
        }

        SpaceAnchor MakeLandableAsteroid(string id, string name, SpaceVector3d pos, SpaceFlightSettings s, System.Random rng)
        {
            var ast = s.asteroids;
            if (ast.landableAsteroidPrefab == null) return null;
            float k = Mathf.Lerp(ast.landableAsteroidScale.x, ast.landableAsteroidScale.y, (float)rng.NextDouble());
            var a = NewAnchor(id, name, SpaceAnchor.Kind.LandableAsteroid, pos, 0f);
            var inst = SpawnPrefab(ast.landableAsteroidPrefab, a.transform, Vector3.zero, RandomRotation(rng), k);
            var b = MeasureBounds(inst);
            a.radius = b.extents.magnitude;
            // Landing pad marker on top of the rock (F3 lands here; the rock has no authored LandingX of its own).
            var pad = new GameObject(s.docking.landingPadPrefix + "_Asteroid");
            pad.layer = _layer;
            pad.transform.SetParent(a.transform, false);
            pad.transform.position = new Vector3(b.center.x, b.max.y, b.center.z);
            var dock = a.gameObject.AddComponent<SpaceDockPoints>();
            dock.stationId = id; dock.displayName = name;
            dock.sourcePrefab = ast.landableAsteroidPrefab; dock.instanceRoot = inst != null ? inst.transform : null;
            dock.Scan(s);
            LandableDocks.Add(dock);
            return a;
        }

        static Quaternion RandomRotation(System.Random rng) =>
            Quaternion.Euler((float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f);

        static Bounds MeasureBounds(GameObject go, bool meshOnly = false, bool activeOnly = false)
        {
            var b = new Bounds(go != null ? go.transform.position : Vector3.zero, Vector3.zero);
            if (go == null) return b;
            bool any = false;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                if (activeOnly && (!r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy)) continue;
                if (meshOnly && r is not MeshRenderer && r is not SkinnedMeshRenderer) continue;
                var wb = WorldBoundsFromLocal(r);
                if (!any) { b = wb; any = true; }
                else b.Encapsulate(wb);
            }
            return b;
        }

        /// <summary>World AABB from <see cref="Renderer.localBounds"/>, so a stale world <c>bounds</c> cache
        /// (inactive particles, unflushed transforms) cannot stretch the box to the origin and throw the chase camera far away.</summary>
        static Bounds WorldBoundsFromLocal(Renderer r)
        {
            var lb = r.localBounds;
            var t = r.transform;
            var c = t.TransformPoint(lb.center);
            var e = lb.extents;
            var ax = t.TransformVector(e.x, 0f, 0f);
            var ay = t.TransformVector(0f, e.y, 0f);
            var az = t.TransformVector(0f, 0f, e.z);
            var we = new Vector3(
                Mathf.Abs(ax.x) + Mathf.Abs(ay.x) + Mathf.Abs(az.x),
                Mathf.Abs(ax.y) + Mathf.Abs(ay.y) + Mathf.Abs(az.y),
                Mathf.Abs(ax.z) + Mathf.Abs(ay.z) + Mathf.Abs(az.z));
            return new Bounds(c, we * 2f);
        }

        void ApplyVisibleHullBounds(GameObject inst, Transform root)
        {
            if (inst == null || root == null)
            {
                ShipViewCenter = ShipModelCenter;
                ShipViewRadius = ShipModelRadius;
                ShipViewBounds = default; // unmeasured: leave the hull footprint guard off rather than use the inflated prefab bounds
                return;
            }
            var b = MeasureBounds(inst, meshOnly: true, activeOnly: true);
            if (b.size.sqrMagnitude < 0.01f)
            {
                ShipViewCenter = ShipModelCenter;
                ShipViewRadius = ShipModelRadius;
                ShipViewBounds = default; // unmeasured: leave the hull footprint guard off rather than use the inflated prefab bounds
                return;
            }
            ShipViewCenter = root.InverseTransformPoint(b.center);
            ShipViewRadius = Mathf.Max(1f, b.extents.magnitude);
            ShipViewBounds = new Bounds(ShipViewCenter, b.size);
        }

        static Material BodyMaterial(Color c)
        {
            if (_lit == null) _lit = DMI.Xenoarch.Scenes.XenoarchLitShader.Find();
            var m = new Material(_lit) { name = "SpaceBody (runtime)" };
            m.SetColor("_BaseColor", c.a > 0f ? c : Color.gray);
            m.SetFloat("_Smoothness", 0.15f);
            return m;
        }

        static Material StarMaterial(string stellarClass)
        {
            var color = StarColor(stellarClass);
            var sh = Shader.Find("Xenoarch/StarPlasma");
            if (sh == null)
            {
                if (_unlit == null) _unlit = Shader.Find("Universal Render Pipeline/Unlit");
                sh = _unlit;
            }
            var m = new Material(sh) { name = "SpaceStar (runtime)" };
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color * 4f);
            if (m.HasProperty("_Brightness")) m.SetFloat("_Brightness", 8f);
            if (m.HasProperty("_Granulation")) m.SetFloat("_Granulation", 1f);
            return m;
        }

        public static Color StarColor(string stellarClass)
        {
            char c = string.IsNullOrEmpty(stellarClass) ? 'G' : char.ToUpperInvariant(stellarClass[0]);
            switch (c)
            {
                case 'O': return new Color(0.62f, 0.72f, 1f);
                case 'B': return new Color(0.7f, 0.8f, 1f);
                case 'A': return new Color(0.88f, 0.92f, 1f);
                case 'F': return new Color(1f, 0.97f, 0.9f);
                case 'K': return new Color(1f, 0.78f, 0.55f);
                case 'M': return new Color(1f, 0.6f, 0.42f);
                default: return new Color(1f, 0.93f, 0.8f);
            }
        }
    }
}
