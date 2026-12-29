using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI8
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
        private const uint CacheTtlTicks = 120u; // ~2 seconds

        public static void Reset()
        {
            shopsByNpcType = null;
            cachedSnapshot = null;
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

            // Collect unique alive town-like NPCs (including TravellingMerchant & SkeletonMerchant!), keeping best PriceAdjustment if duplicated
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

                ShoppingSettings settings = ShoppingSettings.NotInShop;
                try { settings = Main.ShopHelper.GetShoppingSettings(owner, npc); }
                catch { settings = ShoppingSettings.NotInShop; }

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

                        // MUST pass shop.FullName so AlchemistNPCLite (2x Tinkerer, RevPrices, Charms) & Fargo Mutant hooks fire accurately!
                        try { NPCLoader.ModifyActiveShop(npc, shop.FullName, shopArr); }
                        catch { }

                        for (int k = 0; k < shopArr.Length; k++)
                        {
                            Item it = shopArr[k];
                            if (it == null || it.IsAir || it.type <= ItemID.None)
                                continue;
                            if (it.shopSpecialCurrency != CustomCurrencyID.None)
                                continue; // Skip Defender Medals & any modded non-coin currencies!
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
