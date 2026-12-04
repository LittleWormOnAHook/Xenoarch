using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Studio
{
    public enum StudioFieldKind { Float, Int, Bool, Enum, String, Color, Vector2, Vector3, Vector4, Vector2Int, Vector3Int, Curve, ObjectRef, LayerMask, Unsupported }

    /// <summary>One editable value of a Studio target (a serialized field, a list element or a material property).</summary>
    public abstract class StudioField
    {
        public string Path;          // stable key used by presets, snapshots and overrides
        public string Label;
        public string Section;
        public string Tooltip;
        public StudioFieldKind Kind;
        public Type ValueType;
        public bool HasRange;
        public float Min, Max, ExtremeMin, ExtremeMax;
        public float? HardMin;       // [Min] attribute (typed values are clamped to this only)
        public bool IsAmount;
        public bool Hdr;

        public abstract object Get(Object target);
        public abstract void Set(Object target, object value);

        /// <summary>True when the value can be stored in presets / snapshots / overrides as text.</summary>
        public bool Encodable => Kind != StudioFieldKind.Curve && Kind != StudioFieldKind.ObjectRef && Kind != StudioFieldKind.Unsupported;

        public string GetEncoded(Object target) => Encodable ? StudioValueCodec.Encode(Get(target)) : null;

        public bool TrySetEncoded(Object target, string text)
        {
            if (!Encodable || text == null) return false;
            if (!StudioValueCodec.TryDecode(text, ValueType, out var v)) return false;
            var cur = Get(target);
            if (Equals(cur, v)) return false;
            Set(target, v);
            return true;
        }

        public bool Matches(string search)
        {
            if (string.IsNullOrEmpty(search)) return true;
            return Contains(Label, search) || Contains(Path, search) || Contains(Section, search) || Contains(Tooltip, search);
        }
        static bool Contains(string s, string q) => !string.IsNullOrEmpty(s) && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    /// <summary>A field reached by reflection: target.a.b[2].c</summary>
    public sealed class ReflectionStudioField : StudioField
    {
        internal struct Seg { public FieldInfo field; public int index; }
        internal Seg[] Segs;

        public override object Get(Object target)
        {
            object o = target;
            for (int i = 0; i < Segs.Length && o != null; i++) o = Step(o, Segs[i]);
            return o;
        }

        public override void Set(Object target, object value)
        {
            if (target == null) return;
            SetRec(target, 0, value);
        }

        object SetRec(object container, int i, object value)
        {
            var s = Segs[i];
            if (i == Segs.Length - 1) return Put(container, s, value);
            var child = Step(container, s);
            if (child == null) return container;
            child = SetRec(child, i + 1, value);
            return Put(container, s, child);   // writes back boxed structs; harmless for classes
        }

        static object Step(object o, Seg s)
        {
            object v = s.field != null ? s.field.GetValue(o) : o;
            if (s.index < 0) return v;
            if (v is IList list) return s.index < list.Count ? list[s.index] : null;
            return null;
        }

        static object Put(object container, Seg s, object value)
        {
            if (s.index < 0) { s.field.SetValue(container, value); return container; }
            object coll = s.field != null ? s.field.GetValue(container) : container;
            if (coll is IList list && s.index < list.Count) list[s.index] = value;
            return container;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    /// <summary>A shader property on a Material asset.</summary>
    public sealed class MaterialStudioField : StudioField
    {
        public string Property;
        public override object Get(Object target)
        {
            var m = target as Material;
            if (m == null || !m.HasProperty(Property)) return null;
            switch (Kind)
            {
                case StudioFieldKind.Color: return m.GetColor(Property);
                case StudioFieldKind.Vector4: return m.GetVector(Property);
                case StudioFieldKind.Int: return m.GetInteger(Property);
                default: return m.GetFloat(Property);
            }
        }
        public override void Set(Object target, object value)
        {
            var m = target as Material;
            if (m == null || value == null) return;
            switch (Kind)
            {
                case StudioFieldKind.Color: m.SetColor(Property, (Color)value); break;
                case StudioFieldKind.Vector4: m.SetVector(Property, (Vector4)value); break;
                case StudioFieldKind.Int: m.SetInteger(Property, (int)value); break;
                default: m.SetFloat(Property, Convert.ToSingle(value, CultureInfo.InvariantCulture)); break;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    /// <summary>Builds the field list for a target type (cached) or a material.</summary>
    public static class StudioFieldBuilder
    {
        const int MaxDepth = 5;
        const int MaxListItems = 64;
        static readonly Dictionary<(Object, string), List<StudioField>> Cache = new Dictionary<(Object, string), List<StudioField>>();

        static readonly Regex AmountName = new Regex(
            "(intensity|strength|amount|opacity|brightness|bloom|glow|density|gain|volume|exaggerat|shake|flicker|emission|boost|multiplier|mul$|chance|peak|wobble|jitter)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex NotAmountName = new Regex(
            "(seconds|duration|time|speed|distance|radius|meters|metres|km|deg|angle|size|count|layer|index|id$|threshold|min|max|range|scale)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static void ClearCache() => Cache.Clear();

        /// <summary>Fields of <paramref name="target"/> under <paramref name="memberPath"/> ("" = whole object).
        /// Ranges for unranged numbers are derived from the value at first build.</summary>
        public static List<StudioField> Build(Object target, string memberPath, ICollection<string> excludeTopLevel)
        {
            if (target == null) return new List<StudioField>();
            if (target is Material mat) return BuildMaterial(mat);
            var key = (target, memberPath ?? "");
            if (Cache.TryGetValue(key, out var cached)) return cached;

            var list = new List<StudioField>();
            var prefix = new List<ReflectionStudioField.Seg>();
            Type rootType = target.GetType();
            object rootObj = target;
            string pathPrefix = "";
            string section = "";
            if (!string.IsNullOrEmpty(memberPath))
            {
                foreach (var name in memberPath.Split('.'))
                {
                    var fi = FindField(rootType, name);
                    if (fi == null) { Cache[key] = list; return list; }
                    prefix.Add(new ReflectionStudioField.Seg { field = fi, index = -1 });
                    rootObj = rootObj != null ? fi.GetValue(rootObj) : null;
                    rootType = fi.FieldType;
                    pathPrefix += name + ".";
                }
            }
            Walk(rootType, rootObj, prefix, pathPrefix, section, 0, list, excludeTopLevel, target);
            Cache[key] = list;
            return list;
        }

        static FieldInfo FindField(Type t, string name)
        {
            for (var tt = t; tt != null && tt != typeof(object); tt = tt.BaseType)
            {
                var f = tt.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }

        static IEnumerable<FieldInfo> SerializedFields(Type t)
        {
            var chain = new List<Type>();
            for (var tt = t; tt != null && tt != typeof(object) && tt != typeof(Object) && tt != typeof(ScriptableObject)
                 && tt != typeof(MonoBehaviour) && tt != typeof(Behaviour) && tt != typeof(Component); tt = tt.BaseType)
                chain.Insert(0, tt);
            foreach (var tt in chain)
                foreach (var f in tt.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsInitOnly || f.IsLiteral || f.IsNotSerialized) continue;
                    if (!f.IsPublic && Attr<SerializeField>(f) == null) continue;
                    if (Attr<HideInInspector>(f) != null || Attr<StudioHideAttribute>(f) != null) continue;
                    yield return f;
                }
        }

        static T Attr<T>(System.Reflection.FieldInfo f) where T : Attribute
        {
            var all = f.GetCustomAttributes(typeof(T), true);
            return all.Length == 0 ? null : (T)all[all.Length - 1];
        }

        static void Walk(Type type, object instance, List<ReflectionStudioField.Seg> prefix, string pathPrefix, string section,
                         int depth, List<StudioField> outList, ICollection<string> excludeTopLevel, Object root)
        {
            if (depth > MaxDepth || type == null) return;
            string header = section;
            foreach (var f in SerializedFields(type))
            {
                if (depth == 0 && excludeTopLevel != null && excludeTopLevel.Contains(f.Name)) continue;
                var h = Attr<HeaderAttribute>(f);
                if (h != null) header = string.IsNullOrEmpty(section) ? h.header : section + " / " + h.header;
                object value = instance != null ? f.GetValue(instance) : null;
                var seg = new ReflectionStudioField.Seg { field = f, index = -1 };
                string path = pathPrefix + f.Name;
                string label = Nicify(f.Name);
                var kind = KindOf(f.FieldType);
                if (kind != StudioFieldKind.Unsupported)
                {
                    outList.Add(MakeLeaf(prefix, seg, path, label, header, f, f.FieldType, kind, value));
                    continue;
                }
                var elemType = ElementType(f.FieldType);
                if (elemType != null)
                {
                    if (value is IList items)
                    {
                        var ek = KindOf(elemType);
                        string listSection = (string.IsNullOrEmpty(header) ? "" : header + " / ") + label;
                        for (int i = 0; i < items.Count && i < MaxListItems; i++)
                        {
                            var eseg = new ReflectionStudioField.Seg { field = f, index = i };
                            if (ek != StudioFieldKind.Unsupported)
                                outList.Add(MakeLeaf(prefix, eseg, path + "[" + i + "]", label + " [" + i + "]", listSection, f, elemType, ek, items[i]));
                            else if (IsRecursable(elemType) && items[i] != null)
                            {
                                var p2 = new List<ReflectionStudioField.Seg>(prefix) { eseg };
                                Walk(elemType, items[i], p2, path + "[" + i + "].", listSection + " [" + ElementLabel(items[i], i) + "]", depth + 1, outList, null, root);
                            }
                        }
                    }
                    continue;
                }
                if (IsRecursable(f.FieldType) && value != null)
                {
                    var p2 = new List<ReflectionStudioField.Seg>(prefix) { seg };
                    string sub = string.IsNullOrEmpty(header) ? label : header + " / " + label;
                    if (depth == 0 && h == null) sub = label;
                    Walk(f.FieldType, value, p2, path + ".", sub, depth + 1, outList, null, root);
                }
            }
        }

        static string ElementLabel(object item, int i)
        {
            foreach (var n in new[] { "id", "name", "bodyId", "displayName", "label" })
            {
                var fi = item.GetType().GetField(n, BindingFlags.Instance | BindingFlags.Public);
                if (fi != null && fi.FieldType == typeof(string)) { var s = fi.GetValue(item) as string; if (!string.IsNullOrEmpty(s)) return s; }
            }
            return i.ToString(CultureInfo.InvariantCulture);
        }

        static StudioField MakeLeaf(List<ReflectionStudioField.Seg> prefix, ReflectionStudioField.Seg seg, string path, string label,
                                    string section, FieldInfo f, Type valueType, StudioFieldKind kind, object value)
        {
            var segs = new List<ReflectionStudioField.Seg>(prefix) { seg };
            var sf = new ReflectionStudioField
            {
                Segs = segs.ToArray(), Path = path, Label = label, Section = string.IsNullOrEmpty(section) ? "General" : section,
                Kind = kind, ValueType = valueType,
                Tooltip = Attr<TooltipAttribute>(f)?.tooltip,
            };
            var cu = Attr<ColorUsageAttribute>(f);
            sf.Hdr = cu != null && cu.hdr;
            var minA = Attr<MinAttribute>(f);
            if (minA != null) sf.HardMin = minA.min;
            sf.IsAmount = kind == StudioFieldKind.Float &&
                          (Attr<StudioAmountAttribute>(f) != null || (AmountName.IsMatch(f.Name) && !NotAmountName.IsMatch(f.Name)));
            if (kind == StudioFieldKind.Float || kind == StudioFieldKind.Int)
            {
                float cur = 0f;
                try { if (value != null) cur = Convert.ToSingle(value, CultureInfo.InvariantCulture); } catch { cur = 0f; }
                var r = Attr<RangeAttribute>(f);
                var sr = Attr<StudioRangeAttribute>(f);
                ComputeRanges(sf, r, sr, cur);
            }
            return sf;
        }

        /// <summary>Normal range = [Range] (or derived from the current value); Extreme = [StudioRange] or a wide automatic range.</summary>
        internal static void ComputeRanges(StudioField sf, RangeAttribute r, StudioRangeAttribute sr, float cur)
        {
            sf.HasRange = true;
            if (sr != null) { sf.Min = sr.min; sf.Max = sr.max; sf.ExtremeMin = sr.extremeMin; sf.ExtremeMax = sr.extremeMax; return; }
            if (r != null)
            {
                sf.Min = r.min; sf.Max = r.max;
                float span = Mathf.Max(1e-4f, r.max - r.min);
                sf.ExtremeMin = r.min < 0f ? r.min * 4f : (r.min > 0f ? r.min * 0.1f : 0f);
                sf.ExtremeMax = r.max > 0f ? r.max * 4f : r.max + span * 3f;
                return;
            }
            float baseV = Mathf.Abs(cur);
            if (sf.HardMin.HasValue) baseV = Mathf.Max(baseV, Mathf.Abs(sf.HardMin.Value));
            if (baseV < 1e-4f) baseV = 1f;
            float lo = sf.HardMin ?? (cur < 0f ? -baseV * 2f : 0f);
            sf.Min = lo; sf.Max = Mathf.Max(lo + 1e-3f, baseV * 2f);
            sf.ExtremeMin = sf.HardMin ?? (cur < 0f ? -baseV * 10f : 0f);
            sf.ExtremeMax = Mathf.Max(sf.ExtremeMin + 1e-3f, baseV * 10f);
        }

        static bool IsRecursable(Type t)
        {
            if (t == null || t.IsPrimitive || t.IsEnum || t == typeof(string)) return false;
            if (typeof(Object).IsAssignableFrom(t)) return false;
            if (t.IsArray || (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))) return false;
            return t.GetCustomAttribute<SerializableAttribute>() != null || (t.IsValueType && t.Namespace != null && t.Namespace.StartsWith("DMI"));
        }

        static Type ElementType(Type t)
        {
            if (t.IsArray && t.GetArrayRank() == 1) return t.GetElementType();
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) return t.GetGenericArguments()[0];
            return null;
        }

        public static StudioFieldKind KindOf(Type t)
        {
            if (t == typeof(float) || t == typeof(double)) return StudioFieldKind.Float;
            if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(uint)) return StudioFieldKind.Int;
            if (t == typeof(bool)) return StudioFieldKind.Bool;
            if (t.IsEnum) return StudioFieldKind.Enum;
            if (t == typeof(string)) return StudioFieldKind.String;
            if (t == typeof(Color)) return StudioFieldKind.Color;
            if (t == typeof(Vector2)) return StudioFieldKind.Vector2;
            if (t == typeof(Vector3)) return StudioFieldKind.Vector3;
            if (t == typeof(Vector4)) return StudioFieldKind.Vector4;
            if (t == typeof(Vector2Int)) return StudioFieldKind.Vector2Int;
            if (t == typeof(Vector3Int)) return StudioFieldKind.Vector3Int;
            if (t == typeof(AnimationCurve)) return StudioFieldKind.Curve;
            if (t == typeof(LayerMask)) return StudioFieldKind.LayerMask;
            if (typeof(Object).IsAssignableFrom(t)) return StudioFieldKind.ObjectRef;
            return StudioFieldKind.Unsupported;
        }

        public static string Nicify(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            if (name.StartsWith("m_")) name = name.Substring(2);
            name = name.TrimStart('_');
            var sb = new System.Text.StringBuilder(name.Length + 8);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (i == 0) { sb.Append(char.ToUpperInvariant(c)); continue; }
                bool split = (char.IsUpper(c) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1]))))
                             || (char.IsDigit(c) && !char.IsDigit(name[i - 1]));
                if (split) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ---- materials ------------------------------------------------------------------------------------------
        static List<StudioField> BuildMaterial(Material m)
        {
            var list = new List<StudioField>();
            var sh = m.shader;
            if (sh == null) return list;
            string section = "Material";
            int n = sh.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                foreach (var a in sh.GetPropertyAttributes(i))
                    if (a.StartsWith("Header(", StringComparison.Ordinal)) section = a.Substring(7).TrimEnd(')');
                var flags = sh.GetPropertyFlags(i);
                if ((flags & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) != 0) continue;
                var type = sh.GetPropertyType(i);
                string prop = sh.GetPropertyName(i);
                var f = new MaterialStudioField
                {
                    Property = prop, Path = "mat:" + prop, Label = sh.GetPropertyDescription(i), Section = section,
                    Tooltip = prop,
                    Hdr = (flags & UnityEngine.Rendering.ShaderPropertyFlags.HDR) != 0,
                };
                switch (type)
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color: f.Kind = StudioFieldKind.Color; f.ValueType = typeof(Color); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector: f.Kind = StudioFieldKind.Vector4; f.ValueType = typeof(Vector4); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Int: f.Kind = StudioFieldKind.Int; f.ValueType = typeof(int); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                    case UnityEngine.Rendering.ShaderPropertyType.Float: f.Kind = StudioFieldKind.Float; f.ValueType = typeof(float); break;
                    default: continue; // textures are not tuned here
                }
                if (f.Kind == StudioFieldKind.Float || f.Kind == StudioFieldKind.Int)
                {
                    RangeAttribute r = null;
                    if (type == UnityEngine.Rendering.ShaderPropertyType.Range) { var lim = sh.GetPropertyRangeLimits(i); r = new RangeAttribute(lim.x, lim.y); }
                    float cur = m.HasProperty(prop) ? (f.Kind == StudioFieldKind.Int ? m.GetInteger(prop) : m.GetFloat(prop)) : 0f;
                    ComputeRanges(f, r, null, cur);
                    f.IsAmount = f.Kind == StudioFieldKind.Float && AmountName.IsMatch(prop) && !NotAmountName.IsMatch(prop);
                }
                list.Add(f);
            }
            return list;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    /// <summary>Invariant text encoding for preset / snapshot / override values.</summary>
    public static class StudioValueCodec
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Encode(object v)
        {
            switch (v)
            {
                case null: return null;
                case float f: return f.ToString("R", Inv);
                case double d: return d.ToString("R", Inv);
                case bool b: return b ? "1" : "0";
                case Enum e: return Convert.ToInt64(e, Inv).ToString(Inv);
                case string s: return s;
                case Color c: return J(c.r, c.g, c.b, c.a);
                case Vector2 a: return J(a.x, a.y);
                case Vector3 a: return J(a.x, a.y, a.z);
                case Vector4 a: return J(a.x, a.y, a.z, a.w);
                case Vector2Int a: return a.x.ToString(Inv) + "," + a.y.ToString(Inv);
                case Vector3Int a: return a.x.ToString(Inv) + "," + a.y.ToString(Inv) + "," + a.z.ToString(Inv);
                case LayerMask m: return m.value.ToString(Inv);
                case IConvertible conv: return conv.ToString(Inv);
                default: return null;
            }
        }

        static string J(params float[] xs)
        {
            var parts = new string[xs.Length];
            for (int i = 0; i < xs.Length; i++) parts[i] = xs[i].ToString("R", Inv);
            return string.Join(",", parts);
        }

        static float[] F(string s, int n)
        {
            var p = s.Split(',');
            if (p.Length < n) return null;
            var r = new float[n];
            for (int i = 0; i < n; i++) if (!float.TryParse(p[i], NumberStyles.Float, Inv, out r[i])) return null;
            return r;
        }

        public static bool TryDecode(string s, Type t, out object value)
        {
            value = null;
            if (s == null || t == null) return false;
            try
            {
                if (t == typeof(float)) { if (!float.TryParse(s, NumberStyles.Float, Inv, out var f)) return false; value = f; return true; }
                if (t == typeof(double)) { if (!double.TryParse(s, NumberStyles.Float, Inv, out var d)) return false; value = d; return true; }
                if (t == typeof(bool)) { value = s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase); return true; }
                if (t.IsEnum) { value = Enum.ToObject(t, long.Parse(s, Inv)); return true; }
                if (t == typeof(string)) { value = s; return true; }
                if (t == typeof(Color)) { var a = F(s, 4); if (a == null) return false; value = new Color(a[0], a[1], a[2], a[3]); return true; }
                if (t == typeof(Vector2)) { var a = F(s, 2); if (a == null) return false; value = new Vector2(a[0], a[1]); return true; }
                if (t == typeof(Vector3)) { var a = F(s, 3); if (a == null) return false; value = new Vector3(a[0], a[1], a[2]); return true; }
                if (t == typeof(Vector4)) { var a = F(s, 4); if (a == null) return false; value = new Vector4(a[0], a[1], a[2], a[3]); return true; }
                if (t == typeof(Vector2Int)) { var a = F(s, 2); if (a == null) return false; value = new Vector2Int((int)a[0], (int)a[1]); return true; }
                if (t == typeof(Vector3Int)) { var a = F(s, 3); if (a == null) return false; value = new Vector3Int((int)a[0], (int)a[1], (int)a[2]); return true; }
                if (t == typeof(LayerMask)) { LayerMask m = int.Parse(s, Inv); value = m; return true; }
                if (typeof(IConvertible).IsAssignableFrom(t)) { value = Convert.ChangeType(s, t, Inv); return true; }
            }
            catch (Exception) { return false; }
            return false;
        }
    }
}
