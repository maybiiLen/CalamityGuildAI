using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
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
        private const int FarmTransitMaxTicks = 4500;         // 75 seconds max travel to farm biome
        private const int FarmCooldownTicks = 36000;          // 10 minutes

        private int storageTick;
        private int sellTick;
        private int farmCheckTick;
        private int cooldownTicks;

        // Remote Biome Farm Boss State (Phase 1 = Summoner transit to biome, Phase 2 = 15s countdown -> spawn ON summoner!)
        private bool farmTransitActive;
        private int farmTransitTicksLeft;
        private int pendingFarmTicks;
        private int pendingFarmNpcType;
        private int pendingFarmSummonItemType;
        private bool pendingFarmSummonConsumable;
        private bool pendingFarmRequiresNight;
        private string pendingFarmRequester = "";
        private string pendingFarmStableId = "";
        private int pendingFarmSlotIndex = -1;
        private string pendingFarmBiomeLabel = "";
        private Vector2 pendingFarmTargetWorld;

        // Delayed post-kill remote coin & boss loot scoop into Magic Storage
        private int remoteScoopTicks;
        private Vector2 remoteScoopCenter;

        public string NeedsStorageMiningGoal { get; private set; } = "";
        public bool IsFarmBossPending => farmTransitActive || pendingFarmTicks > 0;
        public bool IsFarmTransitActive => farmTransitActive;
        public string PendingFarmBossName { get; private set; } = "";
        public string PendingFarmRequester => pendingFarmRequester;
        public string PendingFarmBiomeLabel => pendingFarmBiomeLabel;
        public int PendingFarmSecondsLeft => farmTransitActive ? 15 : (pendingFarmTicks + 59) / 60;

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
            farmTransitActive = false;
            farmTransitTicksLeft = 0;
            pendingFarmTicks = 0;
            pendingFarmNpcType = 0;
            pendingFarmSummonItemType = 0;
            pendingFarmSummonConsumable = false;
            pendingFarmRequiresNight = false;
            pendingFarmRequester = "";
            pendingFarmStableId = "";
            pendingFarmSlotIndex = -1;
            pendingFarmBiomeLabel = "";
            pendingFarmTargetWorld = Vector2.Zero;
            remoteScoopTicks = 0;
            remoteScoopCenter = Vector2.Zero;
            PendingFarmBossName = "";
            NeedsStorageMiningGoal = "";
        }

        public void ScheduleRemoteLootScoop(Vector2 worldCenter)
        {
            remoteScoopCenter = worldCenter;
            remoteScoopTicks = 20;
        }

        public bool TryGetFarmTransitTarget(int slotIndex, out Vector2 worldTarget, out bool anchored)
        {
            worldTarget = Vector2.Zero;
            anchored = false;
            if ((!farmTransitActive && pendingFarmTicks <= 0) || slotIndex < 0 || slotIndex != pendingFarmSlotIndex)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;

            worldTarget = pendingFarmTargetWorld;
            anchored = !farmTransitActive && pendingFarmTicks > 0;
            return true;
        }

        public bool IsMemberSummoningFarmBoss(string stableId, string memberName)
        {
            if (!farmTransitActive && pendingFarmTicks <= 0)
                return false;
            if (!string.IsNullOrEmpty(stableId) && string.Equals(pendingFarmStableId, stableId, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(memberName) && string.Equals(pendingFarmRequester, memberName, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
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

                if (remoteScoopTicks > 0)
                {
                    remoteScoopTicks--;
                    if (remoteScoopTicks == 0)
                        ScoopRemoteBossDropsIntoStorage(owner, remoteScoopCenter, cfg);
                }

                if (farmTransitActive)
                    TickFarmTransit(owner, cfg);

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

        public List<ItemValuationResult> GetSellPreview(Player owner, TileEntity heart, int maxRows = 12)
        {
            var preview = new List<ItemValuationResult>();
            if (owner == null || !owner.active || heart == null)
                return preview;

            GuildSquadGearSnapshot squadSnap = GuildItemValuation.BuildSquadSnapshot(owner);
            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);

            foreach (var kv in counts)
            {
                if (!ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || sample.IsAir)
                    continue;
                ItemValuationResult val = GuildItemValuation.Evaluate(sample, squadSnap, kv.Value, false);
                if (val.ShouldSell && val.SellCount > 0 && val.UnitSellCopper > 0L)
                    preview.Add(val);
            }

            // Deterministic ordering: lowest KeepWeight (most obsolete) first, then highest total gold payout!
            preview.Sort((a, b) =>
            {
                int cmp = a.KeepWeight.CompareTo(b.KeepWeight);
                if (cmp != 0) return cmp;
                long pa = a.UnitSellCopper * a.SellCount;
                long pb = b.UnitSellCopper * b.SellCount;
                int pcmp = pb.CompareTo(pa);
                if (pcmp != 0) return pcmp;
                return a.ItemType.CompareTo(b.ItemType);
            });

            if (preview.Count > maxRows)
                preview.RemoveRange(maxRows, preview.Count - maxRows);
            return preview;
        }

        public int RunAutoSellDuplicates(Player owner, TileEntity heart, bool force = false)
        {
            if (owner == null || !owner.active || heart == null)
                return 0;

            var cfg = GuildAIConfig.Instance;
            if (!force && cfg != null && !cfg.AutoSellObsoleteGear)
                return 0;

            GuildSquadGearSnapshot squadSnap = GuildItemValuation.BuildSquadSnapshot(owner);
            var candidates = GetSellPreview(owner, heart, force ? 60 : 25);
            if (candidates.Count == 0)
                return 0;

            int soldItems = 0;
            long earnedCopper = 0L;
            int maxPerPass = force ? 60 : 25;
            var soldNames = new List<string>(4);

            for (int i = 0; i < candidates.Count && soldItems < maxPerPass; i++)
            {
                ItemValuationResult val = candidates[i];
                int qty = Math.Min(val.SellCount, maxPerPass - soldItems);
                int soldThisType = 0;

                for (int k = 0; k < qty; k++)
                {
                    // Prefer unprefixed / weakest copies first so Kirito's best reforged gear stays untouched!
                    Item taken = MagicStorageBridge.WithdrawExact(heart, val.ItemType, 1, true);
                    if (taken == null || taken.IsAir)
                        break;

                    earnedCopper += val.UnitSellCopper;
                    soldItems++;
                    soldThisType++;
                }

                if (soldThisType > 0 && soldNames.Count < 4)
                    soldNames.Add(soldThisType > 1 ? (soldThisType + "x " + val.ItemName) : val.ItemName);
            }

            if (soldItems > 0 && earnedCopper > 0L)
            {
                MagicStorageBridge.DepositCopperCoins(heart, earnedCopper, owner);
                if (cfg == null || cfg.ShowGuildChatUpdates)
                {
                    string detail = soldNames.Count > 0 ? (" (" + string.Join(", ", soldNames) + ")") : "";
                    Main.NewText(
                        "[Economy] Sold " + soldItems + " obsolete/excess items" + detail + " to " +
                        squadSnap.HappiestVendorName + " for +" + FormatCoins(earnedCopper) + "!",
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
            if (!farmTransitActive && pendingFarmTicks <= 0)
                return false;

            string skippedName = PendingFarmBossName;
            ClearPendingFarm();
            Main.NewText("[AutoFarm] Canceled scheduled " + skippedName + " summon.", AutoFarmChatColor);
            return true;
        }

        private void ClearPendingFarm()
        {
            farmTransitActive = false;
            farmTransitTicksLeft = 0;
            pendingFarmTicks = 0;
            pendingFarmNpcType = 0;
            pendingFarmSummonItemType = 0;
            pendingFarmSummonConsumable = false;
            pendingFarmRequiresNight = false;
            pendingFarmRequester = "";
            pendingFarmStableId = "";
            pendingFarmSlotIndex = -1;
            pendingFarmBiomeLabel = "";
            pendingFarmTargetWorld = Vector2.Zero;
            PendingFarmBossName = "";
        }

        private void CheckAutoFarmTrigger(Player owner, GuildAIConfig cfg)
        {
            if (farmTransitActive || pendingFarmTicks > 0 || cooldownTicks > 0)
                return;
            if (FastBrainRoamAndRally.IsBossCombatActive() || owner.dead || Main.invasionType != 0 || Main.bloodMoon || Main.eclipse)
                return;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return;

            long reserveGold = cfg != null ? cfg.GoldReserveForKirito : 25;
            // While All-Hands Megabuilds/Base Builds are actively constructing, pause AutoFarm Boss summons unless gold is critically depleted!
            bool buildingNow = (cfg == null || cfg.EnableAllHandsBuildPriority) &&
                               GuildArchitectSystem.Instance != null &&
                               GuildArchitectSystem.Instance.HasActiveProject;
            long triggerCopper = (buildingNow ? (reserveGold - 2L) : (reserveGold + 15L)) * 10000L;
            long bankCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);

            if (bankCopper >= Math.Max(0L, triggerCopper))
                return;

            ScheduleFarmBoss(owner, "Yuuki", "");
        }

        public bool ScheduleFarmBoss(Player owner, string requesterName = "", string explicitBoss = "")
        {
            if (owner == null || !owner.active)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive() || Main.invasionType != 0 || Main.bloodMoon || Main.eclipse)
                return false;
            if (farmTransitActive || pendingFarmTicks > 0)
                return false;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return false;

            GuildMember summoner = ResolveFarmSummoner(owner, requesterName);
            if (summoner == null || summoner.Body == null || !summoner.Body.active || summoner.Body.dead)
                return false;

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            CraftingContext stations = MagicStorageBridge.GetAvailableStations(heart);

            // v5.2.0 Safe Farm Boss Table — Queen Bee REMOVED (no more Jungle surface enrages!); fast safe farm pool!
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

                Vector2 remoteArena = PickRemoteFarmArena(owner, summoner.Body.Center, cand.TargetBiome);
                if (remoteArena == Vector2.Zero)
                    continue;

                long bankCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                string goldStr = FormatCoins(bankCopper);

                farmTransitActive = true;
                farmTransitTicksLeft = FarmTransitMaxTicks;
                pendingFarmTicks = 0;
                pendingFarmNpcType = cand.NpcType;
                pendingFarmSummonItemType = cand.SummonItemId;
                pendingFarmSummonConsumable = isConsumable;
                pendingFarmRequiresNight = cand.RequiresNight;
                pendingFarmRequester = summoner.Name;
                pendingFarmStableId = summoner.StableId;
                pendingFarmSlotIndex = summoner.SlotIndex;
                pendingFarmBiomeLabel = cand.BiomeLabel;
                pendingFarmTargetWorld = remoteArena;
                PendingFarmBossName = cand.BossName;

                Main.NewText(
                    "[AutoFarm] Bank is low (" + goldStr + ") — " + summoner.Name + " is heading to " + cand.BiomeLabel +
                    " to summon " + cand.BossName + " away from base! (Click [AutoFarm] or /guild cancel to skip)",
                    AutoFarmChatColor);

                AntigravityBridge.Instance?.RequestImmediateExport();
                return true;
            }

            return false;
        }

        private static GuildMember ResolveFarmSummoner(Player owner, string preferredName)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return null;

            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                for (int i = 0; i < members.Count; i++)
                {
                    if (string.Equals(members[i].Name, preferredName.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        members[i].Body != null && members[i].Body.active && !members[i].Body.dead)
                        return members[i];
                }
            }

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m.Body == null || !m.Body.active || m.Body.dead)
                    continue;
                if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(m.SlotIndex))
                    continue;
                if (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex))
                    continue;
                if (GuildFishingSystem.Instance != null && GuildFishingSystem.Instance.IsMemberFishing(m.SlotIndex))
                    continue;
                return m;
            }

            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Body != null && members[i].Body.active && !members[i].Body.dead)
                    return members[i];
            }
            return null;
        }

        private static Vector2 PickRemoteFarmArena(Player owner, Vector2 summonerCenter, string targetBiome)
        {
            const float minDistFromOwnerPx = 190f * 16f;
            Vector2 best = Vector2.Zero;

            if (string.Equals(targetBiome, "jungle", StringComparison.OrdinalIgnoreCase))
            {
                // v5.2.0 FIX: ALWAYS summon Queen Bee in the UNDERGROUND Jungle (never Surface Jungle!) so Infernum Queen Bee NEVER enrages!
                if (WorldBiomeLocator.TryGetBiomeAnchors("jungle_hunt", out List<Point> ugPts) && ugPts != null)
                {
                    int minUgY = (int)Main.rockLayer + 25;
                    for (int i = 0; i < ugPts.Count; i++)
                    {
                        Point pt = ugPts[i];
                        if (pt.Y < minUgY) continue;
                        Vector2 cand = new Vector2(pt.X * 16f + 8f, pt.Y * 16f);
                        if (Vector2.Distance(cand, owner.Center) >= minDistFromOwnerPx)
                        {
                            best = cand;
                            break;
                        }
                    }
                }
                if (best == Vector2.Zero)
                {
                    Vector2 wp = WorldBiomeLocator.PickWaypointForGoal("jungle_hunt", summonerCenter, 1);
                    if (wp != Vector2.Zero && Vector2.Distance(wp, owner.Center) >= minDistFromOwnerPx)
                        best = new Vector2(wp.X, Math.Max(wp.Y, ((int)Main.rockLayer + 35) * 16f));
                }
            }
            else if (string.Equals(targetBiome, "desert", StringComparison.OrdinalIgnoreCase))
            {
                var cands = WorldBiomeLocator.GetTownCandidates("desert");
                if (cands != null)
                {
                    for (int i = 0; i < cands.Count; i++)
                    {
                        Point pt = cands[i];
                        Vector2 cand = new Vector2(pt.X * 16f + 8f, Math.Max(75, pt.Y - 6) * 16f);
                        if (Vector2.Distance(cand, owner.Center) >= minDistFromOwnerPx)
                        {
                            best = cand;
                            break;
                        }
                    }
                }
            }
            else if (string.Equals(targetBiome, "evil", StringComparison.OrdinalIgnoreCase))
            {
                Vector2 wp = WorldBiomeLocator.PickWaypointForGoal("evil_cavern", summonerCenter, 2);
                if (wp != Vector2.Zero && Vector2.Distance(wp, owner.Center) >= minDistFromOwnerPx)
                    best = wp;
            }

            if (best == Vector2.Zero && string.Equals(targetBiome, "surface", StringComparison.OrdinalIgnoreCase))
            {
                int ownerTx = (int)(owner.Center.X / 16f);
                int dir = (ownerTx > Main.maxTilesX / 2) ? -1 : 1;
                int tx = Math.Clamp(ownerTx + dir * 260, 140, Main.maxTilesX - 140);
                int sy = WorldBiomeLocator.FindSurfaceY(tx);
                best = new Vector2(tx * 16f + 8f, Math.Max(75, sy - 6) * 16f);
            }

            return best;
        }

        private sealed class FarmBossCandidate
        {
            public string BossName;
            public int NpcType;
            public int SummonItemId;
            public bool ConditionMet;
            public bool RequiresNight;
            public string TargetBiome;
            public string BiomeLabel;
        }

        private static List<FarmBossCandidate> BuildSafeFarmBossCandidates()
        {
            var list = new List<FarmBossCandidate>();

            list.Add(new FarmBossCandidate
            {
                BossName = "King Slime",
                NpcType = NPCID.KingSlime,
                SummonItemId = ItemID.SlimeCrown,
                ConditionMet = NPC.downedSlimeKing,
                RequiresNight = false,
                TargetBiome = "surface",
                BiomeLabel = "Distant Surface Arena"
            });

            list.Add(new FarmBossCandidate
            {
                BossName = "Eye of Cthulhu",
                NpcType = NPCID.EyeofCthulhu,
                SummonItemId = ItemID.SuspiciousLookingEye,
                ConditionMet = !Main.dayTime && NPC.downedBoss1,
                RequiresNight = true,
                TargetBiome = "surface",
                BiomeLabel = "Distant Surface Arena"
            });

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
                    RequiresNight = false,
                    TargetBiome = "desert",
                    BiomeLabel = "the Desert"
                });
            }

            if (WorldGen.crimson)
            {
                list.Add(new FarmBossCandidate
                {
                    BossName = "Brain of Cthulhu",
                    NpcType = NPCID.BrainofCthulhu,
                    SummonItemId = ItemID.BloodySpine,
                    ConditionMet = NPC.downedBoss2,
                    RequiresNight = false,
                    TargetBiome = "evil",
                    BiomeLabel = "the Crimson"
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
                    RequiresNight = false,
                    TargetBiome = "evil",
                    BiomeLabel = "the Corruption"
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

        private void TickFarmTransit(Player owner, GuildAIConfig cfg)
        {
            if (FastBrainRoamAndRally.IsBossCombatActive() || Main.invasionType != 0)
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

            if (!CompanionBridge.IsActiveCompanion(pendingFarmSlotIndex, out Player summoner) || summoner.dead)
            {
                ClearPendingFarm();
                return;
            }

            if (--farmTransitTicksLeft <= 0)
            {
                Main.NewText("[AutoFarm] " + pendingFarmRequester + " could not reach " + pendingFarmBiomeLabel + " in time; skipping.", AutoFarmChatColor);
                ClearPendingFarm();
                return;
            }

            if (Vector2.Distance(summoner.Center, pendingFarmTargetWorld) <= 10f * 16f)
            {
                farmTransitActive = false;
                pendingFarmTicks = FarmCountdownTicks;
                Main.NewText(
                    "[AutoFarm] " + pendingFarmRequester + " reached " + pendingFarmBiomeLabel + " — summoning " + PendingFarmBossName +
                    " in 15s! Guildmates will rally to " + pendingFarmRequester + " (you're safe at base; /guild watch to spectate)!",
                    AutoFarmChatColor);
                AntigravityBridge.Instance?.RequestImmediateExport();
            }
        }

        private void TickPendingFarmCountdown(Player owner, GuildAIConfig cfg)
        {
            if (FastBrainRoamAndRally.IsBossCombatActive() || Main.invasionType != 0)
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

            if (!CompanionBridge.IsActiveCompanion(pendingFarmSlotIndex, out Player summoner) || summoner.dead)
            {
                Main.NewText("[AutoFarm] " + pendingFarmRequester + " was knocked out before summoning; skipping.", AutoFarmChatColor);
                ClearPendingFarm();
                return;
            }

            pendingFarmTicks--;

            if (pendingFarmTicks == 300)
            {
                Main.NewText("[AutoFarm] " + pendingFarmRequester + " summoning " + PendingFarmBossName + " in " + pendingFarmBiomeLabel + " in 5s! (/guild cancel to skip)", AutoFarmChatColor);
                return;
            }

            if (pendingFarmTicks > 0)
                return;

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
            string biomeLabel = pendingFarmBiomeLabel;
            int sumSlot = pendingFarmSlotIndex;
            Vector2 arenaPos = summoner.Center;
            ClearPendingFarm();

            if (npcType > 0 && CompanionBridge.IsActiveCompanion(sumSlot, out Player liveSummoner) && !liveSummoner.dead)
            {
                FastBrainRoamAndRally.Instance?.BeginAiSummonedBoss(sumSlot, req, bossName, arenaPos);
                NPC.SpawnOnPlayer(sumSlot, npcType);
                try { SoundEngine.PlaySound(SoundID.Roar, liveSummoner.Center); } catch { }
                cooldownTicks = FarmCooldownTicks;
                Main.NewText(
                    "[AutoFarm] " + req + " summoned " + bossName + " in " + biomeLabel + "! Raid squad warped to " + req + " — type /guild watch to spectate!",
                    AutoFarmChatColor);
            }
        }

        private static void ScoopRemoteBossDropsIntoStorage(Player owner, Vector2 worldCenter, GuildAIConfig cfg)
        {
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null || owner == null || !owner.active)
                    return;

                const float scoopRadiusPx = 65f * 16f;
                float r2 = scoopRadiusPx * scoopRadiusPx;
                int scoopedStacks = 0;
                long scoopedCopper = 0L;

                for (int i = 0; i < Main.maxItems; i++)
                {
                    Item it = Main.item[i];
                    if (it == null || !it.active || it.IsAir || it.stack <= 0)
                        continue;
                    if (Vector2.DistanceSquared(it.Center, worldCenter) > r2)
                        continue;

                    bool isBag = it.type > 0 && it.type < ItemID.Sets.BossBag.Length && ItemID.Sets.BossBag[it.type];
                    if (isBag && Vector2.Distance(owner.Center, worldCenter) < 90f * 16f)
                        continue;

                    if (it.IsACoin)
                    {
                        long mult = it.type == ItemID.PlatinumCoin ? 1000000L
                            : it.type == ItemID.GoldCoin ? 10000L
                            : it.type == ItemID.SilverCoin ? 100L : 1L;
                        scoopedCopper += mult * it.stack;
                    }

                    Item copy = it.Clone();
                    if (MagicStorageBridge.DepositItem(heart, copy, out Item rem))
                    {
                        it.TurnToAir();
                        it.active = false;
                        scoopedStacks++;
                    }
                    else if (rem != null && rem.stack < it.stack)
                    {
                        it.stack = rem.stack;
                        scoopedStacks++;
                    }
                }

                if (scoopedStacks > 0 && (cfg == null || cfg.ShowGuildChatUpdates))
                {
                    string coinNote = scoopedCopper > 0 ? (" (+" + FormatCoins(scoopedCopper) + ")") : "";
                    Main.NewText("[AutoFarm] Squad collected " + scoopedStacks + " dropped boss loot stacks into Magic Storage" + coinNote + "!", EconomyChatColor);
                }
            }
            catch { }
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
