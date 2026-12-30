using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI18
{
    public class FishingJob
    {
        public string AssigneeName = "";
        public string StableId = "";
        public int SlotIndex = -1;
        public string BiomeKey = "Forest";
        public int LiquidType = LiquidID.Water;
        public Point DockTile;
        public Point WaterTile;
        public int WaterCount;
        public int TicksRemaining;
        public int BiteTimer;
        public bool IsBiting;
        public int BiteAnimTicks;
        public bool AutoBrew = true;
        public int CatchesThisSession;

        internal bool Arrived;
        internal bool DockBuilt;
        internal int LastCatchItemType;
    }

    public class GuildFishingSystem : ModSystem
    {
        public static GuildFishingSystem Instance { get; private set; }

        private const int MaxSimultaneousAnglers = 2;
        private const int KiritoBaitReserve = 10;
        private const int TargetBrewPotionStack = 30;

        private static readonly Color FishChatColor = new Color(120, 225, 255);
        private static readonly Color BrewChatColor = new Color(155, 245, 195);

        private static readonly int[] SafeBaitPriority = new int[]
        {
            ItemID.MasterBait,
            ItemID.EnchantedNightcrawler,
            ItemID.LightningBug,
            ItemID.JourneymanBait,
            ItemID.Worm,
            ItemID.Firefly,
            ItemID.ApprenticeBait
        };

        private static readonly int[] BaseBrewTargets = new int[]
        {
            ItemID.EndurancePotion,
            ItemID.LifeforcePotion,
            ItemID.WrathPotion,
            ItemID.RagePotion,
            ItemID.SummoningPotion,
            ItemID.AmmoReservationPotion,
            ItemID.InfernoPotion,
            ItemID.HeartreachPotion,
            ItemID.FishingPotion,
            ItemID.CratePotion
        };

        private readonly List<FishingJob> activeJobs = new List<FishingJob>();
        private int calamityBloodwormId = -1;
        private int calamitySoaringPotionId = -1;
        private int calamityShadowPotionId = -1;
        private bool resolvedModIds;

        public int ActiveJobCount => activeJobs.Count;

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            Instance = null;
            activeJobs.Clear();
            resolvedModIds = false;
        }

        public override void OnWorldLoad()
        {
            activeJobs.Clear();
            resolvedModIds = false;
        }

        public override void OnWorldUnload()
        {
            activeJobs.Clear();
        }

        private void EnsureModIds()
        {
            if (resolvedModIds)
                return;
            resolvedModIds = true;
            calamityBloodwormId = CalamityProgressionDB.ResolveItemType("CalamityMod:BloodwormItem");
            calamitySoaringPotionId = CalamityProgressionDB.ResolveItemType("CalamityMod:SoaringPotion");
            calamityShadowPotionId = CalamityProgressionDB.ResolveItemType("CalamityMod:ShadowPotion");
        }

        private bool IsBlacklistedBossBait(int itemType)
        {
            EnsureModIds();
            if (itemType == ItemID.TruffleWorm ||
                itemType == ItemID.GoldWorm ||
                itemType == ItemID.LadyBug ||
                itemType == ItemID.GoldLadyBug)
                return true;
            if (calamityBloodwormId > 0 && itemType == calamityBloodwormId)
                return true;
            return false;
        }

        public bool AssignFishing(Player owner, string assigneeName, string biomeKey, int durationMinutes = 5, bool autoBrew = true)
        {
            if (owner == null || !owner.active)
                return false;

            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return false;

            GuildMember chosen = PickAngler(members, assigneeName);
            if (chosen == null || chosen.Body == null)
                return false;

            string normBiome = string.IsNullOrWhiteSpace(biomeKey) ? "Forest" : biomeKey.Trim();
            string bkLower = normBiome.ToLowerInvariant();
            int liquidType = LiquidID.Water;
            if (bkLower == "hell" || bkLower == "underworld" || bkLower == "lava")
                liquidType = LiquidID.Lava;
            else if (bkLower == "honey" || bkLower == "hive")
                liquidType = LiquidID.Honey;

            string locatorBiome = (liquidType == LiquidID.Honey && bkLower == "honey") ? "Jungle" : normBiome;
            if (!WorldBiomeLocator.TryFindFishingPond(locatorBiome, liquidType, out Point dockTile, out Point waterTile, out int waterCount))
            {
                if (liquidType == LiquidID.Honey)
                {
                    if (!WorldBiomeLocator.TryFindFishingPond("Jungle", LiquidID.Honey, out dockTile, out waterTile, out waterCount))
                        return false;
                }
                else
                {
                    return false;
                }
            }

            // Replace existing job for this same member if already fishing
            for (int i = activeJobs.Count - 1; i >= 0; i--)
            {
                if (string.Equals(activeJobs[i].StableId, chosen.StableId, StringComparison.OrdinalIgnoreCase))
                    activeJobs.RemoveAt(i);
            }

            // Enforce simultaneous angler cap (2)
            while (activeJobs.Count >= MaxSimultaneousAnglers)
                activeJobs.RemoveAt(0);

            int clampedMin = Math.Clamp(durationMinutes, 1, 30);
            var job = new FishingJob
            {
                AssigneeName = chosen.Name,
                StableId = chosen.StableId,
                SlotIndex = chosen.SlotIndex,
                BiomeKey = normBiome,
                LiquidType = liquidType,
                DockTile = dockTile,
                WaterTile = waterTile,
                WaterCount = waterCount,
                TicksRemaining = clampedMin * 3600,
                BiteTimer = Main.rand.Next(420, 680),
                IsBiting = false,
                BiteAnimTicks = 0,
                AutoBrew = autoBrew,
                CatchesThisSession = 0,
                Arrived = false,
                DockBuilt = false
            };

            activeJobs.Add(job);

            // Best-effort: equip an unfavorited fishing rod from Magic Storage if angler has none
            TryEquipRodFromStorage(chosen);

            var cfg = GuildAIConfig.Instance;
            if (cfg == null || cfg.ShowGuildChatUpdates)
            {
                Main.NewText(
                    "[Fishing] " + chosen.Name + " headed to " + FormatBiomeName(normBiome) +
                    " to fish (" + clampedMin + "m, " + waterCount + " liquid tiles)!",
                    FishChatColor);
            }

            return true;
        }

        private GuildMember PickAngler(List<GuildMember> members, string explicitName)
        {
            if (!string.IsNullOrWhiteSpace(explicitName))
            {
                string want = explicitName.Trim();
                for (int i = 0; i < members.Count; i++)
                {
                    if (members[i].Body != null && members[i].Body.active &&
                        string.Equals(members[i].Name, want, StringComparison.OrdinalIgnoreCase))
                        return members[i];
                }
                for (int i = 0; i < members.Count; i++)
                {
                    if (members[i].Body != null && members[i].Body.active &&
                        members[i].Name.StartsWith(want, StringComparison.OrdinalIgnoreCase))
                        return members[i];
                }
            }

            string[] preferred = new string[] { "Eugeo", "Silica", "Sinon", "Asuna", "Alice" };
            for (int p = 0; p < preferred.Length; p++)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m.Body == null || !m.Body.active || m.Body.dead)
                        continue;
                    if (!string.Equals(m.Name, preferred[p], StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (IsStableIdFishing(m.StableId))
                        continue;
                    if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(m.SlotIndex))
                        continue;
                    if (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex))
                        continue;
                    return m;
                }
            }

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m.Body == null || !m.Body.active || m.Body.dead)
                    continue;
                if (IsStableIdFishing(m.StableId))
                    continue;
                if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(m.SlotIndex))
                    continue;
                if (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex))
                    continue;
                return m;
            }

            return null;
        }

        private bool IsStableIdFishing(string stableId)
        {
            for (int i = 0; i < activeJobs.Count; i++)
            {
                if (string.Equals(activeJobs[i].StableId, stableId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void TryEquipRodFromStorage(GuildMember m)
        {
            try
            {
                Item cur = CompanionBridge.GetFishingRod(m);
                if (cur != null && !cur.IsAir && cur.fishingPole >= 20)
                    return;

                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                    return;

                var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                int bestType = 0;
                int bestPow = cur != null && !cur.IsAir ? cur.fishingPole : 0;

                foreach (var kv in counts)
                {
                    if (kv.Value <= 1) // Leave at least 1 spare rod for Kirito!
                        continue;
                    if (ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) && sample != null && sample.fishingPole > bestPow)
                    {
                        bestPow = sample.fishingPole;
                        bestType = kv.Key;
                    }
                }

                if (bestType > 0)
                {
                    Item rod = MagicStorageBridge.WithdrawExact(heart, bestType, 1, false);
                    if (rod != null && !rod.IsAir)
                    {
                        Item old = CompanionBridge.SetFishingRod(m, rod);
                        if (old != null && !old.IsAir)
                            MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    }
                }
            }
            catch { }
        }

        public bool IsMemberFishing(int slotIndex)
        {
            if (slotIndex < 0)
                return false;
            for (int i = 0; i < activeJobs.Count; i++)
            {
                if (activeJobs[i].SlotIndex == slotIndex)
                    return true;
            }
            return false;
        }

        public bool TryGetFishingTarget(int slotIndex, out Vector2 worldPos, out bool anchored)
        {
            worldPos = Vector2.Zero;
            anchored = false;
            if (slotIndex < 0)
                return false;

            for (int i = 0; i < activeJobs.Count; i++)
            {
                FishingJob job = activeJobs[i];
                if (job.SlotIndex == slotIndex)
                {
                    worldPos = new Vector2(job.DockTile.X * 16f + 8f, job.DockTile.Y * 16f);
                    anchored = job.Arrived;
                    return true;
                }
            }
            return false;
        }

        public bool TryGetJobForMember(string stableId, string memberName, out FishingJob job)
        {
            job = null;
            for (int i = 0; i < activeJobs.Count; i++)
            {
                FishingJob j = activeJobs[i];
                if ((!string.IsNullOrEmpty(stableId) && string.Equals(j.StableId, stableId, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(memberName) && string.Equals(j.AssigneeName, memberName, StringComparison.OrdinalIgnoreCase)))
                {
                    job = j;
                    return true;
                }
            }
            return false;
        }

        public List<FishingJob> GetActiveJobsSnapshot()
        {
            return new List<FishingJob>(activeJobs);
        }

        public void CancelFishing(string assigneeName = null)
        {
            if (string.IsNullOrWhiteSpace(assigneeName))
            {
                activeJobs.Clear();
                return;
            }

            string target = assigneeName.Trim();
            for (int i = activeJobs.Count - 1; i >= 0; i--)
            {
                if (string.Equals(activeJobs[i].AssigneeName, target, StringComparison.OrdinalIgnoreCase))
                    activeJobs.RemoveAt(i);
            }
        }

        public List<string> GetActiveFishingSummaries()
        {
            var list = new List<string>();
            for (int i = 0; i < activeJobs.Count; i++)
            {
                FishingJob j = activeJobs[i];
                int minsLeft = Math.Max(0, (j.TicksRemaining + 3599) / 3600);
                string status = j.Arrived ? "fishing" : "traveling to";
                list.Add(j.AssigneeName + " " + status + " " + FormatBiomeName(j.BiomeKey) +
                    " (" + j.CatchesThisSession + " caught, ~" + minsLeft + "m left)");
            }
            return list;
        }

        public static string FormatBiomeName(string biomeKey)
        {
            if (string.IsNullOrWhiteSpace(biomeKey))
                return "Forest";
            string s = biomeKey.Trim().Replace("_", " ");
            if (s.Length == 1)
                return s.ToUpperInvariant();
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0 || activeJobs.Count == 0)
                return;

            try
            {
                Player owner = Main.LocalPlayer;
                if (owner == null || !owner.active)
                    return;

                // Pause fishing while a boss is active so anglers rally to Kirito cleanly
                if (FastBrainRoamAndRally.IsBossCombatActive())
                    return;

                var cfg = GuildAIConfig.Instance;
                var members = CompanionBridge.GetAllActiveMembers(owner);

                for (int i = activeJobs.Count - 1; i >= 0; i--)
                {
                    FishingJob job = activeJobs[i];
                    GuildMember m = FindMember(members, job.StableId);
                    if (m == null || m.Body == null || !m.Body.active)
                        continue;

                    job.SlotIndex = m.SlotIndex;
                    job.AssigneeName = m.Name;

                    Player body = m.Body;
                    if (body.dead)
                    {
                        job.Arrived = false;
                        continue;
                    }

                    Vector2 dockWorld = new Vector2(job.DockTile.X * 16f + 8f, job.DockTile.Y * 16f);
                    float dist = Vector2.Distance(body.Center, dockWorld);
                    if (dist <= 72f)
                        job.Arrived = true;
                    else if (dist > 112f)
                        job.Arrived = false;

                    if (!job.Arrived)
                        continue;

                    if (!job.DockBuilt)
                    {
                        job.DockBuilt = true;
                        EnsureFishingDock(job.DockTile);
                    }

                    // Keep angler facing the fishing pond
                    float waterWorldX = job.WaterTile.X * 16f + 8f;
                    body.direction = waterWorldX >= body.Center.X ? 1 : -1;

                    if (job.IsBiting)
                    {
                        SpawnBiteSplashDust(job);
                        if (--job.BiteAnimTicks <= 0)
                        {
                            job.IsBiting = false;
                            PerformAuthenticCatch(owner, m, job, cfg);
                        }
                    }
                    else
                    {
                        if (--job.BiteTimer <= 0)
                        {
                            job.IsBiting = true;
                            job.BiteAnimTicks = 42;
                        }
                    }

                    if (--job.TicksRemaining <= 0)
                    {
                        if (job.AutoBrew)
                        {
                            TileEntity heart = MagicStorageBridge.FindStorageHeart();
                            if (heart != null)
                                RunAutoBrewPotions(heart, owner);
                        }

                        if (cfg == null || cfg.ShowGuildChatUpdates)
                        {
                            Main.NewText(
                                "[Fishing] " + job.AssigneeName + " finished fishing " + FormatBiomeName(job.BiomeKey) +
                                " (" + job.CatchesThisSession + " catches stored)!",
                                FishChatColor);
                        }

                        activeJobs.RemoveAt(i);
                    }
                }
            }
            catch { }
        }

        private static GuildMember FindMember(List<GuildMember> members, string stableId)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (string.Equals(members[i].StableId, stableId, StringComparison.OrdinalIgnoreCase))
                    return members[i];
            }
            return null;
        }

        private static void EnsureFishingDock(Point dockTile)
        {
            try
            {
                int floorY = Math.Clamp(dockTile.Y + 1, 50, Main.maxTilesY - 50);
                Tile directlyBelow = Framing.GetTileSafely(dockTile.X, floorY);
                bool hasFloor = directlyBelow.HasTile && (Main.tileSolid[directlyBelow.TileType] || Main.tileSolidTop[directlyBelow.TileType]);
                if (hasFloor)
                    return;

                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                int placedPlats = 0;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int tx = Math.Clamp(dockTile.X + dx, 50, Main.maxTilesX - 50);
                    Tile t = Framing.GetTileSafely(tx, floorY);
                    if (!t.HasTile && t.LiquidAmount == 0)
                    {
                        if (WorldGen.PlaceTile(tx, floorY, TileID.Platforms, true, false, -1, 0))
                        {
                            WorldGen.SquareTileFrame(tx, floorY, true);
                            placedPlats++;
                        }
                    }
                }

                // Consume matching wood/platforms from storage if present (never touch favorited)
                if (placedPlats > 0 && heart != null)
                {
                    Item tookPlat = MagicStorageBridge.WithdrawExact(heart, ItemID.WoodPlatform, placedPlats, true);
                    if (tookPlat == null)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Wood, Math.Max(1, (placedPlats + 1) / 2), true);
                }

                // Place 1 torch on dock edge if open air
                int torchX = Math.Clamp(dockTile.X - 1, 50, Main.maxTilesX - 50);
                int torchY = Math.Clamp(dockTile.Y, 50, Main.maxTilesY - 50);
                Tile tt = Framing.GetTileSafely(torchX, torchY);
                if (!tt.HasTile && tt.LiquidAmount == 0)
                {
                    if (WorldGen.PlaceTile(torchX, torchY, TileID.Torches, true, false, -1, 0))
                    {
                        WorldGen.SquareTileFrame(torchX, torchY, true);
                        if (heart != null)
                            MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, 1, true);
                    }
                }
            }
            catch { }
        }

        private static void SpawnBiteSplashDust(FishingJob job)
        {
            if (Main.GameUpdateCount % 4 != 0)
                return;

            Vector2 pos = new Vector2(job.WaterTile.X * 16f + 4f, job.WaterTile.Y * 16f);
            if (Vector2.DistanceSquared(Main.screenPosition + new Vector2(Main.screenWidth * 0.5f, Main.screenHeight * 0.5f), pos) > 1600f * 1600f)
                return;

            int dustType = job.LiquidType == LiquidID.Lava ? DustID.Lava :
                           (job.LiquidType == LiquidID.Honey ? DustID.Honey : DustID.Water);

            for (int d = 0; d < 2; d++)
            {
                Dust dust = Dust.NewDustDirect(pos, 10, 6, dustType, Main.rand.NextFloat(-1.8f, 1.8f), Main.rand.NextFloat(-2.6f, -0.8f));
                dust.scale = 1.1f;
            }
        }

        private void PerformAuthenticCatch(Player owner, GuildMember m, FishingJob job, GuildAIConfig cfg)
        {
            Player body = m.Body;
            if (body == null || !body.active)
                return;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            var counts = heart != null ? MagicStorageBridge.GetUnfavoritedItemCounts(heart) : new Dictionary<int, int>();

            // 1. Resolve fishing rod
            Item rodItem = CompanionBridge.GetFishingRod(m);
            if (rodItem == null || rodItem.IsAir || rodItem.fishingPole <= 0)
            {
                rodItem = new Item();
                rodItem.SetDefaults(ItemID.WoodFishingPole);
            }
            int rodPower = Math.Max(15, rodItem.fishingPole);
            int bobberType = rodItem.shoot > 0 ? rodItem.shoot : ProjectileID.BobberWooden;

            // 2. Resolve safe bait (strictly blacklists TruffleWorm/GoldWorm/LadyBug/GoldLadyBug/BloodwormItem, reserves >= 10 for Kirito!)
            Item baitItem = SelectSafeBait(m, heart, counts, out bool baitFromStorage);
            int baitPower = (baitItem != null && !baitItem.IsAir && baitItem.bait > 0) ? baitItem.bait : 15;

            bool hasFishingPot = counts.TryGetValue(ItemID.FishingPotion, out int fp) && fp > 0;
            bool hasCratePot = counts.TryGetValue(ItemID.CratePotion, out int cp) && cp > 0;

            int itemDrop = 0;
            int enemySpawn = 0;
            int computedPower = 30;
            Vector2 prevBodyPos = body.position;

            try
            {
                // Move companion body briefly onto pond coordinate for biome/height/ocean calculation
                body.position = new Vector2(job.WaterTile.X * 16f, Math.Max(50, job.WaterTile.Y - 2) * 16f);

                Main.SceneMetrics.ScanAndExportToMain(new SceneMetricsScanSettings
                {
                    BiomeScanCenterPositionInWorld = new Vector2(job.WaterTile.X * 16f, job.WaterTile.Y * 16f),
                    ScanOreFinderData = false
                });
                body.UpdateBiomes();

                float waterNeeded = job.LiquidType == LiquidID.Honey ? 100f : 300f;
                float waterQuality = Math.Min(1f, job.WaterCount / waterNeeded);
                float rawPower = rodPower + baitPower + (body.usedGummyWorm ? 3 : 0) + (hasFishingPot ? 15 : 0);
                try { PlayerLoader.GetFishingLevel(body, rodItem, baitItem, ref rawPower); } catch { }

                int fishingLevel = Math.Max(1, (int)Math.Round(rawPower * waterQuality));
                computedPower = fishingLevel;

                int heightLevel = ComputeHeightLevel(job.WaterTile.Y);
                var attempt = new FishingAttempt
                {
                    X = job.WaterTile.X,
                    Y = job.WaterTile.Y,
                    bobberType = bobberType,
                    waterTilesCount = job.WaterCount,
                    waterNeededToFish = (int)waterNeeded,
                    waterQuality = waterQuality,
                    inLava = job.LiquidType == LiquidID.Lava,
                    inHoney = job.LiquidType == LiquidID.Honey,
                    CanFishInLava = job.LiquidType == LiquidID.Lava,
                    fishingLevel = fishingLevel,
                    heightLevel = heightLevel,
                    common = Main.rand.Next(Math.Max(2, 150 / Math.Max(1, fishingLevel))) == 0,
                    uncommon = Main.rand.Next(Math.Max(3, 300 / Math.Max(1, fishingLevel))) == 0,
                    rare = Main.rand.Next(Math.Max(4, 1050 / Math.Max(1, fishingLevel))) == 0,
                    veryrare = Main.rand.Next(Math.Max(5, 2250 / Math.Max(1, fishingLevel))) == 0,
                    legendary = Main.rand.Next(Math.Max(6, 4500 / Math.Max(1, fishingLevel))) == 0,
                    crate = Main.rand.Next(100) < (hasCratePot ? 25 : 10),
                    questFish = GetDesiredQuestFish(counts, owner),
                    playerFishingConditions = new PlayerFishingConditions
                    {
                        Pole = rodItem,
                        Bait = baitItem,
                        FinalFishingLevel = fishingLevel,
                        LevelMultipliers = waterQuality
                    }
                };

                try { PlayerLoader.ModifyFishingAttempt(body, ref attempt); } catch { }

                itemDrop = ResolveVanillaFishingDrop(body, attempt);

                AdvancedPopupRequest sonar = default(AdvancedPopupRequest);
                Vector2 sonarPos = new Vector2(job.WaterTile.X * 16f, job.WaterTile.Y * 16f);
                try { PlayerLoader.CatchFish(body, attempt, ref itemDrop, ref enemySpawn, ref sonar, ref sonarPos); } catch { }

                // CRITICAL: NEVER spawn fishing enemies (Dreadnautilus, Duke Fishron, etc.) off-screen!
                enemySpawn = 0;
            }
            finally
            {
                body.position = prevBodyPos;
                Main.SceneMetrics.ScanAndExportToMain(new SceneMetricsScanSettings
                {
                    BiomeScanCenterPositionInWorld = Main.LocalPlayer.Center,
                    VisualScanArea = Utils.CenteredRectangle(Main.LocalPlayer.Center, new Vector2(Main.screenWidth, Main.screenHeight)),
                    ScanOreFinderData = false
                });
                Main.LocalPlayer.UpdateBiomes();
            }

            // Consume 1 safe bait with vanilla conservation chance: 1 / (1 + baitPower / 6)
            if (baitFromStorage && heart != null && baitItem != null && !baitItem.IsAir && !IsBlacklistedBossBait(baitItem.type))
            {
                float consumeChance = 1f / (1f + baitPower / 6f);
                if (Main.rand.NextFloat() < consumeChance && counts.TryGetValue(baitItem.type, out int haveBait) && haveBait > KiritoBaitReserve)
                    MagicStorageBridge.WithdrawExact(heart, baitItem.type, 1, true);
            }

            if (itemDrop <= 0)
                itemDrop = ItemID.Bass;

            Item caught = new Item();
            caught.SetDefaults(itemDrop);
            if (!caught.IsAir)
            {
                caught.stack = 1;
                MagicStorageBridge.DepositOrDrop(heart, caught, owner);

                job.CatchesThisSession++;
                job.LastCatchItemType = itemDrop;

                bool isCrate = IsCrateItem(itemDrop);
                MemberRecord rec = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(m) : null;
                if (rec != null)
                {
                    rec.FishCaught++;
                    if (isCrate)
                        rec.CratesCaught++;
                }

                bool isQuest = !Main.anglerQuestFinished &&
                    Main.anglerQuest >= 0 && Main.anglerQuest < Main.anglerQuestItemNetIDs.Length &&
                    itemDrop == Main.anglerQuestItemNetIDs[Main.anglerQuest];

                if ((isCrate || isQuest) && (cfg == null || cfg.ShowGuildChatUpdates))
                {
                    string tag = isQuest ? "Quest Fish" : "Crate";
                    Main.NewText(
                        "[Fishing] " + m.Name + " reeled in [" + Lang.GetItemNameValue(itemDrop) + "] (" + tag + ") from " + FormatBiomeName(job.BiomeKey) + "!",
                        FishChatColor);
                }

                if (job.AutoBrew && heart != null && job.CatchesThisSession % 5 == 0)
                    RunAutoBrewPotions(heart, owner);
            }

            // Reset bite timer (420..780 ticks scaled by fishing power)
            int minTicks = Math.Clamp(520 - computedPower, 420, 520);
            int maxTicks = Math.Clamp(780 - computedPower, Math.Max(minTicks + 40, 480), 780);
            job.BiteTimer = Main.rand.Next(minTicks, maxTicks + 1);
        }

        private Item SelectSafeBait(GuildMember m, TileEntity heart, Dictionary<int, int> storageCounts, out bool fromStorage)
        {
            fromStorage = false;

            // 1. Check angler's own backpack for safe unfavorited bait first
            Item[] bag = CompanionBridge.GetMemberBagArray(m, out int s, out int e);
            if (bag != null)
            {
                for (int i = s; i < e && i < bag.Length; i++)
                {
                    Item it = bag[i];
                    if (it != null && !it.IsAir && !it.favorited && it.bait > 0 && !IsBlacklistedBossBait(it.type))
                        return it;
                }
            }

            // 2. Auto-pull safe bait from Magic Storage leaving >= 10 reserve for Kirito
            if (heart != null && storageCounts != null)
            {
                for (int i = 0; i < SafeBaitPriority.Length; i++)
                {
                    int bid = SafeBaitPriority[i];
                    if (IsBlacklistedBossBait(bid))
                        continue;
                    if (storageCounts.TryGetValue(bid, out int have) && have > KiritoBaitReserve)
                    {
                        Item sample = new Item();
                        sample.SetDefaults(bid);
                        fromStorage = true;
                        return sample;
                    }
                }
            }

            // 3. Baseline fallback so early-game fishing remains functional without draining Kirito's bait reserve
            Item fallback = new Item();
            fallback.SetDefaults(ItemID.ApprenticeBait);
            return fallback;
        }

        private static int ComputeHeightLevel(int tileY)
        {
            if (tileY < Main.worldSurface * 0.5) return 0;
            if (tileY < Main.worldSurface) return 1;
            if (tileY < Main.rockLayer) return 2;
            if (tileY < Main.maxTilesY - 200) return 3;
            return 4;
        }

        private static int GetDesiredQuestFish(Dictionary<int, int> counts, Player owner)
        {
            if (Main.anglerQuestFinished || Main.anglerQuest < 0 || Main.anglerQuest >= Main.anglerQuestItemNetIDs.Length)
                return -1;

            int qId = Main.anglerQuestItemNetIDs[Main.anglerQuest];
            if (qId <= 0)
                return -1;
            if (counts != null && counts.TryGetValue(qId, out int have) && have > 0)
                return -1;
            if (owner != null && owner.HasItem(qId))
                return -1;
            return qId;
        }

        private static int ResolveVanillaFishingDrop(Player p, FishingAttempt attempt)
        {
            bool hm = Main.hardMode;

            // 1. Honey
            if (attempt.inHoney)
            {
                if (attempt.uncommon && attempt.questFish == ItemID.Honeyfin)
                    return ItemID.Honeyfin;
                if (attempt.uncommon || Main.rand.NextBool(2))
                    return ItemID.Honeyfin;
                return ItemID.Bass;
            }

            // 2. Lava
            if (attempt.inLava)
            {
                if (attempt.crate)
                    return hm ? ItemID.LavaCrateHard : ItemID.LavaCrate;
                if (attempt.rare || attempt.veryrare || attempt.legendary)
                    return ItemID.FlarefinKoi;
                return ItemID.Obsidifish;
            }

            // 3. Crates (biome crates first, then Golden/Iron/Wooden)
            if (attempt.crate)
            {
                if (attempt.rare || attempt.veryrare || attempt.legendary)
                {
                    if (p.ZoneDungeon) return hm ? ItemID.DungeonFishingCrateHard : ItemID.DungeonFishingCrate;
                    if (p.ZoneBeach) return hm ? ItemID.OceanCrateHard : ItemID.OceanCrate;
                    if (p.ZoneCorrupt) return hm ? ItemID.CorruptFishingCrateHard : ItemID.CorruptFishingCrate;
                    if (p.ZoneCrimson) return hm ? ItemID.CrimsonFishingCrateHard : ItemID.CrimsonFishingCrate;
                    if (p.ZoneHallow) return hm ? ItemID.HallowedFishingCrateHard : ItemID.HallowedFishingCrate;
                    if (p.ZoneJungle) return hm ? ItemID.JungleFishingCrateHard : ItemID.JungleFishingCrate;
                    if (p.ZoneSnow) return hm ? ItemID.FrozenCrateHard : ItemID.FrozenCrate;
                    if (p.ZoneDesert) return hm ? ItemID.OasisCrateHard : ItemID.OasisCrate;
                    if (attempt.heightLevel == 0 || p.ZoneSkyHeight) return hm ? ItemID.FloatingIslandFishingCrateHard : ItemID.FloatingIslandFishingCrate;
                }
                if (attempt.veryrare || attempt.legendary)
                    return hm ? ItemID.GoldenCrateHard : ItemID.GoldenCrate;
                if (attempt.uncommon || attempt.rare)
                    return hm ? ItemID.IronCrateHard : ItemID.IronCrate;
                return hm ? ItemID.WoodenCrateHard : ItemID.WoodenCrate;
            }

            // 4. Quest fish roll (when valid & biome roughly aligns with uncommon roll)
            if (attempt.questFish > 0 && attempt.uncommon && Main.rand.NextBool(4))
                return attempt.questFish;

            // 5. Biome Potion Fish & Vanilla Specialties
            if (p.ZoneCorrupt)
            {
                if (attempt.uncommon || attempt.rare)
                    return ItemID.Ebonkoi;
                return ItemID.Bass;
            }

            if (p.ZoneCrimson)
            {
                if (attempt.uncommon || attempt.rare)
                    return Main.rand.NextBool(2) ? ItemID.Hemopiranha : ItemID.CrimsonTigerfish;
                return ItemID.CrimsonTigerfish;
            }

            if (p.ZoneHallow)
            {
                if ((attempt.rare || attempt.veryrare) && attempt.heightLevel >= 2)
                    return ItemID.ChaosFish;
                if (attempt.uncommon || attempt.rare)
                    return Main.rand.NextBool(2) ? ItemID.Prismite : ItemID.PrincessFish;
                return ItemID.PrincessFish;
            }

            if (p.ZoneJungle)
            {
                if (attempt.uncommon || attempt.rare)
                    return (attempt.heightLevel >= 2 && Main.rand.NextBool(2)) ? ItemID.VariegatedLardfish : ItemID.DoubleCod;
                return ItemID.NeonTetra;
            }

            if (p.ZoneSnow)
            {
                if (attempt.uncommon || attempt.rare)
                    return Main.rand.NextBool(3) ? ItemID.FrostDaggerfish : ItemID.FrostMinnow;
                return ItemID.AtlanticCod;
            }

            if (p.ZoneDesert)
            {
                if (attempt.uncommon || attempt.rare)
                    return ItemID.Oyster;
                return Main.rand.NextBool(2) ? ItemID.Flounder : ItemID.RockLobster;
            }

            if (p.ZoneBeach)
            {
                if (attempt.uncommon || attempt.rare)
                    return ItemID.Shrimp;
                int pick = Main.rand.Next(3);
                if (pick == 0) return ItemID.Trout;
                if (pick == 1) return ItemID.Tuna;
                return ItemID.RedSnapper;
            }

            if (p.ZoneSkyHeight || attempt.heightLevel == 0)
            {
                if (attempt.uncommon || attempt.rare)
                    return ItemID.Damselfish;
                return ItemID.Bass;
            }

            if (p.ZoneRockLayerHeight || attempt.heightLevel >= 2)
            {
                if (attempt.legendary)
                    return ItemID.GoldenCarp;
                if (attempt.uncommon || attempt.rare)
                    return Main.rand.NextBool(2) ? ItemID.ArmoredCavefish : ItemID.SpecularFish;
                return Main.rand.NextBool(3) ? ItemID.Stinkfish : ItemID.SpecularFish;
            }

            if (attempt.uncommon)
                return Main.rand.NextBool(3) ? ItemID.BombFish : ItemID.Salmon;
            return ItemID.Bass;
        }

        private static bool IsCrateItem(int itemType)
        {
            if (itemType <= 0)
                return false;
            if (ItemID.Sets.IsFishingCrate != null && itemType < ItemID.Sets.IsFishingCrate.Length && ItemID.Sets.IsFishingCrate[itemType])
                return true;
            if (ItemID.Sets.IsFishingCrateHardmode != null && itemType < ItemID.Sets.IsFishingCrateHardmode.Length && ItemID.Sets.IsFishingCrateHardmode[itemType])
                return true;
            string nm = Lang.GetItemNameValue(itemType);
            return !string.IsNullOrEmpty(nm) && nm.IndexOf("Crate", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public int RunAutoBrewPotions(TileEntity heart, Player owner)
        {
            if (heart == null || owner == null || !owner.active)
                return 0;

            EnsureModIds();
            CraftingContext stations = MagicStorageBridge.GetAvailableStations(heart);
            bool hasAlchemyTable = stations.Tiles.Contains(TileID.AlchemyTable);
            bool hasBottles = hasAlchemyTable || stations.Tiles.Contains(TileID.Bottles);
            if (!hasBottles)
                return 0;

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            var targetList = new List<int>(BaseBrewTargets);
            if (calamitySoaringPotionId > 0) targetList.Add(calamitySoaringPotionId);
            if (calamityShadowPotionId > 0) targetList.Add(calamityShadowPotionId);

            int totalBrewed = 0;

            for (int t = 0; t < targetList.Count; t++)
            {
                int potionType = targetList[t];
                if (potionType <= 0)
                    continue;

                int have = counts.TryGetValue(potionType, out int h) ? h : 0;
                if (have >= TargetBrewPotionStack)
                    continue;

                Recipe rec = FindBrewRecipe(potionType, stations);
                if (rec == null || rec.requiredItem == null || rec.requiredItem.Count == 0)
                    continue;

                int outPerCraft = Math.Max(1, rec.createItem.stack);
                int maxBatch = Math.Min(15, (TargetBrewPotionStack - have + outPerCraft - 1) / outPerCraft);

                for (int c = 0; c < maxBatch; c++)
                {
                    if (!CanSatisfyBrewRecipe(rec, counts, out List<KeyValuePair<int, int>> resolvedIngs))
                        break;

                    // Withdraw each ingredient (honoring Alchemy Table's 33% save chance!)
                    bool ok = true;
                    var withdrawn = new List<Item>();
                    for (int k = 0; k < resolvedIngs.Count; k++)
                    {
                        int ingType = resolvedIngs[k].Key;
                        int ingAmt = resolvedIngs[k].Value;

                        if (hasAlchemyTable && Main.rand.NextBool(3))
                            continue; // 33% Alchemy Table save!

                        Item w = MagicStorageBridge.WithdrawExact(heart, ingType, ingAmt, true);
                        if (w == null || w.IsAir || w.stack < ingAmt)
                        {
                            ok = false;
                            break;
                        }
                        withdrawn.Add(w);
                        counts[ingType] = Math.Max(0, counts[ingType] - ingAmt);
                    }

                    if (!ok)
                    {
                        for (int r = 0; r < withdrawn.Count; r++)
                        {
                            MagicStorageBridge.DepositOrDrop(heart, withdrawn[r], owner);
                            int wt = withdrawn[r].type;
                            counts[wt] = (counts.TryGetValue(wt, out int cur) ? cur : 0) + withdrawn[r].stack;
                        }
                        break;
                    }

                    Item brewed = new Item();
                    brewed.SetDefaults(potionType);
                    brewed.stack = outPerCraft;
                    MagicStorageBridge.DepositOrDrop(heart, brewed, owner);

                    counts[potionType] = (counts.TryGetValue(potionType, out int pCur) ? pCur : 0) + outPerCraft;
                    totalBrewed += outPerCraft;
                }
            }

            if (totalBrewed > 0)
            {
                var cfg = GuildAIConfig.Instance;
                if (cfg == null || cfg.ShowGuildChatUpdates)
                {
                    Main.NewText(
                        "[Alchemy] Brewed " + totalBrewed + " combat/fishing potions into Magic Storage (" +
                        (hasAlchemyTable ? "Alchemy Table 33% save" : "Bottle") + ")!",
                        BrewChatColor);
                }
            }

            return totalBrewed;
        }

        private static Recipe FindBrewRecipe(int potionType, CraftingContext stations)
        {
            for (int i = 0; i < Recipe.numRecipes; i++)
            {
                Recipe rec = Main.recipe[i];
                if (rec == null || rec.Disabled || rec.createItem == null || rec.createItem.type != potionType)
                    continue;
                if (rec.requiredItem == null || rec.requiredItem.Count == 0)
                    continue;

                bool stationsOk = true;
                for (int j = 0; j < rec.requiredTile.Count; j++)
                {
                    int reqT = rec.requiredTile[j];
                    if (reqT >= 0 && !stations.Tiles.Contains(reqT))
                    {
                        stationsOk = false;
                        break;
                    }
                }
                if (stationsOk)
                    return rec;
            }
            return null;
        }

        private static bool CanSatisfyBrewRecipe(Recipe rec, Dictionary<int, int> counts, out List<KeyValuePair<int, int>> resolved)
        {
            resolved = new List<KeyValuePair<int, int>>();
            var needed = new Dictionary<int, int>();

            for (int i = 0; i < rec.requiredItem.Count; i++)
            {
                Item ing = rec.requiredItem[i];
                if (ing == null || ing.IsAir || ing.stack <= 0)
                    continue;

                int chosenType = 0;
                if (counts.TryGetValue(ing.type, out int directHave) &&
                    directHave >= (needed.TryGetValue(ing.type, out int already) ? already : 0) + ing.stack)
                {
                    chosenType = ing.type;
                }
                else if (rec.acceptedGroups != null && rec.acceptedGroups.Count > 0)
                {
                    for (int g = 0; g < rec.acceptedGroups.Count && chosenType == 0; g++)
                    {
                        if (!RecipeGroup.recipeGroups.TryGetValue(rec.acceptedGroups[g], out RecipeGroup grp))
                            continue;
                        if (grp.IconicItemId != ing.type && !grp.ValidItems.Contains(ing.type))
                            continue;
                        foreach (int validId in grp.ValidItems)
                        {
                            if (counts.TryGetValue(validId, out int gHave) &&
                                gHave >= (needed.TryGetValue(validId, out int gAlready) ? gAlready : 0) + ing.stack)
                            {
                                chosenType = validId;
                                break;
                            }
                        }
                    }
                }

                if (chosenType <= 0)
                    return false;

                needed[chosenType] = (needed.TryGetValue(chosenType, out int prev) ? prev : 0) + ing.stack;
                resolved.Add(new KeyValuePair<int, int>(chosenType, ing.stack));
            }

            return resolved.Count > 0;
        }

        public override void PostDrawTiles()
        {
            if (Main.gameMenu || Main.dedServ || activeJobs.Count == 0)
                return;

            try
            {
                Rectangle viewRect = new Rectangle(
                    (int)Main.screenPosition.X - 180,
                    (int)Main.screenPosition.Y - 180,
                    Main.screenWidth + 360,
                    Main.screenHeight + 360);

                var visibleJobs = new List<KeyValuePair<FishingJob, Player>>();
                for (int i = 0; i < activeJobs.Count; i++)
                {
                    FishingJob job = activeJobs[i];
                    if (!job.Arrived || job.SlotIndex < 0 || job.SlotIndex >= Main.maxPlayers)
                        continue;
                    Player body = Main.player[job.SlotIndex];
                    if (body == null || !body.active || body.dead)
                        continue;

                    Point bobPt = new Point(job.WaterTile.X * 16 + 8, job.WaterTile.Y * 16);
                    if (viewRect.Contains(bobPt) || viewRect.Contains((int)body.Center.X, (int)body.Center.Y))
                        visibleJobs.Add(new KeyValuePair<FishingJob, Player>(job, body));
                }

                if (visibleJobs.Count == 0)
                    return;

                Main.instance.LoadProjectile(ProjectileID.BobberWooden);
                Texture2D bobberTex = TextureAssets.Projectile[ProjectileID.BobberWooden].Value;
                Texture2D pixel = TextureAssets.MagicPixel.Value;
                if (bobberTex == null || pixel == null)
                    return;

                Main.spriteBatch.Begin(
                    SpriteSortMode.Deferred,
                    BlendState.AlphaBlend,
                    SamplerState.PointClamp,
                    DepthStencilState.None,
                    RasterizerState.CullNone,
                    null,
                    Main.GameViewMatrix.TransformationMatrix);

                try
                {
                    for (int i = 0; i < visibleJobs.Count; i++)
                    {
                        FishingJob job = visibleJobs[i].Key;
                        Player body = visibleJobs[i].Value;

                        Vector2 handWorld = body.MountedCenter + new Vector2(body.direction * 14f, -6f);
                        float bobWave = (float)Math.Sin(Main.GameUpdateCount * 0.08f + job.SlotIndex * 1.9f) * 2.5f;
                        if (job.IsBiting)
                            bobWave += (float)Math.Sin(Main.GameUpdateCount * 0.85f) * 4.5f;

                        Vector2 bobWorld = new Vector2(job.WaterTile.X * 16f + 8f, job.WaterTile.Y * 16f + 4f + bobWave);

                        // Crisp silver/white catenary fishing line
                        float dist = Vector2.Distance(handWorld, bobWorld);
                        float maxSag = Math.Min(30f, dist * 0.18f);
                        const int segments = 14;
                        Vector2 prev = handWorld;

                        for (int s = 1; s <= segments; s++)
                        {
                            float t = s / (float)segments;
                            Vector2 cur = Vector2.Lerp(handWorld, bobWorld, t);
                            cur.Y += 4f * t * (1f - t) * maxSag;

                            Vector2 delta = cur - prev;
                            float segLen = delta.Length();
                            if (segLen > 0.5f)
                            {
                                float rot = (float)Math.Atan2(delta.Y, delta.X);
                                Vector2 mid = (prev + cur) * 0.5f;
                                Color lineColor = Lighting.GetColor((int)(mid.X / 16f), (int)(mid.Y / 16f), new Color(235, 245, 255));
                                Main.spriteBatch.Draw(
                                    pixel,
                                    prev - Main.screenPosition,
                                    new Rectangle(0, 0, 1, 1),
                                    lineColor,
                                    rot,
                                    new Vector2(0f, 0.5f),
                                    new Vector2(segLen + 0.5f, 1.4f),
                                    SpriteEffects.None,
                                    0f);
                            }
                            prev = cur;
                        }

                        // Wooden fishing bobber floating on the water surface
                        Color bobColor = Lighting.GetColor(job.WaterTile.X, job.WaterTile.Y, Color.White);
                        Vector2 bobOrigin = new Vector2(bobberTex.Width * 0.5f, bobberTex.Height * 0.5f);
                        Main.spriteBatch.Draw(
                            bobberTex,
                            bobWorld - Main.screenPosition,
                            null,
                            bobColor,
                            0f,
                            bobOrigin,
                            1f,
                            SpriteEffects.None,
                            0f);
                    }
                }
                finally
                {
                    Main.spriteBatch.End();
                }
            }
            catch { }
        }
    }
}
