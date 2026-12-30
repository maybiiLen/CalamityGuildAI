using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.Tile_Entities;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;

namespace CalamityGuildAI15
{
    public class GuildTileSafety : ModSystem
    {
        private const int FootprintRefreshIntervalTicks = 30;
        private const int SpawnStationRefreshIntervalTicks = 120;
        private const int BaseSpawnProtectRadius = 58;
        private const int HeartProtectRadius = 35;
        private const int SpawnChestScanRadius = 80;
        private const int SpawnStationScanHalfX = 55;
        private const int SpawnStationScanHalfY = 35;

        // Cached multi-tile TileEntity footprints (expanded +1 tile downward to protect supporting floors)
        private static readonly List<Rectangle> CachedTileEntityFootprints = new List<Rectangle>(64);
        private static readonly List<Point16> CachedMagicStoragePositions = new List<Point16>(32);
        private static readonly List<Point> CachedSpawnChests = new List<Point>(32);
        private static readonly List<Point> CachedSpawnStations = new List<Point>(32);
        private static readonly List<Point> CachedHousedNpcHomes = new List<Point>(32);
        private static readonly HashSet<long> CachedAllChestTiles = new HashSet<long>();
        private static int teBoundsMinX = int.MaxValue, teBoundsMaxX = int.MinValue;
        private static int teBoundsMinY = int.MaxValue, teBoundsMaxY = int.MinValue;

        private static Point16 cachedHeartPos = Point16.NegativeOne;
        private static bool hasCachedHeart;
        private static bool cacheInitialized;
        private static int refreshTick;
        private static int stationRefreshTick;

        private static readonly int[] PickPowerProbeThresholds = new int[]
        {
            35, 50, 55, 65, 100, 110, 150, 200, 210, 225, 250, 300, 500, 1000
        };

        public override void OnWorldLoad()
        {
            ClearCaches();
        }

        public override void OnWorldUnload()
        {
            ClearCaches();
        }

        public override void Unload()
        {
            ClearCaches();
        }

        private static void ClearCaches()
        {
            CachedTileEntityFootprints.Clear();
            CachedMagicStoragePositions.Clear();
            CachedSpawnChests.Clear();
            CachedSpawnStations.Clear();
            CachedHousedNpcHomes.Clear();
            CachedAllChestTiles.Clear();
            teBoundsMinX = int.MaxValue; teBoundsMaxX = int.MinValue;
            teBoundsMinY = int.MaxValue; teBoundsMaxY = int.MinValue;
            cachedHeartPos = Point16.NegativeOne;
            hasCachedHeart = false;
            cacheInitialized = false;
            refreshTick = 0;
            stationRefreshTick = 0;
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ)
                return;

            if (!cacheInitialized || ++refreshTick >= FootprintRefreshIntervalTicks)
            {
                refreshTick = 0;
                RefreshDynamicCaches();
            }

            if (++stationRefreshTick >= SpawnStationRefreshIntervalTicks)
            {
                stationRefreshTick = 0;
                RefreshSpawnStationCache();
            }
        }

        private static void EnsureCachesInitialized()
        {
            if (cacheInitialized || Main.gameMenu)
                return;
            RefreshDynamicCaches();
            RefreshSpawnStationCache();
        }

