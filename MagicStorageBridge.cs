using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI4
{
    public static class MagicStorageBridge
    {
        private static bool resolved;
        private static Type heartType;
        private static Type unitType;
        private static Type craftAccessType;
        private static MethodInfo getStoredItemsMethod;
        private static MethodInfo getStorageUnitsMethod;
        private static MethodInfo resetCompactStageMethod;
        private static MethodInfo tryDepositMethod;
        private static FieldInfo unitItemsField;
        private static MethodInfo unitPostChangeMethod;
        private static MethodInfo magicUiRefreshMethod;
        private static FieldInfo stationsField;

        private static void EnsureResolved()
        {
            if (resolved)
                return;
            resolved = true;

            try
            {
                if (!ModLoader.TryGetMod("MagicStorage", out Mod ms) || ms.Code == null)
                    return;

                Assembly asm = ms.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                heartType = asm.GetType("MagicStorage.Components.TEStorageHeart");
                unitType = asm.GetType("MagicStorage.Components.TEStorageUnit");
                craftAccessType = asm.GetType("MagicStorage.Components.TECraftingAccess");
                Type magicUiType = asm.GetType("MagicStorage.Common.Systems.MagicUI");

                if (heartType != null)
                {
                    getStoredItemsMethod = heartType.GetMethod("GetStoredItems", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    getStorageUnitsMethod = heartType.GetMethod("GetStorageUnits", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    resetCompactStageMethod = heartType.GetMethod("ResetCompactStage", any, null, new Type[] { typeof(int) }, null);
                    tryDepositMethod = heartType.GetMethod("TryDeposit", BindingFlags.Public | BindingFlags.Instance, null, new Type[] { typeof(Item) }, null);
                }

                if (unitType != null)
                {
                    unitItemsField = unitType.GetField("items", any);
                    unitPostChangeMethod = unitType.GetMethod("PostChangeContents", any, null, Type.EmptyTypes, null);
                }

                if (magicUiType != null)
                {
                    magicUiRefreshMethod = magicUiType.GetMethod("SetNextCollectionsToRefresh", any, null, new Type[] { typeof(int) }, null);
                }

                if (craftAccessType != null)
                {
                    stationsField = craftAccessType.GetField("stations", BindingFlags.Public | BindingFlags.Instance);
                }
            }
            catch { }
        }

        public static TileEntity FindStorageHeart()
        {
            EnsureResolved();
            if (heartType == null)
                return null;

            TileEntity best = null;
            int bestCount = -1;
            foreach (TileEntity te in TileEntity.ByID.Values)
            {
                if (te != null && heartType.IsInstanceOfType(te))
                {
                    int cnt = 0;
                    if (getStoredItemsMethod != null)
                    {
                        var items = getStoredItemsMethod.Invoke(te, null) as IEnumerable<Item>;
                        if (items != null)
                        {
                            foreach (Item it in items)
                                if (it != null && !it.IsAir) cnt++;
                        }
                    }
                    if (cnt > bestCount)
                    {
                        bestCount = cnt;
                        best = te;
                    }
                }
            }
            return best;
        }

        public static Dictionary<int, int> GetUnfavoritedItemCounts(TileEntity heart)
        {
            var counts = new Dictionary<int, int>();
            if (heart == null || getStoredItemsMethod == null)
                return counts;

            try
            {
                var items = getStoredItemsMethod.Invoke(heart, null) as IEnumerable<Item>;
                if (items == null)
                    return counts;

                foreach (Item it in items)
                {
                    if (it == null || it.IsAir || it.stack <= 0 || it.favorited)
                        continue;
                    if (counts.TryGetValue(it.type, out int existing))
                        counts[it.type] = existing + it.stack;
                    else
                        counts[it.type] = it.stack;
                }
            }
            catch { }
            return counts;
        }

        public static HashSet<int> GetAvailableStationTiles(TileEntity heart)
        {
            var tiles = new HashSet<int>();
            EnsureResolved();
            try
            {
                if (craftAccessType != null && stationsField != null)
                {
                    foreach (TileEntity te in TileEntity.ByID.Values)
                    {
                        if (te == null || !craftAccessType.IsInstanceOfType(te))
                            continue;
                        var stList = stationsField.GetValue(te) as List<Item>;
                        if (stList == null)
                            continue;
                        foreach (Item st in stList)
                        {
                            if (st == null || st.IsAir)
                                continue;
                            if (st.createTile >= 0)
                                AddTileWithAdj(tiles, st.createTile);
                        }
                    }
                }

                if (heart != null)
                {
                    int hx = heart.Position.X;
                    int hy = heart.Position.Y;
                    for (int x = Math.Max(10, hx - 20); x <= Math.Min(Main.maxTilesX - 10, hx + 20); x++)
                    {
                        for (int y = Math.Max(10, hy - 14); y <= Math.Min(Main.maxTilesY - 10, hy + 14); y++)
                        {
                            Tile t = Framing.GetTileSafely(x, y);
                            if (t.HasTile)
                                AddTileWithAdj(tiles, t.TileType);
                        }
                    }
                }
            }
            catch { }
            return tiles;
        }

        private static void AddTileWithAdj(HashSet<int> tiles, int tileType)
        {
            tiles.Add(tileType);
            if (tileType == TileID.MythrilAnvil) tiles.Add(TileID.Anvils);
            if (tileType == TileID.Hellforge) tiles.Add(TileID.Furnaces);
            if (tileType == TileID.AdamantiteForge) { tiles.Add(TileID.Hellforge); tiles.Add(TileID.Furnaces); }
            if (tileType == TileID.HeavyWorkBench) tiles.Add(TileID.WorkBenches);
            if (tileType == TileID.TinkerersWorkbench) tiles.Add(TileID.WorkBenches);
            if (tileType == TileID.AlchemyTable) tiles.Add(TileID.Bottles);
            if (tileType == TileID.BewitchingTable) tiles.Add(TileID.Tables);
            try
            {
                ModTile mt = TileLoader.GetTile(tileType);
                if (mt != null && mt.AdjTiles != null)
                {
                    foreach (int adj in mt.AdjTiles)
                        tiles.Add(adj);
                }
            }
            catch { }
        }

        public static bool DepositItem(TileEntity heart, Item item, out Item remainder)
        {
            remainder = item != null ? item.Clone() : null;
            if (heart == null || tryDepositMethod == null || item == null || item.IsAir || item.stack <= 0)
                return false;
            try
            {
                Item copy = item.Clone();
                tryDepositMethod.Invoke(heart, new object[] { copy });
                remainder = copy;
                return copy.IsAir || copy.stack <= 0;
            }
            catch
            {
                return false;
            }
        }

        // Safely deposits into Magic Storage and drops ANY undeposited remainder onto Kirito so gear is NEVER lost!
        public static bool DepositOrDrop(TileEntity heart, Item item, Player fallbackOwner)
        {
            if (item == null || item.IsAir || item.stack <= 0)
                return true;

            Item rem = null;
            if (heart != null && DepositItem(heart, item, out rem))
                return true;

            Item toDrop = (heart != null && rem != null) ? rem : item;
            if (toDrop != null && !toDrop.IsAir && toDrop.stack > 0 && fallbackOwner != null && fallbackOwner.active)
                fallbackOwner.QuickSpawnItem(fallbackOwner.GetSource_Misc("CalamityGuildAI"), toDrop, toDrop.stack);
            return false;
        }

        // P0 FIX: Strictly unfavorited + prefix-aware withdrawal!
        // Preserves exact modifier (Ruthless, Warding, Menacing, Unreal, Mythical, etc.) and NEVER steals from favorited stacks.
        public static Item WithdrawExact(TileEntity heart, int itemType, int count)
        {
            EnsureResolved();
            if (heart == null || itemType <= 0 || count <= 0 || getStorageUnitsMethod == null || unitItemsField == null)
                return null;

            try
            {
                var units = getStorageUnitsMethod.Invoke(heart, null) as IEnumerable;
                if (units == null)
                    return null;

                // Single-item equipment grab: pick the highest-value (best prefixed!) unfavorited copy
                if (count == 1)
                {
                    object bestUnit = null;
                    List<Item> bestList = null;
                    int bestIdx = -1;
                    int bestVal = -1;

                    foreach (object unit in units)
                    {
                        if (unit == null) continue;
                        var items = unitItemsField.GetValue(unit) as List<Item>;
                        if (items == null) continue;
                        for (int i = 0; i < items.Count; i++)
                        {
                            Item it = items[i];
                            if (it == null || it.IsAir || it.stack <= 0 || it.favorited || it.type != itemType)
                                continue;
                            int scoreVal = it.value + (it.prefix > 0 ? 50000 : 0);
                            if (scoreVal > bestVal)
                            {
                                bestVal = scoreVal;
                                bestUnit = unit;
                                bestList = items;
                                bestIdx = i;
                            }
                        }
                    }

                    if (bestUnit == null || bestList == null || bestIdx < 0)
                        return null;

                    Item match = bestList[bestIdx];
                    Item taken = match.Clone();
                    taken.stack = 1;
                    taken.favorited = false;

                    match.stack--;
                    if (match.stack <= 0)
                        bestList.RemoveAt(bestIdx);

                    NotifyStorageChanged(heart, bestUnit, itemType);
                    return taken;
                }

                // Multi-item material/potion/ammo grab: verify total strictly unfavorited count first
                int totalAvail = 0;
                var unitSnapshots = new List<KeyValuePair<object, List<Item>>>();
                foreach (object unit in units)
                {
                    if (unit == null) continue;
                    var items = unitItemsField.GetValue(unit) as List<Item>;
                    if (items == null) continue;
                    unitSnapshots.Add(new KeyValuePair<object, List<Item>>(unit, items));
                    for (int i = 0; i < items.Count; i++)
                    {
                        Item it = items[i];
                        if (it != null && !it.IsAir && !it.favorited && it.type == itemType && it.stack > 0)
                            totalAvail += it.stack;
                    }
                }

                if (totalAvail < count)
                    return null;

                int remainingNeed = count;
                Item result = null;
                var touchedUnits = new HashSet<object>();

                for (int u = 0; u < unitSnapshots.Count && remainingNeed > 0; u++)
                {
                    object unit = unitSnapshots[u].Key;
                    List<Item> items = unitSnapshots[u].Value;
                    for (int i = items.Count - 1; i >= 0 && remainingNeed > 0; i--)
                    {
                        Item it = items[i];
                        if (it == null || it.IsAir || it.favorited || it.type != itemType || it.stack <= 0)
                            continue;

                        int take = Math.Min(it.stack, remainingNeed);
                        if (result == null)
                        {
                            result = it.Clone();
                            result.stack = take;
                            result.favorited = false;
                        }
                        else
                        {
                            result.stack += take;
                        }

                        it.stack -= take;
                        remainingNeed -= take;
                        if (it.stack <= 0)
                            items.RemoveAt(i);
                        touchedUnits.Add(unit);
                    }
                }

                foreach (object unit in touchedUnits)
                    NotifyStorageChanged(heart, unit, itemType);

                return result;
            }
            catch { }
            return null;
        }

        private static void NotifyStorageChanged(TileEntity heart, object unit, int itemType)
        {
            try { unitPostChangeMethod?.Invoke(unit, null); } catch { }
            try { resetCompactStageMethod?.Invoke(heart, new object[] { 0 }); } catch { }
            try { magicUiRefreshMethod?.Invoke(null, new object[] { itemType }); } catch { }
        }

        public static bool CanCraftFromStorage(int targetItemType, Dictionary<int, int> counts, HashSet<int> stationTiles)
        {
            if (targetItemType <= 0 || counts == null || stationTiles == null)
                return false;

            var sim = new Dictionary<int, int>(counts);
            return CanCraftInternal(targetItemType, 1, sim, stationTiles, 1);
        }

        private static bool CanCraftInternal(int targetItemType, int neededQty, Dictionary<int, int> remaining, HashSet<int> stationTiles, int depth)
        {
            try
            {
                for (int r = 0; r < Recipe.numRecipes; r++)
                {
                    Recipe rec = Main.recipe[r];
                    if (rec == null || rec.Disabled || rec.createItem == null || rec.createItem.type != targetItemType)
                        continue;

                    if (!HasRequiredStationsAndConditions(rec, stationTiles))
                        continue;

                    int outPerCraft = Math.Max(1, rec.createItem.stack);
                    int crafts = (neededQty + outPerCraft - 1) / outPerCraft;

                    var trial = new Dictionary<int, int>(remaining);
                    bool matsOk = true;

                    foreach (Item ing in rec.requiredItem)
                    {
                        if (ing == null || ing.IsAir || ing.stack <= 0)
                            continue;
                        if (!TryReserveIngredient(rec, ing.type, ing.stack * crafts, trial, stationTiles, depth))
                        {
                            matsOk = false;
                            break;
                        }
                    }

                    if (matsOk)
                    {
                        remaining.Clear();
                        foreach (var kv in trial) remaining[kv.Key] = kv.Value;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool TryReserveIngredient(Recipe rec, int ingType, int reqAmt, Dictionary<int, int> remaining, HashSet<int> stationTiles, int depth)
        {
            int matchedType = FindMatchingIngredientType(rec, ingType, reqAmt, remaining);
            if (matchedType > 0)
            {
                remaining[matchedType] -= reqAmt;
                return true;
            }

            // 1-level auto-smelt / sub-craft (e.g., Ore -> Bars!)
            if (depth > 0)
            {
                int have = remaining.TryGetValue(ingType, out int h) ? h : 0;
                int shortfall = reqAmt - have;
                if (shortfall > 0 && CanCraftInternal(ingType, shortfall, remaining, stationTiles, depth - 1))
                {
                    if (have > 0)
                        remaining[ingType] = Math.Max(0, (remaining.TryGetValue(ingType, out int cur) ? cur : 0) - have);
                    return true;
                }
            }
            return false;
        }

        private static bool HasRequiredStationsAndConditions(Recipe rec, HashSet<int> stationTiles)
        {
            foreach (int reqTile in rec.requiredTile)
            {
                if (reqTile >= 0 && !stationTiles.Contains(reqTile))
                    return false;
            }
            if (rec.Conditions != null && rec.Conditions.Count > 0)
            {
                foreach (Condition cond in rec.Conditions)
                {
                    if (cond == null) continue;
                    // Allow basic Water/Honey/Lava conditions if a Sink/AlchemyTable/CrystalBall is near, otherwise check live condition
                    if (cond == Condition.NearWater && (stationTiles.Contains(TileID.Sinks) || stationTiles.Contains(TileID.AlchemyTable)))
                        continue;
                    if (!cond.IsMet())
                        return false;
                }
            }
            return true;
        }

        public static Item TryCraftFromStorage(TileEntity heart, int targetItemType, Dictionary<int, int> counts, HashSet<int> stationTiles)
        {
            return TryCraftInternal(heart, targetItemType, 1, counts, stationTiles, 1);
        }

        private static Item TryCraftInternal(TileEntity heart, int targetItemType, int neededQty, Dictionary<int, int> counts, HashSet<int> stationTiles, int depth)
        {
            if (heart == null || targetItemType <= 0 || counts == null || stationTiles == null)
                return null;

            try
            {
                for (int r = 0; r < Recipe.numRecipes; r++)
                {
                    Recipe rec = Main.recipe[r];
                    if (rec == null || rec.Disabled || rec.createItem == null || rec.createItem.type != targetItemType)
                        continue;

                    if (!HasRequiredStationsAndConditions(rec, stationTiles))
                        continue;

                    int outPerCraft = Math.Max(1, rec.createItem.stack);
                    int crafts = (neededQty + outPerCraft - 1) / outPerCraft;

                    var sim = new Dictionary<int, int>(counts);
                    bool canPlan = true;
                    foreach (Item ing in rec.requiredItem)
                    {
                        if (ing == null || ing.IsAir || ing.stack <= 0)
                            continue;
                        if (!TryReserveIngredient(rec, ing.type, ing.stack * crafts, sim, stationTiles, depth))
                        {
                            canPlan = false;
                            break;
                        }
                    }
                    if (!canPlan)
                        continue;

                    // Snapshot counts so any rollback restores counts accurately!
                    var countsBackup = new Dictionary<int, int>(counts);
                    var withdrawnList = new List<Item>();
                    bool allOk = true;

                    foreach (Item ing in rec.requiredItem)
                    {
                        if (ing == null || ing.IsAir || ing.stack <= 0)
                            continue;

                        int reqAmt = ing.stack * crafts;
                        int matchedType = FindMatchingIngredientType(rec, ing.type, reqAmt, counts);
                        if (matchedType > 0)
                        {
                            Item w = WithdrawExact(heart, matchedType, reqAmt);
                            if (w == null || w.IsAir || w.stack < reqAmt) { allOk = false; break; }
                            withdrawnList.Add(w);
                            counts[matchedType] = Math.Max(0, counts[matchedType] - reqAmt);
                        }
                        else if (depth > 0)
                        {
                            int have = counts.TryGetValue(ing.type, out int h) ? h : 0;
                            int takeExisting = Math.Min(have, reqAmt);
                            if (takeExisting > 0)
                            {
                                Item w = WithdrawExact(heart, ing.type, takeExisting);
                                if (w == null || w.IsAir || w.stack < takeExisting) { allOk = false; break; }
                                withdrawnList.Add(w);
                                counts[ing.type] = Math.Max(0, counts[ing.type] - takeExisting);
                            }
                            int shortfall = reqAmt - takeExisting;
                            if (shortfall > 0)
                            {
                                Item sub = TryCraftInternal(heart, ing.type, shortfall, counts, stationTiles, depth - 1);
                                if (sub == null || sub.IsAir || sub.stack < shortfall) { allOk = false; break; }
                                if (sub.stack > shortfall)
                                {
                                    Item extra = sub.Clone();
                                    extra.stack = sub.stack - shortfall;
                                    DepositItem(heart, extra, out _);
                                    counts[ing.type] = (counts.TryGetValue(ing.type, out int cur) ? cur : 0) + extra.stack;
                                    sub.stack = shortfall;
                                }
                                withdrawnList.Add(sub);
                            }
                        }
                        else
                        {
                            allOk = false;
                            break;
                        }
                    }

                    if (!allOk)
                    {
                        foreach (Item w in withdrawnList)
                            DepositItem(heart, w, out _);
                        counts.Clear();
                        foreach (var kv in countsBackup) counts[kv.Key] = kv.Value;
                        continue;
                    }

                    Item crafted = new Item();
                    crafted.SetDefaults(targetItemType);
                    crafted.stack = Math.Max(1, outPerCraft * crafts);
                    if (depth == 1 && crafted.stack == 1)
                        crafted.Prefix(-1);
                    return crafted;
                }
            }
            catch { }
            return null;
        }

        private static int FindMatchingIngredientType(Recipe rec, int ingType, int needed, Dictionary<int, int> remaining)
        {
            if (remaining.TryGetValue(ingType, out int direct) && direct >= needed)
                return ingType;

            if (rec.acceptedGroups != null)
            {
                foreach (int groupId in rec.acceptedGroups)
                {
                    if (!RecipeGroup.recipeGroups.TryGetValue(groupId, out RecipeGroup grp))
                        continue;
                    if (grp.IconicItemId != ingType && !grp.ValidItems.Contains(ingType))
                        continue;
                    foreach (int validType in grp.ValidItems)
                    {
                        if (remaining.TryGetValue(validType, out int avail) && avail >= needed)
                            return validType;
                    }
                }
            }
            return 0;
        }

        // === v3.1 Coin Economy Helpers (Strictly Unfavorited, Exact Change Deposit) ===
        public static long GetTotalUnfavoritedCopper(TileEntity heart)
        {
            var counts = GetUnfavoritedItemCounts(heart);
            long total = 0L;
            if (counts.TryGetValue(ItemID.CopperCoin, out int c)) total += c;
            if (counts.TryGetValue(ItemID.SilverCoin, out int s)) total += s * 100L;
            if (counts.TryGetValue(ItemID.GoldCoin, out int g)) total += g * 10000L;
            if (counts.TryGetValue(ItemID.PlatinumCoin, out int p)) total += p * 1000000L;
            return total;
        }

        public static void DepositCopperCoins(TileEntity heart, long copperAmount, Player fallbackOwner)
        {
            if (copperAmount <= 0)
                return;

            long plat = copperAmount / 1000000L; copperAmount %= 1000000L;
            long gold = copperAmount / 10000L; copperAmount %= 10000L;
            long silv = copperAmount / 100L; copperAmount %= 100L;
            long copp = copperAmount;

            DepositCoinStack(heart, ItemID.PlatinumCoin, (int)plat, fallbackOwner);
            DepositCoinStack(heart, ItemID.GoldCoin, (int)gold, fallbackOwner);
            DepositCoinStack(heart, ItemID.SilverCoin, (int)silv, fallbackOwner);
            DepositCoinStack(heart, ItemID.CopperCoin, (int)copp, fallbackOwner);
        }

        private static void DepositCoinStack(TileEntity heart, int coinType, int count, Player fallbackOwner)
        {
            while (count > 0)
            {
                Item coin = new Item();
                coin.SetDefaults(coinType);
                int chunk = Math.Min(count, Math.Max(1, coin.maxStack));
                coin.stack = chunk;
                DepositOrDrop(heart, coin, fallbackOwner);
                count -= chunk;
            }
        }

        public static bool TrySpendUnfavoritedCoins(TileEntity heart, long copperCost, long reserveCopper, Player fallbackOwner)
        {
            if (heart == null || copperCost <= 0)
                return false;

            var counts = GetUnfavoritedItemCounts(heart);
            int cHave = counts.TryGetValue(ItemID.CopperCoin, out int cv) ? cv : 0;
            int sHave = counts.TryGetValue(ItemID.SilverCoin, out int sv) ? sv : 0;
            int gHave = counts.TryGetValue(ItemID.GoldCoin, out int gv) ? gv : 0;
            int pHave = counts.TryGetValue(ItemID.PlatinumCoin, out int pv) ? pv : 0;

            long totalHave = cHave + sHave * 100L + gHave * 10000L + pHave * 1000000L;
            if (totalHave - copperCost < reserveCopper)
                return false;

            // Withdraw minimal unfavorited coins from lowest denomination upward until >= copperCost
            int[] coinIds = new int[] { ItemID.CopperCoin, ItemID.SilverCoin, ItemID.GoldCoin, ItemID.PlatinumCoin };
            long[] coinVals = new long[] { 1L, 100L, 10000L, 1000000L };
            int[] coinHave = new int[] { cHave, sHave, gHave, pHave };

            long collected = 0L;
            var withdrawn = new List<Item>();

            for (int i = 0; i < 4 && collected < copperCost; i++)
            {
                if (coinHave[i] <= 0)
                    continue;
                long remain = copperCost - collected;
                long needCount = (remain + coinVals[i] - 1L) / coinVals[i];
                int take = (int)Math.Min(coinHave[i], needCount);
                if (take <= 0)
                    continue;

                Item w = WithdrawExact(heart, coinIds[i], take);
                if (w != null && !w.IsAir && w.stack > 0)
                {
                    withdrawn.Add(w);
                    collected += w.stack * coinVals[i];
                }
            }

            if (collected < copperCost)
            {
                foreach (Item w in withdrawn)
                    DepositOrDrop(heart, w, fallbackOwner);
                return false;
            }

            long change = collected - copperCost;
            if (change > 0)
                DepositCopperCoins(heart, change, fallbackOwner);

            return true;
        }
    }
}
