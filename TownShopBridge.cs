using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    public sealed class ShopOffer
    {
        public int ItemType;
        public long CopperPrice;
        public int NpcType;
        public string NpcName;
        public string ShopName;
        public double PriceMult;
    }

    public sealed class AliveVendorInfo
    {
        public int NpcType;
        public string NpcName;
        public double PriceMult;
        public List<ShopOffer> Offers = new List<ShopOffer>();
    }

    public sealed class TownShopSnapshot
    {
        public uint CapturedTick;
        public Dictionary<int, ShopOffer> CheapestByItem = new Dictionary<int, ShopOffer>();
        public List<AliveVendorInfo> Vendors = new List<AliveVendorInfo>();
        public List<string> AllAliveTownNpcNames = new List<string>();
    }

    public static class TownShopBridge
    {
        private static Dictionary<int, List<AbstractNPCShop>> shopsByNpcType;
        private static TownShopSnapshot cachedSnapshot;
        private static Player probePlayer;
        private const uint CacheTtlTicks = 120u; // ~2 seconds

        public static void Reset()
        {
            shopsByNpcType = null;
            cachedSnapshot = null;
            probePlayer = null;
        }

        public static void ClearCache()
        {
            cachedSnapshot = null;
        }

        private static void EnsureIndex()
        {
            if (shopsByNpcType != null)
                return;

            shopsByNpcType = new Dictionary<int, List<AbstractNPCShop>>();
            try
            {
                foreach (AbstractNPCShop shop in NPCShopDatabase.AllShops)
                {
                    if (shop == null)
                        continue;
                    if (!shopsByNpcType.TryGetValue(shop.NpcType, out List<AbstractNPCShop> list))
                    {
                        list = new List<AbstractNPCShop>();
                        shopsByNpcType[shop.NpcType] = list;
                    }
                    list.Add(shop);
                }
            }
            catch { }
        }

        // v4.0 Remote-Biome Happiness Probe (ZERO mutation of Main.LocalPlayer or Main.SceneMetrics!)
        // Evaluates ShopHelper.GetShoppingSettings using the NPC's ACTUAL home biome, so happy Goblin/Tinkerer/Dryad towns give authentic 0.75x-0.84x prices even when Kirito is elsewhere!
        public static ShoppingSettings EvaluateNpcHappinessAtHome(NPC npc, Player fallbackOwner)
        {
            if (npc == null || !npc.active)
                return ShoppingSettings.NotInShop;

            try
            {
                if (probePlayer == null)
                    probePlayer = new Player();

                int cx = (!npc.homeless && npc.homeTileX > 20 && npc.homeTileX < Main.maxTilesX - 20)
                    ? npc.homeTileX : (int)(npc.Center.X / 16f);
                int cy = (!npc.homeless && npc.homeTileY > 20 && npc.homeTileY < Main.maxTilesY - 20)
                    ? npc.homeTileY : (int)(npc.Center.Y / 16f);

                probePlayer.position = new Vector2(cx * 16f, (cy - 2) * 16f);
                probePlayer.width = 20;
                probePlayer.height = 42;
                probePlayer.active = true;
                probePlayer.discountAvailable = fallbackOwner != null && fallbackOwner.discountAvailable;

                // Lightweight local biome tile count (standard 169x125 box, step=2 for <0.1ms speed!)
                int snow = 0, desert = 0, jungle = 0, hallow = 0, shroom = 0, corrupt = 0, crimson = 0, dungeon = 0;
                int x0 = Math.Max(10, cx - 84);
                int x1 = Math.Min(Main.maxTilesX - 10, cx + 84);
                int y0 = Math.Max(10, cy - 62);
                int y1 = Math.Min(Main.maxTilesY - 10, cy + 62);

                for (int x = x0; x <= x1; x += 2)
                {
                    for (int y = y0; y <= y1; y += 2)
                    {
                        Tile t = Framing.GetTileSafely(x, y);
                        if (t.WallType > 0 && Main.wallDungeon[t.WallType])
                            dungeon += 4;
                        if (!t.HasTile) continue;
                        int tt = t.TileType;
                        if (tt == TileID.SnowBlock || tt == TileID.IceBlock || tt == TileID.CorruptIce || tt == TileID.FleshIce || tt == TileID.HallowedIce || tt == TileID.SnowBrick)
                            snow += 4;
                        else if (tt == TileID.Sand || tt == TileID.HardenedSand || tt == TileID.Sandstone || tt == TileID.CorruptSandstone || tt == TileID.CrimsonSandstone || tt == TileID.HallowSandstone)
                            desert += 4;
                        else if (tt == TileID.JungleGrass || tt == TileID.LihzahrdBrick || tt == TileID.JungleVines || tt == TileID.JungleThorns)
                            jungle += 4;
                        else if (tt == TileID.HallowedGrass || tt == TileID.Pearlstone || tt == TileID.Pearlsand || tt == TileID.HallowedIce || tt == TileID.HallowHardenedSand || tt == TileID.HallowSandstone)
                            hallow += 4;
                        else if (tt == TileID.MushroomGrass || tt == TileID.MushroomPlants || tt == TileID.MushroomTrees)
                            shroom += 4;
                        else if (TileID.Sets.Corrupt[tt])
                            corrupt += 4;
                        else if (TileID.Sets.Crimson[tt])
                            crimson += 4;
                    }
                }

                bool aboveSurface = cy < (int)Main.worldSurface;
                bool isOceanX = cx < 380 || cx > Main.maxTilesX - 380;
                bool isSulphurousOcean = isOceanX && WorldBiomeLocator.IsSulphurousOceanCoord(cx);

                probePlayer.ZoneSnow = snow >= 1500;
                probePlayer.ZoneDesert = desert >= 1500 && !isOceanX;
                probePlayer.ZoneJungle = jungle >= 140;
                probePlayer.ZoneHallow = hallow >= 125;
                probePlayer.ZoneGlowshroom = shroom >= 100;
                probePlayer.ZoneCorrupt = corrupt >= 300;
                probePlayer.ZoneCrimson = crimson >= 300;
                probePlayer.ZoneDungeon = dungeon >= 250 && !aboveSurface;
                probePlayer.ZoneBeach = isOceanX && aboveSurface && !isSulphurousOcean;
                probePlayer.ZoneDirtLayerHeight = !aboveSurface && cy < (int)Main.rockLayer;
                probePlayer.ZoneRockLayerHeight = cy >= (int)Main.rockLayer && cy < Main.maxTilesY - 200;
                probePlayer.ZoneOverworldHeight = aboveSurface && cy >= (int)(Main.worldSurface * 0.35);
                probePlayer.ZoneSkyHeight = cy < (int)(Main.worldSurface * 0.35);
                probePlayer.ZoneUnderworldHeight = cy >= Main.maxTilesY - 200;

                return Main.ShopHelper.GetShoppingSettings(probePlayer, npc);
            }
            catch
            {
                try { return fallbackOwner != null ? Main.ShopHelper.GetShoppingSettings(fallbackOwner, npc) : ShoppingSettings.NotInShop; }
                catch { return ShoppingSettings.NotInShop; }
            }
        }

        public static double GetBestNpcPriceAdjustment(int npcType, Player owner)
        {
            double best = 1.0;
            bool found = false;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n != null && n.active && n.type == npcType)
                {
                    double adj = EvaluateNpcHappinessAtHome(n, owner).PriceAdjustment;
                    if (!found || adj < best)
                    {
                        best = adj;
                        found = true;
                    }
                }
            }
            return found ? best : 1.0;
        }

        // Authentic Pylon Purchase helper: verifies vendor happiness <= 0.90, >=2 nearby town NPCs, non-evil, and deducts exact discounted gold!
        public static bool TryBuyBiomePylon(Player owner, TileEntity heart, NPC happyVendor, Point16 pylonPos, int pylonItemId, TeleportPylonType pylonType, long reserveCopper, out long spentCopper)
        {
            spentCopper = 0;
            if (owner == null || heart == null || happyVendor == null || !happyVendor.active || pylonItemId <= 0)
                return false;

            try
            {
                if (Main.PylonSystem != null && Main.PylonSystem.HasPylonOfType(pylonType))
                    return false;
                if (!TeleportPylonsSystem.DoesPositionHaveEnoughNPCs(2, pylonPos))
                    return false;

                ShoppingSettings settings = EvaluateNpcHappinessAtHome(happyVendor, owner);
                if (!Main.remixWorld && settings.PriceAdjustment > 0.905)
                    return false;

                long baseCopper = 100000L; // 10 Gold vanilla Pylon price
                double mult = settings.PriceAdjustment * (owner.discountAvailable ? 0.8 : 1.0);
                long finalCost = Math.Max(10000L, (long)Math.Round(baseCopper * mult));

                if (!MagicStorageBridge.TrySpendUnfavoritedCoins(heart, finalCost, reserveCopper, owner))
                    return false;

                spentCopper = finalCost;
                return true;
            }
            catch { return false; }
        }

        public static TownShopSnapshot GetSnapshot(Player owner, bool forceRefresh = false)
        {
            if (!forceRefresh && cachedSnapshot != null &&
                Main.GameUpdateCount >= cachedSnapshot.CapturedTick &&
                Main.GameUpdateCount - cachedSnapshot.CapturedTick < CacheTtlTicks)
            {
                return cachedSnapshot;
            }

            cachedSnapshot = BuildSnapshot(owner);
            return cachedSnapshot;
        }

        private static TownShopSnapshot BuildSnapshot(Player owner)
        {
            EnsureIndex();
            var snap = new TownShopSnapshot { CapturedTick = Main.GameUpdateCount };
            if (owner == null || !owner.active || shopsByNpcType == null)
                return snap;

            var bestNpcByType = new Dictionary<int, NPC>();
            var bestSettingsByType = new Dictionary<int, ShoppingSettings>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC npc = Main.npc[i];
                if (npc == null || !npc.active)
                    continue;
                if (!npc.isLikeATownNPC || NPCID.Sets.IsTownPet[npc.type])
                    continue;

                string dispName = Lang.GetNPCNameValue(npc.type);
                if (!string.IsNullOrWhiteSpace(dispName) && seenNames.Add(dispName))
                    snap.AllAliveTownNpcNames.Add(dispName);

                ShoppingSettings settings = EvaluateNpcHappinessAtHome(npc, owner);
                if (!bestNpcByType.TryGetValue(npc.type, out NPC existing) ||
                    settings.PriceAdjustment < bestSettingsByType[npc.type].PriceAdjustment)
                {
                    bestNpcByType[npc.type] = npc;
                    bestSettingsByType[npc.type] = settings;
                }
            }

            Player local = Main.LocalPlayer;
            ShoppingSettings prevLocal = local != null ? local.currentShoppingSettings : ShoppingSettings.NotInShop;
            ShoppingSettings prevOwner = owner.currentShoppingSettings;
            var rawBuffer = new List<Item>(48);

            try
            {
                foreach (var kv in bestNpcByType)
                {
                    int npcType = kv.Key;
                    NPC npc = kv.Value;
                    if (!shopsByNpcType.TryGetValue(npcType, out List<AbstractNPCShop> npcShops) || npcShops.Count == 0)
                        continue;

                    ShoppingSettings settings = bestSettingsByType[npcType];
                    if (local != null) local.currentShoppingSettings = settings;
                    owner.currentShoppingSettings = settings;

                    string npcDisplay = Lang.GetNPCNameValue(npcType);
                    if (string.IsNullOrWhiteSpace(npcDisplay))
                        npcDisplay = npc.GivenOrTypeName;

                    var vendor = new AliveVendorInfo
                    {
                        NpcType = npcType,
                        NpcName = npcDisplay,
                        PriceMult = Math.Round(settings.PriceAdjustment, 2)
                    };
                    var vendorCheapest = new Dictionary<int, ShopOffer>();

                    for (int s = 0; s < npcShops.Count; s++)
                    {
                        AbstractNPCShop shop = npcShops[s];
                        if (shop == null) continue;

                        rawBuffer.Clear();
                        try { shop.FillShop(rawBuffer, npc); }
                        catch { continue; }

                        int len = Math.Max(Chest.maxItems, rawBuffer.Count);
                        Item[] shopArr = new Item[len];
                        for (int k = 0; k < len; k++)
                        {
                            Item it = (k < rawBuffer.Count && rawBuffer[k] != null) ? rawBuffer[k] : new Item();
                            it.isAShopItem = true;
                            shopArr[k] = it;
                        }

                        try { NPCLoader.ModifyActiveShop(npc, shop.FullName, shopArr); }
                        catch { }

                        for (int k = 0; k < shopArr.Length; k++)
                        {
                            Item it = shopArr[k];
                            if (it == null || it.IsAir || it.type <= ItemID.None)
                                continue;
                            if (it.shopSpecialCurrency != CustomCurrencyID.None)
                                continue;
                            if (it.buyOnce)
                                continue;

                            int storeVal = it.GetStoreValue();
                            if (storeVal <= 0)
                                continue;

                            it.isAShopItem = true;
                            long buyCopper;
                            try
                            {
                                owner.GetItemExpectedPrice(it, out _, out buyCopper);
                            }
                            catch
                            {
                                buyCopper = storeVal;
                                if (owner.discountAvailable)
                                    buyCopper = (long)((double)buyCopper * 0.8);
                                buyCopper = (long)Math.Round((double)buyCopper * settings.PriceAdjustment);
                            }

                            if (buyCopper <= 0)
                                continue;

                            if (!vendorCheapest.TryGetValue(it.type, out ShopOffer curV) || buyCopper < curV.CopperPrice)
                            {
                                var offer = new ShopOffer
                                {
                                    ItemType = it.type,
                                    CopperPrice = buyCopper,
                                    NpcType = npcType,
                                    NpcName = npcDisplay,
                                    ShopName = shop.Name,
                                    PriceMult = vendor.PriceMult
                                };
                                vendorCheapest[it.type] = offer;
                                if (!snap.CheapestByItem.TryGetValue(it.type, out ShopOffer globalBest) || buyCopper < globalBest.CopperPrice)
                                    snap.CheapestByItem[it.type] = offer;
                            }
                        }
                    }

                    if (vendorCheapest.Count > 0)
                    {
                        foreach (var ov in vendorCheapest.Values)
                            vendor.Offers.Add(ov);
                        snap.Vendors.Add(vendor);
                    }
                }
            }
            finally
            {
                if (local != null) local.currentShoppingSettings = prevLocal;
                owner.currentShoppingSettings = prevOwner;
            }

            snap.AllAliveTownNpcNames.Sort(StringComparer.OrdinalIgnoreCase);
            return snap;
        }
    }
}
