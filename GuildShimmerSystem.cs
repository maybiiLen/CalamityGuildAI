using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    public class GuildShimmerSystem : ModSystem
    {
        public static GuildShimmerSystem Instance { get; private set; }

        private static readonly Color ShimmerChatColor = new Color(220, 155, 255);
        private static readonly Color ShimmerAlertColor = new Color(240, 185, 255);

        private static readonly int[] VanillaFruitIds = new int[]
        {
            ItemID.Apple,
            ItemID.Apricot,
            ItemID.Grapefruit,
            ItemID.Lemon,
            ItemID.Peach,
            ItemID.Cherry,
            ItemID.Plum,
            ItemID.BlackCurrant,
            ItemID.Elderberry,
            ItemID.BloodOrange,
            ItemID.Rambutan,
            ItemID.Mango,
            ItemID.Pineapple,
            ItemID.Banana,
            ItemID.Coconut,
            ItemID.Dragonfruit,
            ItemID.Starfruit,
            ItemID.Pomegranate,
            ItemID.SpicyPepper
        };

        private static readonly string[] ShimmerUpgradeLabels = new string[]
        {
            "Vital Crystal",
            "Arcane Crystal",
            "Aegis Fruit",
            "Ambrosia",
            "Gummy Worm",
            "Galaxy Pearl"
        };

        // Chunked scanner state (16 columns/tick -> <0.15ms/tick)
        private bool scanInitialized;
        private bool scanExhausted;
        private int scanPhase; // 0 = outer 24% Jungle side, 1 = remaining world
        private int scanX;
        private int primaryMinX;
        private int primaryMaxX;

        // Active physical scout mission
        private bool scoutActive;
        private string scoutAssigneeName = "";
        private string scoutStableId = "";
        private int scoutSlotIndex = -1;
        private Vector2 scoutTargetWorld;

        // Periodic timers
        private int persistenceTick;
        private int upgradePassTick;

        public string ActiveScoutAssigneeName => scoutActive ? scoutAssigneeName : "";
        public string ActiveScoutStableId => scoutActive ? scoutStableId : "";
        public bool HasActiveScout => scoutActive;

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
            scanInitialized = false;
            scanExhausted = false;
            scanPhase = 0;
            scanX = 50;
            primaryMinX = 50;
            primaryMaxX = 50;
            scoutActive = false;
            scoutAssigneeName = "";
            scoutStableId = "";
            scoutSlotIndex = -1;
            scoutTargetWorld = Vector2.Zero;
            persistenceTick = 0;
            upgradePassTick = 0;
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            try
            {
                Player owner = Main.LocalPlayer;
                GuildWorldData data = GuildWorldData.Instance;
                if (owner == null || !owner.active || data == null)
                    return;

                var cfg = GuildAIConfig.Instance;

                // 1. Zero-lag chunked Aether scanner (runs silently until Aether pool is found; does NOT reveal map)
                if (!data.AetherFound && !scanExhausted)
                    TickChunkedAetherScanner(data);

                // 2. Phantom Shimmer upgrade persistence (every 120 ticks)
                if (++persistenceTick >= 120)
                {
                    persistenceTick = 0;
                    ReapplyMemberShimmerUpgrades(owner);
                }

                // 3. Active physical scout arrival check
                if (scoutActive && !FastBrainRoamAndRally.IsBossCombatActive())
                    TickScoutMission(owner, data, cfg);

                // 4. Periodic Kirito-First Auto-Shimmer upgrades (every 15s once Aether is scouted)
                if (data.AetherScouted && (cfg == null || cfg.EnableGuildShimmer) && !FastBrainRoamAndRally.IsBossCombatActive())
                {
                    if (++upgradePassTick >= 900)
                    {
                        upgradePassTick = 0;
                        RunShimmerUpgradePass(owner, false);
                    }
                }
            }
            catch { }
        }

        private void TickChunkedAetherScanner(GuildWorldData data)
        {
            int maxX = Main.maxTilesX;
            int maxY = Main.maxTilesY;
            if (maxX < 200 || maxY < 400)
                return;

            if (!scanInitialized)
            {
                scanInitialized = true;
                bool east = Main.dungeonX < maxX / 2;
                if (east)
                {
                    primaryMinX = Math.Max(50, (int)(maxX * 0.76f));
                    primaryMaxX = maxX - 50;
                }
                else
                {
                    primaryMinX = 50;
                    primaryMaxX = Math.Min(maxX - 50, (int)(maxX * 0.24f));
                }
                scanPhase = 0;
                scanX = primaryMinX;
            }

            int yStart = Math.Clamp((int)Main.worldSurface, 50, maxY - 220);
            int yEnd = Math.Clamp(maxY - 210, yStart + 10, maxY - 50);

            int columnsBudget = 16;
            while (columnsBudget > 0)
            {
                if (scanPhase == 0)
                {
                    if (scanX > primaryMaxX)
                    {
                        scanPhase = 1;
                        scanX = 50;
                        continue;
                    }
                }
                else
                {
                    if (scanX >= primaryMinX && scanX <= primaryMaxX)
                    {
                        scanX = primaryMaxX + 6;
                        continue;
                    }
                    if (scanX > maxX - 50)
                    {
                        scanExhausted = true;
                        return;
                    }
                }

                int x = scanX;
                scanX += 6;
                columnsBudget--;

                for (int y = yStart; y <= yEnd; y += 4)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.LiquidAmount > 32 && t.LiquidType == LiquidID.Shimmer)
                    {
                        MeasureAndRecordAetherPool(data, x, y);
                        return;
                    }
                }
            }
        }

        private static void MeasureAndRecordAetherPool(GuildWorldData data, int hitX, int hitY)
        {
            int maxX = Main.maxTilesX - 45;
            int maxY = Main.maxTilesY - 45;

            // Step upward to the top surface of the shimmer pool
            int surfaceY = hitY;
            while (surfaceY > 50)
            {
                Tile up = Framing.GetTileSafely(hitX, surfaceY - 1);
                if (up.LiquidAmount > 32 && up.LiquidType == LiquidID.Shimmer)
                    surfaceY--;
                else
                    break;
            }

            int minX = hitX;
            int maxPoolX = hitX;

            // Expand left across contiguous shimmer surface
            for (int x = hitX - 1; x >= Math.Max(45, hitX - 120); x--)
            {
                int foundY = FindShimmerInBand(x, surfaceY - 3, surfaceY + 4, maxY);
                if (foundY < 0)
                    break;
                minX = x;
                if (foundY < surfaceY)
                    surfaceY = foundY;
            }

            // Expand right across contiguous shimmer surface
            for (int x = hitX + 1; x <= Math.Min(maxX, hitX + 120); x++)
            {
                int foundY = FindShimmerInBand(x, surfaceY - 3, surfaceY + 4, maxY);
                if (foundY < 0)
                    break;
                maxPoolX = x;
                if (foundY < surfaceY)
                    surfaceY = foundY;
            }

            data.AetherFound = true;
            data.AetherX = (minX + maxPoolX) / 2;
            data.AetherY = surfaceY;
        }

        private static int FindShimmerInBand(int x, int yMin, int yMax, int maxY)
        {
            int lo = Math.Clamp(yMin, 45, maxY);
            int hi = Math.Clamp(yMax, lo, maxY);
            for (int y = lo; y <= hi; y++)
            {
                Tile t = Framing.GetTileSafely(x, y);
                if (t.LiquidAmount > 32 && t.LiquidType == LiquidID.Shimmer)
                    return y;
            }
            return -1;
        }

        public bool QueueScoutShimmer(string assigneeName = "")
        {
            Player owner = Main.LocalPlayer;
            GuildWorldData data = GuildWorldData.Instance;
            if (owner == null || !owner.active || data == null || !data.AetherFound)
                return false;

            var cfg = GuildAIConfig.Instance;

            if (data.AetherScouted)
            {
                RevealAetherMapRadius(data.AetherX, data.AetherY, 30);
                if (cfg == null || cfg.ShowGuildChatUpdates)
                    Main.NewText("[Shimmer] Aether pool is already scouted at " + GetCompassString() + "!", ShimmerChatColor);
                return true;
            }

            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return false;

            GuildMember chosen = PickScoutMember(members, assigneeName);
            if (chosen == null || chosen.Body == null)
                return false;

            int tx = Math.Clamp(data.AetherX - 22, 55, Main.maxTilesX - 55);
            int ty = Math.Clamp(data.AetherY - 2, 55, Main.maxTilesY - 55);
            // Push scout stand-point safely onto dry stone away from Shimmer liquid so Scout never phases through rock!
            for (int off = 14; off <= 44; off += 3)
            {
                int candX = Math.Clamp(data.AetherX - off, 55, Main.maxTilesX - 55);
                bool hasShimmerNear = false;
                for (int dx = -4; dx <= 4 && !hasShimmerNear; dx++)
                {
                    for (int dy = -2; dy <= 5; dy++)
                    {
                        Tile t = Framing.GetTileSafely(candX + dx, ty + dy);
                        if (t.LiquidAmount > 16 && t.LiquidType == LiquidID.Shimmer) { hasShimmerNear = true; break; }
                    }
                }
                if (!hasShimmerNear && WorldBiomeLocator.IsOpenSpace(candX, ty))
                {
                    tx = candX;
                    break;
                }
            }

            scoutActive = true;
            scoutAssigneeName = chosen.Name;
            scoutStableId = chosen.StableId;
            scoutSlotIndex = chosen.SlotIndex;
            scoutTargetWorld = new Vector2(tx * 16f + 8f, ty * 16f);

            if (cfg == null || cfg.ShowGuildChatUpdates)
                Main.NewText("[Shimmer] " + chosen.Name + " is heading underground to scout the Aether Shimmer pool!", ShimmerChatColor);

            return true;
        }

        private static GuildMember PickScoutMember(List<GuildMember> members, string explicitName)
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

            string[] preferred = new string[] { "Argo", "Yui", "Yuuki", "Sinon" };
            for (int p = 0; p < preferred.Length; p++)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m.Body == null || !m.Body.active || m.Body.dead)
                        continue;
                    if (string.Equals(m.Name, preferred[p], StringComparison.OrdinalIgnoreCase))
                    {
                        if (GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(m.SlotIndex))
                            continue;
                        if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(m.SlotIndex))
                            continue;
                        GuildArchitectSystem.Instance?.RemoveHelperFromAllProjects(m.SlotIndex, m.StableId);
                        return m;
                    }
                }
            }

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m.Body == null || !m.Body.active || m.Body.dead)
                    continue;
                if (GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(m.SlotIndex))
                    continue;
                if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(m.SlotIndex))
                    continue;
                if (GuildFishingSystem.Instance != null && GuildFishingSystem.Instance.IsMemberFishing(m.SlotIndex))
                    continue;
                return m;
            }

            return null;
        }

        private void TickScoutMission(Player owner, GuildWorldData data, GuildAIConfig cfg)
        {
            if (data.AetherScouted)
            {
                scoutActive = false;
                return;
            }

            GuildMember active = ResolveMemberByStableId(owner, scoutStableId);
            if (active == null || active.Body == null || !active.Body.active)
                return;

            scoutSlotIndex = active.SlotIndex;
            scoutAssigneeName = active.Name;

            if (active.Body.dead)
                return;

            float distPx = Vector2.Distance(active.Body.Center, scoutTargetWorld);
            if (distPx <= 22f * 16f)
            {
                CompleteScoutDiscovery(owner, data, cfg);
            }
        }

        private void CompleteScoutDiscovery(Player owner, GuildWorldData data, GuildAIConfig cfg)
        {
            RevealAetherMapRadius(data.AetherX, data.AetherY, 30);
            PlaceSafeShimmerDock(data.AetherX, data.AetherY);

            data.AetherScouted = true;
            data.SaveJsonMirror();
            string discoverer = string.IsNullOrWhiteSpace(scoutAssigneeName) ? "Argo" : scoutAssigneeName;
            scoutActive = false;
            scoutSlotIndex = -1;

            try { SoundEngine.PlaySound(SoundID.Shimmer1, owner.Center); } catch { }

            if (cfg == null || cfg.ShowGuildChatUpdates)
            {
                Main.NewText(
                    "[Shimmer] " + discoverer + " discovered the Aether pool at " + GetCompassString() + "! Map revealed & dock placed!",
                    ShimmerAlertColor);
            }

            AntigravityBridge.Instance?.RequestImmediateExport();
            if (cfg == null || cfg.EnableGuildShimmer)
                RunShimmerUpgradePass(owner, false);
        }

        private static void RevealAetherMapRadius(int cx, int cy, int radius)
        {
            if (Main.Map == null || !Main.mapEnabled)
                return;

            int r2 = radius * radius;
            int minX = Math.Max(10, cx - radius);
            int maxX = Math.Min(Main.maxTilesX - 10, cx + radius);
            int minY = Math.Max(10, cy - radius);
            int maxY = Math.Min(Main.maxTilesY - 10, cy + radius);

            bool changed = false;
            for (int x = minX; x <= maxX; x++)
            {
                int dx = x - cx;
                for (int y = minY; y <= maxY; y++)
                {
                    int dy = y - cy;
                    if (dx * dx + dy * dy <= r2)
                    {
                        if (Main.Map.UpdateLighting(x, y, 255))
                            changed = true;
                    }
                }
            }

            if (changed)
                Main.refreshMap = true;
        }

        private static void PlaceSafeShimmerDock(int aetherX, int aetherY)
        {
            // Try dry lip on left side first (AetherX - 12..AetherX - 6), then right side
            int[] startCandidates = new int[] { aetherX - 12, aetherX + 7 };
            int dockY = Math.Clamp(aetherY - 1, 55, Main.maxTilesY - 55);

            for (int c = 0; c < startCandidates.Length; c++)
            {
                int startX = Math.Clamp(startCandidates[c], 55, Main.maxTilesX - 60);
                int validAir = 0;
                for (int i = 0; i < 5; i++)
                {
                    if (IsSafeEmptyAirNoChestNoWall(startX + i, dockY))
                        validAir++;
                }

                if (validAir < 2 && c == 0)
                    continue;

                int placed = 0;
                for (int i = 0; i < 5; i++)
                {
                    int tx = startX + i;
                    if (IsSafeEmptyAirNoChestNoWall(tx, dockY))
                    {
                        if (WorldGen.PlaceTile(tx, dockY, TileID.Platforms, true, false, -1, 0))
                        {
                            WorldGen.SquareTileFrame(tx, dockY, true);
                            placed++;
                        }
                    }
                }

                // Place up to 2 torches on outer ends of the dry dock (only on empty air tiles with zero chests/walls)
                int[] torchXs = new int[] { startX, startX + 4 };
                for (int k = 0; k < torchXs.Length; k++)
                {
                    int tx = torchXs[k];
                    int ty = dockY - 1;
                    if (IsSafeEmptyAirNoChestNoWall(tx, ty))
                    {
                        WorldGen.PlaceTile(tx, ty, TileID.Torches, true, false, -1, 0);
                        WorldGen.SquareTileFrame(tx, ty, true);
                    }
                }

                if (placed > 0)
                    return;
            }
        }

        private static bool IsSafeEmptyAirNoChestNoWall(int tx, int ty)
        {
            if (tx < 45 || tx >= Main.maxTilesX - 45 || ty < 45 || ty >= Main.maxTilesY - 45)
                return false;

            Tile t = Framing.GetTileSafely(tx, ty);
            if (t.HasTile || t.LiquidAmount > 0 || t.WallType != 0)
                return false;

            // Never touch or crowd any chest tile in a 2-tile neighborhood
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    Tile n = Framing.GetTileSafely(tx + dx, ty + dy);
                    if (n.HasTile && n.TileType < TileID.Sets.BasicChest.Length && TileID.Sets.BasicChest[n.TileType])
                        return false;
                }
            }
            if (Chest.FindChest(tx, ty) >= 0)
                return false;

            return true;
        }

        public void CancelScout()
        {
            scoutActive = false;
            scoutAssigneeName = "";
            scoutStableId = "";
            scoutSlotIndex = -1;
        }

        public bool IsScouting(int slotIndex)
        {
            return scoutActive && slotIndex >= 0 && slotIndex == scoutSlotIndex;
        }

        public bool TryGetScoutTarget(int slotIndex, out Vector2 worldPos, out bool anchored)
        {
            worldPos = Vector2.Zero;
            anchored = false;
            if (!scoutActive || slotIndex < 0 || slotIndex != scoutSlotIndex)
                return false;

            worldPos = scoutTargetWorld;
            anchored = false; // Flying to Aether until arrival completes mission
            return true;
        }

        public string GetCompassString()
        {
            GuildWorldData data = GuildWorldData.Instance;
            if (data == null || !data.AetherFound)
                return "Unknown";

            int horizFeet = (data.AetherX - Main.maxTilesX / 2) * 2;
            string ew = horizFeet == 0 ? "Center" : (Math.Abs(horizFeet) + "' " + (horizFeet > 0 ? "East" : "West"));

            int depthFeet = Math.Abs(data.AetherY - (int)Main.worldSurface) * 2;
            string layer;
            if (data.AetherY >= Main.maxTilesY - 200)
                layer = "Underworld";
            else if (data.AetherY >= (int)Main.rockLayer)
                layer = "Caverns";
            else if (data.AetherY >= (int)Main.worldSurface)
                layer = "Underground";
            else
                layer = "Surface";

            return ew + ", " + depthFeet + "' " + layer;
        }

        public static string[] GetMemberShimmerNames(byte mask)
        {
            var list = new List<string>();
            for (int bit = 0; bit < ShimmerUpgradeLabels.Length; bit++)
            {
                if ((mask & (1 << bit)) != 0)
                    list.Add(ShimmerUpgradeLabels[bit]);
            }
            return list.ToArray();
        }

        private static void ReapplyMemberShimmerUpgrades(Player owner)
        {
            GuildWorldData data = GuildWorldData.Instance;
            if (data == null || owner == null || !owner.active)
                return;

            var members = CompanionBridge.GetAllActiveMembers(owner);
            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m.Body == null || !m.Body.active)
                    continue;
                MemberRecord rec = data.GetOrCreate(m);
                if (rec == null || rec.ShimmerUpgradesMask == 0)
                    continue;

                byte mask = rec.ShimmerUpgradesMask;
                if ((mask & (1 << 0)) != 0) m.Body.usedAegisCrystal = true;
                if ((mask & (1 << 1)) != 0) m.Body.usedArcaneCrystal = true;
                if ((mask & (1 << 2)) != 0) m.Body.usedAegisFruit = true;
                if ((mask & (1 << 3)) != 0) m.Body.usedAmbrosia = true;
                if ((mask & (1 << 4)) != 0) m.Body.usedGummyWorm = true;
                if ((mask & (1 << 5)) != 0) m.Body.usedGalaxyPearl = true;
            }
        }

        private static bool HasPlayerUsedUpgrade(Player p, int bit)
        {
            if (p == null) return false;
            switch (bit)
            {
                case 0: return p.usedAegisCrystal;
                case 1: return p.usedArcaneCrystal;
                case 2: return p.usedAegisFruit;
                case 3: return p.usedAmbrosia;
                case 4: return p.usedGummyWorm;
                case 5: return p.usedGalaxyPearl;
                default: return false;
            }
        }

        private static void ApplyUpgradeBitToBody(Player body, int bit)
        {
            if (body == null) return;
            switch (bit)
            {
                case 0: body.usedAegisCrystal = true; break;
                case 1: body.usedArcaneCrystal = true; break;
                case 2: body.usedAegisFruit = true; break;
                case 3: body.usedAmbrosia = true; break;
                case 4: body.usedGummyWorm = true; break;
                case 5: body.usedGalaxyPearl = true; break;
            }
        }

        private static bool KiritoPrereqMet(Player owner, int bit)
        {
            if (owner == null) return false;
            if (bit == 0) return owner.ConsumedLifeCrystals >= 15;
            if (bit == 1) return owner.ConsumedManaCrystals >= 9;
            if (bit == 2) return owner.ConsumedLifeFruit >= 20;
            return true;
        }

        private static int[] GetBaseInputsForBit(int bit)
        {
            switch (bit)
            {
                case 0: return new int[] { ItemID.LifeCrystal };
                case 1: return new int[] { ItemID.ManaCrystal };
                case 2: return new int[] { ItemID.LifeFruit };
                case 3: return VanillaFruitIds;
                case 4: return new int[] { ItemID.GoldWorm };
                case 5: return new int[] { ItemID.PinkPearl };
                default: return new int[0];
            }
        }

        private static int GetShimmerOutputForBit(int bit)
        {
            switch (bit)
            {
                case 0: return ItemID.AegisCrystal;
                case 1: return ItemID.ArcaneCrystal;
                case 2: return ItemID.AegisFruit;
                case 3: return ItemID.Ambrosia;
                case 4: return ItemID.GummyWorm;
                case 5: return ItemID.GalaxyPearl;
                default: return 0;
            }
        }

        public int RunShimmerUpgradePass(Player owner, bool force = false)
        {
            GuildWorldData data = GuildWorldData.Instance;
            var cfg = GuildAIConfig.Instance;
            if (owner == null || !owner.active || data == null || !data.AetherScouted)
                return 0;
            if (!force && cfg != null && !cfg.EnableGuildShimmer)
                return 0;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return 0;

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            var members = CompanionBridge.GetAllActiveMembers(owner);
            int actions = 0;
            int actionCap = force ? 64 : 4;

            // 1. World-wide Peddler's Hat -> Peddler's Satchel (Kirito-First deposit into storage)
            if (!NPC.peddlersSatchelWasUsed &&
                (!counts.TryGetValue(ItemID.PeddlersSatchel, out int satchelHave) || satchelHave <= 0) &&
                counts.TryGetValue(ItemID.PeddlersHat, out int hatHave) && hatHave > 0)
            {
                Item w = MagicStorageBridge.WithdrawExact(heart, ItemID.PeddlersHat, 1, true);
                if (w != null && !w.IsAir)
                {
                    Item outSatchel = new Item();
                    outSatchel.SetDefaults(ItemID.PeddlersSatchel);
                    outSatchel.stack = 1;
                    MagicStorageBridge.DepositOrDrop(heart, outSatchel, owner);
                    counts[ItemID.PeddlersHat] = Math.Max(0, hatHave - 1);
                    counts[ItemID.PeddlersSatchel] = 1;
                    actions++;
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Shimmer] Shimmered Peddler's Hat -> Peddler's Satchel into Magic Storage for " + owner.name + "!", ShimmerChatColor);
                }
            }

            // 2. Permanent Player Shimmer Upgrades (bits 0..5)
            for (int bit = 0; bit < 6 && actions < actionCap; bit++)
            {
                int outputId = GetShimmerOutputForBit(bit);
                int[] baseInputs = GetBaseInputsForBit(bit);
                bool kiritoUsed = HasPlayerUsedUpgrade(owner, bit);
                bool prereqOk = KiritoPrereqMet(owner, bit);
                int storedOut = counts.TryGetValue(outputId, out int so) ? so : 0;

                // Kirito-First: if Kirito hasn't used it and storage has 0, shimmer 1 for Kirito first!
                if (!kiritoUsed && storedOut <= 0 && prereqOk)
                {
                    int pickedInput = FindFirstAvailableInput(counts, baseInputs);
                    if (pickedInput > 0)
                    {
                        Item w = MagicStorageBridge.WithdrawExact(heart, pickedInput, 1, true);
                        if (w != null && !w.IsAir)
                        {
                            Item outItem = new Item();
                            outItem.SetDefaults(outputId);
                            outItem.stack = 1;
                            MagicStorageBridge.DepositOrDrop(heart, outItem, owner);
                            counts[pickedInput] = Math.Max(0, counts[pickedInput] - 1);
                            storedOut = 1;
                            counts[outputId] = storedOut;
                            actions++;
                            if (cfg == null || cfg.ShowGuildChatUpdates)
                                Main.NewText("[Shimmer] Shimmered " + Lang.GetItemNameValue(pickedInput) + " -> " + Lang.GetItemNameValue(outputId) + " into Magic Storage for " + owner.name + "!", ShimmerChatColor);
                        }
                    }
                }

                // Companions may ONLY shimmer/consume spare copies once Kirito has used it OR 1 is reserved in storage for Kirito!
                if (!kiritoUsed && storedOut <= 0)
                    continue;
                if (!prereqOk)
                    continue;

                int reserveOutForKirito = kiritoUsed ? 0 : 1;

                for (int i = 0; i < members.Count && actions < actionCap; i++)
                {
                    GuildMember m = members[i];
                    if (m.Body == null || !m.Body.active)
                        continue;

                    MemberRecord rec = data.GetOrCreate(m);
                    if (rec == null || (rec.ShimmerUpgradesMask & (1 << bit)) != 0)
                        continue;

                    bool consumed = false;
                    // Prefer an already-shimmered spare in storage (leaving Kirito's reserved copy untouched!)
                    if (storedOut > reserveOutForKirito)
                    {
                        Item wOut = MagicStorageBridge.WithdrawExact(heart, outputId, 1, true);
                        if (wOut != null && !wOut.IsAir)
                        {
                            storedOut--;
                            counts[outputId] = storedOut;
                            consumed = true;
                        }
                    }
                    else
                    {
                        int pickedInput = FindFirstAvailableInput(counts, baseInputs);
                        if (pickedInput > 0)
                        {
                            Item wIn = MagicStorageBridge.WithdrawExact(heart, pickedInput, 1, true);
                            if (wIn != null && !wIn.IsAir)
                            {
                                counts[pickedInput] = Math.Max(0, counts[pickedInput] - 1);
                                consumed = true;
                            }
                        }
                    }

                    if (consumed)
                    {
                        ApplyUpgradeBitToBody(m.Body, bit);
                        rec.ShimmerUpgradesMask |= (byte)(1 << bit);
                        actions++;
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Shimmer] " + m.Name + " shimmered & consumed " + Lang.GetItemNameValue(outputId) + " (permanent upgrade)!", ShimmerChatColor);
                    }
                }
            }

            if (actions > 0)
                AntigravityBridge.Instance?.RequestImmediateExport();

            return actions;
        }

        private static int FindFirstAvailableInput(Dictionary<int, int> counts, int[] inputIds)
        {
            for (int i = 0; i < inputIds.Length; i++)
            {
                if (counts.TryGetValue(inputIds[i], out int have) && have > 0)
                    return inputIds[i];
            }
            return 0;
        }

        public bool QueueShimmerItem(string inputName, int count = 1)
        {
            Player owner = Main.LocalPlayer;
            if (owner == null || !owner.active || string.IsNullOrWhiteSpace(inputName))
                return false;

            int itemId = ResolveItemByNameOrKey(inputName.Trim());
            if (itemId <= 0)
                return false;

            return TryShimmerStorageItem(owner, itemId, count);
        }

        public bool TryShimmerStorageItem(Player owner, int inputItemType, int count)
        {
            return TryShimmerStorageItem(owner, inputItemType, count, out _);
        }

        public bool TryShimmerStorageItem(Player owner, int inputItemType, int count, out string resultSummary)
        {
            resultSummary = "";
            GuildWorldData data = GuildWorldData.Instance;
            if (owner == null || !owner.active || data == null || !data.AetherScouted)
            {
                resultSummary = "Aether Shimmer pool has not been scouted yet.";
                return false;
            }

            if (inputItemType <= 0)
            {
                resultSummary = "Unknown item.";
                return false;
            }

            // Honor Calamity's progression locks (e.g. Post-SCal/Exo Rod of Harmony lock!)
            try
            {
                if (ShimmerTransforms.IsItemTransformLocked(inputItemType))
                {
                    resultSummary = Lang.GetItemNameValue(inputItemType) + " shimmer transform is currently progression-locked.";
                    return false;
                }
            }
            catch { }

            int outputType = ResolveShimmerTransformOutput(inputItemType);
            if (outputType <= 0)
            {
                resultSummary = Lang.GetItemNameValue(inputItemType) + " has no direct Shimmer transform.";
                return false;
            }

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
            {
                resultSummary = "Magic Storage Heart not found.";
                return false;
            }

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            if (!counts.TryGetValue(inputItemType, out int have) || have <= 0)
            {
                resultSummary = "No unfavorited " + Lang.GetItemNameValue(inputItemType) + " in Magic Storage.";
                return false;
            }

            int toConvert = Math.Min(have, Math.Clamp(count, 1, 999));
            Item taken = MagicStorageBridge.WithdrawExact(heart, inputItemType, toConvert, true);
            if (taken == null || taken.IsAir || taken.stack <= 0)
            {
                resultSummary = "Failed to withdraw " + Lang.GetItemNameValue(inputItemType) + " from Magic Storage.";
                return false;
            }

            int actualCount = taken.stack;
            int remaining = actualCount;
            while (remaining > 0)
            {
                Item outItem = new Item();
                outItem.SetDefaults(outputType);
                if (outItem.IsAir)
                    break;
                int chunk = Math.Min(remaining, Math.Max(1, outItem.maxStack));
                outItem.stack = chunk;
                MagicStorageBridge.DepositOrDrop(heart, outItem, owner);
                remaining -= chunk;
            }

            try { SoundEngine.PlaySound(SoundID.Shimmer1, owner.Center); } catch { }

            string inName = Lang.GetItemNameValue(inputItemType);
            string outName = Lang.GetItemNameValue(outputType);
            resultSummary = actualCount + "x " + inName + " -> " + actualCount + "x " + outName;

            var cfg = GuildAIConfig.Instance;
            if (cfg == null || cfg.ShowGuildChatUpdates)
                Main.NewText("[Shimmer] Transformed " + resultSummary + " in Magic Storage!", ShimmerChatColor);

            AntigravityBridge.Instance?.RequestImmediateExport();
            return true;
        }

        private static int ResolveShimmerTransformOutput(int inputItemType)
        {
            if (inputItemType <= 0)
                return 0;

            try
            {
                if (ShimmerTransforms.IsItemTransformLocked(inputItemType))
                    return 0;
            }
            catch { }

            // Explicit high-value checks (respecting IsItemTransformLocked above)
            if (inputItemType == ItemID.RodofDiscord)
                return ItemID.RodOfHarmony;
            if (inputItemType == ItemID.Clentaminator && NPC.downedMoonlord)
                return ItemID.Clentaminator2;

            if (ItemID.Sets.ShimmerTransformToItem != null &&
                inputItemType < ItemID.Sets.ShimmerTransformToItem.Length)
            {
                int mapped = ItemID.Sets.ShimmerTransformToItem[inputItemType];
                if (mapped > 0)
                    return mapped;
            }

            if (ItemID.Sets.ShimmerCountsAsItem != null &&
                inputItemType < ItemID.Sets.ShimmerCountsAsItem.Length)
            {
                int alias = ItemID.Sets.ShimmerCountsAsItem[inputItemType];
                if (alias > 0 && alias < ItemID.Sets.ShimmerTransformToItem.Length)
                {
                    int mapped = ItemID.Sets.ShimmerTransformToItem[alias];
                    if (mapped > 0)
                        return mapped;
                }
            }

            // Fallback permanent shimmer table
            if (inputItemType == ItemID.LifeCrystal) return ItemID.AegisCrystal;
            if (inputItemType == ItemID.ManaCrystal) return ItemID.ArcaneCrystal;
            if (inputItemType == ItemID.LifeFruit) return ItemID.AegisFruit;
            if (inputItemType == ItemID.GoldWorm) return ItemID.GummyWorm;
            if (inputItemType == ItemID.PinkPearl) return ItemID.GalaxyPearl;
            if (inputItemType == ItemID.PeddlersHat) return ItemID.PeddlersSatchel;
            for (int i = 0; i < VanillaFruitIds.Length; i++)
            {
                if (inputItemType == VanillaFruitIds[i])
                    return ItemID.Ambrosia;
            }

            return 0;
        }

        private static int ResolveItemByNameOrKey(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return 0;

            int direct = CalamityProgressionDB.ResolveItemType(query);
            if (direct > 0)
                return direct;

            string compact = query.Replace(" ", "").Replace("'", "");
            direct = CalamityProgressionDB.ResolveItemType(compact);
            if (direct > 0)
                return direct;

            if (int.TryParse(query, out int numId) && numId > 0 && numId < ItemLoader.ItemCount)
                return numId;

            int partialMatch = 0;
            foreach (var kv in ContentSamples.ItemsByType)
            {
                int id = kv.Key;
                if (id <= 0) continue;
                string nm = Lang.GetItemNameValue(id);
                if (string.IsNullOrWhiteSpace(nm)) continue;
                if (string.Equals(nm, query, StringComparison.OrdinalIgnoreCase))
                    return id;
                if (partialMatch == 0 && nm.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    partialMatch = id;
            }
            return partialMatch;
        }

        private static GuildMember ResolveMemberByStableId(Player owner, string stableId)
        {
            if (owner == null || string.IsNullOrEmpty(stableId))
                return null;
            var members = CompanionBridge.GetAllActiveMembers(owner);
            for (int i = 0; i < members.Count; i++)
            {
                if (string.Equals(members[i].StableId, stableId, StringComparison.OrdinalIgnoreCase))
                    return members[i];
            }
            return null;
        }
    }
}
