using System;
using System.Collections.Generic;
using DMI.Xenoarch.Save;
using UnityEngine;

namespace DMI.Xenoarch.Crafting
{
    [Serializable]
    public sealed class CraftingProgressState
    {
        public int xp;
        /// <summary>Recipe ids crafted at least once (tree parents).</summary>
        public List<string> crafted = new List<string>();
        /// <summary>Recipe ids pinned into the objective tracker (max <see cref="CraftingProgress.MaxPins"/>).</summary>
        public List<string> pinned = new List<string>();
    }

    /// <summary>
    /// Phase 2 M4: crafting level (XP from completed crafts), crafted-recipe record and recipe pins. Save key
    /// "crafting.progress" (new key, no migration). Older saves: on load, every installed upgrade counts as crafted
    /// and its XP is credited (idempotent), so existing progress is not locked away.
    /// </summary>
    public sealed class CraftingProgress
    {
        public const string Key = "crafting.progress";
        public const int MaxPins = 2;
        /// <summary>XP needed for level 1..5 (index = level - 1).</summary>
        public static readonly int[] LevelXp = { 0, 40, 120, 260, 480 };
        public static int MaxLevel => LevelXp.Length;

        public CraftingProgressState State { get; private set; } = new CraftingProgressState();
        public event Action Changed;
        /// <summary>(new level) when a craft raises the crafting level.</summary>
        public event Action<int> LevelUp;

        readonly CraftingService _crafting;

        public CraftingProgress(CraftingService crafting, SaveService saves)
        {
            _crafting = crafting;
            saves?.Register(new JsonStateSection<CraftingProgressState>(Key, 41, () => State, s =>
            {
                State = s ?? new CraftingProgressState();
                if (State.crafted == null) State.crafted = new List<string>();
                if (State.pinned == null) State.pinned = new List<string>();
                Changed?.Invoke();
            }));
            if (saves != null) saves.Loaded += _ => BackFill();
            if (_crafting != null)
            {
                _crafting.Crafted += OnCrafted;
                _crafting.CraftLevel = () => Level;
                _crafting.HasCrafted = HasCrafted;
            }
        }

        public int Xp => State.xp;
        public int Level => LevelFor(State.xp);
        public static int LevelFor(int xp) { int l = 1; for (int i = 1; i < LevelXp.Length; i++) if (xp >= LevelXp[i]) l = i + 1; return l; }
        /// <summary>XP at which the next level starts (-1 at max level).</summary>
        public int NextLevelXp => Level >= MaxLevel ? -1 : LevelXp[Level];
        public float Progress01 { get { if (Level >= MaxLevel) return 1f; int a = LevelXp[Level - 1], b = LevelXp[Level]; return Mathf.Clamp01((State.xp - a) / (float)Mathf.Max(1, b - a)); } }
        public bool HasCrafted(string recipeId) => !string.IsNullOrEmpty(recipeId) && State.crafted.Contains(recipeId);

        void OnCrafted(CraftRecipe r)
        {
            if (r == null) return;
            int before = Level;
            State.xp += r.Xp;
            if (!State.crafted.Contains(r.Id)) State.crafted.Add(r.Id);
            if (State.pinned.Remove(r.Id)) { } // a pin is done once the thing is made / installed
            Changed?.Invoke();
            if (Level > before) LevelUp?.Invoke(Level);
        }

        /// <summary>Installed upgrades count as crafted, with their XP (older saves, vendor-bought upgrades). Idempotent.</summary>
        public int BackFill()
        {
            if (_crafting == null) return 0;
            int n = 0;
            foreach (var r in _crafting.Recipes)
            {
                if (r == null || !r.IsUpgrade || State.crafted.Contains(r.Id) || _crafting.UpgradeLevel(r.upgradeId) < r.upgradeLevel) continue;
                State.crafted.Add(r.Id); State.xp += r.Xp; n++;
            }
            if (n > 0) Changed?.Invoke();
            return n;
        }

        public bool IsPinned(string recipeId) => State.pinned.Contains(recipeId);

        public bool Pin(string recipeId)
        {
            if (string.IsNullOrEmpty(recipeId) || State.pinned.Contains(recipeId) || State.pinned.Count >= MaxPins) return false;
            var r = _crafting?.Find(recipeId);
            if (r == null || !_crafting.Revealed(r)) return false; // "?" nodes cannot be pinned
            State.pinned.Add(recipeId); Changed?.Invoke(); return true;
        }

        public bool Unpin(string recipeId) { bool ok = State.pinned.Remove(recipeId); if (ok) Changed?.Invoke(); return ok; }

        /// <summary>DEV / Test All: max level.</summary>
        public void UnlockAll() { State.xp = Mathf.Max(State.xp, LevelXp[LevelXp.Length - 1]); Changed?.Invoke(); }
    }
}
