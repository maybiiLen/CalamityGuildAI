using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI10
{
    public class GuildEconomySystem : ModSystem
    {
        public static GuildEconomySystem Instance { get; private set; }

        private static readonly Color StorageChatColor = new Color(140, 235, 255);
        private static readonly Color EconomyChatColor = new Color(255, 225, 115);
        private static readonly Color AutoFarmChatColor = new Color(255, 175, 95);

        private const int StorageUpgradeIntervalTicks = 5400; // 90 seconds
        private const int AutoSellIntervalTicks = 7200;       // 120 seconds
        private const int AutoFarmCheckIntervalTicks = 3600;  // 60 seconds
        private const int FarmCountdownTicks = 900;           // 15 seconds
        private const int FarmCooldownTicks = 36000;          // 10 minutes

        private int storageTick;
        private int sellTick;
        private int farmCheckTick;
        private int cooldownTicks;

        private int pendingFarmTicks;
        private int pendingFarmNpcType;
        private int pendingFarmSummonItemType;
        private bool pendingFarmSummonConsumable;
        private bool pendingFarmRequiresNight;
        private string pendingFarmRequester = "";

        public string NeedsStorageMiningGoal { get; private set; } = "";
        public bool IsFarmBossPending => pendingFarmTicks > 0;
        public string PendingFarmBossName { get; private set; } = "";
        public int PendingFarmSecondsLeft => (pendingFarmTicks + 59) / 60;

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            Instance = null;
            ResetRuntime();
        }

        public override void OnWorldLoad()
        {
            ResetRuntime();
        }

        public override void OnWorldUnload()
        {
            ResetRuntime();
        }

        private void ResetRuntime()
        {
            storageTick = 0;
            sellTick = 0;
            farmCheckTick = 0;
            cooldownTicks = 0;
            pendingFarmTicks = 0;
            pendingFarmNpcType = 0;
            pendingFarmSummonItemType = 0;
            pendingFarmSummonConsumable = false;
            pendingFarmRequiresNight = false;
            pendingFarmRequester = "";
            PendingFarmBossName = "";
            NeedsStorageMiningGoal = "";
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            try
            {
                Player owner = Main.LocalPlayer;
                if (owner == null || !owner.active)
                    return;

                var cfg = GuildAIConfig.Instance;

                if (cooldownTicks > 0)
                    cooldownTicks--;

                // Active 15-second boss gold-farm countdown
                if (pendingFarmTicks > 0)
                    TickPendingFarmCountdown(owner, cfg);

                if (FastBrainRoamAndRally.IsBossCombatActive())
                    return;

                // 1. Magic Storage Capacity Auto-Upgrader (every 90s)
                if ((cfg == null || cfg.AutoUpgradeMagicStorage) && ++storageTick >= StorageUpgradeIntervalTicks)
                {
                    storageTick = 0;
                    TryRunStorageUpgradeNow(owner, out _);
                }

                // 2. Safe Duplicate-Junk Auto-Seller (every 120s when unfavorited gold < reserve + 40g)
                if (++sellTick >= AutoSellIntervalTicks)
                {
                    sellTick = 0;
                    TileEntity heart = MagicStorageBridge.FindStorageHeart();
                    if (heart != null)
                        RunAutoSellDuplicates(owner, heart, false);
                }

                // 3. Smart Gold-Farm Boss Auto-Trigger (every 60s)
                bool autoFarmOn = (cfg == null || cfg.AutoFarmBosses) &&
                                  (GuildWorldData.Instance == null || GuildWorldData.Instance.AutoFarmEnabled);
                if (autoFarmOn && ++farmCheckTick >= AutoFarmCheckIntervalTicks)
                {
                    farmCheckTick = 0;
                    CheckAutoFarmTrigger(owner, cfg);
                }
            }
            catch { }
        }

        public bool TryRunStorageUpgradeNow(Player owner, out string summary)
        {
            summary = "";
            if (owner == null || !owner.active)
                return false;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return false;

            var cap = MagicStorageBridge.GetStorageCapacity(heart);
            if (cap.TotalCapacity <= 0 || cap.FillPercent < 75f || cap.UpgradeableUnitCount <= 0)
                return false;

            var cfg = GuildAIConfig.Instance;
            long reserveCopper = (cfg != null ? cfg.GoldReserveForKirito : 25) * 10000L;

            if (MagicStorageBridge.TryUpgradeLowestStorageUnitInPlace(heart, owner, reserveCopper, out summary, out int missingItemId))
            {
                NeedsStorageMiningGoal = "";
                if (cfg == null || cfg.ShowGuildChatUpdates)
                    Main.NewText("[Storage] Leafa upgraded a Magic Storage Unit in-place -> " + summary + "!", StorageChatColor);
                AntigravityBridge.Instance?.RequestImmediateExport();
                return true;
            }

            if (missingItemId > 0)
            {
                string goal = InferMiningGoalForUpgradeItem(missingItemId);
                NeedsStorageMiningGoal = goal;
                DispatchMinerForStorageGoal(owner, goal);
            }

            return false;
        }

        private static string InferMiningGoalForUpgradeItem(int missingUpgradeItemId)
        {
            string nm = Lang.GetItemNameValue(missingUpgradeItemId) ?? "";
            if (nm.IndexOf("Hellstone", StringComparison.OrdinalIgnoreCase) >= 0)
                return "underworld_hellstone";
            if (nm.IndexOf("Crimtane", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("Demonite", StringComparison.OrdinalIgnoreCase) >= 0)
                return "evil_cavern";
            if (nm.IndexOf("Chlorophyte", StringComparison.OrdinalIgnoreCase) >= 0 && Main.hardMode)
                return "hardmode_jungle";
            if (nm.IndexOf("Hallowed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("Luminite", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("Terra", StringComparison.OrdinalIgnoreCase) >= 0)
                return Main.hardMode ? "hardmode_ores" : "underworld_hellstone";

            if (Main.hardMode)
                return "hardmode_ores";
            if (NPC.downedBoss2)
                return "underworld_hellstone";
            return "evil_cavern";
        }

        private static void DispatchMinerForStorageGoal(Player owner, string goalId)
        {
            if (string.IsNullOrEmpty(goalId) || SlowBrainDirector.Instance == null)
                return;

            var members = CompanionBridge.GetAllActiveMembers(owner);
            GuildMember miner = null;
            for (int i = 0; i < members.Count; i++)
            {
                if (string.Equals(members[i].Name, "Leafa", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(members[i].Name, "Bew", StringComparison.OrdinalIgnoreCase))
                {
                    miner = members[i];
                    break;
                }
            }

            if (miner == null)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(members[i].SlotIndex))
                        continue;
                    if (GuildFishingSystem.Instance != null && GuildFishingSystem.Instance.IsMemberFishing(members[i].SlotIndex))
                        continue;
                    miner = members[i];
                    break;
                }
            }

            if (miner != null)
            {
                GuildGoalDef def = CalamityProgressionDB.GetGoalById(goalId);
                if (def != null && CompanionBridge.GetPickaxePower(miner) >= def.MinPickPower)
                    SlowBrainDirector.Instance.AssignDirectGoal(miner, def.Id);
            }
        }

        public int RunAutoSellDuplicates(Player owner, TileEntity heart, bool force = false)
        {
            if (owner == null || !owner.active || heart == null)
                return 0;

            var cfg = GuildAIConfig.Instance;
            long reserveGold = cfg != null ? cfg.GoldReserveForKirito : 25;
            long thresholdCopper = (reserveGold + 40L) * 10000L;

            if (!force && MagicStorageBridge.GetTotalUnfavoritedCopper(heart) >= thresholdCopper)
                return 0;

            TownShopSnapshot snap = TownShopBridge.GetSnapshot(owner);
            if (snap == null || snap.Vendors == null || snap.Vendors.Count == 0)
                return 0;

            AliveVendorInfo happiest = snap.Vendors[0];
            for (int i = 1; i < snap.Vendors.Count; i++)
            {
                if (snap.Vendors[i].PriceMult < happiest.PriceMult)
                    happiest = snap.Vendors[i];
            }

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            int soldItems = 0;
            long earnedCopper = 0L;
            const int maxPerPass = 10;

            foreach (var kv in counts)
            {
                if (soldItems >= maxPerPass)
                    break;

                int itemType = kv.Key;
                int unfavCount = kv.Value;

                // Strictly keep at least 2 copies untouched
                if (unfavCount < 3)
                    continue;

                if (!ContentSamples.ItemsByType.TryGetValue(itemType, out Item sample) || sample == null || sample.IsAir)
                    continue;

                if (!IsStrictlySafeDuplicateJunk(itemType, sample))
                    continue;

                int excess = Math.Min(unfavCount - 2, maxPerPass - soldItems);
                for (int k = 0; k < excess; k++)
                {
                    // Prefer unprefixed copy so Kirito's best reforged copies remain untouched
                    Item taken = MagicStorageBridge.WithdrawExact(heart, itemType, 1, true);
                    if (taken == null || taken.IsAir)
                        break;

                    long sellCopper = Math.Max(1L, sample.value / 5L);
                    earnedCopper += sellCopper;
                    soldItems++;
                }
            }

            if (soldItems > 0 && earnedCopper > 0L)
            {
                MagicStorageBridge.DepositCopperCoins(heart, earnedCopper, owner);
                if (cfg == null || cfg.ShowGuildChatUpdates)
                {
                    Main.NewText(
                        "[Economy] Sold " + soldItems + " spare duplicates to " + happiest.NpcName +
                        " for +" + FormatCoins(earnedCopper) + "!",
                        EconomyChatColor);
                }
                AntigravityBridge.Instance?.RequestImmediateExport();
            }

            return soldItems;
        }

        private static bool IsStrictlySafeDuplicateJunk(int itemType, Item sample)
        {
            if (sample == null || sample.IsAir || sample.favorited)
                return false;
            if (sample.material)
                return false;
            if (sample.value < 5000) // Must be 50s+
                return false;
            if (sample.IsACoin || sample.ammo > 0 || sample.bait > 0 || sample.fishingPole > 0)
                return false;
            if (sample.potion || sample.healLife > 0 || sample.healMana > 0 || sample.buffType > 0 || sample.mountType >= 0)
                return false;

            // Never sell boss bags, boss summons, crates, or permanent crystals/fruits
            if (ItemID.Sets.BossBag != null && itemType < ItemID.Sets.BossBag.Length && ItemID.Sets.BossBag[itemType])
                return false;
            if (ItemID.Sets.SortingPriorityBossSpawns != null && itemType < ItemID.Sets.SortingPriorityBossSpawns.Length &&
                ItemID.Sets.SortingPriorityBossSpawns[itemType] >= 0)
                return false;
            if (ItemID.Sets.IsFishingCrate != null && itemType < ItemID.Sets.IsFishingCrate.Length && ItemID.Sets.IsFishingCrate[itemType])
                return false;
            if (ItemID.Sets.IsFishingCrateHardmode != null && itemType < ItemID.Sets.IsFishingCrateHardmode.Length && ItemID.Sets.IsFishingCrateHardmode[itemType])
                return false;
            if (itemType == ItemID.LifeCrystal || itemType == ItemID.ManaCrystal || itemType == ItemID.LifeFruit ||
                itemType == ItemID.AegisCrystal || itemType == ItemID.ArcaneCrystal || itemType == ItemID.AegisFruit ||
                itemType == ItemID.Ambrosia || itemType == ItemID.GummyWorm || itemType == ItemID.GalaxyPearl ||
                itemType == ItemID.DemonHeart || itemType == ItemID.PeddlersSatchel || itemType == ItemID.PeddlersHat)
                return false;

            bool isWeapon = sample.damage > 0 && sample.pick <= 0 && sample.axe <= 0 && sample.hammer <= 0 &&
                            !sample.consumable && sample.maxStack == 1;
            bool isAccessoryOrVanity = (sample.accessory || sample.vanity) && sample.maxStack == 1;
            bool isTrophyOrBanner = sample.createTile == TileID.Banners ||
                                    sample.createTile == TileID.Painting3X3 ||
                                    (!string.IsNullOrEmpty(sample.Name) &&
                                     (sample.Name.IndexOf("Trophy", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      sample.Name.IndexOf("Banner", StringComparison.OrdinalIgnoreCase) >= 0));

            return isWeapon || isAccessoryOrVanity || isTrophyOrBanner;
        }

        public bool ToggleAutoFarm()
        {
            bool next = true;
            if (GuildWorldData.Instance != null)
            {
                GuildWorldData.Instance.AutoFarmEnabled = !GuildWorldData.Instance.AutoFarmEnabled;
                next = GuildWorldData.Instance.AutoFarmEnabled;
            }

            if (pendingFarmTicks > 0)
                ClearPendingFarm();

            Main.NewText(
                "[AutoFarm] Boss Gold Auto-Farm is now " + (next ? "ENABLED" : "PAUSED") + ".",
                AutoFarmChatColor);
            AntigravityBridge.Instance?.RequestImmediateExport();
            return next;
        }

        public bool CancelPendingFarm()
        {
            if (pendingFarmTicks <= 0)
                return false;

            string skippedName = PendingFarmBossName;
            ClearPendingFarm();
            Main.NewText("[AutoFarm] Canceled scheduled " + skippedName + " summon.", AutoFarmChatColor);
            return true;
        }

        private void ClearPendingFarm()
        {
            pendingFarmTicks = 0;
            pendingFarmNpcType = 0;
            pendingFarmSummonItemType = 0;
            pendingFarmSummonConsumable = false;
            pendingFarmRequiresNight = false;
            pendingFarmRequester = "";
            PendingFarmBossName = "";
        }

        private void CheckAutoFarmTrigger(Player owner, GuildAIConfig cfg)
        {
            if (pendingFarmTicks > 0 || cooldownTicks > 0)
                return;
            if (FastBrainRoamAndRally.IsBossCombatActive() || owner.dead || Main.invasionType != 0 || Main.bloodMoon || Main.eclipse)
                return;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return;

            long reserveGold = cfg != null ? cfg.GoldReserveForKirito : 25;
            long triggerCopper = (reserveGold + 15L) * 10000L;
            long bankCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);

            if (bankCopper >= triggerCopper)
                return;

            ScheduleFarmBoss(owner, "Yuuki", "");
        }

        public bool ScheduleFarmBoss(Player owner, string requesterName = "", string explicitBoss = "")
        {
            if (owner == null || !owner.active || owner.dead)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive() || Main.invasionType != 0 || Main.bloodMoon || Main.eclipse)
                return false;
            if (pendingFarmTicks > 0)
                return false;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return false;

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            CraftingContext stations = MagicStorageBridge.GetAvailableStations(heart);

            // Safe Farm Boss Table — EXPLICITLY SKIPS BUGGED INFERNUM KING SLIME!
            var candidates = BuildSafeFarmBossCandidates();
            for (int i = 0; i < candidates.Count; i++)
            {
                FarmBossCandidate cand = candidates[i];
                if (cand.NpcType <= 0 || cand.SummonItemId <= 0)
                    continue;

                if (!string.IsNullOrWhiteSpace(explicitBoss))
                {
                    if (cand.BossName.IndexOf(explicitBoss.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }

                if (!cand.ConditionMet)
                    continue;

                if (!EnsureSummonItemAvailable(owner, heart, counts, stations, cand.SummonItemId, out bool isConsumable))
                    continue;

                string req = string.IsNullOrWhiteSpace(requesterName) ? "Yuuki" : requesterName.Trim();
                long bankCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                string goldStr = FormatCoins(bankCopper);

                pendingFarmTicks = FarmCountdownTicks;
                pendingFarmNpcType = cand.NpcType;
                pendingFarmSummonItemType = cand.SummonItemId;
                pendingFarmSummonConsumable = isConsumable;
                pendingFarmRequiresNight = cand.RequiresNight;
                pendingFarmRequester = req;
                PendingFarmBossName = cand.BossName;

                Main.NewText(
                    "[AutoFarm] Bank is low (" + goldStr + ") — " + req + " will summon " + cand.BossName +
                    " in 15s to farm gold! (Click [AutoFarm] or type /guild cancel to skip)",
                    AutoFarmChatColor);

                AntigravityBridge.Instance?.RequestImmediateExport();
                return true;
            }

            return false;
        }

        private sealed class FarmBossCandidate
        {
            public string BossName;
            public int NpcType;
            public int SummonItemId;
            public bool ConditionMet;
            public bool RequiresNight;
        }

        private static List<FarmBossCandidate> BuildSafeFarmBossCandidates()
        {
            var list = new List<FarmBossCandidate>();

            // 1. Eye of Cthulhu (night + downed)
            list.Add(new FarmBossCandidate
            {
                BossName = "Eye of Cthulhu",
                NpcType = NPCID.EyeofCthulhu,
                SummonItemId = ItemID.SuspiciousLookingEye,
                ConditionMet = !Main.dayTime && NPC.downedBoss1,
                RequiresNight = true
            });

            // 2. Queen Bee (anytime + downed)
            list.Add(new FarmBossCandidate
            {
                BossName = "Queen Bee",
                NpcType = NPCID.QueenBee,
                SummonItemId = ItemID.Abeemination,
                ConditionMet = NPC.downedQueenBee,
                RequiresNight = false
            });

            // 3. Desert Scourge (CalamityMod, anytime + downed)
            int scourgeNpc = ResolveModNpcType("CalamityMod", "DesertScourgeHead");
            int medallionItem = CalamityProgressionDB.ResolveItemType("CalamityMod:DesertMedallion");
            if (scourgeNpc > 0 && medallionItem > 0)
            {
                list.Add(new FarmBossCandidate
                {
                    BossName = "Desert Scourge",
                    NpcType = scourgeNpc,
                    SummonItemId = medallionItem,
                    ConditionMet = CalamityProgressionDB.GetCalamityDowned("downedDesertScourge"),
                    RequiresNight = false
                });
            }

            // 4. Brain of Cthulhu / Eater of Worlds (downed)
            if (WorldGen.crimson)
            {
                list.Add(new FarmBossCandidate
                {
                    BossName = "Brain of Cthulhu",
                    NpcType = NPCID.BrainofCthulhu,
                    SummonItemId = ItemID.BloodySpine,
                    ConditionMet = NPC.downedBoss2,
                    RequiresNight = false
                });
            }
            else
            {
                list.Add(new FarmBossCandidate
                {
                    BossName = "Eater of Worlds",
                    NpcType = NPCID.EaterofWorldsHead,
                    SummonItemId = ItemID.WormFood,
                    ConditionMet = NPC.downedBoss2,
                    RequiresNight = false
                });
            }

            return list;
        }

        private static bool EnsureSummonItemAvailable(Player owner, TileEntity heart, Dictionary<int, int> counts, CraftingContext stations, int summonItemId, out bool isConsumable)
        {
            isConsumable = true;
            if (ContentSamples.ItemsByType.TryGetValue(summonItemId, out Item sample) && sample != null)
                isConsumable = sample.consumable;

            // Already in Magic Storage (unfavorited)?
            if (counts.TryGetValue(summonItemId, out int have) && have > 0)
                return true;

            // Non-consumable Calamity boss summons owned by Kirito count without ever touching Kirito's item!
            if (!isConsumable && owner.HasItem(summonItemId))
                return true;

            // Otherwise try crafting 1 from Magic Storage materials
            Item crafted = MagicStorageBridge.TryCraftFromStorage(heart, summonItemId, counts, stations, owner);
            if (crafted != null && !crafted.IsAir)
            {
                MagicStorageBridge.DepositOrDrop(heart, crafted, owner);
                counts[summonItemId] = (counts.TryGetValue(summonItemId, out int c) ? c : 0) + crafted.stack;
                return true;
            }

            return false;
        }

        private void TickPendingFarmCountdown(Player owner, GuildAIConfig cfg)
        {
            if (FastBrainRoamAndRally.IsBossCombatActive() || owner.dead || Main.invasionType != 0)
            {
                ClearPendingFarm();
                return;
            }

            if (pendingFarmRequiresNight && Main.dayTime)
            {
                Main.NewText("[AutoFarm] Dawn arrived — skipping " + PendingFarmBossName + " summon.", AutoFarmChatColor);
                ClearPendingFarm();
                return;
            }

            pendingFarmTicks--;

            if (pendingFarmTicks == 300)
            {
                Main.NewText("[AutoFarm] Summoning " + PendingFarmBossName + " in 5s! (/guild cancel to skip)", AutoFarmChatColor);
                return;
            }

            if (pendingFarmTicks > 0)
                return;

            // Time to summon!
            if (pendingFarmSummonConsumable)
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                {
                    ClearPendingFarm();
                    return;
                }
                Item consumed = MagicStorageBridge.WithdrawExact(heart, pendingFarmSummonItemType, 1, true);
                if (consumed == null || consumed.IsAir)
                {
                    Main.NewText("[AutoFarm] Summon item for " + PendingFarmBossName + " no longer available; skipping.", AutoFarmChatColor);
                    ClearPendingFarm();
                    return;
                }
            }

            int npcType = pendingFarmNpcType;
            string bossName = PendingFarmBossName;
            string req = pendingFarmRequester;
            ClearPendingFarm();

            if (npcType > 0)
            {
                NPC.SpawnOnPlayer(owner.whoAmI, npcType);
                try { SoundEngine.PlaySound(SoundID.Roar, owner.Center); } catch { }
                cooldownTicks = FarmCooldownTicks;
                Main.NewText("[AutoFarm] " + req + " summoned " + bossName + " for guild gold farming!", AutoFarmChatColor);
            }
        }

        private static int ResolveModNpcType(string modName, string npcName)
        {
            if (ModLoader.TryGetMod(modName, out Mod mod) && mod.TryFind<ModNPC>(npcName, out ModNPC mn))
                return mn.Type;
            return -1;
        }

        private static string FormatCoins(long copper)
        {
            if (copper <= 0)
                return "0g";
            long plat = copper / 1000000L;
            long gold = (copper % 1000000L) / 10000L;
            long silv = (copper % 10000L) / 100L;
            if (plat > 0)
                return plat + "p " + gold + "g";
            if (gold > 0)
                return silv > 0 ? (gold + "g " + silv + "s") : (gold + "g");
            return silv + "s";
        }
    }
}