        private static void RefreshDynamicCaches()
        {
            cacheInitialized = true;
            CachedTileEntityFootprints.Clear();
            CachedMagicStoragePositions.Clear();
            CachedSpawnChests.Clear();
            CachedHousedNpcHomes.Clear();
            CachedAllChestTiles.Clear();
            teBoundsMinX = int.MaxValue; teBoundsMaxX = int.MinValue;
            teBoundsMinY = int.MaxValue; teBoundsMaxY = int.MinValue;
            cachedHeartPos = Point16.NegativeOne;
            hasCachedHeart = false;

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    cachedHeartPos = heart.Position;
                    hasCachedHeart = true;
                }
            }
            catch { }

            try
            {
                foreach (KeyValuePair<Point16, TileEntity> kv in TileEntity.ByPosition)
                {
                    Point16 pos = kv.Key;
                    TileEntity te = kv.Value;
                    if (te == null)
                        continue;

                    int originX = pos.X;
                    int originY = pos.Y;
                    int w = 1;
                    int h = 1;

                    if (WorldGen.InWorld(pos.X, pos.Y, 1))
                    {
                        Tile t = Framing.GetTileSafely(pos.X, pos.Y);
                        if (t.HasTile)
                        {
                            TileObjectData tod = TileObjectData.GetTileData(t);
                            if (tod == null)
                                tod = TileObjectData.GetTileData(t.TileType, 0);

                            if (tod != null)
                            {
                                w = Math.Max(1, tod.Width);
                                h = Math.Max(1, tod.Height);
                            }

                            Point16 tl = TileObjectData.TopLeft(pos.X, pos.Y);
                            if (tl.X >= 0 && tl.Y >= 0 && Math.Abs(tl.X - pos.X) <= w && Math.Abs(tl.Y - pos.Y) <= h)
                            {
                                originX = Math.Min(pos.X, tl.X);
                                originY = Math.Min(pos.Y, tl.Y);
                            }
                        }
                    }

                    if (te is TETeleportationPylon)
                    {
                        if (w < 3) w = 3;
                        if (h < 4) h = 4;
                    }

                    ModTileEntity mte = te as ModTileEntity;
                    if (mte != null && mte.Mod != null &&
                        string.Equals(mte.Mod.Name, "MagicStorage", StringComparison.OrdinalIgnoreCase))
                    {
                        CachedMagicStoragePositions.Add(pos);
                        if (w < 2) w = 2;
                        if (h < 2) h = 2;
                    }

                    // Expand +1 tile downward to protect supporting floor tiles beneath the TileEntity!
                    Rectangle rect = new Rectangle(originX, originY, w, h + 1);
                    CachedTileEntityFootprints.Add(rect);
                    if (rect.Left < teBoundsMinX) teBoundsMinX = rect.Left;
                    if (rect.Right > teBoundsMaxX) teBoundsMaxX = rect.Right;
                    if (rect.Top < teBoundsMinY) teBoundsMinY = rect.Top;
                    if (rect.Bottom > teBoundsMaxY) teBoundsMaxY = rect.Bottom;
                }
            }
            catch { }

            try
            {
                int sx = Main.spawnTileX;
                int sy = Main.spawnTileY;
                int maxDistSq = SpawnChestScanRadius * SpawnChestScanRadius;

                if (Main.chest != null)
                {
                    for (int i = 0; i < Main.chest.Length; i++)
                    {
                        Chest c = Main.chest[i];
                        if (c == null)
                            continue;
                        // Index 2x2 chest tiles + 1-tile supporting floor row in O(1) HashSet (kills 8,000-element FindChest scans!)
                        for (int cx = c.x; cx <= c.x + 1; cx++)
                            for (int cy = c.y; cy <= c.y + 2; cy++)
                                CachedAllChestTiles.Add(((long)cx << 32) | (uint)cy);
                        int dx = c.x - sx;
                        int dy = c.y - sy;
                        if (dx * dx + dy * dy <= maxDistSq)
                            CachedSpawnChests.Add(new Point(c.x, c.y));
                    }
                }
            }
            catch { }

            try
            {
                if (Main.npc != null)
                {
                    for (int i = 0; i < Main.maxNPCs; i++)
                    {
                        NPC npc = Main.npc[i];
                        if (npc == null || !npc.active || !npc.townNPC || npc.homeless)
                            continue;
                        if (npc.homeTileX > 0 && npc.homeTileY > 0)
                            CachedHousedNpcHomes.Add(new Point(npc.homeTileX, npc.homeTileY));
                    }
                }
            }
            catch { }
        }

        private static void RefreshSpawnStationCache()
        {
            CachedSpawnStations.Clear();
            try
            {
                int sx = Main.spawnTileX;
                int sy = Main.spawnTileY;
                if (sx <= 0 || sy <= 0)
                    return;

                int minX = Math.Max(5, sx - SpawnStationScanHalfX);
                int maxX = Math.Min(Main.maxTilesX - 6, sx + SpawnStationScanHalfX);
                int minY = Math.Max(5, sy - SpawnStationScanHalfY);
                int maxY = Math.Min(Main.maxTilesY - 6, sy + SpawnStationScanHalfY);

                for (int x = minX; x <= maxX; x++)
                {
                    for (int y = minY; y <= maxY; y++)
                    {
                        Tile t = Framing.GetTileSafely(x, y);
                        if (!t.HasTile)
                            continue;
                        if (!IsCraftingStationTile(t.TileType))
                            continue;

                        // Record only top-left anchor (or single tile) to keep list compact
                        Point16 tl = TileObjectData.TopLeft(x, y);
                        if (tl.X == x && tl.Y == y)
                            CachedSpawnStations.Add(new Point(x, y));
                        else if (tl.X < 0 || tl.Y < 0)
                            CachedSpawnStations.Add(new Point(x, y));
                    }
                }
            }
            catch { }
        }

        private static bool IsCraftingStationTile(int tt)
        {
            switch (tt)
            {
                case TileID.WorkBenches:
                case TileID.Furnaces:
                case TileID.Hellforge:
                case TileID.AdamantiteForge:
                case TileID.Anvils:
                case TileID.MythrilAnvil:
                case TileID.TinkerersWorkbench:
                case TileID.AlchemyTable:
                case TileID.Sawmill:
                case TileID.Loom:
                case TileID.LivingLoom:
                case TileID.HeavyWorkBench:
                case TileID.CookingPots:
                case TileID.ImbuingStation:
                case TileID.Bookcases:
                case TileID.Kegs:
                case TileID.CrystalBall:
                case TileID.Autohammer:
                case TileID.DyeVat:
                case TileID.Blendomatic:
                case TileID.Solidifier:
                case TileID.Extractinator:
                case TileID.ChlorophyteExtractinator:
                case TileID.LunarCraftingStation:
                case TileID.IceMachine:
                case TileID.HoneyDispenser:
                case TileID.LihzahrdFurnace:
                case TileID.BewitchingTable:
                case TileID.DemonAltar:
                    return true;
            }

            if (tt >= TileID.Count)
            {
                ModTile mt = TileLoader.GetTile(tt);
                if (mt != null && mt.AdjTiles != null && mt.AdjTiles.Length > 0)
                    return true;
            }
            return false;
        }

        private static bool IsPylonTile(int tt)
        {
            if (tt < 0)
                return false;
            if (tt == TileID.TeleportationPylon)
                return true;

            int[] pylons = TileID.Sets.CountsAsPylon;
            if (pylons != null)
            {
                for (int i = 0; i < pylons.Length; i++)
                {
                    if (pylons[i] == tt)
                        return true;
                }
            }

            if (tt >= TileID.Count)
                return TileLoader.GetTile(tt) is ModPylon;
            return false;
        }

        // =========================================================================
        // 1. CORE TILE CLASSIFICATION & DOOR INTERACTION
        // =========================================================================

        public static bool IsSolidBlockingTile(Tile t)
        {
            if (!t.HasUnactuatedTile)
                return false;
            int tt = t.TileType;
            if (tt >= Main.tileSolid.Length)
                return false;
            return Main.tileSolid[tt] && !Main.tileSolidTop[tt] && !IsDoorOrGate(tt);
        }

        public static bool IsStandableTile(int x, int y)
        {
            if (!WorldGen.InWorld(x, y, 1))
                return false;
            Tile t = Framing.GetTileSafely(x, y);
            if (!t.HasUnactuatedTile)
                return false;
            int tt = t.TileType;
            if (tt >= Main.tileSolid.Length)
                return false;
            return (Main.tileSolid[tt] || Main.tileSolidTop[tt]) && !IsDoorOrGate(tt);
        }

        public static bool IsDoorOrGate(int tt)
        {
            if (tt < 0)
                return false;

            return TileLoader.IsClosedDoor(tt) ||
                   tt == TileID.ClosedDoor ||
                   tt == TileID.OpenDoor ||
                   (tt < TileID.Sets.OpenDoorID.Length && TileID.Sets.OpenDoorID[tt] >= 0) ||
                   (tt < TileID.Sets.CloseDoorID.Length && TileID.Sets.CloseDoorID[tt] >= 0) ||
                   tt == TileID.TrapdoorClosed ||
                   tt == TileID.TrapdoorOpen ||
                   tt == TileID.TallGateClosed ||
                   tt == TileID.TallGateOpen;
        }

        public static bool IsClosedDoorOrGate(Tile t)
        {
            if (!t.HasTile)
                return false;
            int tt = t.TileType;
            return TileLoader.IsClosedDoor(t) ||
                   tt == TileID.ClosedDoor ||
                   tt == TileID.TrapdoorClosed ||
                   tt == TileID.TallGateClosed;
        }

        private static bool IsLockedTempleDoorTile(Tile t)
        {
            if (!t.HasTile)
                return false;
            if (WorldGen.IsLockedDoor(t))
                return true;
            if (t.TileType == TileID.ClosedDoor && t.TileFrameY >= 594 && t.TileFrameY < 648 && !NPC.downedPlantBoss)
                return true;
            return false;
        }

        public static bool TryOpenDoorOrGate(int x, int y, int dir, bool playerAbove = false)
        {
            if (!WorldGen.InWorld(x, y, 2))
                return false;

            Tile t = Framing.GetTileSafely(x, y);
            if (!t.HasTile)
                return false;

            // NEVER break doors, and reject locked Lihzahrd Temple doors!
            if (IsLockedTempleDoorTile(t))
                return false;

            int tt = t.TileType;

            // Already open
            if (tt == TileID.OpenDoor ||
                tt == TileID.TrapdoorOpen ||
                tt == TileID.TallGateOpen ||
                (tt < TileID.Sets.CloseDoorID.Length && TileID.Sets.CloseDoorID[tt] >= 0))
            {
                return true;
            }

            try
            {
                if (tt == TileID.TrapdoorClosed)
                    return WorldGen.ShiftTrapdoor(x, y, playerAbove, 1);

                if (tt == TileID.TallGateClosed)
                    return WorldGen.ShiftTallGate(x, y, false);

                if (TileLoader.IsClosedDoor(t) || tt == TileID.ClosedDoor)
                {
                    int openDir = dir >= 0 ? 1 : -1;
                    if (WorldGen.OpenDoor(x, y, openDir))
                        return true;
                    return WorldGen.OpenDoor(x, y, -openDir);
                }
            }
            catch { }

            return false;
        }

        // =========================================================================
        // 2. CONTAINERS, TILE ENTITIES, BASE & BOSS-TRIGGER PROTECTION
        // =========================================================================

        public static bool IsChestOrContainer(int x, int y)
        {
            if (!WorldGen.InWorld(x, y, 1))
                return false;

            EnsureCachesInitialized();
            if (CachedAllChestTiles.Contains(((long)x << 32) | (uint)y))
                return true;

            Tile t = Main.tile[x, y];
            if (!t.HasTile)
                return false;

            int tt = t.TileType;
            // O(1) instant reject for normal terrain (non-frame-important tiles can NEVER be chests/containers!)
            if (tt < Main.tileFrameImportant.Length && !Main.tileFrameImportant[tt])
                return false;

            if ((tt < TileID.Sets.BasicChest.Length && TileID.Sets.BasicChest[tt]) ||
                (tt < TileID.Sets.BasicChestFake.Length && TileID.Sets.BasicChestFake[tt]) ||
                (tt < TileID.Sets.IsAContainer.Length && TileID.Sets.IsAContainer[tt]) ||
                (tt < Main.tileContainer.Length && Main.tileContainer[tt]) ||
                WorldGen.IsAContainer(t))
            {
                return true;
            }

            if (tt == TileID.Dressers ||
                tt == TileID.PiggyBank ||
                tt == TileID.Safes ||
                tt == TileID.DefendersForge ||
                tt == TileID.VoidVault ||
                tt == TileID.TrashCan)
            {
                return true;
            }

            return false;
        }

        public static bool IsOccupiedOrSupportingTileEntity(int x, int y)
        {
            EnsureCachesInitialized();

            if (x >= teBoundsMinX && x <= teBoundsMaxX && y >= teBoundsMinY && y <= teBoundsMaxY)
            {
                for (int i = 0; i < CachedTileEntityFootprints.Count; i++)
                {
                    if (CachedTileEntityFootprints[i].Contains(x, y))
                        return true;
                }
            }

            if (!WorldGen.InWorld(x, y, 1))
                return false;

            Tile t = Main.tile[x, y];
            if (t.HasTile && t.TileType < Main.tileFrameImportant.Length && Main.tileFrameImportant[t.TileType])
            {
                if (TileEntity.ByPosition.ContainsKey(new Point16(x, y)))
                    return true;
                Point16 tl = TileObjectData.TopLeft(x, y);
                if (tl.X >= 0 && tl.Y >= 0 && TileEntity.ByPosition.ContainsKey(tl))
                    return true;
            }

            if (y > 1)
            {
                Tile above = Main.tile[x, y - 1];
                if (above.HasTile && above.TileType < Main.tileFrameImportant.Length && Main.tileFrameImportant[above.TileType])
                {
                    if (TileEntity.ByPosition.ContainsKey(new Point16(x, y - 1)))
                        return true;
                    Point16 tlAbove = TileObjectData.TopLeft(x, y - 1);
                    if (tlAbove.X >= 0 && tlAbove.Y >= 0 && TileEntity.ByPosition.ContainsKey(tlAbove))
                        return true;
                }
            }

            return false;
        }

        public static bool IsMagicStorageShielded(int x, int y, int radiusTiles = 12)
        {
            EnsureCachesInitialized();

            int r = Math.Max(0, radiusTiles);
            int rSq = r * r;

            if (hasCachedHeart)
            {
                int dx = x - cachedHeartPos.X;
                int dy = y - cachedHeartPos.Y;
                if (dx * dx + dy * dy <= rSq)
                    return true;
            }

            for (int i = 0; i < CachedMagicStoragePositions.Count; i++)
            {
                Point16 p = CachedMagicStoragePositions[i];
                int dx = x - p.X;
                int dy = y - p.Y;
                if (dx * dx + dy * dy <= rSq)
                    return true;
            }

            for (int i = 0; i < CachedSpawnChests.Count; i++)
            {
                Point p = CachedSpawnChests[i];
                int dx = x - p.X;
                int dy = y - p.Y;
                if (dx * dx + dy * dy <= rSq)
                    return true;
            }

            for (int i = 0; i < CachedSpawnStations.Count; i++)
            {
                Point p = CachedSpawnStations[i];
                int dx = x - p.X;
                int dy = y - p.Y;
                if (dx * dx + dy * dy <= rSq)
                    return true;
            }

            return false;
        }

        public static bool IsInsideProtectedBaseOrHouse(int x, int y)
        {
            if (!WorldGen.InWorld(x, y, 2))
                return true;

            EnsureCachesInitialized();

            // 1. Tile itself OR any 8-neighbor has a player-placed house wall
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    Tile n = Framing.GetTileSafely(x + dx, y + dy);
                    if (n.WallType > 0 && n.WallType < Main.wallHouse.Length && Main.wallHouse[n.WallType])
                        return true;
                }
            }

            // 2. Within 35 tiles of Magic Storage Heart
            if (hasCachedHeart)
            {
                int dx = x - cachedHeartPos.X;
                int dy = y - cachedHeartPos.Y;
                if (dx * dx + dy * dy <= HeartProtectRadius * HeartProtectRadius)
                    return true;
            }

            // 3. Within 40 tiles of World Spawn
            if (Main.spawnTileX > 0 && Main.spawnTileY > 0)
            {
                int dx = x - Main.spawnTileX;
                int dy = y - Main.spawnTileY;
                if (dx * dx + dy * dy <= BaseSpawnProtectRadius * BaseSpawnProtectRadius)
                    return true;
            }

            // 4. Inside any GuildWorldData.Instance.BuiltTowns cottage footprint (padded)
            GuildWorldData gwd = GuildWorldData.Instance;
            if (gwd != null && gwd.BuiltTowns != null)
            {
                for (int i = 0; i < gwd.BuiltTowns.Count; i++)
                {
                    BuiltTownRecord tr = gwd.BuiltTowns[i];
                    if (tr == null)
                        continue;
                    // GuildArchitectSystem cottages: width 29 [OriginX..OriginX+29], height 19 [OriginY-18..OriginY]
                    if (x >= tr.OriginX - 5 && x <= tr.OriginX + 34 &&
                        y >= tr.OriginY - 22 && y <= tr.OriginY + 4)
                    {
                        return true;
                    }
                }
            }

            // 5. Within [homeX-12..+12, homeY-10..+3] of any housed Town NPC
            for (int i = 0; i < CachedHousedNpcHomes.Count; i++)
            {
                Point home = CachedHousedNpcHomes[i];
                if (x >= home.X - 12 && x <= home.X + 12 &&
                    y >= home.Y - 10 && y <= home.Y + 3)
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsNearBossTriggerOrAltar(int x, int y, bool allowBreakOrb = false)
        {
            for (int dx = -3; dx <= 3; dx++)
            {
                int nx = x + dx;
                if (nx < 1 || nx >= Main.maxTilesX - 1)
                    continue;

                for (int dy = -3; dy <= 3; dy++)
                {
                    int ny = y + dy;
                    if (ny < 1 || ny >= Main.maxTilesY - 1)
                        continue;

                    Tile t = Framing.GetTileSafely(nx, ny);
                    if (!t.HasTile)
                        continue;

                    int nt = t.TileType;

                    // 7x7 box around Queen Bee Larva
                    if (nt == TileID.Larva)
                        return true;

                    // 5x5 box around Plantera Bulb, Calamity GiantPlanteraBulb, and Shadow Orbs / Crimson Hearts
                    if (dx >= -2 && dx <= 2 && dy >= -2 && dy <= 2)
                    {
                        if (nt == TileID.PlanteraBulb || WorldHazardOracle.IsGiantPlanteraBulb(nt))
                            return true;

                        if (!allowBreakOrb && nt == TileID.ShadowOrbs)
                            return true;
                    }

                    // (x, y) and (x, y - 1) for Demon/Crimson Altar & Lihzahrd Altar
                    if (dx == 0 && (dy == 0 || dy == -1))
                    {
                        if (nt == TileID.DemonAltar || nt == TileID.LihzahrdAltar)
                            return true;
                    }
                }
            }

            return false;
        }

        // =========================================================================
        // 3. HAZARDS, FALLING COLUMNS & LIQUID / ABYSS BREACH LOOKAHEAD
        // =========================================================================

        public static bool IsExplicitlyClearableHazard(int tt)
        {
            switch (tt)
            {
                case TileID.Cobweb:
                case TileID.CorruptThorns:
                case TileID.CrimsonThorns:
                case TileID.JungleThorns:
                case TileID.PlanteraThorns:
                case TileID.Spikes:
                case TileID.WoodenSpikes:
                case TileID.PressurePlates:
                case TileID.WeightedPressurePlate:
                case TileID.BreakableIce:
                case TileID.CrackedBlueDungeonBrick:
                case TileID.CrackedGreenDungeonBrick:
                case TileID.CrackedPinkDungeonBrick:
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsFallingTile(int tt)
        {
            if (tt < 0)
                return false;
            return (tt < TileID.Sets.Falling.Length && TileID.Sets.Falling[tt]) ||
                   (tt < Main.tileSand.Length && Main.tileSand[tt]);
        }

        public static int CountFallingColumnAbove(int x, int y, int maxScan = 16)
        {
            if (x < 1 || x >= Main.maxTilesX - 1 || y <= 1 || maxScan <= 0)
                return 0;

            int count = 0;
            int limit = Math.Min(maxScan, y - 1);
            for (int dy = 1; dy <= limit; dy++)
            {
                Tile above = Framing.GetTileSafely(x, y - dy);
                if (!above.HasTile || !IsFallingTile(above.TileType))
                    break;
                count++;
            }
            return count;
        }

        private static bool HasLiquidAt(int x, int y, int liquidType, byte minAmount)
        {
            if (!WorldGen.InWorld(x, y, 1))
                return false;
            Tile t = Framing.GetTileSafely(x, y);
            return t.LiquidAmount >= minAmount && t.LiquidType == liquidType;
        }

        public static bool WouldReleaseLava(int x, int y)
        {
            if (!WorldGen.InWorld(x, y, 2))
                return true;

            Tile self = Framing.GetTileSafely(x, y);
            // Mining Underworld Hellstone spawns Lava!
            if (self.HasTile && self.TileType == TileID.Hellstone && y >= Main.maxTilesY - 200)
                return true;

            if (self.LiquidAmount >= 16 && self.LiquidType == LiquidID.Lava)
                return true;

            // 2-tile lookahead above & sides (plus upper diagonals)
            return HasLiquidAt(x, y - 1, LiquidID.Lava, 16) ||
                   HasLiquidAt(x, y - 2, LiquidID.Lava, 16) ||
                   HasLiquidAt(x - 1, y, LiquidID.Lava, 16) ||
                   HasLiquidAt(x + 1, y, LiquidID.Lava, 16) ||
                   HasLiquidAt(x - 2, y, LiquidID.Lava, 16) ||
                   HasLiquidAt(x + 2, y, LiquidID.Lava, 16) ||
                   HasLiquidAt(x - 1, y - 1, LiquidID.Lava, 16) ||
                   HasLiquidAt(x + 1, y - 1, LiquidID.Lava, 16);
        }

        public static bool WouldReleaseShimmer(int x, int y)
        {
            if (!WorldGen.InWorld(x, y, 2))
                return true;

            if (HasLiquidAt(x, y, LiquidID.Shimmer, 16))
                return true;

            // 2-tile lookahead above & sides (plus upper diagonals)
            return HasLiquidAt(x, y - 1, LiquidID.Shimmer, 16) ||
                   HasLiquidAt(x, y - 2, LiquidID.Shimmer, 16) ||
                   HasLiquidAt(x - 1, y, LiquidID.Shimmer, 16) ||
                   HasLiquidAt(x + 1, y, LiquidID.Shimmer, 16) ||
                   HasLiquidAt(x - 2, y, LiquidID.Shimmer, 16) ||
                   HasLiquidAt(x + 2, y, LiquidID.Shimmer, 16) ||
                   HasLiquidAt(x - 1, y - 1, LiquidID.Shimmer, 16) ||
                   HasLiquidAt(x + 1, y - 1, LiquidID.Shimmer, 16);
        }

        public static bool WouldBreachAbyss(int x, int y)
        {
            if (!WorldHazardOracle.HasCalamity && !WorldHazardOracle.HasInfernum)
                return false;
            if (!WorldGen.InWorld(x, y, 1))
                return false;
            // Calamity Abyss ONLY exists in the outer ~560 tiles of the world ocean flank — O(1) instant skip everywhere else!
            if (x >= 560 && x <= Main.maxTilesX - 560)
                return false;

            // Full exact ±12 X / ±8 Y scan near world ocean flanks (where the Abyss always generates),
            // plus fast 2-stride + exact ±2 center scan elsewhere for zero false negatives & low A* overhead.
            bool nearOceanBand = x <= 850 || x >= Main.maxTilesX - 850;
            int minX = Math.Max(1, x - 12);
            int maxX = Math.Min(Main.maxTilesX - 2, x + 12);
            int minY = Math.Max(1, y - 8);
            int maxY = Math.Min(Main.maxTilesY - 2, y + 8);

            if (nearOceanBand)
            {
                for (int nx = minX; nx <= maxX; nx++)
                {
                    for (int ny = minY; ny <= maxY; ny++)
                    {
                        if (WorldHazardOracle.IsAbyssWallOrTile(nx, ny))
                            return true;
                    }
                }
                return false;
            }

            // Inner exact ±2 check
            for (int nx = Math.Max(1, x - 2); nx <= Math.Min(Main.maxTilesX - 2, x + 2); nx++)
            {
                for (int ny = Math.Max(1, y - 2); ny <= Math.Min(Main.maxTilesY - 2, y + 2); ny++)
                {
                    if (WorldHazardOracle.IsAbyssWallOrTile(nx, ny))
                        return true;
                }
            }

            // Outer ±12 X / ±8 Y stride-2 check
            for (int nx = minX; nx <= maxX; nx += 2)
            {
                for (int ny = minY; ny <= maxY; ny += 2)
                {
                    if (WorldHazardOracle.IsAbyssWallOrTile(nx, ny))
                        return true;
                }
            }
            return false;
        }

        // =========================================================================
        // 4. PICKAXE POWER & DAMAGE ESTIMATION (SIDE-EFFECT FREE!)
        // =========================================================================

        public static int GetRequiredPickPower(int x, int y, int tt)
        {
            if (tt < 0)
                return int.MaxValue;

            int minPick = 0;

            ModTile mt = TileLoader.GetTile(tt);
            if (mt != null)
            {
                minPick = mt.MinPick;
            }
            else
            {
                switch (tt)
                {
                    case TileID.Meteorite:
                        minPick = 50;
                        break;
                    case TileID.Demonite:
                    case TileID.Crimtane:
                        minPick = (y > Main.worldSurface) ? 55 : 0;
                        break;
                    case TileID.Obsidian:
                        minPick = 55;
                        break;
                    case TileID.Ebonstone:
                    case TileID.Crimstone:
                    case TileID.Pearlstone:
                    case TileID.Hellstone:
                    case TileID.DesertFossil:
                        minPick = 65;
                        break;
                    case TileID.Hellforge:
                        minPick = (y >= Main.UnderworldLayer) ? 65 : 0;
                        break;
                    case TileID.Cobalt:
                    case TileID.Palladium:
                        minPick = 100;
                        break;
                    case TileID.Mythril:
                    case TileID.Orichalcum:
                        minPick = 110;
                        break;
                    case TileID.Adamantite:
                    case TileID.Titanium:
                        minPick = 150;
                        break;
                    case TileID.Chlorophyte:
                        minPick = 200;
                        break;
                    case TileID.LihzahrdBrick:
                    case TileID.LihzahrdAltar:
                        minPick = 210;
                        break;
                    case TileID.Traps:
                        if (WorldGen.InWorld(x, y, 1))
                        {
                            Tile trapTile = Framing.GetTileSafely(x, y);
                            int style = trapTile.TileFrameY / 18;
                            if (style >= 1 && style <= 4)
                                minPick = 210;
                        }
                        break;
                    default:
                        if (tt < Main.tileDungeon.Length && Main.tileDungeon[tt])
                        {
                            if (y > Main.worldSurface &&
                                (x < Main.maxTilesX * 0.35 || x > Main.maxTilesX * 0.65))
                            {
                                minPick = 100;
                            }
                        }
                        break;
                }
            }

            // Respect GlobalTile / ModTile PickPowerCheck hooks (without mutating game state)
            if (WorldGen.InWorld(x, y, 1))
            {
                try
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.HasTile && t.TileType == tt)
                    {
                        int probeDmg = 100;
                        TileLoader.PickPowerCheck(t, minPick, ref probeDmg);
                        if (probeDmg <= 0)
                        {
                            int found = int.MaxValue;
                            for (int i = 0; i < PickPowerProbeThresholds.Length; i++)
                            {
                                int pwr = PickPowerProbeThresholds[i];
                                if (pwr <= minPick)
                                    continue;
                                int d = 100;
                                TileLoader.PickPowerCheck(t, pwr, ref d);
                                if (d > 0)
                                {
                                    found = pwr;
                                    break;
                                }
                            }
                            if (found > minPick)
                                minPick = found;
                        }
                    }
                }
                catch { }
            }

            return minPick;
        }

        public static int EstimatePickaxeDamagePerHit(int x, int y, int tt, int pickPower)
        {
            if (pickPower <= 0 || tt < 0 || !WorldGen.InWorld(x, y, 1))
                return 0;

            Tile t = Framing.GetTileSafely(x, y);
            if (!t.HasTile)
                return 0;

            bool blockDamaged = false;
            try
            {
                if (!TileLoader.CanKillTile(x, y, tt, ref blockDamaged))
                    return 0;
            }
            catch
            {
                return 0;
            }

            int reqPick = GetRequiredPickPower(x, y, tt);
            if (pickPower < reqPick)
                return 0;

            // Exact tML Player.GetPickaxeDamage formula WITHOUT calling Player.GetPickaxeDamage
            // (avoids Main.blockMouse = true side-effect on Mannequins / WeaponsRacks!)
            int num = 0;
            if (tt < Main.tileNoFail.Length && Main.tileNoFail[tt])
                num = 100;

            ModTile mt = TileLoader.GetTile(tt);
            if (mt != null)
            {
                float resist = mt.MineResist > 0.001f ? mt.MineResist : 1f;
                num += (int)(pickPower / resist);
            }
            else if ((tt < Main.tileDungeon.Length && Main.tileDungeon[tt]) ||
                     tt == TileID.Ebonstone ||
                     tt == TileID.Hellstone ||
                     tt == TileID.Pearlstone ||
                     tt == TileID.Crimstone)
            {
                num += pickPower / 2;
            }
            else if (tt == TileID.Tombstones)
            {
                num += Main.getGoodWorld ? (pickPower / 4) : (pickPower / 3);
            }
            else if (tt == TileID.Spikes || tt == TileID.WoodenSpikes)
            {
                num += pickPower * 2;
            }
            else if (tt == TileID.LihzahrdBrick)
            {
                num += pickPower / 4;
            }
            else if (tt == TileID.Cobalt || tt == TileID.Palladium)
            {
                num += pickPower / 2;
            }
            else if (tt == TileID.Mythril || tt == TileID.Orichalcum)
            {
                num += pickPower / 3;
            }
            else if (tt == TileID.Adamantite || tt == TileID.Titanium)
            {
                num += pickPower / 4;
            }
            else if (tt == TileID.Chlorophyte)
            {
                num += pickPower / 5;
            }
            else
            {
                num += pickPower;
            }

            try
            {
                TileLoader.PickPowerCheck(t, pickPower, ref num);
            }
            catch
            {
                return 0;
            }

            if (num <= 0)
                return 0;

            // Soft 2x tiles (exact Player.GetPickaxeDamage IL list)
            if (tt == TileID.SnowBlock ||
                tt == TileID.Dirt ||
                tt == TileID.ClayBlock ||
                tt == TileID.Sand ||
                tt == TileID.Ash ||
                tt == TileID.Mud ||
                tt == TileID.Silt ||
                tt == TileID.Slush ||
                tt == TileID.HardenedSand)
            {
                num += pickPower;
            }

            if (tt == TileID.DesertFossil)
                num += 5;

            if (tt == TileID.Stalactite ||
                (tt < Main.tileRope.Length && Main.tileRope[tt]) ||
                tt == TileID.CrimsonGrass)
            {
                num = 100;
            }

            return num > 0 ? num : 0;
        }

        public static int EstimateDigTicks(int x, int y, int tt, int pickPower, int pickUseTime)
        {
            int dmg = EstimatePickaxeDamagePerHit(x, y, tt, pickPower);
            if (dmg <= 0)
                return int.MaxValue;

            int hits = (100 + dmg - 1) / dmg;
            if (hits < 1)
                hits = 1;
            int swing = Math.Max(1, pickUseTime);
            return hits * swing;
        }

        // =========================================================================
        // 5. IRONCLAD MINING & PLACEMENT VALIDATORS
        // =========================================================================

        private static bool IsProtectedFurnitureOrStructureAbove(int att)
        {
            if (att < 0)
                return false;
            if (att < TileID.Sets.PreventsTileRemovalIfOnTopOfIt.Length &&
                TileID.Sets.PreventsTileRemovalIfOnTopOfIt[att])
            {
                return true;
            }

            if (IsDoorOrGate(att) || IsPylonTile(att) || IsCraftingStationTile(att))
                return true;

            switch (att)
            {
                case TileID.DemonAltar:
                case TileID.LihzahrdAltar:
                case TileID.Tombstones:
                case TileID.Tables:
                case TileID.Tables2:
                case TileID.PicnicTable:
                case TileID.Chairs:
                case TileID.Beds:
                case TileID.Mannequin:
                case TileID.Womannequin:
                case TileID.WeaponsRack:
                case TileID.WeaponsRack2:
                case TileID.DisplayDoll:
                case TileID.HatRack:
                case TileID.ItemFrame:
                case TileID.FoodPlatter:
                case TileID.Teleporter:
                case TileID.Larva:
                case TileID.PlanteraBulb:
                case TileID.ShadowOrbs:
                    return true;
                default:
                    return WorldHazardOracle.IsGiantPlanteraBulb(att);
            }
        }

        public static bool CanSafelyMineTile(int x, int y, Player body, int pickPower, bool allowBreakOrb = false)
        {
            if (!WorldGen.InWorld(x, y, 4))
                return false;

            Tile t = Framing.GetTileSafely(x, y);
            if (!t.HasTile)
                return false;

            int tt = t.TileType;

            // 1. Tool type guard: never try to mine hammer-only or axe-only tiles (altars, trees)
            if (tt < Main.tileHammer.Length && Main.tileHammer[tt])
                return false;
            if (tt < Main.tileAxe.Length && Main.tileAxe[tt])
                return false;

            // 2. ModTile / GlobalTile CanKillTile
            bool blockDamaged = false;
            try
            {
                if (!TileLoader.CanKillTile(x, y, tt, ref blockDamaged))
                    return false;
            }
            catch
            {
                return false;
            }

            // 3. Vanilla breakability (protects chests, altars, tiles supporting protected tops, etc.)
            if (WorldGen.CheckTileBreakability(x, y) != 0)
                return false;

            // 4. Pickaxe power check (and PickPowerCheck hook verification)
            int reqPick = GetRequiredPickPower(x, y, tt);
            if (pickPower < reqPick)
                return false;
            if (EstimatePickaxeDamagePerHit(x, y, tt, pickPower) <= 0)
                return false;

            // 5. Chest / Container guard (tile itself and directly above)
            if (IsChestOrContainer(x, y) || IsChestOrContainer(x, y - 1))
                return false;

            // 6. TileEntity guard (occupied OR supporting floor)
            if (IsOccupiedOrSupportingTileEntity(x, y))
                return false;

            // 7. Base / House / Magic Storage shield
            if (IsInsideProtectedBaseOrHouse(x, y) || IsMagicStorageShielded(x, y, 12))
                return false;

            // 8. Door / Gate guard
            if (IsDoorOrGate(tt))
                return false;

            // 9. Pylon guard
            if (IsPylonTile(tt))
                return false;

            // 10. Boss trigger / Altar guard
            if (IsNearBossTriggerOrAltar(x, y, allowBreakOrb))
                return false;

            // 11. Protected mod structures & progression-gated biomes
            if (WorldHazardOracle.IsProtectedModStructure(x, y) ||
                WorldHazardOracle.IsPreSkeletronDungeonBlocked(x, y) ||
                WorldHazardOracle.IsPrePlanteraTempleBlocked(x, y))
            {
                return false;
            }

            // 12. Protect all frame-important furniture/decorations unless explicitly clearable hazard (or allowed Shadow Orb)
            bool clearableHazard = IsExplicitlyClearableHazard(tt);
            bool allowedOrb = allowBreakOrb && tt == TileID.ShadowOrbs;
            if (tt < Main.tileFrameImportant.Length && Main.tileFrameImportant[tt] && !clearableHazard && !allowedOrb)
                return false;

            // 13. Above-tile support guard
            Tile above = Framing.GetTileSafely(x, y - 1);
            if (above.HasTile && IsProtectedFurnitureOrStructureAbove(above.TileType))
                return false;

            // 14. Liquid, Abyss & Sand-collapse hazards
            if (WouldReleaseLava(x, y) ||
                WouldReleaseShimmer(x, y) ||
                WouldBreachAbyss(x, y) ||
                CountFallingColumnAbove(x, y, 16) >= 4)
            {
                return false;
            }

            return true;
        }

        private static bool IsValidPlacementAnchor(int ax, int ay, int placingTileType)
        {
            if (!WorldGen.InWorld(ax, ay, 1))
                return false;
            Tile n = Framing.GetTileSafely(ax, ay);
            if (!n.HasTile)
                return false;

            int nt = n.TileType;
            if (nt < Main.tileCut.Length && Main.tileCut[nt])
                return false;

            if (nt < Main.tileSolid.Length && (Main.tileSolid[nt] || Main.tileSolidTop[nt]))
                return true;

            if (placingTileType >= 0 && placingTileType < Main.tileRope.Length && Main.tileRope[placingTileType] &&
                nt < Main.tileRope.Length && Main.tileRope[nt])
            {
                return true;
            }

            if (nt < Main.tileNoAttach.Length && !Main.tileNoAttach[nt] &&
                nt < Main.tileFrameImportant.Length && !Main.tileFrameImportant[nt])
            {
                return true;
            }

            return false;
        }

        public static bool CanSafelyPlaceTile(int x, int y, int tileType, int style, Player body)
        {
            if (!WorldGen.InWorld(x, y, 4))
                return false;
            if (tileType < 0 || tileType >= Main.tileSolid.Length)
                return false;

            if (IsInsideProtectedBaseOrHouse(x, y) ||
                IsMagicStorageShielded(x, y, 12) ||
                IsOccupiedOrSupportingTileEntity(x, y) ||
                IsChestOrContainer(x, y) ||
                WorldHazardOracle.IsProtectedModStructure(x, y) ||
                WorldHazardOracle.IsPreSkeletronDungeonBlocked(x, y) ||
                WorldHazardOracle.IsPrePlanteraTempleBlocked(x, y))
            {
                return false;
            }

            Tile t = Framing.GetTileSafely(x, y);
            bool hasCuttableTile = false;
            if (t.HasTile)
            {
                int cur = t.TileType;
                // NEVER trigger Rolling Cactus by placing on it!
                if (cur == TileID.RollingCactus)
                    return false;

                bool cuttable = cur < Main.tileCut.Length && Main.tileCut[cur];
                bool breakable = cur < TileID.Sets.BreakableWhenPlacing.Length && TileID.Sets.BreakableWhenPlacing[cur];
                if (!cuttable && !breakable)
                    return false;
                hasCuttableTile = true;
            }

            // Lava blocking: NEVER place solid blocks, platforms, or ropes inside Lava!
            if (t.LiquidAmount > 0 && t.LiquidType == LiquidID.Lava)
            {
                if (Main.tileSolid[tileType] ||
                    Main.tileSolidTop[tileType] ||
                    (tileType < Main.tileRope.Length && Main.tileRope[tileType]) ||
                    !TileObjectData.CheckLiquidPlacement(tileType, style, t))
                {
                    return false;
                }
            }

            // Vanilla 4-neighbor or background wall adjacency anchor
            bool hasAnchor = t.WallType > 0;
            if (!hasAnchor)
            {
                hasAnchor = IsValidPlacementAnchor(x - 1, y, tileType) ||
                            IsValidPlacementAnchor(x + 1, y, tileType) ||
                            IsValidPlacementAnchor(x, y - 1, tileType) ||
                            IsValidPlacementAnchor(x, y + 1, tileType);
            }
            if (!hasAnchor)
                return false;

            try
            {
                if (!TileLoader.CanPlace(x, y, tileType))
                    return false;
            }
            catch
            {
                return false;
            }

            // Ensure no active Player or NPC occupies the tile when placing a solid block
            bool isSolid = Main.tileSolid[tileType] && !Main.tileSolidTop[tileType];
            if (isSolid)
            {
                if (!Collision.EmptyTile(x, y, hasCuttableTile))
                    return false;
            }

            return true;
        }

        // =========================================================================
        // 6. PATHFINDER TILE CLASSIFIER
        // =========================================================================

        private static bool IsDangerousTrapOrBoulderTile(int tt)
        {
            if (tt < 0)
                return false;
            if (tt < TileID.Sets.Boulders.Length && TileID.Sets.Boulders[tt])
                return true;

            switch (tt)
            {
                case TileID.Boulder:
                case TileID.BouncyBoulder:
                case TileID.LifeCrystalBoulder:
                case TileID.Explosives:
                case TileID.LandMine:
                case TileID.GeyserTrap:
                case TileID.Detonator:
                case TileID.RollingCactus:
                case TileID.Traps:
                case TileID.Larva:
                case TileID.PlanteraBulb:
                    return true;
                default:
                    return WorldHazardOracle.IsGiantPlanteraBulb(tt);
            }
        }

        public static TileNavClass ClassifyTile(int x, int y, ref AgentMobilityProfile prof, out ushort digTicks)
        {
            digTicks = 0;

            if (!WorldGen.InWorld(x, y, 4))
                return TileNavClass.Protected;

            if (WorldHazardOracle.IsPreSkeletronDungeonBlocked(x, y) ||
                WorldHazardOracle.IsPrePlanteraTempleBlocked(x, y))
            {
                return TileNavClass.Protected;
            }

            Tile t = Framing.GetTileSafely(x, y);

            if (t.HasUnactuatedTile)
            {
                int tt = t.TileType;

                // 1. Doors & Gates
                if (IsClosedDoorOrGate(t))
                {
                    if (IsLockedTempleDoorTile(t))
                        return TileNavClass.Protected;
                    return TileNavClass.DoorClosed;
                }

                if (IsDoorOrGate(tt))
                    return TileNavClass.DoorOpen;

                // 2. Ropes
                if (tt < Main.tileRope.Length && Main.tileRope[tt])
                    return TileNavClass.Rope;

                // 3. Platforms & solid-top surfaces (tables/planter boxes/platforms)
                if ((tt < TileID.Sets.Platforms.Length && TileID.Sets.Platforms[tt]) ||
                    (tt < Main.tileSolidTop.Length && Main.tileSolidTop[tt]))
                {
                    return TileNavClass.Platform;
                }

                // 4. Dangerous traps / boulders / boss triggers
                if (IsDangerousTrapOrBoulderTile(tt))
                    return TileNavClass.DangerousHazard;

                // 5. Explicitly clearable hazards (Cobweb, Thorns, Spikes, PressurePlates, BreakableIce, CrackedDungeonBrick)
                if (IsExplicitlyClearableHazard(tt))
                {
                    if (prof.AllowTerrainEdit && CanSafelyMineTile(x, y, null, Math.Max(35, prof.PickPower), false))
                    {
                        int dt = EstimateDigTicks(x, y, tt, Math.Max(35, prof.PickPower), Math.Max(1, prof.PickUseTime));
                        digTicks = (ushort)Math.Clamp(dt == int.MaxValue ? 1 : dt, 1, ushort.MaxValue);
                        return TileNavClass.ClearableHazard;
                    }

                    if (tt == TileID.Cobweb || tt == TileID.BreakableIce)
                    {
                        digTicks = 1;
                        return TileNavClass.ClearableHazard;
                    }
                    return TileNavClass.DangerousHazard;
                }

                // 6. Solid blocking tiles (v5.0.1 Ultra-Fast O(1) Micro-A* Classifier — full CanSafelyMineTile runs before any real PickTile swing!)
                if (tt < Main.tileSolid.Length && Main.tileSolid[tt] && !Main.tileSolidTop[tt])
                {
                    // Instant O(1) guard for all frame-important tiles (chests, stations, furniture, pylons, altars, doors)
                    if ((tt < Main.tileFrameImportant.Length && Main.tileFrameImportant[tt]) ||
                        (tt < Main.tileHammer.Length && Main.tileHammer[tt]) ||
                        (tt < Main.tileAxe.Length && Main.tileAxe[tt]) ||
                        IsPylonTile(tt))
                    {
                        return TileNavClass.Protected;
                    }

                    // Instant O(1) chest/TileEntity/base check
                    if (CachedAllChestTiles.Contains(((long)x << 32) | (uint)y) ||
                        CachedAllChestTiles.Contains(((long)x << 32) | (uint)(y - 1)) ||
                        IsInsideProtectedBaseOrHouse(x, y) ||
                        IsOccupiedOrSupportingTileEntity(x, y) ||
                        WorldHazardOracle.IsProtectedModStructure(x, y))
                    {
                        return TileNavClass.Protected;
                    }

                    // Above-tile frame-important support check (1 read)
                    if (y > 1)
                    {
                        Tile above = Main.tile[x, y - 1];
                        if (above.HasTile && above.TileType < Main.tileFrameImportant.Length && Main.tileFrameImportant[above.TileType] &&
                            !IsExplicitlyClearableHazard(above.TileType))
                        {
                            return TileNavClass.Protected;
                        }
                        if (above.HasTile && IsFallingTile(above.TileType) && CountFallingColumnAbove(x, y, 6) >= 4)
                            return TileNavClass.FallingSand;
                    }

                    // Fast 3-neighbor lava/shimmer check + ocean-flank-only Abyss check
                    if ((tt == TileID.Hellstone && y >= Main.maxTilesY - 200) ||
                        HasLiquidAt(x, y - 1, LiquidID.Lava, 16) ||
                        HasLiquidAt(x - 1, y, LiquidID.Lava, 16) ||
                        HasLiquidAt(x + 1, y, LiquidID.Lava, 16) ||
                        HasLiquidAt(x, y - 1, LiquidID.Shimmer, 16) ||
                        HasLiquidAt(x - 1, y, LiquidID.Shimmer, 16) ||
                        HasLiquidAt(x + 1, y, LiquidID.Shimmer, 16) ||
                        WouldBreachAbyss(x, y))
                    {
                        return TileNavClass.DangerousHazard;
                    }

                    // Only scan 7x7 Larva / 5x5 Bulb when actually inside Hive/Jungle/Evil biome blocks!
                    if (tt == TileID.Hive || tt == TileID.JungleGrass || tt == TileID.Mud || tt == TileID.Ebonstone || tt == TileID.Crimstone)
                    {
                        if (IsNearBossTriggerOrAltar(x, y, false))
                            return TileNavClass.Protected;
                    }

                    if (!prof.AllowTerrainEdit || prof.PickPower <= 0)
                        return TileNavClass.Unmineable;

                    int reqPick = GetRequiredPickPower(x, y, tt);
                    if (prof.PickPower < reqPick)
                        return TileNavClass.Unmineable;

                    int dt = EstimateDigTicks(x, y, tt, prof.PickPower, prof.PickUseTime);
                    if (dt == int.MaxValue)
                        return TileNavClass.Unmineable;

                    digTicks = (ushort)Math.Clamp(dt, 1, ushort.MaxValue);
                    return TileNavClass.SolidDiggable;
                }
            }

            // 7. Liquids in non-blocking space
            if (t.LiquidAmount >= 16)
            {
                if (t.LiquidType == LiquidID.Lava)
                    return TileNavClass.Lava;
                if (t.LiquidType == LiquidID.Shimmer)
                    return TileNavClass.Shimmer;
            }

            if (t.LiquidAmount >= 32)
            {
                if (t.LiquidType == LiquidID.Honey)
                    return TileNavClass.Honey;
                if (t.LiquidType == LiquidID.Water)
                    return TileNavClass.Water;
            }

            return TileNavClass.Air;
        }
    }
}
