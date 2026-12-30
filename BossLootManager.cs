using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI18
{
    public class BossLootManager : ModSystem
    {
        private static readonly Color BossBagChatColor = new Color(255, 200, 110);

        private delegate int OrigNewItemType(IEntitySource source, int x, int y, int width, int height, int type, int stack, bool noBroadcast, int pfix, bool noGrabDelay, bool reverseLookup);
        private delegate int OrigNewItemObj(IEntitySource source, int x, int y, int width, int height, Item item, bool noBroadcast, bool noGrabDelay, bool reverseLookup);

        private static bool hooksInstalled;
        private static bool capturingBagLoot;
        private static readonly List<Item> capturedItems = new List<Item>();
        private static readonly HashSet<int> grantedBagsThisEncounter = new HashSet<int>();

        private sealed class PendingGuildBag
        {
            public string MemberName;
            public int BagType;
            public int DelayTicks;
            public bool IsTerramateCheck;
            public int TerramateWho;
        }
        private static readonly List<PendingGuildBag> pendingBags = new List<PendingGuildBag>();

        public override void PostSetupContent()
        {
            if (Main.dedServ || hooksInstalled)
                return;

            try
            {
                MethodInfo mType = typeof(Item).GetMethod("NewItem", BindingFlags.Public | BindingFlags.Static, null,
                    new Type[] { typeof(IEntitySource), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int), typeof(bool), typeof(int), typeof(bool), typeof(bool) }, null);
                if (mType != null)
                    MonoModHooks.Add(mType, (Func<OrigNewItemType, IEntitySource, int, int, int, int, int, int, bool, int, bool, bool, int>)DetourNewItemType);

                MethodInfo mObj = typeof(Item).GetMethod("NewItem", BindingFlags.Public | BindingFlags.Static, null,
                    new Type[] { typeof(IEntitySource), typeof(int), typeof(int), typeof(int), typeof(int), typeof(Item), typeof(bool), typeof(bool), typeof(bool) }, null);
                if (mObj != null)
                    MonoModHooks.Add(mObj, (Func<OrigNewItemObj, IEntitySource, int, int, int, int, Item, bool, bool, bool, int>)DetourNewItemObj);

                hooksInstalled = true;
                Mod.Logger.Info("CalamityGuildAI18: Hooked Item.NewItem for authentic Guild Boss Treasure Bag auto-opening.");
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI18: BossLootManager hook skipped: " + ex.Message);
            }
        }

        public override void Unload()
        {
            capturingBagLoot = false;
            capturedItems.Clear();
            grantedBagsThisEncounter.Clear();
            pendingBags.Clear();
            hooksInstalled = false;
        }

        public override void OnWorldUnload()
        {
            capturingBagLoot = false;
            capturedItems.Clear();
            grantedBagsThisEncounter.Clear();
            pendingBags.Clear();
        }

        public static void ResetEncounter()
        {
            grantedBagsThisEncounter.Clear();
        }

        private static int DetourNewItemType(OrigNewItemType orig, IEntitySource source, int x, int y, int width, int height, int type, int stack, bool noBroadcast, int pfix, bool noGrabDelay, bool reverseLookup)
        {
            if (capturingBagLoot)
            {
                if (type > 0 && stack > 0)
                {
                    Item it = new Item();
                    it.SetDefaults(type);
                    if (!it.IsAir)
                    {
                        it.stack = stack;
                        if (pfix > 0) it.Prefix(pfix);
                        else if (pfix == -1 || (pfix == 0 && it.maxStack == 1)) it.Prefix(-1);
                        capturedItems.Add(it);
                    }
                }
                if (Main.item != null && Main.maxItems < Main.item.Length && Main.item[Main.maxItems] != null)
                    Main.item[Main.maxItems].TurnToAir();
                return Main.maxItems;
            }
            return orig(source, x, y, width, height, type, stack, noBroadcast, pfix, noGrabDelay, reverseLookup);
        }

        private static int DetourNewItemObj(OrigNewItemObj orig, IEntitySource source, int x, int y, int width, int height, Item item, bool noBroadcast, bool noGrabDelay, bool reverseLookup)
        {
            if (capturingBagLoot)
            {
                if (item != null && !item.IsAir && item.stack > 0)
                    capturedItems.Add(item.Clone());
                if (Main.item != null && Main.maxItems < Main.item.Length && Main.item[Main.maxItems] != null)
                    Main.item[Main.maxItems].TurnToAir();
                return Main.maxItems;
            }
            return orig(source, x, y, width, height, item, noBroadcast, noGrabDelay, reverseLookup);
        }

        public static int FindBossBagTypeForNpc(int npcType)
        {
            if (npcType <= 0)
                return 0;
            try
            {
                var rules = Main.ItemDropsDB.GetRulesForNPCID(npcType, false);
                if (rules == null || rules.Count == 0)
                    return 0;

                var rates = new List<DropRateInfo>();
                var feed = new DropRateInfoChainFeed(1f);
                for (int i = 0; i < rules.Count; i++)
                {
                    try { rules[i]?.ReportDroprates(rates, feed); } catch { }
                }
                for (int i = 0; i < rates.Count; i++)
                {
                    int id = rates[i].itemId;
                    if (id > 0 && id < ItemID.Sets.BossBag.Length && ItemID.Sets.BossBag[id])
                        return id;
                }
            }
            catch { }
            return 0;
        }

        public static void OnBossNpcKilled(NPC npc)
        {
            if (Main.dedServ || Main.netMode != 0 || !Main.expertMode || npc == null)
                return;

            var cfg = GuildAIConfig.Instance;
            if (cfg != null && !cfg.EnableGuildBossBags)
                return;

            Player owner = Main.LocalPlayer;
            if (owner == null || !owner.active)
                return;

            int bagType = FindBossBagTypeForNpc(npc.type);
            if (bagType <= 0)
                return;

            // Ensure multi-part bosses (Twins, Slime God, EoW) only grant 1 bag per guildmate per encounter!
            if (!grantedBagsThisEncounter.Add(bagType))
                return;

            var members = CompanionBridge.GetAllActiveMembers(owner);
            int stagger = 120; // Start opening 2s after boss kill (lets Terramate BossBagSystem flush first!)
            foreach (GuildMember m in members)
            {
                pendingBags.Add(new PendingGuildBag
                {
                    MemberName = m.Name,
                    BagType = bagType,
                    DelayTicks = stagger,
                    IsTerramateCheck = m.IsTerramate,
                    TerramateWho = m.TerramateWho
                });
                stagger += 25; // Clean staggered chat cadence (~0.4s apart)
            }
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0 || pendingBags.Count == 0)
                return;

            Player owner = Main.LocalPlayer;
            if (owner == null || !owner.active)
                return;

            var cfg = GuildAIConfig.Instance;
            TileEntity heart = null;

            for (int i = pendingBags.Count - 1; i >= 0; i--)
            {
                PendingGuildBag pb = pendingBags[i];
                if (--pb.DelayTicks > 0)
                    continue;

                pendingBags.RemoveAt(i);
                if (heart == null) heart = MagicStorageBridge.FindStorageHeart();

                // For Terramate: if Terramate's BossBagSystem already gave them this bag in their backpack, consume THAT bag instead of granting a duplicate!
                if (pb.IsTerramateCheck)
                    CompanionBridge.ConsumeOneTerramateBackpackItem(owner, pb.TerramateWho, pb.BagType);

                OpenBagForMember(owner, pb.MemberName, pb.BagType, heart, cfg);
            }
        }

        // Authentically opens 1 Boss Treasure Bag silently via Player.OpenBossBag -> Magic Storage!
        public static int OpenBagForMember(Player owner, string memberName, int bagType, TileEntity heart, GuildAIConfig cfg)
        {
            if (owner == null || !owner.active || bagType <= 0 || !hooksInstalled)
                return 0;

            capturedItems.Clear();
            capturingBagLoot = true;
            try
            {
                owner.OpenBossBag(bagType);
            }
            catch { }
            finally
            {
                capturingBagLoot = false;
            }

            if (capturedItems.Count == 0)
                return 0;

            bool autoSell = heart != null && (cfg == null || cfg.AutoSellObsoleteGear);
            GuildSquadGearSnapshot squadSnap = autoSell ? GuildItemValuation.BuildSquadSnapshot(owner) : null;
            Dictionary<int, int> storageCounts = autoSell ? MagicStorageBridge.GetUnfavoritedItemCounts(heart) : null;

            long bagCopper = 0L;
            long soldCopper = 0L;
            var keptHighlights = new List<string>();
            var soldHighlights = new List<string>();
            int processedCount = 0;

            for (int i = 0; i < capturedItems.Count; i++)
            {
                Item it = capturedItems[i];
                if (it == null || it.IsAir || it.stack <= 0)
                    continue;

                if (it.IsACoin)
                {
                    long unitVal = it.type == ItemID.PlatinumCoin ? 1000000L
                                 : it.type == ItemID.GoldCoin ? 10000L
                                 : it.type == ItemID.SilverCoin ? 100L : 1L;
                    bagCopper += unitVal * it.stack;
                    MagicStorageBridge.DepositOrDrop(heart, it, owner);
                    processedCount++;
                    continue;
                }

                // v4.0.2 Deterministic Keep-Weight Valuation: sell obsolete gear & excess duplicates straight to happiest NPC instead of cluttering Magic Storage!
                if (autoSell && squadSnap != null && storageCounts != null)
                {
                    int existing = storageCounts.TryGetValue(it.type, out int ec) ? ec : 0;
                    ItemValuationResult val = GuildItemValuation.Evaluate(it, squadSnap, existing, true);
                    if (val.ShouldSell && val.UnitSellCopper > 0L)
                    {
                        soldCopper += val.UnitSellCopper * it.stack;
                        if (soldHighlights.Count < 3)
                            soldHighlights.Add(it.Name);
                        processedCount++;
                        continue;
                    }
                    storageCounts[it.type] = existing + it.stack;
                }

                if (keptHighlights.Count < 3)
                    keptHighlights.Add(it.stack > 1 ? (it.stack + "x " + it.Name) : it.AffixName());

                MagicStorageBridge.DepositOrDrop(heart, it, owner);
                processedCount++;
            }
            capturedItems.Clear();

            if (soldCopper > 0L && heart != null)
                MagicStorageBridge.DepositCopperCoins(heart, soldCopper, owner);

            long totalCopper = bagCopper + soldCopper;
            if (processedCount > 0 && (cfg == null || cfg.ShowGuildChatUpdates))
            {
                string bagName = Lang.GetItemNameValue(bagType);
                var parts = new List<string>();
                if (totalCopper > 0L)
                    parts.Add("+" + ReforgeManager.FormatCopper(totalCopper));
                if (soldHighlights.Count > 0)
                    parts.Add("sold " + string.Join(", ", soldHighlights));
                if (keptHighlights.Count > 0)
                    parts.Add("kept " + string.Join(", ", keptHighlights));

                string dest = heart != null ? " -> Magic Storage" : " -> " + owner.name;
                Main.NewText("[Boss Bag] " + memberName + " opened " + bagName + ": " + string.Join(" | ", parts) + dest, BossBagChatColor);
            }
            return processedCount;
        }
    }
}
