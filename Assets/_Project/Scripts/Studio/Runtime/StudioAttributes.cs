using System;

namespace DMI.Xenoarch.Studio
{
    /// <summary>
    /// Optional ranges for Xenoarch Studio. Normal = the slider range shown by default; Extreme = the slider range when
    /// "Wide ranges" is on. Typed values are never clamped to either (only [Min] is respected).
    /// Fields without this attribute use their [Range] as Normal and an automatic Extreme range.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class StudioRangeAttribute : Attribute
    {
        public readonly float min, max, extremeMin, extremeMax;
        public StudioRangeAttribute(float min, float max, float extremeMin, float extremeMax)
        { this.min = min; this.max = max; this.extremeMin = extremeMin; this.extremeMax = extremeMax; }
    }

    /// <summary>Hide a field from Xenoarch Studio (it stays in the Inspector).</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class StudioHideAttribute : Attribute { }

    /// <summary>Marks a float as an "amount" (intensity-like) so the Subtle / Extreme presets scale it.</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class StudioAmountAttribute : Attribute { }
}
