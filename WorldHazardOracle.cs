using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI18
{
    public class WorldHazardOracle : ModSystem
    {
        public static bool HasCalamity { get; private set; }
        public static bool HasInfernum { get; private set; }

        private static bool contentResolved;
        private static int worldRefreshTick;

        // Cached Calamity & Infernum tile/wall/buff IDs
        private static readonly HashSet<int> AbyssTileIds = new HashSet<int>();
        private static readonly HashSet<int> AbyssWallIds = new HashSet<int>();
        private static readonly HashSet<int> SulphurousWallIds = new HashSet<int>();
        private static readonly HashSet<int> ProtectedStructureTileIds = new HashSet<int>();
        private static readonly HashSet<int> ProtectedStructureWallIds = new HashSet<int>();

        private static int tileGiantPlanteraBulb = -1;
        private static int tilePyreMantleMolten = -1;
        private static int tileSuperheatedObsidian = -1;
        private static int wallUnsafeSulphurousShale = -1;

        private static int buffSulphurskin = -1;
        private static int buffAbyssalDivingSuit = -1;

        // Cached Calamity reflection handles
        private static Type calPlayerType;
        private static FieldInfo calSulphurskinField;
        private static FieldInfo calAbyssalDivingSuitField;
        private static FieldInfo calSulphurSetField;

        private static FieldInfo calAbyssAtLeftField;
        private static readonly List<FieldInfo> CalLabCenterFields = new List<FieldInfo>(8);

        // Cached Infernum reflection handles
        private static PropertyInfo infProvidenceArenaProp;
        private static PropertyInfo infProvidenceDoorXProp;
        private static PropertyInfo infProvidenceDoorShatteredProp;
        private static PropertyInfo infBlossomGardenCenterProp;
        private static PropertyInfo infForbiddenArchiveCenterProp;
        private static PropertyInfo infEidolistPedestalCenterProp;

        // Cached per-world coordinates (tile coordinates!)
        private static readonly List<Point> CachedDraedonLabTileCenters = new List<Point>(8);
        private static Rectangle cachedProvidenceArena = Rectangle.Empty;
        private static int cachedProvidenceDoorTileX = -1;
        private static bool cachedProvidenceDoorShattered;
        private static Point cachedBlossomGardenCenter = Point.Zero;
        private static Point cachedForbiddenArchiveCenter = Point.Zero;
        private static Point cachedEidolistPedestalCenter = Point.Zero;
        private static bool hasAbyssSideOverride;
        private static bool abyssAtLeftSide;
        private static bool worldValuesLoaded;

        private static readonly string[] CalamityAbyssTileNames = new string[]
        {
            "AbyssGravel",
            "Voidstone",
            "PyreMantle",
            "PyreMantleMolten",
            "PlantyMush",
            "AbyssFossilTile",
            "LumenylCrystals",
            "TenebrisRemnant",
            "AbyssTreasureChest",
            "ThermalVent1",
            "ThermalVent2",
            "ThermalVent3",
            "AbyssVent1",
            "AbyssVent2",
            "AbyssVent3",
            "SteamGeyser1",
            "SteamGeyser2",
            "SteamGeyser3"
        };

        private static readonly string[] CalamityAbyssWallNames = new string[]
        {
            "UnsafeAbyssGravelWall",
            "UnsafeVoidstoneWall",
            "PyreMantleWall"
        };

        private static readonly string[] CalamitySulphurousWallNames = new string[]
        {
            "UnsafeSulphurousSandWall",
            "UnsafeSulphurousSandstoneWall",
            "UnsafeSulphurousShaleWall",
            "UnsafeAbyssGravelWall",
            "UnsafeVoidstoneWall",
            "PyreMantleWall"
        };

        private static readonly string[] CalamityProtectedTileNames = new string[]
        {
            "AstralBeacon",
            "AstralChestLocked",
            "AbyssTreasureChest",
            "GiantPlanteraBulb",
            "CodebreakerTile",
            "OnyxExcavatorTile",
            "LaboratoryPlating",
            "LaboratoryPanels",
            "LaboratoryPipePlating",
            "RustedPlating",
            "RustedPipes",
            "HazardChevronPanels",
            "LaboratoryConsole",
            "AgedLaboratoryConsole",
            "LaboratoryDisplay",
            "AgedLaboratoryDisplay",
            "LaboratoryScreen",
            "AgedLaboratoryScreen",
            "LaboratoryServer",
            "AgedLaboratoryServer",
            "LaboratoryTerminal",
            "AgedLaboratoryTerminal",
            "LaboratoryContainmentBox",
            "AgedLaboratoryContainmentBox",
            "LaboratoryElectricPanel",
            "AgedLaboratoryElectricPanel",
            "LaboratoryShelf",
            "RustedShelf",
            "ChargingStation",
            "PowerCellFactory",
            "InactivePowerCellFactory",
            "LabHologramProjector",
            "SecurityChestTile",
            "AgedSecurityChestTile",
            "ReinforcedCrate",
            "AgedReinforcedCrate",
            "DraedonLabTurret",
            "HostileFireTurret",
            "HostileIceTurret",
            "HostileLaserTurret",
            "HostileOnyxTurret",
            "HostilePlagueTurret",
            "HostileWaterTurret"
        };

        private static readonly string[] CalamityProtectedWallNames = new string[]
        {
            "LaboratoryPlatingWall",
            "LaboratoryPanelWall",
            "RustedPlatingWall",
            "HazardChevronWall",
            "LaboratoryPlateBeam",
            "LaboratoryPlatePillar",
            "RustedPlateBeam",
            "RustedPlatePillar"
        };

        private static readonly string[] CalamityLabCenterFieldNames = new string[]
        {
            "SunkenSeaLabCenter",
            "PlanetoidLabCenter",
            "JungleLabCenter",
            "HellLabCenter",
            "IceLabCenter",
            "CavernLabCenter"
        };

        private static readonly string[] InfernumAbyssTileNames = new string[]
        {
            "TerminusTile",
            "HydrothermalVent",
            "LargeLumenylCrystal",
            "IronBootsSkeleton",
            "StrangeOrbTile"
        };

        private static readonly string[] InfernumProtectedTileNames = new string[]
        {
            "TerminusTile",
            "ColosseumPortal",
            "GrandStatue",
            "ProvidenceRoomDoorPedestal",
            "ProvidenceSummoner",
            "WayfinderTile",
            "GuardiansPlaque",
            "ArenaTile",
            "GolemArena",
            "MoonlordArena",
            "SakuraTreetopTile",
            "EggSwordShrine",
            "ElysianRoseTile",
            "InfernalChaliceTile",
            "AquaticScourgeSkullTile",
            "StrangeOrbTile"
        };

        public override void PostSetupContent()
        {
            ResolveModContent();
        }

        public override void OnWorldLoad()
        {
            ResolveModContent();
            RefreshWorldValues();
        }

        public override void OnWorldUnload()
        {
            ResetWorldValues();
        }

        public override void Unload()
        {
            contentResolved = false;
            HasCalamity = false;
            HasInfernum = false;
            AbyssTileIds.Clear();
            AbyssWallIds.Clear();
            SulphurousWallIds.Clear();
            ProtectedStructureTileIds.Clear();
            ProtectedStructureWallIds.Clear();
            CalLabCenterFields.Clear();
            tileGiantPlanteraBulb = -1;
            tilePyreMantleMolten = -1;
            tileSuperheatedObsidian = -1;
            wallUnsafeSulphurousShale = -1;
            buffSulphurskin = -1;
            buffAbyssalDivingSuit = -1;
            calPlayerType = null;
            calSulphurskinField = null;
            calAbyssalDivingSuitField = null;
            calSulphurSetField = null;
            calAbyssAtLeftField = null;
            infProvidenceArenaProp = null;
            infProvidenceDoorXProp = null;
            infProvidenceDoorShatteredProp = null;
            infBlossomGardenCenterProp = null;
            infForbiddenArchiveCenterProp = null;
            infEidolistPedestalCenterProp = null;
            ResetWorldValues();
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ)
                return;

            if (!contentResolved)
                ResolveModContent();

            if (!worldValuesLoaded || ++worldRefreshTick >= 180)
            {
                worldRefreshTick = 0;
                RefreshWorldValues();
            }
        }

        private static void ResetWorldValues()
        {
            CachedDraedonLabTileCenters.Clear();
            cachedProvidenceArena = Rectangle.Empty;
            cachedProvidenceDoorTileX = -1;
            cachedProvidenceDoorShattered = false;
            cachedBlossomGardenCenter = Point.Zero;
            cachedForbiddenArchiveCenter = Point.Zero;
            cachedEidolistPedestalCenter = Point.Zero;
            hasAbyssSideOverride = false;
            abyssAtLeftSide = false;
            worldValuesLoaded = false;
            worldRefreshTick = 0;
        }

        private static void EnsureContentResolved()
        {
            if (!contentResolved)
                ResolveModContent();
        }

        private static void EnsureWorldValuesLoaded()
        {
            EnsureContentResolved();
            if (!worldValuesLoaded && !Main.gameMenu)
                RefreshWorldValues();
        }

        private static void ResolveModContent()
        {
            if (contentResolved)
                return;
            contentResolved = true;

            AbyssTileIds.Clear();
            AbyssWallIds.Clear();
            SulphurousWallIds.Clear();
            ProtectedStructureTileIds.Clear();
            ProtectedStructureWallIds.Clear();
            CalLabCenterFields.Clear();

            BindingFlags anyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            BindingFlags anyInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            // --- CalamityMod v2.2.4 ---
            try
            {
                if (ModLoader.TryGetMod("CalamityMod", out Mod cal) && cal != null)
                {
                    HasCalamity = true;

                    AddModTiles(cal, CalamityAbyssTileNames, AbyssTileIds);
                    AddModWalls(cal, CalamityAbyssWallNames, AbyssWallIds);
                    AddModWalls(cal, CalamitySulphurousWallNames, SulphurousWallIds);
                    AddModTiles(cal, CalamityProtectedTileNames, ProtectedStructureTileIds);
                    AddModWalls(cal, CalamityProtectedWallNames, ProtectedStructureWallIds);

                    tileGiantPlanteraBulb = TryFindTile(cal, "GiantPlanteraBulb");
                    tilePyreMantleMolten = TryFindTile(cal, "PyreMantleMolten");
                    tileSuperheatedObsidian = TryFindTile(cal, "SuperheatedObsidian");
                    wallUnsafeSulphurousShale = TryFindWall(cal, "UnsafeSulphurousShaleWall");

                    if (cal.TryFind<ModBuff>("SulphurskinBuff", out ModBuff sb))
                        buffSulphurskin = sb.Type;
                    if (cal.TryFind<ModBuff>("AbyssalDivingSuitBuff", out ModBuff adb))
                        buffAbyssalDivingSuit = adb.Type;

                    Assembly calAsm = cal.Code;
                    if (calAsm != null)
                    {
                        calPlayerType = calAsm.GetType("CalamityMod.CalPlayer.CalamityPlayer");
                        if (calPlayerType != null)
                        {
                            calSulphurskinField = calPlayerType.GetField("sulphurskin", anyInst);
                            calAbyssalDivingSuitField = calPlayerType.GetField("abyssalDivingSuit", anyInst);
                            calSulphurSetField = calPlayerType.GetField("sulphurSet", anyInst);
                        }

                        Type abyssType = calAsm.GetType("CalamityMod.World.Abyss");
                        if (abyssType != null)
                            calAbyssAtLeftField = abyssType.GetField("AtLeftSideOfWorld", anyStatic);

                        Type calWorldType = calAsm.GetType("CalamityMod.World.CalamityWorld");
                        if (calWorldType != null)
                        {
                            for (int i = 0; i < CalamityLabCenterFieldNames.Length; i++)
                            {
                                FieldInfo fi = calWorldType.GetField(CalamityLabCenterFieldNames[i], anyStatic);
                                if (fi != null)
                                    CalLabCenterFields.Add(fi);
                            }
                        }
                    }
                }
            }
            catch { }

            // --- InfernumMode v2.0.1.35 ---
            try
            {
                if (ModLoader.TryGetMod("InfernumMode", out Mod inf) && inf != null)
                {
                    HasInfernum = true;

                    AddModTiles(inf, InfernumAbyssTileNames, AbyssTileIds);
                    AddModTiles(inf, InfernumProtectedTileNames, ProtectedStructureTileIds);

                    Assembly infAsm = inf.Code;
                    if (infAsm != null)
                    {
                        Type wssType = infAsm.GetType("InfernumMode.Core.GlobalInstances.Systems.WorldSaveSystem");
                        if (wssType != null)
                        {
                            infProvidenceArenaProp = wssType.GetProperty("ProvidenceArena", anyStatic);
                            infProvidenceDoorXProp = wssType.GetProperty("ProvidenceDoorXPosition", anyStatic);
                            infProvidenceDoorShatteredProp = wssType.GetProperty("HasProvidenceDoorShattered", anyStatic);
                            infBlossomGardenCenterProp = wssType.GetProperty("BlossomGardenCenter", anyStatic);
                            infForbiddenArchiveCenterProp = wssType.GetProperty("ForbiddenArchiveCenter", anyStatic);
                            infEidolistPedestalCenterProp = wssType.GetProperty("EidolistWorshipPedestalCenter", anyStatic);
                        }
                    }
                }
            }
            catch { }
        }

        private static void RefreshWorldValues()
        {
            worldValuesLoaded = true;
            CachedDraedonLabTileCenters.Clear();
            cachedProvidenceArena = Rectangle.Empty;
            cachedProvidenceDoorTileX = -1;
            cachedProvidenceDoorShattered = false;
            cachedBlossomGardenCenter = Point.Zero;
            cachedForbiddenArchiveCenter = Point.Zero;
            cachedEidolistPedestalCenter = Point.Zero;
            hasAbyssSideOverride = false;

            // Calamity world fields
            if (HasCalamity)
            {
                try
                {
                    if (calAbyssAtLeftField != null)
                    {
                        object v = calAbyssAtLeftField.GetValue(null);
                        if (v is bool b)
                        {
                            hasAbyssSideOverride = true;
                            abyssAtLeftSide = b;
                        }
                    }
                }
                catch { }

                try
                {
                    for (int i = 0; i < CalLabCenterFields.Count; i++)
                    {
                        object v = CalLabCenterFields[i].GetValue(null);
                        if (v is Vector2 worldPx && (worldPx.X > 16f || worldPx.Y > 16f))
                        {
                            // CalamityWorld.*LabCenter is stored in world pixels
                            int tx = (int)(worldPx.X / 16f);
                            int ty = (int)(worldPx.Y / 16f);
                            if (WorldGen.InWorld(tx, ty, 2))
                                CachedDraedonLabTileCenters.Add(new Point(tx, ty));
                        }
                    }
                }
                catch { }
            }

            // Infernum WorldSaveSystem properties
            if (HasInfernum)
            {
                try
                {
                    if (infProvidenceArenaProp != null)
                    {
                        object v = infProvidenceArenaProp.GetValue(null);
                        if (v is Rectangle rect && rect.Width > 0 && rect.Height > 0)
                            cachedProvidenceArena = rect;
                    }

                    if (infProvidenceDoorXProp != null)
                    {
                        object v = infProvidenceDoorXProp.GetValue(null);
                        if (v is int px && px > 0 && px < Main.maxTilesX * 16)
                            cachedProvidenceDoorTileX = px / 16;
                    }

                    if (infProvidenceDoorShatteredProp != null)
                    {
                        object v = infProvidenceDoorShatteredProp.GetValue(null);
                        if (v is bool shattered)
                            cachedProvidenceDoorShattered = shattered;
                    }

                    if (infBlossomGardenCenterProp != null)
                    {
                        object v = infBlossomGardenCenterProp.GetValue(null);
                        if (v is Point pt && pt.X > 0 && pt.Y > 0)
                            cachedBlossomGardenCenter = pt;
                    }

                    if (infForbiddenArchiveCenterProp != null)
                    {
                        object v = infForbiddenArchiveCenterProp.GetValue(null);
                        if (v is Point pt && pt.X > 0 && pt.Y > 0)
                            cachedForbiddenArchiveCenter = pt;
                    }

                    if (infEidolistPedestalCenterProp != null)
                    {
                        object v = infEidolistPedestalCenterProp.GetValue(null);
                        if (v is Point pt && pt.X > 0 && pt.Y > 0)
                            cachedEidolistPedestalCenter = pt;
                    }
                }
                catch { }
            }
        }

        private static void AddModTiles(Mod mod, string[] names, HashSet<int> target)
        {
            for (int i = 0; i < names.Length; i++)
            {
                int id = TryFindTile(mod, names[i]);
                if (id >= 0)
                    target.Add(id);
            }
        }

        private static void AddModWalls(Mod mod, string[] names, HashSet<int> target)
        {
            for (int i = 0; i < names.Length; i++)
            {
                int id = TryFindWall(mod, names[i]);
                if (id >= 0)
                    target.Add(id);
            }
        }

        private static int TryFindTile(Mod mod, string tileName)
        {
            try
            {
                if (mod.TryFind<ModTile>(tileName, out ModTile mt) && mt != null)
                    return mt.Type;
            }
            catch { }
            return -1;
        }

        private static int TryFindWall(Mod mod, string wallName)
        {
            try
            {
                if (mod.TryFind<ModWall>(wallName, out ModWall mw) && mw != null)
                    return mw.Type;
            }
            catch { }
            return -1;
        }

        public static bool IsGiantPlanteraBulb(int tt)
        {
            EnsureContentResolved();
            return tileGiantPlanteraBulb >= 0 && tt == tileGiantPlanteraBulb;
        }

        // =========================================================================
        // 1. BIOME & MOD STRUCTURE HAZARD QUERIES
        // =========================================================================

        public static bool IsAbyssWallOrTile(int x, int y)
        {
            EnsureContentResolved();
            if (!HasCalamity && !HasInfernum)
                return false;
            if (!WorldGen.InWorld(x, y, 1))
                return false;

            Tile t = Framing.GetTileSafely(x, y);
            if (t.WallType > 0)
            {
                if (AbyssWallIds.Contains(t.WallType))
                    return true;
                if (wallUnsafeSulphurousShale >= 0 && t.WallType == wallUnsafeSulphurousShale && y > Main.worldSurface)
                    return true;
            }

            if (t.HasTile && AbyssTileIds.Contains(t.TileType))
                return true;

            return false;
        }

        public static bool IsSulphurousWaterHazard(int x, int y, bool hasSulphurProtect)
        {
            if (hasSulphurProtect)
                return false;
            EnsureWorldValuesLoaded();
            if (!HasCalamity)
                return false;
            if (!WorldGen.InWorld(x, y, 1))
                return false;

            Tile t = Framing.GetTileSafely(x, y);
            if (t.LiquidAmount < 16 || t.LiquidType != LiquidID.Water)
                return false;

            if (IsAbyssWallOrTile(x, y))
                return true;

            if (t.WallType > 0 && SulphurousWallIds.Contains(t.WallType))
                return true;

            if (y < Main.maxTilesY - 210)
            {
                if (WorldBiomeLocator.IsSulphurousOceanCoord(x))
                    return true;

                if (hasAbyssSideOverride)
                {
                    bool onAbyssSide = abyssAtLeftSide ? (x < 500) : (x > Main.maxTilesX - 500);
                    if (onAbyssSide)
                        return true;
                }
            }

            return false;
        }

        public static bool IsProtectedModStructure(int x, int y)
        {
            if (!WorldGen.InWorld(x, y, 1))
                return true;

            EnsureWorldValuesLoaded();
            if (!HasCalamity && !HasInfernum)
                return false;

            Tile t = Framing.GetTileSafely(x, y);
            if (t.HasTile && ProtectedStructureTileIds.Contains(t.TileType))
                return true;
            if (t.WallType > 0 && ProtectedStructureWallIds.Contains(t.WallType))
                return true;

            // Calamity Draedon Labs
            for (int i = 0; i < CachedDraedonLabTileCenters.Count; i++)
            {
                Point c = CachedDraedonLabTileCenters[i];
                if (Math.Abs(x - c.X) <= 26 && Math.Abs(y - c.Y) <= 18)
                    return true;
            }

            // Infernum structures
            if (HasInfernum)
            {
                if (!cachedProvidenceArena.IsEmpty)
                {
                    if (x >= cachedProvidenceArena.Left - 4 && x <= cachedProvidenceArena.Right + 4 &&
                        y >= cachedProvidenceArena.Top - 4 && y <= cachedProvidenceArena.Bottom + 4)
                    {
                        return true;
                    }
                }

                if (!cachedProvidenceDoorShattered && cachedProvidenceDoorTileX > 0)
                {
                    if (y >= Main.maxTilesY - 250 && Math.Abs(x - cachedProvidenceDoorTileX) <= 6)
                        return true;
                }

                if (cachedBlossomGardenCenter != Point.Zero)
                {
                    if (Math.Abs(x - cachedBlossomGardenCenter.X) <= 45 &&
                        Math.Abs(y - cachedBlossomGardenCenter.Y) <= 30)
                    {
                        return true;
                    }
                }

                if (cachedForbiddenArchiveCenter != Point.Zero)
                {
                    if (Math.Abs(x - cachedForbiddenArchiveCenter.X) <= 50 &&
                        Math.Abs(y - cachedForbiddenArchiveCenter.Y) <= 35)
                    {
                        return true;
                    }
                }

                if (cachedEidolistPedestalCenter != Point.Zero)
                {
                    int dx = x - cachedEidolistPedestalCenter.X;
                    int dy = y - cachedEidolistPedestalCenter.Y;
                    if (dx * dx + dy * dy <= 22 * 22)
                        return true;
                }
            }

            return false;
        }

        public static bool IsPreSkeletronDungeonBlocked(int x, int y)
        {
            if (NPC.downedBoss3)
                return false;
            if (!WorldGen.InWorld(x, y, 1))
                return false;

            // Keep 4-tile vertical safety buffer above worldSurface so Dungeon Guardian cannot spawn
            if (y < (int)Main.worldSurface - 4)
                return false;

            Tile t = Framing.GetTileSafely(x, y);
            if (t.WallType > 0 && t.WallType < Main.wallDungeon.Length && Main.wallDungeon[t.WallType])
                return true;
            if (t.HasTile && t.TileType < Main.tileDungeon.Length && Main.tileDungeon[t.TileType])
                return true;

            return false;
        }

        public static bool IsPrePlanteraTempleBlocked(int x, int y)
        {
            if (NPC.downedPlantBoss)
                return false;
            if (!WorldGen.InWorld(x, y, 1))
                return false;

            Tile t = Framing.GetTileSafely(x, y);
            if (t.WallType == WallID.LihzahrdBrickUnsafe)
                return true;

            if (t.HasTile)
            {
                int tt = t.TileType;
                if (tt == TileID.LihzahrdBrick || tt == TileID.LihzahrdAltar)
                    return true;
                if (tt == TileID.ClosedDoor && t.TileFrameY >= 594 && t.TileFrameY < 648)
                    return true;
            }

            return false;
        }

        public static bool IsBurningFloorTile(int tt)
        {
            if (tt < 0)
                return false;

            EnsureContentResolved();

            if (tt == TileID.Hellstone ||
                tt == TileID.Meteorite ||
                tt == TileID.HellstoneBrick ||
                tt == TileID.CrispyHoneyBlock)
            {
                return true;
            }

            if (tt < TileID.Sets.TouchDamageHot.Length && TileID.Sets.TouchDamageHot[tt])
                return true;

            if ((tilePyreMantleMolten >= 0 && tt == tilePyreMantleMolten) ||
                (tileSuperheatedObsidian >= 0 && tt == tileSuperheatedObsidian))
            {
                return true;
            }

            return false;
        }

        // =========================================================================
        // 2. PATHFINDER HAZARD COST FUNCTION
        // =========================================================================

        private static bool IsAdjacentToLiquid(int x, int y, int liquidType, byte minAmount)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0)
                        continue;
                    int nx = x + dx;
                    int ny = y + dy;
                    if (!WorldGen.InWorld(nx, ny, 1))
                        continue;
                    Tile n = Framing.GetTileSafely(nx, ny);
                    if (n.LiquidAmount >= minAmount && n.LiquidType == liquidType)
                        return true;
                }
            }
            return false;
        }

        public static float GetTileHazardCost(int x, int y, ref AgentMobilityProfile prof)
        {
            if (!WorldGen.InWorld(x, y, 4))
                return float.PositiveInfinity;

            EnsureWorldValuesLoaded();

            // Progression-blocked biomes
            if (IsPreSkeletronDungeonBlocked(x, y) || IsPrePlanteraTempleBlocked(x, y))
                return float.PositiveInfinity;

            // Abyss interior (lethal crush/breath/wyrm hazard unless explicit diving, never path through randomly)
            if (IsAbyssWallOrTile(x, y))
                return float.PositiveInfinity;

            // Locked Infernum Profaned Temple door
            if (HasInfernum && !cachedProvidenceDoorShattered && cachedProvidenceDoorTileX > 0 &&
                y >= Main.maxTilesY - 250 && Math.Abs(x - cachedProvidenceDoorTileX) <= 3)
            {
                return float.PositiveInfinity;
            }

            Tile t = Framing.GetTileSafely(x, y);

            // Direct liquid hazards at (x, y)
            if (t.LiquidAmount >= 16)
            {
                if (t.LiquidType == LiquidID.Lava)
                {
                    if (!prof.LavaImmune)
                    {
                        bool canWalkSurface = prof.WaterWalkLava &&
                                              WorldGen.InWorld(x, y - 1, 1) &&
                                              !(Framing.GetTileSafely(x, y - 1).LiquidAmount >= 16 &&
                                                Framing.GetTileSafely(x, y - 1).LiquidType == LiquidID.Lava);
                        if (!canWalkSurface)
                            return float.PositiveInfinity;
                    }
                }
                else if (t.LiquidType == LiquidID.Shimmer)
                {
                    if (!prof.ShimmerImmune)
                        return float.PositiveInfinity;
                }
                else if (t.LiquidType == LiquidID.Water)
                {
                    if (IsSulphurousWaterHazard(x, y, prof.HasSulphurProtect))
                        return float.PositiveInfinity;
                }
            }

            // Direct lethal/explosive tiles inside (x, y)
            if (t.HasUnactuatedTile)
            {
                int tt = t.TileType;
                if (tt == TileID.Explosives ||
                    tt == TileID.LandMine ||
                    tt == TileID.RollingCactus ||
                    tt == TileID.Larva ||
                    tt == TileID.PlanteraBulb ||
                    IsGiantPlanteraBulb(tt))
                {
                    return float.PositiveInfinity;
                }
            }

            // Baseline safe tile cost = 1.0f; hazards add penalties on top; Hellbridge highway gives 0.4x bonus!
            float penalty = 0f;

            // Foot tile hazards
            if (t.HasUnactuatedTile)
            {
                int tt = t.TileType;
                if (tt == TileID.Spikes || tt == TileID.WoodenSpikes)
                    penalty += 28f;
                else if (tt == TileID.PressurePlates || tt == TileID.WeightedPressurePlate)
                    penalty += 35f;
                else if (tt == TileID.GeyserTrap)
                    penalty += 40f;
                else if (tt == TileID.Boulder || tt == TileID.BouncyBoulder || tt == TileID.LifeCrystalBoulder ||
                         (tt < TileID.Sets.Boulders.Length && TileID.Sets.Boulders[tt]) ||
                         tt == TileID.Detonator || tt == TileID.Traps)
                    penalty += 45f;
                else if (tt == TileID.CorruptThorns || tt == TileID.CrimsonThorns ||
                         tt == TileID.JungleThorns || tt == TileID.PlanteraThorns)
                    penalty += 14f;
                else if (tt == TileID.Cobweb)
                    penalty += 5f;
                else if (GuildTileSafety.IsFallingTile(tt))
                    penalty += 3.5f;
            }

            // Floor tile underfoot at (x, y + 1)
            if (WorldGen.InWorld(x, y + 1, 1))
            {
                Tile floor = Framing.GetTileSafely(x, y + 1);
                if (floor.HasUnactuatedTile)
                {
                    int ft = floor.TileType;
                    if (!prof.FireWalk && IsBurningFloorTile(ft))
                        penalty += 22f;
                    if (ft == TileID.Spikes || ft == TileID.WoodenSpikes)
                        penalty += 28f;
                    if (ft == TileID.GeyserTrap)
                        penalty += 40f;
                    if (ft == TileID.PressurePlates || ft == TileID.WeightedPressurePlate)
                        penalty += 35f;
                    if (ft == TileID.Boulder || ft == TileID.BouncyBoulder || ft == TileID.LifeCrystalBoulder ||
                        (ft < TileID.Sets.Boulders.Length && TileID.Sets.Boulders[ft]) ||
                        ft == TileID.Explosives || ft == TileID.LandMine)
                        penalty += 45f;
                    if (ft == TileID.HoneyBlock)
                        penalty += 4f;
                    if (GuildTileSafety.IsFallingTile(ft))
                        penalty += 2.5f;
                }
            }

            // Overhead falling sand / boulder risk at (x, y - 1) & (x, y - 2)
            if (WorldGen.InWorld(x, y - 2, 1))
            {
                Tile up1 = Framing.GetTileSafely(x, y - 1);
                Tile up2 = Framing.GetTileSafely(x, y - 2);
                if (up1.HasTile && (up1.TileType == TileID.Boulder || up1.TileType == TileID.BouncyBoulder ||
                    up1.TileType == TileID.LifeCrystalBoulder || (up1.TileType < TileID.Sets.Boulders.Length && TileID.Sets.Boulders[up1.TileType])))
                    penalty += 45f;
                else if (up2.HasTile && (up2.TileType == TileID.Boulder || up2.TileType == TileID.BouncyBoulder ||
                         up2.TileType == TileID.LifeCrystalBoulder || (up2.TileType < TileID.Sets.Boulders.Length && TileID.Sets.Boulders[up2.TileType])))
                    penalty += 30f;

                if (up1.HasTile && GuildTileSafety.IsFallingTile(up1.TileType))
                    penalty += 2.5f;
            }

            // Liquid drag & adjacency penalties
            if (t.LiquidAmount >= 32)
            {
                if (t.LiquidType == LiquidID.Honey)
                    penalty += 4.5f;
                else if (t.LiquidType == LiquidID.Water && !prof.CanSwim)
                    penalty += 2.0f;
                else if (t.LiquidType == LiquidID.Lava)
                    penalty += prof.LavaImmune ? 1.5f : 3.0f;
                else if (t.LiquidType == LiquidID.Shimmer)
                    penalty += 2.0f;
            }

            if (!prof.LavaImmune && IsAdjacentToLiquid(x, y, LiquidID.Lava, 16))
                penalty += prof.WaterWalkLava ? 2.0f : 6.0f;

            if (!prof.ShimmerImmune)
            {
                if (IsAdjacentToLiquid(x, y, LiquidID.Shimmer, 16))
                    penalty += 32.0f;
                else if (WorldGen.InWorld(x, y + 2, 1))
                {
                    Tile below2 = Framing.GetTileSafely(x, y + 2);
                    if (below2.LiquidAmount >= 16 && below2.LiquidType == LiquidID.Shimmer)
                        penalty += 24.0f;
                }
            }

            // Hellbridge highway bonus: 0.4x cost when cruising cleanly along GuildWorldData.Instance.HellbridgeY - 1!
            GuildWorldData gwd = GuildWorldData.Instance;
            if (penalty <= 0.01f &&
                gwd != null &&
                gwd.HellbridgeY > 0 &&
                y == gwd.HellbridgeY - 1 &&
                GuildTileSafety.IsStandableTile(x, y + 1))
            {
                return 0.4f;
            }

            return 1.0f + penalty;
        }

        // =========================================================================
        // 3. IL-VERIFIED GRAPPLING HOOK REACH TABLE
        // =========================================================================

        public static float GetHookReachTiles(int projType)
        {
            if (projType <= 0)
                return 0f;

            // TrackHook ONLY latches Minecart Tracks (cannot hook general tiles)
            if (projType == ProjectileID.TrackHook)
                return 0f;

            // Exact IL-verified Projectile.AI_007_GrapplingHooks distances (pixels / 16f)
            if (projType >= ProjectileID.GemHookAmethyst && projType <= ProjectileID.GemHookDiamond)
                return (300f + (projType - ProjectileID.GemHookAmethyst) * 30f) / 16f;

            if (projType >= ProjectileID.TendonHook && projType <= ProjectileID.WormHook)
                return 480f / 16f;

            if (projType >= ProjectileID.LunarHookSolar && projType <= ProjectileID.LunarHookStardust)
                return 550f / 16f;

            switch (projType)
            {
                case ProjectileID.Hook:             return 300f / 16f; // 18.75
                case ProjectileID.IvyWhip:          return 400f / 16f; // 25.0
                case ProjectileID.DualHookBlue:
                case ProjectileID.DualHookRed:      return 440f / 16f; // 27.5
                case ProjectileID.Web:              return 375f / 16f; // 23.4375
                case ProjectileID.SkeletronHand:    return 350f / 16f; // 21.875
                case ProjectileID.BatHook:          return 500f / 16f; // 31.25
                case ProjectileID.WoodHook:         return 550f / 16f; // 34.375 (Spooky Hook)
                case ProjectileID.CandyCaneHook:    return 400f / 16f; // 25.0
                case ProjectileID.ChristmasHook:    return 550f / 16f; // 34.375
                case ProjectileID.FishHook:         return 400f / 16f; // 25.0
                case ProjectileID.SlimeHook:        return 300f / 16f; // 18.75
                case ProjectileID.AntiGravityHook:  return 500f / 16f; // 31.25
                case ProjectileID.StaticHook:       return 600f / 16f; // 37.5
                case ProjectileID.AmberHook:        return 420f / 16f; // 26.25
                case ProjectileID.SquirrelHook:     return 300f / 16f; // 18.75
                case ProjectileID.QueenSlimeHook:   return 500f / 16f; // 31.25
            }

            try
            {
                ModProjectile mp = ProjectileLoader.GetProjectile(projType);
                if (mp != null)
                {
                    float rangePx = mp.GrappleRange();
                    if (rangePx > 0f)
                        return rangePx / 16f;
                }
            }
            catch { }

            if (projType < Main.projHook.Length && Main.projHook[projType])
                return 300f / 16f;

            return 0f;
        }

        // =========================================================================
        // 4. PER-AGENT MOBILITY PROFILE SAMPLER
        // =========================================================================

        private static bool HasSulphurousWaterProtection(Player body)
        {
            if (body == null)
                return false;

            EnsureContentResolved();
            if (!HasCalamity)
                return false;

            if (buffSulphurskin >= 0 && body.HasBuff(buffSulphurskin))
                return true;
            if (buffAbyssalDivingSuit >= 0 && body.HasBuff(buffAbyssalDivingSuit))
                return true;

            try
            {
                if (calPlayerType != null)
                {
                    var mps = body.ModPlayers;
                    for (int i = 0; i < mps.Length; i++)
                    {
                        ModPlayer mp = mps[i];
                        if (mp == null || !calPlayerType.IsInstanceOfType(mp))
                            continue;

                        if (calSulphurskinField != null && calSulphurskinField.GetValue(mp) is bool s && s)
                            return true;
                        if (calAbyssalDivingSuitField != null && calAbyssalDivingSuitField.GetValue(mp) is bool d && d)
                            return true;
                        if (calSulphurSetField != null && calSulphurSetField.GetValue(mp) is bool a && a)
                            return true;
                        break;
                    }
                }
            }
            catch { }

            return false;
        }

        public static AgentMobilityProfile SampleMobilityProfile(GuildMember m)
        {
            AgentMobilityProfile prof = new AgentMobilityProfile();
            prof.MaxRunSpeed = 3.0f;
            prof.Gravity = 0.4f;
            prof.JumpSpeed = 5.01f;
            prof.JumpHeightTicks = 15;
            prof.MaxJumpTilesY = 6;
            prof.MaxJumpHorizTiles = 8;
            prof.SafeFallTiles = 24;
            prof.PickSlot = -1;
            prof.PickUseTime = 20;
            prof.WalkTicksPerTile = 16f / 3.0f;
            prof.AllowTerrainEdit = !FastBrainRoamAndRally.IsBossCombatActive();

            if (m == null || m.Body == null)
                return prof;

            Player p = m.Body;

            // 1. Horizontal run speed & gravity
            float maxRun = Math.Max(p.maxRunSpeed, p.accRunSpeed);
            if (maxRun < 2.5f)
                maxRun = 3.0f;
            float grav = p.gravity > 0.05f ? p.gravity : 0.4f;
            prof.MaxRunSpeed = maxRun;
            prof.Gravity = grav;
            prof.WalkTicksPerTile = 16f / Math.Max(3.0f, maxRun);

            // 2. Per-player recomputed jump apex (NOT reading static Player.jumpHeight / Player.jumpSpeed,
            //    and NOT double-adding frogLegJumpBoost / empressBrooch / moonLordLegs to p.jumpSpeedBoost!)
            int jumpH = 15;
            float jumpSpd = 5.01f;
            if (p.mount != null && p.mount.Active)
            {
                try
                {
                    jumpH = p.mount.JumpHeight(p, p.velocity.X);
                    jumpSpd = p.mount.JumpSpeed(p, p.velocity.X);
                }
                catch
                {
                    jumpH = 15;
                    jumpSpd = 5.01f;
                }
            }
            else
            {
                if (p.jumpBoost)
                {
                    jumpH = 20;
                    jumpSpd = 6.51f;
                }
                if (p.moonLordLegs)
                    jumpH += 1;
                if (p.wereWolf)
                {
                    jumpH += 2;
                    jumpSpd += 0.2f;
                }
                if (p.portableStoolInfo.IsInUse)
                    jumpH += 5;

                // Player.UpdateJumpHeight() already folded empressBrooch (+1.8), frogLegJumpBoost (+2.4),
                // and moonLordLegs (+1.8) into p.jumpSpeedBoost on this tick; add p.jumpSpeedBoost once!
                jumpSpd += p.jumpSpeedBoost;
            }

            if (p.sticky)
            {
                jumpH /= 10;
                jumpSpd /= 5f;
            }
            if (p.dazed)
            {
                jumpH /= 5;
                jumpSpd /= 2f;
            }

            if (jumpH < 1) jumpH = 1;
            if (jumpSpd < 1f) jumpSpd = 1f;

            prof.JumpHeightTicks = jumpH;
            prof.JumpSpeed = jumpSpd;

            // Exact discrete Terraria vertical jump apex:
            // jumpH powered ticks at -jumpSpd + coast phase against grav
            float poweredPx = jumpH * jumpSpd;
            float coastPx = Math.Max(0f, (jumpSpd * jumpSpd) / (2f * grav) - 0.5f * jumpSpd);
            float apexPx = poweredPx + coastPx;
            prof.MaxJumpTilesY = Math.Clamp((int)((apexPx - 4f) / 16f), 2, 40);

            float tUp = jumpH + (jumpSpd / grav);
            float tDown = (float)Math.Sqrt(Math.Max(0f, (2f * apexPx) / grav));
            float horizPx = maxRun * (tUp + tDown) * 0.82f;
            prof.MaxJumpHorizTiles = Math.Clamp((int)(horizPx / 16f), 4, 48);

            // 3. Exact tML 1.4.4 ExtraJumpLoader enabled jump count
            int extraJumps = 0;
            if (!p.blockExtraJumps)
            {
                try
                {
                    int ejCount = ExtraJumpLoader.ExtraJumpCount;
                    for (int i = 0; i < ejCount; i++)
                    {
                        ExtraJump ej = ExtraJumpLoader.Get(i);
                        if (ej != null && p.GetJumpState(ej).Enabled)
                            extraJumps++;
                    }
                }
                catch { }
            }
            prof.ExtraJumpCount = extraJumps;

            // 4. Flight & fall damage immunity
            bool hasInfFlight = p.empressBrooch;
            bool hasWings = p.wingsLogic > 0 ||
                            (p.equippedWings != null && !p.equippedWings.IsAir) ||
                            p.wingTimeMax > 0;
            prof.HasInfiniteFlight = hasInfFlight;
            prof.HasWings = hasWings;
            prof.WingTimeMax = hasInfFlight
                ? 9999
                : Math.Max(0, p.wingTimeMax) + Math.Max(0, p.rocketTimeMax) * 6;

            bool noFall = p.noFallDmg ||
                          (p.equippedWings != null && !p.equippedWings.IsAir) ||
                          p.wingsLogic > 0 ||
                          p.slowFall;
            prof.NoFallDamage = noFall;
            prof.SafeFallTiles = noFall ? 96 : Math.Max(16, 24 + p.extraFall);

            // 5. Liquid / hazard / swimming flags
            prof.LavaImmune = p.lavaImmune;
            prof.LavaTimeRemaining = p.lavaTime;
            prof.WaterWalkLava = p.waterWalk;
            prof.WaterWalkOnly = p.waterWalk2;
            prof.FireWalk = p.fireWalk;
            prof.ShimmerImmune = p.shimmerImmune;
            prof.CanSwim = p.accFlipper || p.merman || p.ignoreWater || p.wingsLogic > 0;
            prof.UnlimitedBreath = p.gills || p.merman || p.accMerman;
            prof.HasSulphurProtect = HasSulphurousWaterProtection(p);

            // 6. Grappling hook (QuickGrapple_GetItemToUse + CompanionBridge miscEquips[4] fallback)
            Item hookItem = null;
            try
            {
                hookItem = p.QuickGrapple_GetItemToUse();
            }
            catch { }

            if (hookItem == null || hookItem.IsAir || hookItem.shoot <= 0)
            {
                try
                {
                    Item miscHook = CompanionBridge.GetMiscEquip(m, 4);
                    if (miscHook != null && !miscHook.IsAir && miscHook.shoot > 0 &&
                        miscHook.shoot < Main.projHook.Length && Main.projHook[miscHook.shoot])
                    {
                        hookItem = miscHook;
                    }
                }
                catch { }
            }

            if (hookItem != null && !hookItem.IsAir && hookItem.shoot > 0)
            {
                float reach = GetHookReachTiles(hookItem.shoot);
                if (reach > 0f)
                {
                    prof.HookProjType = hookItem.shoot;
                    prof.HookReachTiles = reach;
                    prof.HookShootSpeed = hookItem.shootSpeed > 0f ? hookItem.shootSpeed : 11f;
                }
            }

            // 7. Best pickaxe & effective swing time
            Item bestPick = null;
            try
            {
                bestPick = p.GetBestPickaxe();
            }
            catch { }

            int pickSlot = -1;
            if (p.inventory != null)
            {
                int limit = Math.Min(50, p.inventory.Length);
                int bestPwr = 0;
                for (int i = 0; i < limit; i++)
                {
                    Item it = p.inventory[i];
                    if (it == null || it.IsAir || it.stack <= 0 || it.pick <= 0)
                        continue;
                    if (bestPick != null && ReferenceEquals(it, bestPick))
                    {
                        pickSlot = i;
                        bestPwr = it.pick;
                        break;
                    }
                    if (it.pick > bestPwr)
                    {
                        bestPwr = it.pick;
                        pickSlot = i;
                        if (bestPick == null)
                            bestPick = it;
                    }
                }
            }

            if (bestPick != null && !bestPick.IsAir && bestPick.pick > 0)
            {
                prof.PickPower = bestPick.pick;
                float pickSpd = p.pickSpeed > 0.05f ? p.pickSpeed : 1f;
                prof.PickUseTime = Math.Max(1, (int)Math.Round(bestPick.useTime * pickSpd));
                prof.PickSlot = pickSlot;
            }

            // 8. Real bag inventory counts: Platforms, Rope, Solid Blocks, Mirrors, Recall, Conches
            prof.HasPlatforms = FindPlatformSlot(p) >= 0;
            prof.HasRope = FindRopeSlot(p) >= 0;
            prof.HasSolidBlocks = FindBestBlockSlot(p, false) >= 0;

            if (p.inventory != null)
            {
                int limit = Math.Min(50, p.inventory.Length);
                for (int i = 0; i < limit; i++)
                {
                    Item it = p.inventory[i];
                    if (it == null || it.IsAir || it.stack <= 0)
                        continue;

                    int id = it.type;
                    if (id == ItemID.MagicMirror ||
                        id == ItemID.IceMirror ||
                        id == ItemID.CellPhone ||
                        id == ItemID.Shellphone ||
                        id == ItemID.ShellphoneSpawn ||
                        id == ItemID.ShellphoneOcean ||
                        id == ItemID.ShellphoneHell ||
                        id == ItemID.ShellphoneDummy)
                    {
                        prof.HasMirror = true;
                    }

                    if (id == ItemID.RecallPotion)
                        prof.HasRecallPotion = true;

                    if (id == ItemID.MagicConch ||
                        id == ItemID.Shellphone ||
                        id == ItemID.ShellphoneSpawn ||
                        id == ItemID.ShellphoneOcean ||
                        id == ItemID.ShellphoneHell ||
                        id == ItemID.ShellphoneDummy)
                    {
                        prof.HasMagicConch = true;
                    }

                    if (id == ItemID.DemonConch ||
                        id == ItemID.Shellphone ||
                        id == ItemID.ShellphoneSpawn ||
                        id == ItemID.ShellphoneOcean ||
                        id == ItemID.ShellphoneHell ||
                        id == ItemID.ShellphoneDummy)
                    {
                        prof.HasDemonConch = true;
                    }
                }
            }

            return prof;
        }

        // =========================================================================
        // 5. NAVIGATION AID INVENTORY SLOT FINDERS
        // =========================================================================

        public static int FindBestBlockSlot(Player body, bool overLava)
        {
            if (body == null || body.inventory == null)
                return -1;

            int bestSlot = -1;
            int bestScore = int.MinValue;
            int limit = Math.Min(50, body.inventory.Length);

            for (int i = 0; i < limit; i++)
            {
                Item it = body.inventory[i];
                if (it == null || it.IsAir || it.stack <= 0)
                    continue;

                int tt = it.createTile;
                if (tt < 0 || tt >= Main.tileSolid.Length)
                    continue;

                // Must be a true non-frame-important solid block
                if (!Main.tileSolid[tt] || Main.tileSolidTop[tt])
                    continue;
                if (tt < Main.tileFrameImportant.Length && Main.tileFrameImportant[tt])
                    continue;

                // Reject falling blocks, burning blocks, doors, evil/hallow spreaders, traps, sticky/fragile blocks, ores
                if (GuildTileSafety.IsFallingTile(tt) ||
                    IsBurningFloorTile(tt) ||
                    GuildTileSafety.IsDoorOrGate(tt))
                {
                    continue;
                }

                if ((tt < TileID.Sets.Corrupt.Length && TileID.Sets.Corrupt[tt]) ||
                    (tt < TileID.Sets.Crimson.Length && TileID.Sets.Crimson[tt]) ||
                    tt == TileID.Pearlstone ||
                    tt == TileID.HallowedGrass ||
                    tt == TileID.HallowedIce)
                {
                    continue;
                }

                if ((tt < Main.tileSpelunker.Length && Main.tileSpelunker[tt]) ||
                    (tt < Main.tileOreFinderPriority.Length && Main.tileOreFinderPriority[tt] > 0))
                {
                    continue;
                }

                if (tt == TileID.BreakableIce ||
                    tt == TileID.Cobweb ||
                    tt == TileID.MagicalIceBlock ||
                    tt == TileID.CrackedBlueDungeonBrick ||
                    tt == TileID.CrackedGreenDungeonBrick ||
                    tt == TileID.CrackedPinkDungeonBrick ||
                    tt == TileID.Boulder ||
                    tt == TileID.BouncyBoulder ||
                    tt == TileID.LifeCrystalBoulder ||
                    tt == TileID.Explosives ||
                    tt == TileID.Spikes ||
                    tt == TileID.WoodenSpikes ||
                    tt == TileID.Hive ||
                    tt == TileID.HoneyBlock)
                {
                    continue;
                }

                if (overLava && tt < Main.tileLavaDeath.Length && Main.tileLavaDeath[tt])
                    continue;

                int score = Math.Min(it.stack, 999);

                if (overLava)
                {
                    if (tt == TileID.Ash || tt == TileID.Stone || tt == TileID.ObsidianBrick || tt == TileID.GrayBrick)
                        score += 3000;
                    else if (tt == TileID.Dirt || tt == TileID.Mud || tt == TileID.SnowBlock)
                        score += 1800;
                }
                else
                {
                    if (tt == TileID.Dirt || tt == TileID.Stone || tt == TileID.Ash || tt == TileID.Mud || tt == TileID.SnowBlock)
                        score += 2500;
                    else if (tt == TileID.WoodBlock || tt == TileID.GrayBrick || tt == TileID.ObsidianBrick)
                        score += 1500;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestSlot = i;
                }
            }

            return bestSlot;
        }

        public static int FindPlatformSlot(Player body)
        {
            if (body == null || body.inventory == null)
                return -1;

            int bestSlot = -1;
            int bestScore = int.MinValue;
            int limit = Math.Min(50, body.inventory.Length);

            for (int i = 0; i < limit; i++)
            {
                Item it = body.inventory[i];
                if (it == null || it.IsAir || it.stack <= 0)
                    continue;

                int tt = it.createTile;
                if (tt < 0 || tt >= TileID.Sets.Platforms.Length || !TileID.Sets.Platforms[tt])
                    continue;

                int score = Math.Min(it.stack, 999);
                if (tt == TileID.Platforms)
                    score += 500;
                if (it.type == ItemID.ObsidianPlatform || it.type == ItemID.StonePlatform)
                    score += 200;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestSlot = i;
                }
            }

            return bestSlot;
        }

        public static int FindRopeSlot(Player body)
        {
            if (body == null || body.inventory == null)
                return -1;

            int bestSlot = -1;
            int bestScore = int.MinValue;
            int limit = Math.Min(50, body.inventory.Length);

            for (int i = 0; i < limit; i++)
            {
                Item it = body.inventory[i];
                if (it == null || it.IsAir || it.stack <= 0)
                    continue;

                int tt = it.createTile;
                if (tt < 0 || tt >= Main.tileRope.Length || !Main.tileRope[tt])
                    continue;

                int score = Math.Min(it.stack, 999);
                if (tt == TileID.Rope)
                    score += 200;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestSlot = i;
                }
            }

            return bestSlot;
        }
    }
}
