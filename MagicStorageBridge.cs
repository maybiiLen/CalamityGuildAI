using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI13
{
    public sealed class CraftingContext
    {
        public HashSet<int> Tiles = new HashSet<int>();
        public bool NearWater;
        public bool NearLava;
        public bool NearHoney;
        public bool NearSnow;
    }

    public sealed class CraftPlan
    {
        public int TargetItemType;
        public int TargetQuantity = 1;
        public bool UsesEquippedItem;
        public int EquippedItemType;
        public Dictionary<int, int> StorageToWithdraw = new Dictionary<int, int>();
        public Dictionary<int, int> ShopToBuy = new Dictionary<int, int>();
        public Dictionary<int, int> SurplusToDeposit = new Dictionary<int, int>();
        public long TotalShopCopper;
        public long CoinIngredientCopper;
        public int SubCraftSteps;
        public bool IsDirectNpcBuy;
        public string DirectNpcName = "";
    }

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
        private static PropertyInfo unitCapacityProp;
        private static PropertyInfo unitNumItemsProp;
        private static MethodInfo unitGetFramingStateMethod;
        private static MethodInfo storageUnitSetTypeAndStyleMethod;
        private static MethodInfo tierFindFromTileMethod;
        private static PropertyInfo tierCapacityProp;
        private static PropertyInfo tierNextTiersProp;
        private static PropertyInfo tierUpgradeItemTypeProp;
        private static MethodInfo magicUiRefreshMethod;
        private static FieldInfo stationsField;

        // Pre-indexed static recipe graphs (built once in PostAddRecipes -> <0.5ms per guildmate gear pass!)
        private static Dictionary<int, List<Recipe>> recipesByResult;
        private static Dictionary<int, List<int>> resultsByIngredient;
        private static int indexedRecipeCount = -1;
        private const int MaxNodesPerCandidate = 128;

        private sealed class PlanState
        {
            public Dictionary<int, int> StorageUsed = new Dictionary<int, int>();
            public Dictionary<int, int> Surplus = new Dictionary<int, int>();
            public Dictionary<int, int> ShopUsed = new Dictionary<int, int>();
            public long ShopCopper;
            public long CoinIngredientCopper;
            public bool EquippedAvailable;
            public bool UsesEquipped;
            public int SubCraftSteps;

            public PlanState Clone()
            {
                return new PlanState
                {
                    StorageUsed = new Dictionary<int, int>(StorageUsed),
                    Surplus = new Dictionary<int, int>(Surplus),
                    ShopUsed = new Dictionary<int, int>(ShopUsed),
                    ShopCopper = ShopCopper,
                    CoinIngredientCopper = CoinIngredientCopper,
                    EquippedAvailable = EquippedAvailable,
                    UsesEquipped = UsesEquipped,
                    SubCraftSteps = SubCraftSteps
                };
            }
        }

        public static void Reset()
        {
            recipesByResult = null;
            resultsByIngredient = null;
            indexedRecipeCount = -1;
        }

        public static void BuildRecipeIndex()
        {
            var byResult = new Dictionary<int, List<Recipe>>(2048);
            var byIngSets = new Dictionary<int, HashSet<int>>(2048);

            try
            {
                for (int r = 0; r < Recipe.numRecipes; r++)
                {
                    Recipe rec = Main.recipe[r];
                    if (rec == null || rec.Disabled || rec.createItem == null || rec.createItem.IsAir || rec.createItem.type <= 0)
                        continue;

                    int resType = rec.createItem.type;
                    if (!byResult.TryGetValue(resType, out List<Recipe> rlist))
                    {
                        rlist = new List<Recipe>();
                        byResult[resType] = rlist;
                    }
                    rlist.Add(rec);

                    if (rec.requiredItem == null)
                        continue;

                    for (int i = 0; i < rec.requiredItem.Count; i++)
                    {
                        Item ing = rec.requiredItem[i];
                        if (ing == null || ing.IsAir || ing.stack <= 0 || ing.type <= 0)
                            continue;

                        AddIngEdge(byIngSets, ing.type, resType);
                        if (rec.acceptedGroups != null && rec.acceptedGroups.Count > 0)
                        {
                            for (int g = 0; g < rec.acceptedGroups.Count; g++)
                            {
                                if (!RecipeGroup.recipeGroups.TryGetValue(rec.acceptedGroups[g], out RecipeGroup grp))
                                    continue;
                                if (grp.IconicItemId != ing.type && !grp.ValidItems.Contains(ing.type))
                                    continue;
                                foreach (int validType in grp.ValidItems)
                                    AddIngEdge(byIngSets, validType, resType);
                            }
                        }
                    }
                }
            }
            catch { }

            var byIng = new Dictionary<int, List<int>>(byIngSets.Count);
            foreach (var kv in byIngSets)
                byIng[kv.Key] = new List<int>(kv.Value);

            recipesByResult = byResult;
            resultsByIngredient = byIng;
            indexedRecipeCount = Recipe.numRecipes;
        }

        private static void AddIngEdge(Dictionary<int, HashSet<int>> map, int ingType, int resType)
        {
            if (ingType == resType)
                return;
            if (!map.TryGetValue(ingType, out HashSet<int> set))
            {
                set = new HashSet<int>();
                map[ingType] = set;
            }
            set.Add(resType);
        }

        private static void EnsureRecipeIndex()
        {
            if (recipesByResult == null || resultsByIngredient == null || indexedRecipeCount != Recipe.numRecipes)
                BuildRecipeIndex();
        }

        // Bounded forward BFS (maxHops = maxSubCraftDepth + 1 = 4) to discover every item craftable from an equipped item!
        public static HashSet<int> GetInPlaceUpgradeTargets(int equippedItemType, int maxHops = 4)
        {
            var targets = new HashSet<int>();
            if (equippedItemType <= 0)
                return targets;
            EnsureRecipeIndex();
            if (resultsByIngredient == null)
                return targets;

            var frontier = new Queue<KeyValuePair<int, int>>();
            frontier.Enqueue(new KeyValuePair<int, int>(equippedItemType, 0));
            var visited = new HashSet<int> { equippedItemType };

            while (frontier.Count > 0)
            {
                var cur = frontier.Dequeue();
                if (cur.Value >= maxHops)
                    continue;
                if (!resultsByIngredient.TryGetValue(cur.Key, out List<int> nextList))
                    continue;
                for (int i = 0; i < nextList.Count; i++)
                {
                    int next = nextList[i];
                    if (visited.Add(next))
                    {
                        targets.Add(next);
                        if (cur.Value + 1 < maxHops)
                            frontier.Enqueue(new KeyValuePair<int, int>(next, cur.Value + 1));
                    }
                }
            }
            return targets;
        }

        // Finds the highest-score catalog item craftable from a shop ingredient within 3 hops (for Antigravity Bridge shop intel!)
        public static bool TryFindHighestStageUsage(int ingredientType, GuildStage maxStage, out string usedForName, out int targetScore)
        {
            usedForName = "";
            targetScore = 0;
            if (ingredientType <= 0)
                return false;

            HashSet<int> reachable = GetInPlaceUpgradeTargets(ingredientType, 4);
            int bestType = 0;
            foreach (int t in reachable)
            {
                if (CalamityProgressionDB.TryGetGlobalTierInfo(t, out TieredItem info) &&
                    info.MinStage <= maxStage && info.Score > targetScore)
                {
                    targetScore = info.Score;
                    bestType = t;
                }
            }
            if (bestType > 0)
            {
                usedForName = Lang.GetItemNameValue(bestType);
                return !string.IsNullOrWhiteSpace(usedForName);
            }
            return false;
        }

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
                    unitCapacityProp = unitType.GetProperty("Capacity", any);
                    unitNumItemsProp = unitType.GetProperty("NumItems", any);
                    unitGetFramingStateMethod = unitType.GetMethod("GetFramingState", any);
                }

                Type suTileType = asm.GetType("MagicStorage.Components.StorageUnit");
                if (suTileType != null)
                {
                    foreach (MethodInfo mi in suTileType.GetMethods(any))
                    {
                        if (mi.Name == "SetTypeAndStyle" && mi.GetParameters().Length == 5)
                        {
                            storageUnitSetTypeAndStyleMethod = mi;
                            break;
                        }
                    }
                }

                Type tierLoaderType = asm.GetType("MagicStorage.CrossMod.Storage.StorageUnitTierLoader");
                if (tierLoaderType != null)
                    tierFindFromTileMethod = tierLoaderType.GetMethod("FindFromTile", any, null, new Type[] { typeof(int), typeof(int) }, null);

                Type tierType = asm.GetType("MagicStorage.CrossMod.Storage.StorageUnitTier");
                if (tierType != null)
                {
                    tierCapacityProp = tierType.GetProperty("Capacity", any);
                    tierNextTiersProp = tierType.GetProperty("NextTiers", any);
                    tierUpgradeItemTypeProp = tierType.GetProperty("UpgradeItemType", any);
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

        public static CraftingContext GetAvailableStations(TileEntity heart)
        {
            var ctx = new CraftingContext();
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
                                AddTileWithAdj(ctx.Tiles, st.createTile);
                            if (st.type == ItemID.WaterBucket || st.type == ItemID.BottomlessBucket) ctx.NearWater = true;
                            if (st.type == ItemID.LavaBucket || st.type == ItemID.BottomlessLavaBucket) ctx.NearLava = true;
                            if (st.type == ItemID.HoneyBucket || st.type == ItemID.BottomlessHoneyBucket) ctx.NearHoney = true;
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
                            {
                                AddTileWithAdj(ctx.Tiles, t.TileType);
                                if (t.TileType == TileID.SnowBlock || t.TileType == TileID.IceBlock)
                                    ctx.NearSnow = true;
                            }
                            if (t.LiquidAmount > 0)
                            {
                                if (t.LiquidType == LiquidID.Water) ctx.NearWater = true;
                                else if (t.LiquidType == LiquidID.Lava) ctx.NearLava = true;
                                else if (t.LiquidType == LiquidID.Honey) ctx.NearHoney = true;
                            }
                        }
                    }
                }
            }
            catch { }
            return ctx;
        }

        private static void AddVanillaAdjEquivalences(HashSet<int> tiles, int tileType)
        {
            tiles.Add(tileType);
            if (tileType == TileID.MythrilAnvil) tiles.Add(TileID.Anvils);
            if (tileType == TileID.Hellforge) tiles.Add(TileID.Furnaces);
            if (tileType == TileID.AdamantiteForge) { tiles.Add(TileID.Hellforge); tiles.Add(TileID.Furnaces); }
            if (tileType == TileID.HeavyWorkBench) tiles.Add(TileID.WorkBenches);
            if (tileType == TileID.TinkerersWorkbench) tiles.Add(TileID.WorkBenches);
            if (tileType == TileID.AlchemyTable) tiles.Add(TileID.Bottles);
            if (tileType == TileID.BewitchingTable || tileType == TileID.Tables2) tiles.Add(TileID.Tables);
        }

        private static void AddTileWithAdj(HashSet<int> tiles, int tileType)
        {
            AddVanillaAdjEquivalences(tiles, tileType);
            try
            {
                ModTile mt = TileLoader.GetTile(tileType);
                if (mt != null && mt.AdjTiles != null)
                {
                    foreach (int adj in mt.AdjTiles)
                        AddVanillaAdjEquivalences(tiles, adj);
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

        // Strictly unfavorited + prefix-aware withdrawal!
        // preferUnprefixed=false (equipping): picks best prefixed copy; preferUnprefixed=true (crafting fodder): saves prefixed copies!
        public static Item WithdrawExact(TileEntity heart, int itemType, int count, bool preferUnprefixed = false)
        {
            EnsureResolved();
            if (heart == null || itemType <= 0 || count <= 0 || getStorageUnitsMethod == null || unitItemsField == null)
                return null;

            try
            {
                var units = getStorageUnitsMethod.Invoke(heart, null) as IEnumerable;
                if (units == null)
                    return null;

                if (count == 1)
                {
                    object bestUnit = null;
                    List<Item> bestList = null;
                    int bestIdx = -1;
                    int bestVal = preferUnprefixed ? int.MaxValue : -1;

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
                            bool better = preferUnprefixed ? (scoreVal < bestVal) : (scoreVal > bestVal);
                            if (better)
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

        // === v3.3 Depth-3 Multi-Step Crafting + In-Place Equipped Upgrade + Live Town NPC Shopping ===
        public static CraftPlan TryPlanAcquire(
            int targetItemType,
            Dictionary<int, int> baseStorage,
            CraftingContext stations,
            TownShopSnapshot shops,
            long maxShopCopperBudget,
            Item equippedItem = null,
            int maxSubCraftDepth = 3,
            bool allowCraft = true,
            bool allowDirectNpcBuy = true)
        {
            if (targetItemType <= 0 || baseStorage == null || (!allowCraft && !allowDirectNpcBuy))
                return null;

            EnsureRecipeIndex();

            Item usableEquipped = (equippedItem != null && !equippedItem.IsAir && !equippedItem.favorited) ? equippedItem : null;
            int equippedType = usableEquipped != null ? usableEquipped.type : 0;
            long budget = Math.Max(0L, maxShopCopperBudget);

            CraftPlan bestPlan = null;

            // 1. Direct Town NPC buy baseline (if target itself is sold by an alive Town NPC)
            if (allowDirectNpcBuy && shops != null &&
                shops.CheapestByItem.TryGetValue(targetItemType, out ShopOffer directOffer) &&
                directOffer.CopperPrice <= budget)
            {
                bestPlan = new CraftPlan
                {
                    TargetItemType = targetItemType,
                    TargetQuantity = 1,
                    TotalShopCopper = directOffer.CopperPrice,
                    IsDirectNpcBuy = true,
                    DirectNpcName = directOffer.NpcName
                };
                bestPlan.ShopToBuy[targetItemType] = 1;
            }

            // 2. Branch-and-bound depth-3 craft search (strictly beats direct NPC buy on copper cost!)
            if (allowCraft && stations != null && recipesByResult != null && recipesByResult.ContainsKey(targetItemType))
            {
                long craftCap = bestPlan != null ? (bestPlan.TotalShopCopper - 1L) : budget;
                if (craftCap >= 0L)
                {
                    var initial = new PlanState { EquippedAvailable = equippedType > 0 };
                    var activeStack = new HashSet<int>();
                    int nodes = 0;

                    if (TryCraftBestPlan(
                        targetItemType, 1, initial, baseStorage, stations, shops, equippedType,
                        craftCap, maxSubCraftDepth, activeStack, ref nodes,
                        out PlanState bestState, out int producedQty))
                    {
                        var plan = new CraftPlan
                        {
                            TargetItemType = targetItemType,
                            TargetQuantity = 1,
                            UsesEquippedItem = bestState.UsesEquipped,
                            EquippedItemType = bestState.UsesEquipped ? equippedType : 0,
                            StorageToWithdraw = bestState.StorageUsed,
                            ShopToBuy = bestState.ShopUsed,
                            SurplusToDeposit = new Dictionary<int, int>(),
                            TotalShopCopper = bestState.ShopCopper,
                            CoinIngredientCopper = bestState.CoinIngredientCopper,
                            SubCraftSteps = bestState.SubCraftSteps,
                            IsDirectNpcBuy = false
                        };
                        foreach (var kv in bestState.Surplus)
                            if (kv.Value > 0) plan.SurplusToDeposit[kv.Key] = kv.Value;
                        if (producedQty > 1)
                            AddMap(plan.SurplusToDeposit, targetItemType, producedQty - 1);

                        bestPlan = plan;
                    }
                }
            }

            return bestPlan;
        }

        private static bool TryCraftBestPlan(
            int itemType, int neededQty, PlanState inState,
            Dictionary<int, int> baseStorage, CraftingContext stations, TownShopSnapshot shops, int equippedType,
            long maxTotalCopper, int depthRemaining, HashSet<int> activeStack, ref int nodesVisited,
            out PlanState bestState, out int bestProduced)
        {
            bestState = null;
            bestProduced = 0;

            if (++nodesVisited > MaxNodesPerCandidate)
                return false;
            if (recipesByResult == null || !recipesByResult.TryGetValue(itemType, out List<Recipe> recipes))
                return false;
            if (!activeStack.Add(itemType))
                return false;

            try
            {
                for (int r = 0; r < recipes.Count; r++)
                {
                    Recipe rec = recipes[r];
                    if (rec == null || rec.Disabled || !HasRequiredStationsAndConditions(rec, stations))
                        continue;

                    int outPerCraft = Math.Max(1, rec.createItem.stack);
                    int crafts = (neededQty + outPerCraft - 1) / outPerCraft;

                    PlanState trial = inState.Clone();
                    long trialCap = bestState != null
                        ? Math.Min(maxTotalCopper, TotalCopperDrain(bestState) - 1L)
                        : maxTotalCopper;
                    if (trialCap < TotalCopperDrain(trial))
                        continue;

                    bool ok = true;
                    for (int i = 0; i < rec.requiredItem.Count; i++)
                    {
                        Item ing = rec.requiredItem[i];
                        if (ing == null || ing.IsAir || ing.stack <= 0)
                            continue;
                        if (!TryReserveIngredient(rec, ing.type, ing.stack * crafts, trial, baseStorage, stations, shops, equippedType, trialCap, depthRemaining, activeStack, ref nodesVisited))
                        {
                            ok = false;
                            break;
                        }
                    }

                    if (!ok)
                        continue;

                    trial.SubCraftSteps++;
                    long trialDrain = TotalCopperDrain(trial);
                    if (bestState == null || trialDrain < TotalCopperDrain(bestState) ||
                        (trialDrain == TotalCopperDrain(bestState) && trial.SubCraftSteps < bestState.SubCraftSteps))
                    {
                        bestState = trial;
                        bestProduced = outPerCraft * crafts;
                        // Cannot beat 0 additional copper!
                        if (trialDrain == TotalCopperDrain(inState))
                            break;
                    }
                }
            }
            finally
            {
                activeStack.Remove(itemType);
            }

            return bestState != null;
        }

        private static bool TryReserveIngredient(
            Recipe rec, int ingType, int reqAmt, PlanState state,
            Dictionary<int, int> baseStorage, CraftingContext stations, TownShopSnapshot shops, int equippedType,
            long maxTotalCopper, int depthRemaining, HashSet<int> activeStack, ref int nodesVisited)
        {
            int need = reqAmt;
            RecipeGroup grp = FindMatchingGroup(rec, ingType);

            // Step 1: Virtual Equipped Item (ONLY when upgrading that exact slot!)
            if (need > 0 && state.EquippedAvailable && equippedType > 0)
            {
                bool eqMatches = equippedType == ingType || (grp != null && grp.ValidItems.Contains(equippedType));
                if (eqMatches)
                {
                    state.EquippedAvailable = false;
                    state.UsesEquipped = true;
                    need--;
                }
            }

            // Step 2: Existing Surplus + Magic Storage (0 shop copper; supports mixed RecipeGroup stacks!)
            if (need > 0)
                need = ConsumeFromSurplusAndStorage(ingType, need, state, baseStorage, maxTotalCopper);

            if (need > 0 && grp != null)
            {
                foreach (int validType in grp.ValidItems)
                {
                    if (validType == ingType) continue;
                    need = ConsumeFromSurplusAndStorage(validType, need, state, baseStorage, maxTotalCopper);
                    if (need <= 0) break;
                }
            }

            if (need <= 0)
                return true;

            // Step 3: Shortfall -> Branch-and-Bound Sub-Crafting vs Live Town NPC Shop!
            ShopOffer cheapestShop = FindCheapestGroupOffer(ingType, grp, shops);
            long directTotalShop = -1L;
            if (cheapestShop != null)
            {
                long cost = cheapestShop.CopperPrice * need;
                if (TotalCopperDrain(state) + cost <= maxTotalCopper)
                    directTotalShop = cost;
            }

            if (depthRemaining > 0)
            {
                long subCap = directTotalShop >= 0L
                    ? Math.Min(maxTotalCopper, TotalCopperDrain(state) + directTotalShop - 1L)
                    : maxTotalCopper;

                if (subCap >= TotalCopperDrain(state))
                {
                    var subCandidates = new List<int> { ingType };
                    if (grp != null && grp.ValidItems.Count <= 8)
                    {
                        foreach (int vt in grp.ValidItems)
                            if (vt != ingType) subCandidates.Add(vt);
                    }

                    PlanState bestSub = null;
                    int bestSubType = 0;
                    int bestSubProd = 0;

                    for (int c = 0; c < subCandidates.Count; c++)
                    {
                        int subType = subCandidates[c];
                        long curCap = bestSub != null ? Math.Min(subCap, TotalCopperDrain(bestSub) - 1L) : subCap;
                        if (curCap < TotalCopperDrain(state))
                            break;

                        if (TryCraftBestPlan(subType, need, state, baseStorage, stations, shops, equippedType,
                            curCap, depthRemaining - 1, activeStack, ref nodesVisited,
                            out PlanState subState, out int subProd))
                        {
                            bestSub = subState;
                            bestSubType = subType;
                            bestSubProd = subProd;
                            if (TotalCopperDrain(bestSub) == TotalCopperDrain(state))
                                break;
                        }
                    }

                    if (bestSub != null)
                    {
                        CopyPlanState(bestSub, state);
                        if (bestSubProd > need)
                            AddMap(state.Surplus, bestSubType, bestSubProd - need);
                        return true;
                    }
                }
            }

            // Fallback to live Town NPC purchase for the shortfall
            if (directTotalShop >= 0L && cheapestShop != null)
            {
                AddMap(state.ShopUsed, cheapestShop.ItemType, need);
                state.ShopCopper += directTotalShop;
                return true;
            }

            return false;
        }

        private static int ConsumeFromSurplusAndStorage(int itemType, int need, PlanState state, Dictionary<int, int> baseStorage, long maxTotalCopper)
        {
            if (need <= 0) return 0;

            if (state.Surplus.TryGetValue(itemType, out int surp) && surp > 0)
            {
                int takeS = Math.Min(need, surp);
                state.Surplus[itemType] = surp - takeS;
                need -= takeS;
            }

            if (need <= 0) return 0;

            if (baseStorage.TryGetValue(itemType, out int totalInStorage) && totalInStorage > 0)
            {
                int alreadyUsed = state.StorageUsed.TryGetValue(itemType, out int u) ? u : 0;
                int avail = totalInStorage - alreadyUsed;
                if (avail > 0)
                {
                    int take = Math.Min(need, avail);
                    // Guard Kirito's Gold Reserve if a recipe directly uses Coins as an ingredient!
                    long coinUnitVal = GetCoinCopperValue(itemType);
                    if (coinUnitVal > 0L)
                    {
                        long maxAffordable = (maxTotalCopper - TotalCopperDrain(state)) / coinUnitVal;
                        if (maxAffordable <= 0L) return need;
                        take = (int)Math.Min(take, maxAffordable);
                        state.CoinIngredientCopper += take * coinUnitVal;
                    }
                    AddMap(state.StorageUsed, itemType, take);
                    need -= take;
                }
            }

            return need;
        }

        private static ShopOffer FindCheapestGroupOffer(int ingType, RecipeGroup grp, TownShopSnapshot shops)
        {
            if (shops == null) return null;
            ShopOffer best = null;
            if (shops.CheapestByItem.TryGetValue(ingType, out ShopOffer direct))
                best = direct;
            if (grp != null)
            {
                foreach (int vt in grp.ValidItems)
                {
                    if (shops.CheapestByItem.TryGetValue(vt, out ShopOffer cand) &&
                        (best == null || cand.CopperPrice < best.CopperPrice))
                    {
                        best = cand;
                    }
                }
            }
            return best;
        }

        private static RecipeGroup FindMatchingGroup(Recipe rec, int ingType)
        {
            if (rec.acceptedGroups == null || rec.acceptedGroups.Count == 0)
                return null;
            for (int i = 0; i < rec.acceptedGroups.Count; i++)
            {
                if (!RecipeGroup.recipeGroups.TryGetValue(rec.acceptedGroups[i], out RecipeGroup grp))
                    continue;
                if (grp.IconicItemId == ingType || grp.ValidItems.Contains(ingType))
                    return grp;
            }
            return null;
        }

        private static long GetCoinCopperValue(int itemType)
        {
            if (itemType == ItemID.CopperCoin) return 1L;
            if (itemType == ItemID.SilverCoin) return 100L;
            if (itemType == ItemID.GoldCoin) return 10000L;
            if (itemType == ItemID.PlatinumCoin) return 1000000L;
            return 0L;
        }

        private static long TotalCopperDrain(PlanState st)
        {
            return st.ShopCopper + st.CoinIngredientCopper;
        }

        private static void AddMap(Dictionary<int, int> dict, int key, int delta)
        {
            if (delta <= 0) return;
            dict[key] = (dict.TryGetValue(key, out int cur) ? cur : 0) + delta;
        }

        private static void CopyPlanState(PlanState src, PlanState dst)
        {
            dst.StorageUsed = src.StorageUsed;
            dst.Surplus = src.Surplus;
            dst.ShopUsed = src.ShopUsed;
            dst.ShopCopper = src.ShopCopper;
            dst.CoinIngredientCopper = src.CoinIngredientCopper;
            dst.EquippedAvailable = src.EquippedAvailable;
            dst.UsesEquipped = src.UsesEquipped;
            dst.SubCraftSteps = src.SubCraftSteps;
        }

        private static bool HasRequiredStationsAndConditions(Recipe rec, CraftingContext ctx)
        {
            if (ctx == null)
                return false;
            foreach (int reqTile in rec.requiredTile)
            {
                if (reqTile >= 0 && !ctx.Tiles.Contains(reqTile))
                    return false;
            }
            if (rec.Conditions != null && rec.Conditions.Count > 0)
            {
                foreach (Condition cond in rec.Conditions)
                {
                    if (cond == null) continue;
                    if (cond == Condition.NearWater && (ctx.NearWater || ctx.Tiles.Contains(TileID.Sinks) || ctx.Tiles.Contains(TileID.AlchemyTable)))
                        continue;
                    if (cond == Condition.NearLava && ctx.NearLava)
                        continue;
                    if (cond == Condition.NearHoney && ctx.NearHoney)
                        continue;
                    if (cond == Condition.InSnow && ctx.NearSnow)
                        continue;
                    if (!cond.IsMet())
                        return false;
                }
            }
            return true;
        }

        // Atomic Execution with Full Rollback (Coins + Withdrawn Storage Mats) — equipped item untouched until commit!
        public static Item TryExecuteCraftPlan(TileEntity heart, CraftPlan plan, Dictionary<int, int> counts, long reserveCopper, Player fallbackOwner)
        {
            if (heart == null || plan == null || plan.TargetItemType <= 0 || counts == null)
                return null;

            long totalNeededCopper = plan.TotalShopCopper + plan.CoinIngredientCopper;
            if (totalNeededCopper > 0L)
            {
                long liveCopper = GetTotalUnfavoritedCopper(heart);
                if (liveCopper - totalNeededCopper < reserveCopper)
                    return null;
            }

            foreach (var kv in plan.StorageToWithdraw)
            {
                if (!counts.TryGetValue(kv.Key, out int have) || have < kv.Value)
                    return null;
            }

            bool spentCoins = false;
            if (plan.TotalShopCopper > 0L)
            {
                if (!TrySpendUnfavoritedCoins(heart, plan.TotalShopCopper, reserveCopper, fallbackOwner))
                    return null;
                spentCoins = true;
            }

            var countsBackup = new Dictionary<int, int>(counts);
            var withdrawn = new List<Item>();
            bool withdrawOk = true;

            foreach (var kv in plan.StorageToWithdraw)
            {
                Item w = WithdrawExact(heart, kv.Key, kv.Value, preferUnprefixed: true);
                if (w == null || w.IsAir || w.stack < kv.Value)
                {
                    withdrawOk = false;
                    break;
                }
                withdrawn.Add(w);
                counts[kv.Key] = Math.Max(0, counts[kv.Key] - kv.Value);
            }

            Item result = null;
            if (withdrawOk)
            {
                result = new Item();
                result.SetDefaults(plan.TargetItemType);
                result.stack = Math.Max(1, plan.TargetQuantity);
                if (result.IsAir)
                    withdrawOk = false;
            }

            if (!withdrawOk)
            {
                foreach (Item w in withdrawn)
                    DepositOrDrop(heart, w, fallbackOwner);
                if (spentCoins)
                    DepositCopperCoins(heart, plan.TotalShopCopper, fallbackOwner);
                counts.Clear();
                foreach (var kv in countsBackup) counts[kv.Key] = kv.Value;
                RefreshCoinCounts(heart, counts);
                return null;
            }

            if (!plan.IsDirectNpcBuy && result.stack == 1)
                result.Prefix(-1);

            foreach (var kv in plan.SurplusToDeposit)
            {
                int qty = kv.Value;
                while (qty > 0)
                {
                    Item extra = new Item();
                    extra.SetDefaults(kv.Key);
                    if (extra.IsAir) break;
                    int chunk = Math.Min(qty, Math.Max(1, extra.maxStack));
                    extra.stack = chunk;
                    DepositOrDrop(heart, extra, fallbackOwner);
                    AddMap(counts, kv.Key, chunk);
                    qty -= chunk;
                }
            }

            if (spentCoins || plan.CoinIngredientCopper > 0L)
                RefreshCoinCounts(heart, counts);

            return result;
        }

        private static void RefreshCoinCounts(TileEntity heart, Dictionary<int, int> counts)
        {
            var fresh = GetUnfavoritedItemCounts(heart);
            int[] coinIds = new int[] { ItemID.CopperCoin, ItemID.SilverCoin, ItemID.GoldCoin, ItemID.PlatinumCoin };
            for (int i = 0; i < coinIds.Length; i++)
            {
                int cid = coinIds[i];
                if (fresh.TryGetValue(cid, out int val)) counts[cid] = val;
                else counts.Remove(cid);
            }
        }

        // Legacy wrapper for simple 1-step storage-only crafts (potions/ammo)
        public static bool CanCraftFromStorage(int targetItemType, Dictionary<int, int> counts, CraftingContext stations)
        {
            return TryPlanAcquire(targetItemType, counts, stations, null, 0L, null, 1, true, false) != null;
        }

        public static Item TryCraftFromStorage(TileEntity heart, int targetItemType, Dictionary<int, int> counts, CraftingContext stations, Player fallbackOwner = null)
        {
            CraftPlan plan = TryPlanAcquire(targetItemType, counts, stations, null, 0L, null, 1, true, false);
            return plan != null ? TryExecuteCraftPlan(heart, plan, counts, 0L, fallbackOwner) : null;
        }

        // === Coin Economy Helpers (Strictly Unfavorited, Exact Change Deposit) ===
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

        // === v4.0 Magic Storage Capacity Monitor & In-Place Tier Auto-Upgrading ===
        public sealed class StorageCapacityInfo
        {
            public int UsedSlots;
            public int TotalCapacity;
            public float FillPercent;
            public int UnitCount;
            public int UpgradeableUnitCount;
            public string LowestTierName = "";
            public Point16 LowestUnitPos;
            public TileEntity LowestUnitEntity;
        }

        public static StorageCapacityInfo GetStorageCapacity(TileEntity heart)
        {
            EnsureResolved();
            var info = new StorageCapacityInfo();
            if (heart == null || getStorageUnitsMethod == null)
                return info;

            try
            {
                IEnumerable units = getStorageUnitsMethod.Invoke(heart, null) as IEnumerable;
                if (units == null) return info;

                int lowestCap = int.MaxValue;
                foreach (object u in units)
                {
                    if (!(u is TileEntity unitTe)) continue;
                    int cap = unitCapacityProp != null ? (int)unitCapacityProp.GetValue(u) : 40;
                    int used = unitNumItemsProp != null ? (int)unitNumItemsProp.GetValue(u) : 0;
                    info.TotalCapacity += Math.Max(0, cap);
                    info.UsedSlots += Math.Max(0, used);
                    info.UnitCount++;

                    if (tierFindFromTileMethod != null && tierNextTiersProp != null)
                    {
                        object tier = tierFindFromTileMethod.Invoke(null, new object[] { (int)unitTe.Position.X, (int)unitTe.Position.Y });
                        if (tier != null)
                        {
                            IEnumerable nexts = tierNextTiersProp.GetValue(tier) as IEnumerable;
                            bool hasNext = false;
                            if (nexts != null)
                                foreach (object _ in nexts) { hasNext = true; break; }
                            if (hasNext)
                            {
                                info.UpgradeableUnitCount++;
                                if (cap < lowestCap)
                                {
                                    lowestCap = cap;
                                    info.LowestUnitPos = unitTe.Position;
                                    info.LowestUnitEntity = unitTe;
                                    info.LowestTierName = tier.ToString();
                                }
                            }
                        }
                    }
                }

                if (info.TotalCapacity > 0)
                    info.FillPercent = (float)Math.Round(info.UsedSlots * 100f / info.TotalCapacity, 1);
            }
            catch { }
            return info;
        }

        // Crafts (or withdraws) the next MagicStorage upgrade item and upgrades the lowest-tier Storage Unit IN-PLACE without touching Kirito's held item!
        public static bool TryUpgradeLowestStorageUnitInPlace(TileEntity heart, Player owner, long reserveCopper, out string summary, out int missingUpgradeItemId)
        {
            EnsureResolved();
            summary = "";
            missingUpgradeItemId = 0;
            if (heart == null || tierFindFromTileMethod == null || storageUnitSetTypeAndStyleMethod == null || unitGetFramingStateMethod == null)
                return false;

            try
            {
                StorageCapacityInfo cap = GetStorageCapacity(heart);
                if (cap.LowestUnitEntity == null)
                    return false;

                int ux = cap.LowestUnitPos.X;
                int uy = cap.LowestUnitPos.Y;
                object curTier = tierFindFromTileMethod.Invoke(null, new object[] { ux, uy });
                if (curTier == null || tierNextTiersProp == null || tierUpgradeItemTypeProp == null)
                    return false;

                IEnumerable nexts = tierNextTiersProp.GetValue(curTier) as IEnumerable;
                if (nexts == null) return false;

                var counts = GetUnfavoritedItemCounts(heart);
                CraftingContext stations = GetAvailableStations(heart);

                object chosenTier = null;
                int chosenItemId = 0;
                int chosenNextCap = 0;

                foreach (object nt in nexts)
                {
                    if (nt == null) continue;
                    int upgItem = (int)tierUpgradeItemTypeProp.GetValue(nt);
                    if (upgItem <= 0) continue;
                    int nCap = tierCapacityProp != null ? (int)tierCapacityProp.GetValue(nt) : 0;

                    if (counts.TryGetValue(upgItem, out int have) && have > 0)
                    {
                        chosenTier = nt;
                        chosenItemId = upgItem;
                        chosenNextCap = nCap;
                        break;
                    }

                    CraftPlan plan = TryPlanAcquire(upgItem, counts, stations, null, 0L, null, 1, true, false);
                    if (plan != null)
                    {
                        Item crafted = TryExecuteCraftPlan(heart, plan, counts, reserveCopper, owner);
                        if (crafted != null && !crafted.IsAir)
                        {
                            chosenTier = nt;
                            chosenItemId = upgItem;
                            chosenNextCap = nCap;
                            break;
                        }
                    }
                    else if (missingUpgradeItemId == 0)
                    {
                        missingUpgradeItemId = upgItem;
                    }
                }

                if (chosenTier == null || chosenItemId <= 0)
                    return false;

                // If upgrade item came directly from storage (not freshly crafted), withdraw & consume 1
                if (counts.TryGetValue(chosenItemId, out int stock) && stock > 0)
                {
                    Item w = WithdrawExact(heart, chosenItemId, 1);
                    if (w == null || w.IsAir)
                        return false;
                }

                object[] frameArgs = new object[] { null, false };
                unitGetFramingStateMethod.Invoke(cap.LowestUnitEntity, frameArgs);
                storageUnitSetTypeAndStyleMethod.Invoke(null, new object[] { ux, uy, chosenTier, frameArgs[0], frameArgs[1] });
                unitPostChangeMethod?.Invoke(cap.LowestUnitEntity, null);
                magicUiRefreshMethod?.Invoke(null, new object[] { 1 });

                // Clean visual feedback at the upgraded Storage Unit
                for (int d = 0; d < 12; d++)
                    Dust.NewDust(new Microsoft.Xna.Framework.Vector2(ux * 16f, uy * 16f), 32, 32, DustID.MagicMirror);

                string upgName = Lang.GetItemNameValue(chosenItemId);
                int curCap = unitCapacityProp != null ? (int)unitCapacityProp.GetValue(cap.LowestUnitEntity) : chosenNextCap;
                summary = upgName + " (" + cap.UsedSlots + "/" + (cap.TotalCapacity + Math.Max(0, curCap - (int)tierCapacityProp.GetValue(curTier))) + " slots)";
                return true;
            }
            catch { return false; }
        }
    }
}
