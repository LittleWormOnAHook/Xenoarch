using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Economy;

namespace DMI.Xenoarch.Crafting
{
    /// <summary>One missing ingredient a trader sells: cheapest vendor the player can buy from (rank, unique rules).</summary>
    public sealed class ComponentOffer
    {
        public string itemId, vendorId, vendorName;
        public int missing, unitPrice;
        public int Total => missing * unitPrice;
    }

    /// <summary>
    /// Phase 2 M4 "trader components": quotes the missing ingredients of a recipe from vendor stock (same price, rank and
    /// unique rules as the vendor terminal) and buys them in one go. Remote order: the crafting screen can offer
    /// "Buy missing parts" without visiting the trade hub. Items go to the backpack, then crates.
    /// </summary>
    public static class ComponentTrader
    {
        public static List<ComponentOffer> Quote(GameSession s, CraftRecipe r, IEnumerable<VendorDefinition> vendors = null)
        {
            var list = new List<ComponentOffer>();
            if (s == null || r == null || s.Stock == null || s.Economy == null) return list;
            var all = vendors ?? VendorDefinition.All();
            foreach (var ing in r.ingredients)
            {
                int missing = ing.count - s.Stock.Count(ing.itemId);
                if (missing <= 0) continue;
                ComponentOffer best = null;
                foreach (var v in all)
                {
                    if (v == null || v.stock == null) continue;
                    foreach (var st in v.stock)
                    {
                        if (st == null || st.itemId != ing.itemId || st.unique || s.Economy.Rank < st.minRank) continue;
                        if (best == null || st.price < best.unitPrice)
                            best = new ComponentOffer { itemId = ing.itemId, vendorId = v.Id, vendorName = v.displayName, missing = missing, unitPrice = st.price };
                    }
                }
                if (best != null) list.Add(best);
            }
            return list;
        }

        public static int Total(List<ComponentOffer> offers) { int t = 0; if (offers != null) foreach (var o in offers) t += o.Total; return t; }

        /// <summary>Buys every offer (all or nothing: credits and space are checked first). Null = done, else the reason.</summary>
        public static string Buy(GameSession s, List<ComponentOffer> offers)
        {
            if (s == null || offers == null || offers.Count == 0) return "Nothing to buy";
            int total = Total(offers);
            if (!s.Economy.CanAfford(total)) return $"Needs {total} credits (have {s.Economy.Credits})";
            var snap = s.Stock.Capture();
            foreach (var o in offers)
                if (s.Stock.Add(o.itemId, o.missing) > 0) { s.Stock.Restore(snap); return "No space in backpack or crates"; }
            foreach (var o in offers) s.Economy.Spend(o.Total, "buy", o.vendorId, o.itemId, o.missing);
            return null;
        }
    }
}
