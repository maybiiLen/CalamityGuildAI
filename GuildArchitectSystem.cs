using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.GameContent.Tile_Entities;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;

namespace CalamityGuildAI12
{
    public class GuildArchitectSystem : ModSystem
    {
        public static GuildArchitectSystem Instance { get; private set; }

        private const int CottageWidth = 29;          // 1 (wall) + 10 (Room1) + 1 (divider) + 10 (Room2) + 1 (wall) + 6 (Pylon Porch)
        private const int CottageHeight3Room = 19;    // dy = -18 .. 0
        private const int CottageHeight2Room = 12;    // dy = -11 .. 0
        private const int MinDistFromBaseTiles = 125;
        private const int MinDistFromPlayerTiles = 45;
        private const int SafetyPaddingTiles = 6;
        private const int BuilderReachTiles = 16;
        private const int TicksPerBuildAction = 8;    // ~7.5 tiles/sec crisp brick-by-brick pace (~1 min per 3-room Pylon town)
        private const int TransitStallMaxTicks = 3600; // 60s anti-stuck watchdog so builders never hang at 0%
        private const int ArenaWidth = 150;
        private const int ArenaTierSpacing = 14;
        private const uint FailedAutoCooldownTicks = 18000u; // ~5 minutes

        private static readonly Color BuildChatColor = new Color(165, 235, 195);
        private static readonly Color PylonChatColor = new Color(130, 225, 255);

        private static readonly string[] AutoTownOrder = new string[]
        {
            "Cavern", "Snow", "Jungle", "Desert", "Forest", "Ocean", "Hallow", "Mushroom"
        };

        private enum BuildOp
        {
            ClearTile = 0,
            PlaceTile = 1,
            PlaceWall = 2,
            PlaceObject = 3,
            PlaceTorch = 4,
            SlopeTile = 5,
            PlaceBuffItem = 6
        }

        private struct BuildAction
        {
            public BuildOp Op;
            public string PhaseName;
            public int X;
            public int Y;
            public int TypeId;
            public int Style;
            public int Direction; // Chair facing (-1 / 1), Slope value (1 / 2), or Buff ItemID
        }

        private sealed class BiomePalette
        {
            public string BiomeKey;
            public int BlockTile;
            public int Wall1;
            public int Wall2;
            public int WindowWall;
            public int DoorStyle;
            public int TableTile;
            public int TableStyle;
            public int ChairStyle;
            public int PlatformStyle;
            public int TorchStyle;
            public int LanternStyle;
            public int BeamTile;
            public int PylonItemId;
            public int PylonStyle;
            public TeleportPylonType PylonType;
            public int[] PreferredMatItemIds;
            public bool PreferStoneFallback;
        }

        private sealed class ActiveBuildProject
        {
            public string Id = "";
            public string Kind = ""; // "biome_town", "hellbridge", "surface_arena"
            public string BiomeKey = "";
            public string Title = "";
            public string AssigneeStableId = "";
            public string AssigneeName = "";
            public int AssigneeSlotIndex = -1;
            public int OriginX;
            public int OriginY;
            public int Rooms;
            public bool PlacePylon;
            public int HellbridgeTargetEndX;
            public List<BuildAction> Actions = new List<BuildAction>();
            public int ActionIndex;
            public int ExecutedActions;
            public Dictionary<int, int> ReservedBuffItems = new Dictionary<int, int>();
        }

        private sealed class NpcPrefSpec
        {
            public int VanillaType;
            public string ModName;
            public string ModNpcName;
            public string FallbackDisplayName;

            public static NpcPrefSpec Vanilla(int npcType)
            {
                return new NpcPrefSpec { VanillaType = npcType };
            }

            public static NpcPrefSpec Modded(string modName, string npcName)
            {
                return new NpcPrefSpec
                {
                    VanillaType = -1,
                    ModName = modName,
                    ModNpcName = npcName,
                    FallbackDisplayName = npcName
                };
            }
        }

        private ActiveBuildProject activeProject;
        private int actionTickCounter;
        private int transitStallTicks;
        private int pylonBackfillTick;
        private readonly Dictionary<string, uint> autoFailCooldownUntil = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

        public bool HasActiveProject => activeProject != null;
        public string ActiveProjectId => activeProject != null ? activeProject.Id : "";
        public string ActiveProjectKind => activeProject != null ? activeProject.Kind : "";
        public string ActiveAssigneeName => activeProject != null ? (activeProject.AssigneeName ?? "") : "";

        public float ActiveProgressPercent
        {
            get
            {
                if (activeProject == null || activeProject.Actions.Count <= 0)
                    return 0f;
                float pct = (activeProject.ActionIndex * 100f) / activeProject.Actions.Count;
                return (float)Math.Round(MathHelper.Clamp(pct, 0f, 100f), 1);
            }
        }

        public string ActiveProjectSummary
        {
            get
            {
                if (activeProject == null)
                    return "";
                string phase = "";
                if (activeProject.ActionIndex >= 0 && activeProject.ActionIndex < activeProject.Actions.Count)
                    phase = activeProject.Actions[activeProject.ActionIndex].PhaseName;
                else
                    phase = "Finalizing";
                return activeProject.Title + " (" + phase + ", " + ActiveProgressPercent.ToString("0.#") + "%)";
            }
        }

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            Instance = null;
            ResetState();
        }

        public override void OnWorldLoad()
        {
            ResetState();
        }

        public override void OnWorldUnload()
        {
            ResetState();
        }

        private void ResetState()
        {
            activeProject = null;
            actionTickCounter = 0;
            transitStallTicks = 0;
            pylonBackfillTick = 300;
            autoFailCooldownUntil.Clear();
        }

        public bool IsMemberBuilding(int slotIndex)
        {
            if (activeProject == null || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            if (activeProject.AssigneeSlotIndex != slotIndex)
                return false;
            Player p = Main.player[slotIndex];
            return p != null && p.active && !p.dead;
        }

        public bool TryGetBuildTarget(int slotIndex, out Vector2 worldPos, out bool anchored)
        {
            worldPos = Vector2.Zero;
            anchored = false;
            if (!IsMemberBuilding(slotIndex))
                return false;

            if (activeProject.ActionIndex >= activeProject.Actions.Count)
            {
                worldPos = new Vector2((activeProject.OriginX + 12) * 16f, (activeProject.OriginY - 3) * 16f);
                anchored = true;
                return true;
            }

            BuildAction act = activeProject.Actions[activeProject.ActionIndex];
            int standX = Math.Clamp(act.X, 55, Main.maxTilesX - 55);
            int standY = Math.Clamp(act.Y - 2, 55, Main.maxTilesY - 58);

            // Keep hover target cleanly above lava for Hellbridge builders
            Tile atStand = Framing.GetTileSafely(standX, standY);
            if (atStand.LiquidAmount > 40 && atStand.LiquidType == LiquidID.Lava)
                standY = Math.Max(55, standY - 4);

            Vector2 actionWorld = new Vector2(act.X * 16f + 8f, act.Y * 16f + 8f);
            worldPos = new Vector2(standX * 16f + 8f, standY * 16f);

            Player body = Main.player[slotIndex];
            if (body != null && body.active)
                anchored = Vector2.Distance(body.Center, actionWorld) <= BuilderReachTiles * 16f;

            return true;
        }

        public void CancelActiveProject()
        {
            if (activeProject == null)
                return;

            try
            {
                Player owner = Main.LocalPlayer;
                RefundUnusedBuffItems(activeProject, owner);

                if (activeProject.Kind == "biome_town" && GuildWorldData.Instance != null && activeProject.ExecutedActions < 25)
                {
                    BuiltTownRecord stub = GuildWorldData.Instance.FindTown(activeProject.BiomeKey);
                    if (stub != null && !stub.Completed)
                        GuildWorldData.Instance.BuiltTowns.Remove(stub);
                }

                if (ShowChatUpdates())
                    Main.NewText("[Architect] Cancelled project: " + activeProject.Title + ".", BuildChatColor);
            }
            catch { }

            activeProject = null;
            actionTickCounter = 0;
        }

        public override void PostDrawTiles()
        {
            if (Main.dedServ || Main.gameMenu || Main.netMode != 0 || activeProject == null)
                return;

            try
            {
                // Terramate-inspired translucent Blueprint Ghost Preview when camera (or [Watch] Spectate!) is near the active build site!
                Vector2 camCenter = Main.screenPosition + new Vector2(Main.screenWidth * 0.5f, Main.screenHeight * 0.5f);
                Vector2 projCenter = new Vector2((activeProject.OriginX + 14) * 16f, (activeProject.OriginY - 8) * 16f);
                if (Vector2.DistanceSquared(camCenter, projCenter) > 1800f * 1800f)
                    return;

                Texture2D px = TextureAssets.MagicPixel.Value;
                if (px == null)
                    return;

                int start = Math.Max(0, activeProject.ActionIndex);
                int end = Math.Min(activeProject.Actions.Count, start + 140);
                if (start >= end)
                    return;

                Main.spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, Main.Rasterizer, null, Main.GameViewMatrix.TransformationMatrix);
                for (int i = start; i < end; i++)
                {
                    BuildAction a = activeProject.Actions[i];
                    if (a.Op == BuildOp.PlaceWall || a.Op == BuildOp.SlopeTile)
                        continue;

                    Vector2 screenPos = new Vector2(a.X * 16f, a.Y * 16f) - Main.screenPosition;
                    if (screenPos.X < -32 || screenPos.Y < -32 || screenPos.X > Main.screenWidth + 32 || screenPos.Y > Main.screenHeight + 32)
                        continue;

                    bool isNext = i == start;
                    Color fill = a.Op == BuildOp.ClearTile
                        ? new Color(255, 120, 95, isNext ? 115 : 42)
                        : (a.Op == BuildOp.PlaceObject || a.Op == BuildOp.PlaceTorch
                            ? new Color(255, 225, 115, isNext ? 130 : 52)
                            : new Color(105, 225, 255, isNext ? 135 : 55));

                    Main.spriteBatch.Draw(px, new Rectangle((int)screenPos.X + 1, (int)screenPos.Y + 1, 14, 14), fill);
                }
                Main.spriteBatch.End();
            }
            catch { }
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            // v4.0.4 Periodic Pylon backfill for already-completed Biome Towns once the guild bank can afford them!
            if (++pylonBackfillTick >= 900)
            {
                pylonBackfillTick = 0;
                TryBackfillCompletedTownPylons();
            }

            if (activeProject == null)
                return;

            try
            {
                if (FastBrainRoamAndRally.IsBossCombatActive())
                    return;

                Player owner = Main.LocalPlayer;
                if (owner == null || !owner.active)
                    return;

                GuildMember builder = ResolveAssignedBuilder(owner, activeProject);
                if (builder == null || builder.Body == null || !builder.Body.active || builder.Body.dead)
                {
                    activeProject.AssigneeSlotIndex = -1;
                    return;
                }

                activeProject.AssigneeSlotIndex = builder.SlotIndex;
                activeProject.AssigneeName = builder.Name;

                // Skip up to 8 already-satisfied/no-op actions per tick so builder never stalls on empty air
                int skipped = 0;
                while (activeProject.ActionIndex < activeProject.Actions.Count && skipped < 8)
                {
                    BuildAction peek = activeProject.Actions[activeProject.ActionIndex];
                    if (IsActionNoOp(peek))
                    {
                        activeProject.ActionIndex++;
                        skipped++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (activeProject.ActionIndex >= activeProject.Actions.Count)
                {
                    FinalizeActiveProject(owner, builder);
                    return;
                }

                BuildAction cur = activeProject.Actions[activeProject.ActionIndex];
                Vector2 targetWorld = new Vector2(cur.X * 16f + 8f, cur.Y * 16f + 8f);
                float distPx = Vector2.Distance(builder.Body.Center, targetWorld);

                // Pause execution while the assigned companion travels to the tile (with 60s anti-stuck recovery!)
                if (distPx > BuilderReachTiles * 16f)
                {
                    if (++transitStallTicks >= TransitStallMaxTicks)
                    {
                        transitStallTicks = 0;
                        Vector2 safePos = new Vector2(cur.X * 16f, Math.Max(60, cur.Y - 3) * 16f);
                        builder.Body.position = safePos;
                        builder.Body.velocity = Vector2.Zero;
                        builder.Body.fallStart = (int)(safePos.Y / 16f);
                    }
                    return;
                }
                transitStallTicks = 0;

                if (++actionTickCounter < TicksPerBuildAction)
                    return;
                actionTickCounter = 0;

                bool didModify = ExecuteBuildAction(cur, owner, activeProject);
                activeProject.ActionIndex++;

                if (didModify)
                {
                    activeProject.ExecutedActions++;
                    AnimateBuilderSwing(builder, targetWorld, cur.Op);

                    MemberRecord rec = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(builder) : null;
                    if (rec != null)
                        rec.TilesBuilt++;
                }

                if (activeProject.Kind == "hellbridge" && GuildWorldData.Instance != null)
                {
                    if (cur.X > GuildWorldData.Instance.HellbridgeLastX)
                        GuildWorldData.Instance.HellbridgeLastX = cur.X;
                }

                if (activeProject.ActionIndex >= activeProject.Actions.Count)
                    FinalizeActiveProject(owner, builder);
            }
            catch { }
        }

        private void TryBackfillCompletedTownPylons()
        {
            try
            {
                if (FastBrainRoamAndRally.IsBossCombatActive())
                    return;
                GuildWorldData data = GuildWorldData.Instance;
                Player owner = Main.LocalPlayer;
                if (data == null || owner == null || !owner.active || data.BuiltTowns.Count == 0)
                    return;

                for (int i = 0; i < data.BuiltTowns.Count; i++)
                {
                    BuiltTownRecord t = data.BuiltTowns[i];
                    if (t == null || !t.Completed || t.PylonPlaced || string.IsNullOrEmpty(t.BiomeKey))
                        continue;
                    if (TryInstallTownPylon(owner, t.BiomeKey))
                        return; // Install 1 per cycle cleanly
                }
            }
            catch { }
        }

        // =========================================================================
        // 1. IRONCLAD SITE SAFETY VALIDATOR
        // =========================================================================

        public static bool IsSiteSafeForBuild(int x0, int y0, int w, int h, bool allowOceanWater)
        {
            return IsSiteSafeInternal(x0, y0, w, h, allowOceanWater, 7, "");
        }

        private static bool IsSiteSafeInternal(int x0, int y0, int w, int h, bool allowOceanWater, int maxSurfaceDelta, string ignoreTownBiomeKey)
        {
            try
            {
                if (w <= 0 || h <= 0)
                    return false;

                int x1 = x0 + w;
                int y1 = y0 + h;

                if (y0 < 60 || y1 > Main.maxTilesY - 55)
                    return false;
                if (!WorldGen.InWorld(x0 - SafetyPaddingTiles, y0 - SafetyPaddingTiles, 48))
                    return false;
                if (!WorldGen.InWorld(x1 + SafetyPaddingTiles, y1 + SafetyPaddingTiles, 48))
                    return false;

                // Distance >= 125 tiles from Spawn
                if (BoxDistanceToPoint(x0, y0, x1, y1, Main.spawnTileX, Main.spawnTileY) < MinDistFromBaseTiles)
                    return false;

                // Distance >= 125 tiles from Kirito's Magic Storage Heart
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null && BoxDistanceToPoint(x0, y0, x1, y1, heart.Position.X, heart.Position.Y) < MinDistFromBaseTiles)
                    return false;

                // Distance >= 125 tiles from any existing BuiltTownRecord
                if (GuildWorldData.Instance != null)
                {
                    var towns = GuildWorldData.Instance.BuiltTowns;
                    for (int i = 0; i < towns.Count; i++)
                    {
                        BuiltTownRecord tr = towns[i];
                        if (tr == null) continue;
                        if (!string.IsNullOrEmpty(ignoreTownBiomeKey) &&
                            !tr.Completed &&
                            string.Equals(tr.BiomeKey, ignoreTownBiomeKey, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (BoxDistanceToPoint(x0, y0, x1, y1, tr.OriginX, tr.OriginY) < MinDistFromBaseTiles)
                            return false;
                    }
                }

                // Distance >= 45 tiles from Kirito's current tile position
                Player local = Main.LocalPlayer;
                if (local != null && local.active)
                {
                    int px = (int)(local.Center.X / 16f);
                    int py = (int)(local.Center.Y / 16f);
                    if (BoxDistanceToPoint(x0, y0, x1, y1, px, py) < MinDistFromPlayerTiles)
                        return false;
                }

                // Ocean Sulphurous Sea guard
                int centerX = x0 + w / 2;
                if ((allowOceanWater || centerX < 400 || centerX > Main.maxTilesX - 400) &&
                    WorldBiomeLocator.IsSulphurousOceanCoord(centerX))
                {
                    return false;
                }

                // Surface terrain flatness check (max delta <= maxSurfaceDelta via WorldBiomeLocator.FindSurfaceY)
                if (y0 < (int)Main.worldSurface && maxSurfaceDelta >= 0)
                {
                    int minSy = int.MaxValue;
                    int maxSy = int.MinValue;
                    int step = w > 40 ? 4 : 1;
                    for (int x = x0; x <= x1; x += step)
                    {
                        int sy = WorldBiomeLocator.FindSurfaceY(x);
                        if (sy < minSy) minSy = sy;
                        if (sy > maxSy) maxSy = sy;
                        if (maxSy - minSy > maxSurfaceDelta)
                            return false;
                    }
                    int endSy = WorldBiomeLocator.FindSurfaceY(x1);
                    if (endSy < minSy) minSy = endSy;
                    if (endSy > maxSy) maxSy = endSy;
                    if (maxSy - minSy > maxSurfaceDelta)
                        return false;
                }

                // Padded bounding box scan [x0 - 6 .. x0 + w + 6, y0 - 6 .. y0 + h + 6]
                int scanMinX = x0 - SafetyPaddingTiles;
                int scanMaxX = x1 + SafetyPaddingTiles;
                int scanMinY = y0 - SafetyPaddingTiles;
                int scanMaxY = y1 + SafetyPaddingTiles;

                for (int x = scanMinX; x <= scanMaxX; x++)
                {
                    for (int y = scanMinY; y <= scanMaxY; y++)
                    {
                        if (TileEntity.ByPosition.ContainsKey(new Point16(x, y)))
                            return false;

                        Tile t = Framing.GetTileSafely(x, y);

                        if (t.WallType > 0 && (Main.wallHouse[t.WallType] || Main.wallDungeon[t.WallType]))
                            return false;

                        if (t.LiquidAmount > 40 && t.LiquidType == LiquidID.Lava)
                            return false;

                        if (t.HasTile)
                        {
                            int tt = t.TileType;
                            if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t))
                                return false;

                            if (IsProtectedStructureTile(tt))
                                return false;

                            if (TileID.Sets.Corrupt[tt] || TileID.Sets.Crimson[tt] || WorldBiomeLocator.IsSulphurousTile(tt))
                                return false;

                            if (x >= x0 && x <= x1 && y >= y0 && y <= y1 && WorldGen.CheckTileBreakability(x, y) != 0)
                                return false;
                        }

                        // Avoid drowning non-ocean interiors
                        if (!allowOceanWater && x >= x0 && x <= x1 && y >= y0 && y <= y1 - 2 &&
                            t.LiquidAmount > 128 && t.LiquidType == LiquidID.Water)
                        {
                            return false;
                        }
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double BoxDistanceToPoint(int x0, int y0, int x1, int y1, int px, int py)
        {
            int cx = Math.Clamp(px, x0, x1);
            int cy = Math.Clamp(py, y0, y1);
            double dx = px - cx;
            double dy = py - cy;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool IsProtectedStructureTile(int tt)
        {
            return tt == TileID.TeleportationPylon ||
                   tt == TileID.Tombstones ||
                   tt == TileID.ClosedDoor ||
                   tt == TileID.OpenDoor ||
                   tt == TileID.Tables ||
                   tt == TileID.Tables2 ||
                   tt == TileID.Chairs ||
                   tt == TileID.Beds ||
                   tt == TileID.WorkBenches ||
                   tt == TileID.Furnaces ||
                   tt == TileID.Anvils ||
                   tt == TileID.Hellforge ||
                   tt == TileID.BlueDungeonBrick ||
                   tt == TileID.GreenDungeonBrick ||
                   tt == TileID.PinkDungeonBrick ||
                   tt == TileID.LihzahrdBrick ||
                   tt == TileID.LihzahrdAltar;
        }

        private static bool IsTileProtectedAtRuntime(int x, int y, bool allowOurOwnBlueprintTile)
        {
            if (!WorldGen.InWorld(x, y, 40))
                return true;

            if (TileEntity.ByPosition.ContainsKey(new Point16(x, y)))
                return true;

            Tile t = Framing.GetTileSafely(x, y);
            if (t.WallType > 0 && Main.wallDungeon[t.WallType])
                return true;

            if (t.HasTile)
            {
                int tt = t.TileType;
                if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t))
                    return true;
                if (WorldGen.CheckTileBreakability(x, y) != 0)
                    return true;
                if (!allowOurOwnBlueprintTile && IsProtectedStructureTile(tt))
                    return true;
                if (tt == TileID.TeleportationPylon || tt == TileID.Tombstones || tt == TileID.Hellforge ||
                    tt == TileID.BlueDungeonBrick || tt == TileID.GreenDungeonBrick || tt == TileID.PinkDungeonBrick ||
                    tt == TileID.LihzahrdBrick || tt == TileID.LihzahrdAltar)
                {
                    return true;
                }
            }

            // Never undermine a chest or container resting directly on top of (x, y)
            if (y > 41)
            {
                if (TileEntity.ByPosition.ContainsKey(new Point16(x, y - 1)))
                    return true;
                Tile above = Framing.GetTileSafely(x, y - 1);
                if (above.HasTile && (TileID.Sets.BasicChest[above.TileType] || Main.tileContainer[above.TileType] || WorldGen.IsAContainer(above)))
                    return true;
            }

            return false;
        }

        // =========================================================================
        // 2. THEMED BIOME PALETTES (ALL 8 BIOMES + WOOD/STONE FALLBACK)
        // =========================================================================

        private static string NormalizeBiomeKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Cavern";
            string s = raw.Trim().ToLowerInvariant();
            if (s == "cavern" || s == "underground" || s == "cave" || s == "caverns") return "Cavern";
            if (s == "snow" || s == "tundra" || s == "ice") return "Snow";
            if (s == "jungle") return "Jungle";
            if (s == "desert" || s == "oasis") return "Desert";
            if (s == "forest" || s == "purity" || s == "surface") return "Forest";
            if (s == "ocean" || s == "beach" || s == "sea") return "Ocean";
            if (s == "hallow" || s == "hallowed") return "Hallow";
            if (s == "mushroom" || s == "glowing_mushroom" || s == "glowshroom" || s == "shroom") return "Mushroom";
            return "";
        }

        private static BiomePalette CreateBasePalette(string biomeKey)
        {
            string key = NormalizeBiomeKey(biomeKey);
            if (key == "Cavern")
            {
                return new BiomePalette
                {
                    BiomeKey = "Cavern",
                    BlockTile = TileID.GrayBrick,
                    Wall1 = WallID.GrayBrick,
                    Wall2 = WallID.Planked,
                    WindowWall = WallID.Glass,
                    DoorStyle = 0,
                    TableTile = TileID.Tables,
                    TableStyle = 0,
                    ChairStyle = 0,
                    PlatformStyle = 43,
                    TorchStyle = 0,
                    LanternStyle = 2,
                    BeamTile = TileID.WoodenBeam,
                    PylonItemId = ItemID.TeleportationPylonUnderground,
                    PylonStyle = 3,
                    PylonType = TeleportPylonType.Underground,
                    PreferredMatItemIds = new int[] { ItemID.GrayBrick, ItemID.StoneBlock, ItemID.Wood },
                    PreferStoneFallback = true
                };
            }
            if (key == "Snow")
            {
                return new BiomePalette
                {
                    BiomeKey = "Snow",
                    BlockTile = TileID.BorealWood,
                    Wall1 = WallID.BorealWood,
                    Wall2 = WallID.SnowBrick,
                    WindowWall = WallID.Glass,
                    DoorStyle = 30,
                    TableTile = TileID.Tables,
                    TableStyle = 28,
                    ChairStyle = 30,
                    PlatformStyle = 19,
                    TorchStyle = 9,
                    LanternStyle = 29,
                    BeamTile = TileID.BorealBeam,
                    PylonItemId = ItemID.TeleportationPylonSnow,
                    PylonStyle = 6,
                    PylonType = TeleportPylonType.Snow,
                    PreferredMatItemIds = new int[] { ItemID.BorealWood },
                    PreferStoneFallback = false
                };
            }
            if (key == "Jungle")
            {
                return new BiomePalette
                {
                    BiomeKey = "Jungle",
                    BlockTile = TileID.RichMahogany,
                    Wall1 = WallID.RichMaogany, // Vanilla Terraria spelling for WallID 42
                    Wall2 = WallID.MudstoneBrick,
                    WindowWall = WallID.Glass,
                    DoorStyle = 2,
                    TableTile = TileID.Tables,
                    TableStyle = 2,
                    ChairStyle = 3,
                    PlatformStyle = 2,
                    TorchStyle = 21,
                    LanternStyle = 16,
                    BeamTile = TileID.RichMahoganyBeam,
                    PylonItemId = ItemID.TeleportationPylonJungle,
                    PylonStyle = 1,
                    PylonType = TeleportPylonType.Jungle,
                    PreferredMatItemIds = new int[] { ItemID.RichMahogany },
                    PreferStoneFallback = false
                };
            }
            if (key == "Desert")
            {
                return new BiomePalette
                {
                    BiomeKey = "Desert",
                    BlockTile = TileID.SmoothSandstone,
                    Wall1 = WallID.SmoothSandstone,
                    Wall2 = WallID.SandstoneBrick,
                    WindowWall = WallID.Glass,
                    DoorStyle = 43,
                    TableTile = TileID.Tables2,
                    TableStyle = 7,
                    ChairStyle = 43,
                    PlatformStyle = 17,
                    TorchStyle = 16,
                    LanternStyle = 44,
                    BeamTile = TileID.SandstoneColumn,
                    PylonItemId = ItemID.TeleportationPylonDesert,
                    PylonStyle = 5,
                    PylonType = TeleportPylonType.Desert,
                    PreferredMatItemIds = new int[] { ItemID.SmoothSandstone, ItemID.Sandstone },
                    PreferStoneFallback = true
                };
            }
            if (key == "Ocean")
            {
                return new BiomePalette
                {
                    BiomeKey = "Ocean",
                    BlockTile = TileID.PalmWood,
                    Wall1 = WallID.PalmWood,
                    Wall2 = WallID.Planked,
                    WindowWall = WallID.Glass,
                    DoorStyle = 29,
                    TableTile = TileID.Tables,
                    TableStyle = 26,
                    ChairStyle = 29,
                    PlatformStyle = 17,
                    TorchStyle = 17,
                    LanternStyle = 27,
                    BeamTile = TileID.WoodenBeam,
                    PylonItemId = ItemID.TeleportationPylonOcean,
                    PylonStyle = 4,
                    PylonType = TeleportPylonType.Beach,
                    PreferredMatItemIds = new int[] { ItemID.PalmWood },
                    PreferStoneFallback = false
                };
            }
            if (key == "Hallow")
            {
                return new BiomePalette
                {
                    BiomeKey = "Hallow",
                    BlockTile = TileID.Pearlwood,
                    Wall1 = WallID.Pearlwood,
                    Wall2 = WallID.PearlstoneBrick,
                    WindowWall = WallID.Glass,
                    DoorStyle = 3,
                    TableTile = TileID.Tables,
                    TableStyle = 3,
                    ChairStyle = 4,
                    PlatformStyle = 3,
                    TorchStyle = 20,
                    LanternStyle = 17,
                    BeamTile = TileID.WoodenBeam,
                    PylonItemId = ItemID.TeleportationPylonHallow,
                    PylonStyle = 2,
                    PylonType = TeleportPylonType.Hallow,
                    PreferredMatItemIds = new int[] { ItemID.Pearlwood },
                    PreferStoneFallback = false
                };
            }
            if (key == "Mushroom")
            {
                return new BiomePalette
                {
                    BiomeKey = "Mushroom",
                    BlockTile = TileID.MushroomBlock,
                    Wall1 = WallID.Mushroom,
                    Wall2 = WallID.Mushroom,
                    WindowWall = WallID.Glass,
                    DoorStyle = 6,
                    TableTile = TileID.Tables,
                    TableStyle = 27,
                    ChairStyle = 9,
                    PlatformStyle = 18,
                    TorchStyle = 22,
                    LanternStyle = 28,
                    BeamTile = TileID.MushroomBeam,
                    PylonItemId = ItemID.TeleportationPylonMushroom,
                    PylonStyle = 7,
                    PylonType = TeleportPylonType.GlowingMushroom,
                    PreferredMatItemIds = new int[] { ItemID.GlowingMushroom },
                    PreferStoneFallback = false
                };
            }

            // Default: Forest
            return new BiomePalette
            {
                BiomeKey = "Forest",
                BlockTile = TileID.WoodBlock,
                Wall1 = WallID.Wood,
                Wall2 = WallID.Planked,
                WindowWall = WallID.Glass,
                DoorStyle = 0,
                TableTile = TileID.Tables,
                TableStyle = 0,
                ChairStyle = 0,
                PlatformStyle = 0,
                TorchStyle = 0,
                LanternStyle = 0,
                BeamTile = TileID.WoodenBeam,
                PylonItemId = ItemID.TeleportationPylonPurity,
                PylonStyle = 0,
                PylonType = TeleportPylonType.SurfacePurity,
                PreferredMatItemIds = new int[] { ItemID.Wood },
                PreferStoneFallback = false
            };
        }

        private static BiomePalette ConsumeMaterialsAndResolvePalette(BiomePalette themed, out string matSummary)
        {
            matSummary = "local timber";
            if (themed == null)
                return CreateBasePalette("Forest");

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                    return themed;

                var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                int needBlocks = 120;
                int themedTaken = 0;

                if (themed.PreferredMatItemIds != null)
                {
                    for (int i = 0; i < themed.PreferredMatItemIds.Length && themedTaken < needBlocks; i++)
                    {
                        int id = themed.PreferredMatItemIds[i];
                        if (counts.TryGetValue(id, out int avail) && avail > 0)
                        {
                            int take = Math.Min(avail, needBlocks - themedTaken);
                            Item w = MagicStorageBridge.WithdrawExact(heart, id, take, preferUnprefixed: true);
                            if (w != null && !w.IsAir)
                                themedTaken += w.stack;
                        }
                    }
                }

                // Consume up to 6 real torches if available
                int torchesTaken = 0;
                if (counts.TryGetValue(ItemID.Torch, out int tAvail) && tAvail > 0)
                {
                    int takeT = Math.Min(tAvail, 6);
                    Item wt = MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, takeT, preferUnprefixed: true);
                    if (wt != null && !wt.IsAir)
                        torchesTaken = wt.stack;
                }

                if (themedTaken >= 60 || themed.BiomeKey == "Forest" || themed.BiomeKey == "Cavern")
                {
                    if (themedTaken < needBlocks)
                    {
                        int rem = needBlocks - themedTaken;
                        int fallbackId = themed.PreferStoneFallback ? ItemID.StoneBlock : ItemID.Wood;
                        if (counts.TryGetValue(fallbackId, out int fbAvail) && fbAvail > 0)
                        {
                            int takeFb = Math.Min(fbAvail, rem);
                            Item wfb = MagicStorageBridge.WithdrawExact(heart, fallbackId, takeFb, preferUnprefixed: true);
                            if (wfb != null && !wfb.IsAir)
                                themedTaken += wfb.stack;
                        }
                    }
                    matSummary = themedTaken > 0
                        ? (themedTaken + " " + themed.BiomeKey + " mats" + (torchesTaken > 0 ? (" + " + torchesTaken + " Torches") : ""))
                        : "local " + themed.BiomeKey + " mats";
                    return themed;
                }

                // Biome-specific wood wasn't stocked -> withdraw regular Wood / StoneBlock & gracefully fall back to clean Wood/Stone tiles!
                int fallbackTaken = 0;
                int stoneTaken = 0;
                int woodTaken = 0;

                int[] fbIds = themed.PreferStoneFallback
                    ? new int[] { ItemID.StoneBlock, ItemID.Wood }
                    : new int[] { ItemID.Wood, ItemID.StoneBlock };

                for (int i = 0; i < fbIds.Length && fallbackTaken < needBlocks - themedTaken; i++)
                {
                    int id = fbIds[i];
                    if (counts.TryGetValue(id, out int avail) && avail > 0)
                    {
                        int take = Math.Min(avail, needBlocks - themedTaken - fallbackTaken);
                        Item w = MagicStorageBridge.WithdrawExact(heart, id, take, preferUnprefixed: true);
                        if (w != null && !w.IsAir)
                        {
                            fallbackTaken += w.stack;
                            if (id == ItemID.StoneBlock) stoneTaken += w.stack;
                            else woodTaken += w.stack;
                        }
                    }
                }

                bool useStoneLook = themed.PreferStoneFallback || (stoneTaken > woodTaken && stoneTaken > 0);
                var fallback = new BiomePalette
                {
                    BiomeKey = themed.BiomeKey,
                    BlockTile = useStoneLook ? TileID.GrayBrick : TileID.WoodBlock,
                    Wall1 = useStoneLook ? WallID.GrayBrick : WallID.Wood,
                    Wall2 = WallID.Planked,
                    WindowWall = WallID.Glass,
                    DoorStyle = 0,
                    TableTile = TileID.Tables,
                    TableStyle = 0,
                    ChairStyle = 0,
                    PlatformStyle = useStoneLook ? 43 : 0,
                    TorchStyle = themed.TorchStyle,
                    LanternStyle = useStoneLook ? 2 : 0,
                    BeamTile = TileID.WoodenBeam,
                    PylonItemId = themed.PylonItemId,
                    PylonStyle = themed.PylonStyle,
                    PylonType = themed.PylonType,
                    PreferredMatItemIds = themed.PreferredMatItemIds,
                    PreferStoneFallback = themed.PreferStoneFallback
                };

                int totalTaken = themedTaken + fallbackTaken;
                matSummary = totalTaken > 0
                    ? (totalTaken + (useStoneLook ? " Stone" : " Wood") + (torchesTaken > 0 ? (" + " + torchesTaken + " Torches") : ""))
                    : (useStoneLook ? "Stone fallback" : "Wood fallback");
                return fallback;
            }
            catch
            {
                return themed;
            }
        }

        // =========================================================================
        // 3. COZY 2- & 3-ROOM BIOME COTTAGE + PYLON PORCH BLUEPRINT
        // =========================================================================

        public bool QueueBuildTown(Player owner, string biomeKey, string assigneeName = "", int rooms = 3, bool placePylon = true)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (activeProject != null)
                return false;

            string key = NormalizeBiomeKey(biomeKey);
            if (string.IsNullOrEmpty(key))
                return false;
            if (key == "Hallow" && !Main.hardMode)
                return false;

            if (GuildWorldData.Instance != null && GuildWorldData.Instance.HasCompletedTown(key))
                return false;

            int clampedRooms = rooms >= 3 ? 3 : 2;
            int roofH = clampedRooms >= 3 ? (CottageHeight3Room - 1) : (CottageHeight2Room - 1);

            GuildMember builder = PickBuilderMember(owner, assigneeName, preferFortifier: false);
            if (builder == null)
                return false;

            WorldBiomeLocator.EnsureScanned();

            if (!TryFindSafeTownOrigin(key, roofH, out int ox, out int oy))
                return false;

            BiomePalette basePal = CreateBasePalette(key);
            BiomePalette pal = ConsumeMaterialsAndResolvePalette(basePal, out string matSummary);

            bool isOcean = key == "Ocean";
            var actions = GenerateCottageBlueprint(ox, oy, clampedRooms, pal, isOcean);
            if (actions.Count == 0)
                return false;

            var proj = new ActiveBuildProject
            {
                Id = "town_" + key.ToLowerInvariant(),
                Kind = "biome_town",
                BiomeKey = key,
                Title = key + " " + clampedRooms + "-Room Cottage",
                AssigneeStableId = builder.StableId,
                AssigneeName = builder.Name,
                AssigneeSlotIndex = builder.SlotIndex,
                OriginX = ox,
                OriginY = oy,
                Rooms = clampedRooms,
                PlacePylon = placePylon,
                Actions = actions,
                ActionIndex = 0,
                ExecutedActions = 0
            };

            // Register or replace uncompleted town record so no other build overlaps this footprint
            if (GuildWorldData.Instance != null)
            {
                BuiltTownRecord existing = GuildWorldData.Instance.FindTown(key);
                if (existing != null && !existing.Completed)
                    GuildWorldData.Instance.BuiltTowns.Remove(existing);

                var rec = new BuiltTownRecord
                {
                    BiomeKey = key,
                    OriginX = ox,
                    OriginY = oy,
                    PylonX = ox + 24,
                    PylonY = oy - 4,
                    Completed = false,
                    PylonPlaced = false
                };
                rec.RoomCentersX.Add(ox + 5);
                rec.RoomCentersY.Add(oy - 4);
                rec.RoomCentersX.Add(ox + 16);
                rec.RoomCentersY.Add(oy - 4);
                if (clampedRooms >= 3)
                {
                    rec.RoomCentersX.Add(ox + 11);
                    rec.RoomCentersY.Add(oy - 11);
                }
                GuildWorldData.Instance.BuiltTowns.Add(rec);
            }

            activeProject = proj;
            actionTickCounter = 0;

            if (ShowChatUpdates())
            {
                Main.NewText(
                    "[Architect] " + builder.Name + " is heading out to build the " + key + " " + clampedRooms +
                    "-room cottage (" + matSummary + ", " + actions.Count + " build steps)!",
                    BuildChatColor);
            }

            return true;
        }

        private bool TryFindSafeTownOrigin(string biomeKey, int roofH, out int originX, out int originY)
        {
            originX = 0;
            originY = 0;

            bool isUndergroundTarget = biomeKey == "Cavern";
            bool isOcean = biomeKey == "Ocean";
            bool isMushroom = biomeKey == "Mushroom";

            var candidates = new List<Point>(WorldBiomeLocator.GetTownCandidates(biomeKey));

            // Add fallback seeds for Forest if TownAnchors was tight
            if (candidates.Count == 0 && biomeKey == "Forest")
            {
                for (int x = 440; x < Main.maxTilesX - 440; x += 64)
                    candidates.Add(new Point(x, WorldBiomeLocator.FindSurfaceY(x)));
            }

            if (candidates.Count == 0)
                return false;

            // Sort candidates to prefer reasonably accessible distances (not edge-cramped, outside 125-tile base bubble)
            int spawnX = Main.spawnTileX;
            candidates.Sort((a, b) => Math.Abs(a.X - spawnX).CompareTo(Math.Abs(b.X - spawnX)));

            int[] xOffsets = new int[] { 0, -10, 10, -20, 20 };
            int maxSamples = Math.Min(candidates.Count, 80);

            for (int pass = 0; pass < 2; pass++)
            {
                bool requireStrictBiomeCounts = (pass == 0);

                for (int i = 0; i < maxSamples; i++)
                {
                    Point cand = candidates[(i * candidates.Count) / maxSamples];
                    for (int oi = 0; oi < xOffsets.Length; oi++)
                    {
                        int cx = Math.Clamp(cand.X + xOffsets[oi], 90, Main.maxTilesX - 90);
                        int ox = cx - (CottageWidth / 2);
                        int oy;

                        bool treatAsSurface = !isUndergroundTarget && (!isMushroom || cand.Y < (int)Main.worldSurface);
                        if (treatAsSurface)
                        {
                            if (isOcean)
                            {
                                if (WorldBiomeLocator.IsSulphurousOceanCoord(cx))
                                    continue;
                                oy = ComputeOceanCottageFloorY(ox, CottageWidth);
                            }
                            else
                            {
                                oy = ComputeSurfaceCottageFloorY(ox, CottageWidth);
                            }
                        }
                        else
                        {
                            oy = FindUndergroundFloorY(cx, cand.Y);
                        }

                        int boxY0 = oy - roofH;
                        if (!IsSiteSafeInternal(ox, boxY0, CottageWidth, roofH + 1, isOcean, 7, biomeKey))
                            continue;

                        if (requireStrictBiomeCounts && !DoesSiteMatchBiome(biomeKey, ox + CottageWidth / 2, oy - 3))
                            continue;

                        originX = ox;
                        originY = oy;
                        return true;
                    }
                }
            }

            return false;
        }

        private static int ComputeSurfaceCottageFloorY(int ox, int width)
        {
            int highestGroundY = int.MaxValue;
            for (int dx = 0; dx < width; dx++)
            {
                int sy = WorldBiomeLocator.FindSurfaceY(ox + dx) + 3;
                if (sy < highestGroundY)
                    highestGroundY = sy;
            }
            if (highestGroundY == int.MaxValue)
                highestGroundY = (int)(Main.worldSurface * 0.72f);
            return Math.Clamp(highestGroundY, 85, Main.maxTilesY - 80);
        }

        private static int ComputeOceanCottageFloorY(int ox, int width)
        {
            int highestGroundY = int.MaxValue;
            int waterTopY = int.MaxValue;
            int startScan = Math.Max(55, (int)(Main.worldSurface * 0.35f));
            int endScan = Math.Min(Main.maxTilesY - 200, (int)(Main.worldSurface + 100));

            for (int dx = 0; dx < width; dx += 2)
            {
                int tx = Math.Clamp(ox + dx, 60, Main.maxTilesX - 60);
                for (int y = startScan; y < endScan; y++)
                {
                    Tile t = Framing.GetTileSafely(tx, y);
                    if (t.LiquidAmount >= 64 && t.LiquidType == LiquidID.Water && y < waterTopY)
                        waterTopY = y;
                    if (t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType] &&
                        t.TileType != TileID.Cloud && t.TileType != TileID.RainCloud && t.TileType != TileID.Sunplate)
                    {
                        if (y < highestGroundY)
                            highestGroundY = y;
                        break;
                    }
                }
            }

            int floorY = highestGroundY != int.MaxValue ? highestGroundY : (int)(Main.worldSurface * 0.72f);
            if (waterTopY != int.MaxValue)
                floorY = Math.Min(floorY, waterTopY - 2);
            return Math.Clamp(floorY, 85, Main.maxTilesY - 80);
        }

        private static int FindUndergroundFloorY(int cx, int seedY)
        {
            int baseY = Math.Clamp(seedY, (int)Main.worldSurface + 30, Main.maxTilesY - 240);
            for (int dy = 0; dy <= 16; dy++)
            {
                Tile t = Framing.GetTileSafely(cx, baseY + dy);
                if (t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                    return baseY + dy;
            }
            return baseY + 4;
        }

        private static bool DoesSiteMatchBiome(string biomeKey, int cx, int cy)
        {
            int snow = 0, desert = 0, jungle = 0, hallow = 0, shroom = 0, evil = 0, dungeon = 0;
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
                    if (!t.HasTile)
                        continue;
                    int tt = t.TileType;
                    if (tt == TileID.SnowBlock || tt == TileID.IceBlock || tt == TileID.SnowBrick)
                        snow += 4;
                    else if (tt == TileID.Sand || tt == TileID.HardenedSand || tt == TileID.Sandstone)
                        desert += 4;
                    else if (tt == TileID.JungleGrass || tt == TileID.LihzahrdBrick)
                        jungle += 4;
                    else if (tt == TileID.HallowedGrass || tt == TileID.Pearlstone || tt == TileID.Pearlsand || tt == TileID.HallowedIce || tt == TileID.HallowSandstone)
                        hallow += 4;
                    else if (tt == TileID.MushroomGrass || tt == TileID.MushroomPlants || tt == TileID.MushroomTrees)
                        shroom += 4;
                    else if (TileID.Sets.Corrupt[tt] || TileID.Sets.Crimson[tt] || WorldBiomeLocator.IsSulphurousTile(tt))
                        evil += 4;
                }
            }

            if (evil >= 200 || dungeon >= 150)
                return false;

            bool aboveSurface = cy < (int)Main.worldSurface;
            bool isOceanX = cx < 380 || cx > Main.maxTilesX - 380;

            if (biomeKey == "Cavern")
                return cy >= (int)Main.rockLayer && cy < Main.maxTilesY - 220 && snow < 1200 && desert < 1200 && jungle < 120 && hallow < 100 && shroom < 80;
            if (biomeKey == "Snow")
                return snow >= 1500;
            if (biomeKey == "Jungle")
                return jungle >= 140;
            if (biomeKey == "Desert")
                return desert >= 1500 && !isOceanX;
            if (biomeKey == "Ocean")
                return aboveSurface && isOceanX && !WorldBiomeLocator.IsSulphurousOceanCoord(cx);
            if (biomeKey == "Hallow")
                return hallow >= 125;
            if (biomeKey == "Mushroom")
                return shroom >= 100;

            // Forest
            return aboveSurface && !isOceanX && snow < 1500 && desert < 1500 && jungle < 140 && hallow < 125 && shroom < 100;
        }

        private static List<BuildAction> GenerateCottageBlueprint(int ox, int oy, int rooms, BiomePalette pal, bool isOcean)
        {
            var list = new List<BuildAction>(640);
            bool hasAttic = rooms >= 3;
            int roofTopDy = hasAttic ? -18 : -11;

            // -----------------------------------------------------------------
            // PHASE 1: CLEAR blocking natural terrain/foliage inside cottage box
            // -----------------------------------------------------------------
            for (int dy = roofTopDy; dy <= 0; dy++)
            {
                for (int dx = 0; dx < CottageWidth; dx++)
                {
                    Tile t = Framing.GetTileSafely(ox + dx, oy + dy);
                    if (t.HasTile)
                        list.Add(MakeAction(BuildOp.ClearTile, "Clearing", ox + dx, oy + dy, 0, 0, 0));
                }
            }
            // Clear 1-tile doorway approaches outside left door and right porch edge
            for (int dy = -3; dy <= -1; dy++)
            {
                Tile tl = Framing.GetTileSafely(ox - 1, oy + dy);
                if (tl.HasTile)
                    list.Add(MakeAction(BuildOp.ClearTile, "Clearing", ox - 1, oy + dy, 0, 0, 0));
                Tile tr = Framing.GetTileSafely(ox + CottageWidth, oy + dy);
                if (tr.HasTile)
                    list.Add(MakeAction(BuildOp.ClearTile, "Clearing", ox + CottageWidth, oy + dy, 0, 0, 0));
            }

            // -----------------------------------------------------------------
            // PHASE 2: FOUNDATION STILTS (solid corner piers + decorative beams)
            // -----------------------------------------------------------------
            int maxStiltDepth = isOcean ? 16 : 10;
            for (int dx = 0; dx < CottageWidth; dx++)
            {
                bool isLoadBearing = (dx == 0 || dx == 11 || dx == 22 || dx == CottageWidth - 1);
                bool isBeamStilt = !isLoadBearing && (dx % 4 == 0);
                if (!isLoadBearing && !isBeamStilt)
                    continue;

                int tileToUse = isLoadBearing ? pal.BlockTile : pal.BeamTile;
                for (int d = 1; d <= maxStiltDepth; d++)
                {
                    int fy = oy + d;
                    if (fy >= Main.maxTilesY - 50)
                        break;
                    Tile ft = Framing.GetTileSafely(ox + dx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    list.Add(MakeAction(BuildOp.PlaceTile, "Foundation", ox + dx, fy, tileToUse, 0, 0));
                }
            }

            // -----------------------------------------------------------------
            // PHASE 3: STRUCTURAL FRAME (floor, walls, ceiling, hatch, roof)
            // -----------------------------------------------------------------
            // Ground floor slab (dy = 0, full width 0..28 including porch!)
            for (int dx = 0; dx < CottageWidth; dx++)
                list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + dx, oy, pal.BlockTile, 0, 0));

            // Ground-floor vertical walls (dx = 0, 11, 22): solid at dy = -6..-4, leaving dy = -3..-1 open for 3-tile doors!
            int[] wallCols = new int[] { 0, 11, 22 };
            for (int w = 0; w < wallCols.Length; w++)
            {
                int wx = wallCols[w];
                for (int dy = -4; dy >= -6; dy--)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + wx, oy + dy, pal.BlockTile, 0, 0));
            }

            // Porch outer beam pillar (dx = 28, dy = -1..-6)
            for (int dy = -1; dy >= -6; dy--)
                list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 28, oy + dy, pal.BeamTile, 0, 0));

            // Ground ceiling / 2nd-floor slab (dy = -7, dx = 0..28; platform hatch at dx = 12..14 if 3-room)
            for (int dx = 0; dx < CottageWidth; dx++)
            {
                if (hasAttic && dx >= 12 && dx <= 14)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + dx, oy - 7, TileID.Platforms, pal.PlatformStyle, 0));
                else
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + dx, oy - 7, pal.BlockTile, 0, 0));
            }

            if (hasAttic)
            {
                // Attic side walls (dx = 5 and dx = 18, dy = -8..-13)
                for (int dy = -8; dy >= -13; dy--)
                {
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 5, oy + dy, pal.BlockTile, 0, 0));
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 18, oy + dy, pal.BlockTile, 0, 0));
                }

                // Attic ceiling + 1-tile eave overhang (dy = -14, dx = 4..19)
                for (int dx = 4; dx <= 19; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + dx, oy - 14, pal.BlockTile, 0, 0));

                // Left lower eave rafters (dy = -8..-10, dx = 0..4 sloping up to attic wall dx = 5)
                for (int dx = 0; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, pal.BlockTile, 0, 0));
                for (int dx = 1; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, pal.BlockTile, 0, 0));
                for (int dx = 2; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 10, pal.BlockTile, 0, 0));

                // Right lower roof & covered porch overhang (dy = -8..-10, dx = 19..28)
                for (int dx = 19; dx <= 28; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, pal.BlockTile, 0, 0));
                for (int dx = 19; dx <= 27; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, pal.BlockTile, 0, 0));
                for (int dx = 19; dx <= 26; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 10, pal.BlockTile, 0, 0));

                // Upper gable roof over attic (dy = -15..-18)
                for (int step = 0; step < 4; step++)
                {
                    int dy = -15 - step;
                    int xMin = 5 + step;
                    int xMax = 18 - step;
                    for (int dx = xMin; dx <= xMax; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, pal.BlockTile, 0, 0));
                }
            }
            else
            {
                // 2-room cottage pitched gable roof across full width (dy = -8..-11)
                for (int step = 0; step < 4; step++)
                {
                    int dy = -8 - step;
                    int xMin = step;
                    int xMax = (CottageWidth - 1) - step;
                    for (int dx = xMin; dx <= xMax; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, pal.BlockTile, 0, 0));
                }
            }

            // -----------------------------------------------------------------
            // PHASE 4: BACKGROUND WALLS + WAINSCOTING + 2x2 GLASS WINDOWS
            // -----------------------------------------------------------------
            // Room 1 interior (dx = 1..10, dy = -6..-1)
            AddRoomWalls(list, ox, oy, 1, 10, -6, -1, 5, 6, -4, -3, pal);
            // Interior divider doorway backing (dx = 11, dy = -3..-1) so opening the indoor door shows seamless wall
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 1, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 2, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 3, pal.Wall1, 0, 0));
            // Room 2 interior (dx = 12..21, dy = -6..-1)
            AddRoomWalls(list, ox, oy, 12, 21, -6, -1, 16, 17, -4, -3, pal);
            // Attic Room 3 interior (dx = 6..17, dy = -13..-8)
            if (hasAttic)
            {
                for (int dy = -8; dy >= -13; dy--)
                {
                    for (int dx = 6; dx <= 17; dx++)
                    {
                        bool isWindow = (dy == -11 || dy == -10) && ((dx >= 8 && dx <= 9) || (dx >= 15 && dx <= 16));
                        int wType = isWindow ? pal.WindowWall : (dy >= -9 ? pal.Wall2 : pal.Wall1);
                        list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                    }
                }
            }

            // -----------------------------------------------------------------
            // PHASE 5: FURNITURE, DOORS & LIGHTING (TileObjectData origin math!)
            // -----------------------------------------------------------------
            // 3 Doors (left exterior, center room divider, right porch exit) -> top-left at dy = -3
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 0, oy - 3, TileID.ClosedDoor, pal.DoorStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 11, oy - 3, TileID.ClosedDoor, pal.DoorStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 22, oy - 3, TileID.ClosedDoor, pal.DoorStyle, 1));

            // Room 1: Table (dx=4..6, dy=-2..-1), Chair facing right (dx=3, dy=-2..-1), Hanging Lantern (dx=5, dy=-6..-5), Torches
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 4, oy - 2, pal.TableTile, pal.TableStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 3, oy - 2, TileID.Chairs, pal.ChairStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 5, oy - 6, TileID.HangingLanterns, pal.LanternStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 2, oy - 5, TileID.Torches, pal.TorchStyle, 0));
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 9, oy - 5, TileID.Torches, pal.TorchStyle, 0));

            // Room 2: WorkBench (dx=13..14, dy=-1), Table (dx=15..17, dy=-2..-1), Chair facing left (dx=18, dy=-2..-1), Lantern (dx=16, dy=-6..-5), Torches
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 13, oy - 1, TileID.WorkBenches, 0, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 15, oy - 2, pal.TableTile, pal.TableStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 18, oy - 2, TileID.Chairs, pal.ChairStyle, -1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 16, oy - 6, TileID.HangingLanterns, pal.LanternStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 19, oy - 5, TileID.Torches, pal.TorchStyle, 0));

            // Porch Hanging Lantern (dx=27, dy=-6..-5, completely clear of Pylon footprint at dx=24..26, dy=-4..-1!)
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 27, oy - 6, TileID.HangingLanterns, pal.LanternStyle, 1));

            // Attic Room 3: Table (dx=7..9, dy=-9..-8), Chair facing left (dx=10, dy=-9..-8), Lantern (dx=11, dy=-13..-12), Torches
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 7, oy - 9, pal.TableTile, pal.TableStyle, 1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 10, oy - 9, TileID.Chairs, pal.ChairStyle, -1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 11, oy - 13, TileID.HangingLanterns, pal.LanternStyle, 1));
                list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 7, oy - 12, TileID.Torches, pal.TorchStyle, 0));
                list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 16, oy - 12, TileID.Torches, pal.TorchStyle, 0));
            }

            // -----------------------------------------------------------------
            // PHASE 6: ROOF GABLE SLOPES (left rafters = 2, right rafters = 1)
            // -----------------------------------------------------------------
            if (hasAttic)
            {
                // Lower left rafters
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 0, oy - 8, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 1, oy - 9, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 2, oy - 10, 0, 0, 2));
                // Lower right rafters
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 28, oy - 8, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 27, oy - 9, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 26, oy - 10, 0, 0, 1));
                // Upper attic gable rafters
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 4, oy - 14, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 19, oy - 14, 0, 0, 1));
                for (int step = 0; step < 4; step++)
                {
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 5 + step, oy - 15 - step, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 18 - step, oy - 15 - step, 0, 0, 1));
                }
            }
            else
            {
                for (int step = 0; step < 4; step++)
                {
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + step, oy - 8 - step, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + (CottageWidth - 1) - step, oy - 8 - step, 0, 0, 1));
                }
            }

            return list;
        }

        private static void AddRoomWalls(List<BuildAction> list, int ox, int oy, int minDx, int maxDx, int minDy, int maxDy, int winX0, int winX1, int winY0, int winY1, BiomePalette pal)
        {
            for (int dy = maxDy; dy >= minDy; dy--)
            {
                for (int dx = minDx; dx <= maxDx; dx++)
                {
                    bool isWin = dx >= winX0 && dx <= winX1 && dy >= winY0 && dy <= winY1;
                    int wallType = isWin ? pal.WindowWall : (dy >= maxDy - 1 ? pal.Wall2 : pal.Wall1);
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wallType, 0, 0));
                }
            }
        }

        // =========================================================================
        // 4. OPTIMAL 31-NPC HAPPINESS PAIRING, RELOCATION & PYLON PLACEMENT
        // =========================================================================

        public int RelocateHappyNpcsToTown(Player owner, string biomeKey, List<string> explicitNpcNames = null)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return 0;

            string key = NormalizeBiomeKey(biomeKey);
            if (string.IsNullOrEmpty(key) || GuildWorldData.Instance == null)
                return 0;

            BuiltTownRecord town = GuildWorldData.Instance.FindTown(key);
            if (town == null || town.RoomCentersX.Count == 0 || town.RoomCentersY.Count == 0)
                return 0;

            int roomCount = Math.Min(town.RoomCentersX.Count, town.RoomCentersY.Count);
            int maxResidents = Math.Min(roomCount, 3);
            if (key == "Desert" && (explicitNpcNames == null || explicitNpcNames.Count == 0))
                maxResidents = Math.Min(roomCount, 2);

            var candidates = ResolveCandidateNpcsForTown(key, explicitNpcNames, maxResidents);
            if (candidates.Count == 0)
                return 0;

            int moved = 0;
            var usedRoomIndices = new HashSet<int>();
            var usedNpcTypes = new HashSet<int>();
            var newlyMovedTypes = new HashSet<int>();

            // Preserve any optimal resident already housed inside one of this cottage's rooms
            if (explicitNpcNames == null || explicitNpcNames.Count == 0)
            {
                for (int r = 0; r < roomCount; r++)
                {
                    int rx = town.RoomCentersX[r];
                    int ry = town.RoomCentersY[r];
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        NPC n = candidates[c];
                        if (n == null || !n.active || n.homeless || usedNpcTypes.Contains(n.type))
                            continue;
                        if (Math.Abs(n.homeTileX - rx) <= 5 && Math.Abs(n.homeTileY - (ry + 4)) <= 4)
                        {
                            usedRoomIndices.Add(r);
                            usedNpcTypes.Add(n.type);
                            if (!town.AssignedNpcTypes.Contains(n.type))
                                town.AssignedNpcTypes.Add(n.type);
                            break;
                        }
                    }
                }
            }

            for (int c = 0; c < candidates.Count && usedNpcTypes.Count < maxResidents; c++)
            {
                NPC npc = candidates[c];
                if (npc == null || !npc.active || usedNpcTypes.Contains(npc.type))
                    continue;

                // Try every open room center in this cottage
                for (int r = 0; r < roomCount; r++)
                {
                    if (usedRoomIndices.Contains(r))
                        continue;

                    int rx = town.RoomCentersX[r];
                    int ry = town.RoomCentersY[r];
                    if (!WorldGen.InWorld(rx, ry, 30))
                        continue;

                    try
                    {
                        if (!WorldGen.StartRoomCheck(rx, ry))
                            continue;
                        if (!WorldGen.RoomNeeds(npc.type))
                            continue;

                        WorldGen.ScoreRoom(-1, npc.type);
                        if (WorldGen.hiScore <= 0)
                            continue;

                        WorldGen.moveRoom(rx, ry, npc.whoAmI);
                        int hx = (npc.homeTileX > 20 && npc.homeTileX < Main.maxTilesX - 20) ? npc.homeTileX : rx;
                        int hy = (npc.homeTileY > 20 && npc.homeTileY < Main.maxTilesY - 20) ? npc.homeTileY : (ry + 3);
                        npc.position = new Vector2(hx * 16f, (hy - 3) * 16f);
                        npc.velocity = Vector2.Zero;
                        npc.homeless = false;

                        usedRoomIndices.Add(r);
                        usedNpcTypes.Add(npc.type);
                        newlyMovedTypes.Add(npc.type);
                        if (!town.AssignedNpcTypes.Contains(npc.type))
                            town.AssignedNpcTypes.Add(npc.type);
                        moved++;
                        break;
                    }
                    catch { }
                }
            }

            if (moved > 0)
            {
                TownShopBridge.ClearCache();
                if (ShowChatUpdates())
                {
                    var names = new List<string>();
                    foreach (int nt in newlyMovedTypes)
                    {
                        string nm = Lang.GetNPCNameValue(nt);
                        if (!string.IsNullOrWhiteSpace(nm)) names.Add(nm);
                    }
                    Main.NewText(
                        "[Architect] Moved " + string.Join(", ", names) + " into the " + key + " cottage for happy shop discounts!",
                        BuildChatColor);
                }
            }

            return moved;
        }

        private static List<NPC> ResolveCandidateNpcsForTown(string biomeKey, List<string> explicitNpcNames, int maxNeeded)
        {
            var result = new List<NPC>();
            var addedTypes = new HashSet<int>();

            // Collect all alive town NPCs
            var aliveByType = new Dictionary<int, NPC>();
            var allAlive = new List<NPC>();
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active || !n.isLikeATownNPC || NPCID.Sets.IsTownPet[n.type])
                    continue;
                if (!aliveByType.ContainsKey(n.type))
                {
                    aliveByType[n.type] = n;
                    allAlive.Add(n);
                }
            }

            // 1. Explicit user/LLM requested NPC names take top priority
            if (explicitNpcNames != null && explicitNpcNames.Count > 0)
            {
                for (int i = 0; i < explicitNpcNames.Count; i++)
                {
                    string q = (explicitNpcNames[i] ?? "").Trim();
                    if (string.IsNullOrEmpty(q)) continue;
                    NPC matched = FindNpcByNameQuery(allAlive, q);
                    if (matched != null && addedTypes.Add(matched.type))
                        result.Add(matched);
                }
                return result;
            }

            // 2. Curated optimal happiness roster for this biome
            GetOptimalNpcSpecs(biomeKey, out NpcPrefSpec[] primary, out NpcPrefSpec[] fallback);

            for (int i = 0; i < primary.Length && result.Count < maxNeeded; i++)
            {
                NPC n = ResolveNpcSpec(primary[i], aliveByType, allAlive);
                if (n != null && !IsNpcLockedToOtherCompletedTown(n.type, biomeKey) && addedTypes.Add(n.type))
                    result.Add(n);
            }

            // 3. Fallback happy neighbors if < maxNeeded (and never steal from another completed town!)
            for (int i = 0; i < fallback.Length && result.Count < maxNeeded; i++)
            {
                NPC n = ResolveNpcSpec(fallback[i], aliveByType, allAlive);
                if (n != null && !IsNpcLockedToOtherCompletedTown(n.type, biomeKey) && addedTypes.Add(n.type))
                    result.Add(n);
            }

            // 4. If still fewer than 2 residents (needed for Pylon), bring in any unassigned alive town NPC (preferring vendors!)
            if (result.Count < Math.Min(2, maxNeeded))
            {
                for (int i = 0; i < allAlive.Count && result.Count < Math.Min(2, maxNeeded); i++)
                {
                    NPC n = allAlive[i];
                    if (addedTypes.Contains(n.type) || IsNpcLockedToOtherCompletedTown(n.type, biomeKey))
                        continue;
                    if (!IsTownShopkeeper(n))
                        continue;
                    if (addedTypes.Add(n.type))
                        result.Add(n);
                }
                for (int i = 0; i < allAlive.Count && result.Count < Math.Min(2, maxNeeded); i++)
                {
                    NPC n = allAlive[i];
                    if (addedTypes.Contains(n.type) || IsNpcLockedToOtherCompletedTown(n.type, biomeKey))
                        continue;
                    if (addedTypes.Add(n.type))
                        result.Add(n);
                }
            }

            return result;
        }

        private static void GetOptimalNpcSpecs(string biomeKey, out NpcPrefSpec[] primary, out NpcPrefSpec[] fallback)
        {
            if (biomeKey == "Cavern")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.GoblinTinkerer),
                    NpcPrefSpec.Vanilla(NPCID.Mechanic),
                    NpcPrefSpec.Vanilla(NPCID.DyeTrader)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Demolitionist),
                    NpcPrefSpec.Vanilla(NPCID.DD2Bartender),
                    NpcPrefSpec.Vanilla(NPCID.Clothier)
                };
                return;
            }
            if (biomeKey == "Snow")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Modded("AlchemistNPCLite", "Tinkerer"),
                    NpcPrefSpec.Modded("AlchemistNPCLite", "Operator")
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Mechanic),
                    NpcPrefSpec.Vanilla(NPCID.GoblinTinkerer),
                    NpcPrefSpec.Vanilla(NPCID.Cyborg),
                    NpcPrefSpec.Vanilla(NPCID.Steampunker),
                    NpcPrefSpec.Vanilla(NPCID.TaxCollector)
                };
                return;
            }
            if (biomeKey == "Jungle")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Dryad),
                    NpcPrefSpec.Vanilla(NPCID.WitchDoctor),
                    NpcPrefSpec.Vanilla(NPCID.Painter)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Guide),
                    NpcPrefSpec.Vanilla(NPCID.BestiaryGirl)
                };
                return;
            }
            if (biomeKey == "Desert")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.ArmsDealer),
                    NpcPrefSpec.Vanilla(NPCID.Nurse)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.DyeTrader),
                    NpcPrefSpec.Vanilla(NPCID.Steampunker)
                };
                return;
            }
            if (biomeKey == "Forest")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Modded("AlchemistNPCLite", "Jeweler"),
                    NpcPrefSpec.Vanilla(NPCID.Merchant),
                    NpcPrefSpec.Vanilla(NPCID.BestiaryGirl)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Golfer),
                    NpcPrefSpec.Vanilla(NPCID.Guide)
                };
                return;
            }
            if (biomeKey == "Ocean")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Modded("Fargowiltas", "Abominationn"),
                    NpcPrefSpec.Modded("Fargowiltas", "Mutant"),
                    NpcPrefSpec.Modded("Fargowiltas", "Deviantt")
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Angler),
                    NpcPrefSpec.Vanilla(NPCID.Stylist),
                    NpcPrefSpec.Vanilla(NPCID.Pirate),
                    NpcPrefSpec.Vanilla(NPCID.PartyGirl),
                    NpcPrefSpec.Vanilla(NPCID.BestiaryGirl)
                };
                return;
            }
            if (biomeKey == "Hallow")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.PartyGirl),
                    NpcPrefSpec.Modded("AlchemistNPCLite", "Musician"),
                    NpcPrefSpec.Vanilla(NPCID.Wizard)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Nurse),
                    NpcPrefSpec.Vanilla(NPCID.DD2Bartender)
                };
                return;
            }

            // Mushroom
            primary = new NpcPrefSpec[]
            {
                NpcPrefSpec.Vanilla(NPCID.Truffle),
                NpcPrefSpec.Vanilla(NPCID.Guide)
            };
            fallback = new NpcPrefSpec[]
            {
                NpcPrefSpec.Vanilla(NPCID.Demolitionist),
                NpcPrefSpec.Vanilla(NPCID.DD2Bartender),
                NpcPrefSpec.Vanilla(NPCID.Dryad)
            };
        }

        private static NPC ResolveNpcSpec(NpcPrefSpec spec, Dictionary<int, NPC> aliveByType, List<NPC> allAlive)
        {
            if (spec == null)
                return null;

            if (spec.VanillaType > 0)
                return aliveByType.TryGetValue(spec.VanillaType, out NPC v) ? v : null;

            try
            {
                if (!string.IsNullOrEmpty(spec.ModName) && !string.IsNullOrEmpty(spec.ModNpcName) &&
                    ModLoader.TryGetMod(spec.ModName, out Mod mod) &&
                    mod.TryFind<ModNPC>(spec.ModNpcName, out ModNPC modNpc))
                {
                    if (aliveByType.TryGetValue(modNpc.Type, out NPC mn))
                        return mn;
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(spec.FallbackDisplayName))
                return FindNpcByNameQuery(allAlive, spec.FallbackDisplayName);

            return null;
        }

        private static NPC FindNpcByNameQuery(List<NPC> allAlive, string query)
        {
            string q = query.Trim();
            NPC partial = null;
            for (int i = 0; i < allAlive.Count; i++)
            {
                NPC n = allAlive[i];
                string typeName = Lang.GetNPCNameValue(n.type) ?? "";
                string modName = n.ModNPC != null ? (n.ModNPC.Name ?? "") : "";
                string given = n.GivenName ?? "";

                if (string.Equals(typeName, q, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(modName, q, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(given, q, StringComparison.OrdinalIgnoreCase))
                {
                    return n;
                }
                if (partial == null &&
                    (typeName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     modName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    partial = n;
                }
            }
            return partial;
        }

        private static bool IsNpcLockedToOtherCompletedTown(int npcType, string currentBiomeKey)
        {
            if (GuildWorldData.Instance == null)
                return false;
            var towns = GuildWorldData.Instance.BuiltTowns;
            for (int i = 0; i < towns.Count; i++)
            {
                BuiltTownRecord t = towns[i];
                if (t == null || !t.Completed)
                    continue;
                if (string.Equals(t.BiomeKey, currentBiomeKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (t.AssignedNpcTypes.Contains(npcType))
                    return true;
            }
            return false;
        }

        private static bool IsTownShopkeeper(NPC npc)
        {
            if (npc == null || !npc.active || !npc.isLikeATownNPC || NPCID.Sets.IsTownPet[npc.type])
                return false;
            if (npc.type == NPCID.Guide || npc.type == NPCID.Angler || npc.type == NPCID.Nurse ||
                npc.type == NPCID.TaxCollector || npc.type == NPCID.OldMan)
            {
                return false;
            }
            return true;
        }

        public bool TryInstallTownPylon(Player owner, string biomeKey)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;

            string key = NormalizeBiomeKey(biomeKey);
            if (string.IsNullOrEmpty(key) || GuildWorldData.Instance == null)
                return false;

            BuiltTownRecord town = GuildWorldData.Instance.FindTown(key);
            if (town == null || !town.Completed)
                return false;

            BiomePalette pal = CreateBasePalette(key);
            int topLeftX = town.PylonX;
            int topLeftY = town.PylonY;
            if (!WorldGen.InWorld(topLeftX, topLeftY, 20))
                return false;

            // Already placed at this exact town porch?
            Tile existing = Framing.GetTileSafely(topLeftX, topLeftY);
            if (existing.HasTile && existing.TileType == TileID.TeleportationPylon)
            {
                if (TETeleportationPylon.Find(topLeftX, topLeftY) < 0)
                    TETeleportationPylon.Place(topLeftX, topLeftY);
                if (Main.PylonSystem != null)
                    Main.PylonSystem.RequestImmediateUpdate();
                town.PylonPlaced = true;
                return true;
            }

            // Terraria only allows 1 pylon per biome type across the world
            if (Main.PylonSystem != null && Main.PylonSystem.HasPylonOfType(pal.PylonType))
                return false;

            Point16 pylonPos = new Point16(topLeftX + 1, topLeftY + 2);

            // Ensure at least 2 NPCs live & stand at this town so DoesPositionHaveEnoughNPCs(2, pylonPos) passes!
            EnsureTownResidentsPresent(town);
            if (!TeleportPylonsSystem.DoesPositionHaveEnoughNPCs(2, pylonPos))
            {
                RelocateHappyNpcsToTown(owner, key, null);
                EnsureTownResidentsPresent(town);
            }
            if (!TeleportPylonsSystem.DoesPositionHaveEnoughNPCs(2, pylonPos))
                return false;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return false;

            // Pick the happiest alive shopkeeper living in/near this town
            NPC happiestVendor = FindHappiestTownVendor(owner, town);
            if (happiestVendor == null)
                return false;

            // Option A: Already have an unfavorited pylon of this biome in Magic Storage
            Item withdrawnPylon = null;
            bool boughtFromNpc = false;
            long spentCopper = 0L;

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            if (counts.TryGetValue(pal.PylonItemId, out int havePylon) && havePylon > 0)
            {
                withdrawnPylon = MagicStorageBridge.WithdrawExact(heart, pal.PylonItemId, 1, preferUnprefixed: true);
            }

            // Option B: Authentically purchase from the happiest town vendor respecting Kirito's Gold Reserve!
            if (withdrawnPylon == null || withdrawnPylon.IsAir)
            {
                long reserveCopper = (GuildAIConfig.Instance != null ? GuildAIConfig.Instance.GoldReserveForKirito : 25) * 10000L;
                if (!TownShopBridge.TryBuyBiomePylon(owner, heart, happiestVendor, pylonPos, pal.PylonItemId, pal.PylonType, reserveCopper, out spentCopper))
                    return false;
                boughtFromNpc = true;
            }

            // Place the Pylon tile + register live TETeleportationPylon
            bool placed = PlacePylonTileAndEntity(topLeftX, topLeftY, pal);
            if (!placed)
            {
                // Rollback so ZERO gold or pylons are ever lost!
                if (withdrawnPylon != null && !withdrawnPylon.IsAir)
                    MagicStorageBridge.DepositOrDrop(heart, withdrawnPylon, owner);
                else if (boughtFromNpc && spentCopper > 0L)
                    MagicStorageBridge.DepositCopperCoins(heart, spentCopper, owner);
                return false;
            }

            town.PylonPlaced = true;

            try
            {
                Vector2 pWorld = new Vector2((topLeftX + 1.5f) * 16f, (topLeftY + 2f) * 16f);
                SoundEngine.PlaySound(SoundID.Item4, pWorld);
                for (int d = 0; d < 18; d++)
                    Dust.NewDust(new Vector2(topLeftX * 16f, topLeftY * 16f), 48, 64, DustID.MagicMirror);
            }
            catch { }

            if (ShowChatUpdates())
            {
                string src = boughtFromNpc
                    ? ("bought from " + happiestVendor.GivenOrTypeName + " for " + FormatCoins(spentCopper))
                    : "installed from Magic Storage";
                Main.NewText("[Architect] " + key + " Pylon " + src + " and linked to the Pylon Network!", PylonChatColor);
            }

            return true;
        }

        private static void EnsureTownResidentsPresent(BuiltTownRecord town)
        {
            if (town == null)
                return;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active || !n.isLikeATownNPC || NPCID.Sets.IsTownPet[n.type])
                    continue;
                if (n.homeless)
                    continue;

                bool belongs = town.AssignedNpcTypes.Contains(n.type) ||
                               (Math.Abs(n.homeTileX - (town.OriginX + 12)) <= 24 && Math.Abs(n.homeTileY - town.OriginY) <= 20);
                if (!belongs)
                    continue;

                Vector2 homeWorld = new Vector2(n.homeTileX * 16f, (n.homeTileY - 3) * 16f);
                if (Vector2.Distance(n.position, homeWorld) > 18f * 16f)
                {
                    n.position = homeWorld;
                    n.velocity = Vector2.Zero;
                }
            }
        }

        private static NPC FindHappiestTownVendor(Player owner, BuiltTownRecord town)
        {
            NPC best = null;
            double bestPrice = double.MaxValue;

            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (!IsTownShopkeeper(n))
                    continue;

                bool nearTown = town.AssignedNpcTypes.Contains(n.type) ||
                                (!n.homeless && Math.Abs(n.homeTileX - (town.OriginX + 12)) <= 32 && Math.Abs(n.homeTileY - town.OriginY) <= 24) ||
                                (Math.Abs((int)(n.Center.X / 16f) - (town.OriginX + 12)) <= 36 && Math.Abs((int)(n.Center.Y / 16f) - town.OriginY) <= 28);
                if (!nearTown)
                    continue;

                ShoppingSettings settings = TownShopBridge.EvaluateNpcHappinessAtHome(n, owner);
                if (settings.PriceAdjustment < bestPrice)
                {
                    bestPrice = settings.PriceAdjustment;
                    best = n;
                }
            }
            return best;
        }

        private static bool PlacePylonTileAndEntity(int topLeftX, int topLeftY, BiomePalette pal)
        {
            try
            {
                // Ensure 3 solid porch floor tiles underneath (y = topLeftY + 4)
                for (int dx = 0; dx < 3; dx++)
                {
                    int fx = topLeftX + dx;
                    int fy = topLeftY + 4;
                    Tile ft = Framing.GetTileSafely(fx, fy);
                    if (!ft.HasTile || !Main.tileSolid[ft.TileType] || Main.tileSolidTop[ft.TileType])
                    {
                        WorldGen.PlaceTile(fx, fy, pal.BlockTile, true, true, -1, 0);
                        WorldGen.SquareTileFrame(fx, fy, true);
                    }
                }

                // Clear any stray non-protected tiles inside the 3x4 Pylon area
                for (int dx = 0; dx < 3; dx++)
                {
                    for (int dy = 0; dy < 4; dy++)
                    {
                        int px = topLeftX + dx;
                        int py = topLeftY + dy;
                        if (TileEntity.ByPosition.ContainsKey(new Point16(px, py)))
                            return false;
                        Tile pt = Framing.GetTileSafely(px, py);
                        if (pt.HasTile)
                        {
                            if (TileID.Sets.BasicChest[pt.TileType] || Main.tileContainer[pt.TileType])
                                return false;
                            WorldGen.KillTile(px, py, false, false, true);
                        }
                    }
                }

                // Place 3x4 Teleportation Pylon via exact origin (topLeftX + 1, topLeftY + 3)
                WorldGen.PlaceObject(topLeftX + 1, topLeftY + 3, TileID.TeleportationPylon, false, pal.PylonStyle);

                Tile check = Framing.GetTileSafely(topLeftX, topLeftY);
                if (!check.HasTile || check.TileType != TileID.TeleportationPylon)
                    return false;

                // Register live TETeleportationPylon so Main.PylonSystem sees it immediately!
                if (TETeleportationPylon.Find(topLeftX, topLeftY) < 0)
                    TETeleportationPylon.Place(topLeftX, topLeftY);
                if (Main.PylonSystem != null)
                    Main.PylonSystem.RequestImmediateUpdate();

                return true;
            }
            catch
            {
                return false;
            }
        }

        // =========================================================================
        // 5. CONTINUOUS EXPERT LAVA-SLIME-PROOF WoF HELLBRIDGE & SURFACE ARENA
        // =========================================================================

        public bool QueueBuildHellbridge(Player owner, string assigneeName = "", int lengthTiles = 1400)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (activeProject != null)
                return false;

            GuildMember builder = PickBuilderMember(owner, assigneeName, preferFortifier: true);
            if (builder == null)
                return false;

            GuildWorldData data = GuildWorldData.Instance;
            int defaultStartX = Math.Max(120, Main.maxTilesX / 2 - 700);
            int startX = (data != null && data.HellbridgeLastX >= 110 && data.HellbridgeLastX < Main.maxTilesX - 130)
                ? data.HellbridgeLastX
                : defaultStartX;

            int clampedLen = Math.Clamp(lengthTiles, 50, 2400);
            int endX = Math.Min(Main.maxTilesX - 110, startX + clampedLen);
            if (endX - startX < 20)
            {
                if (data != null) data.HellbridgeDone = true;
                return false;
            }

            int bridgeY = (data != null && data.HellbridgeY >= Main.maxTilesY - 190 && data.HellbridgeY <= Main.maxTilesY - 75)
                ? data.HellbridgeY
                : PickSafeHellbridgeY(startX, Math.Min(endX, startX + 240));

            if (data != null)
            {
                data.HellbridgeY = bridgeY;
                if (data.HellbridgeLastX < startX)
                    data.HellbridgeLastX = startX;
            }

            // Consume real StoneBlock / AshBlock + Torches + optional Campfires from Magic Storage
            int bridgeTileType = TileID.Ash;
            int campfiresReserved = 0;
            int blocksConsumed = 0;
            int torchesConsumed = 0;
            var reservedBuffs = new Dictionary<int, int>();

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    int ashAvail = counts.TryGetValue(ItemID.AshBlock, out int av) ? av : 0;
                    int stoneAvail = counts.TryGetValue(ItemID.StoneBlock, out int sv) ? sv : 0;
                    int blockNeed = Math.Min(endX - startX, 500);

                    if (stoneAvail >= ashAvail && stoneAvail > 0)
                    {
                        bridgeTileType = TileID.Stone;
                        Item w = MagicStorageBridge.WithdrawExact(heart, ItemID.StoneBlock, Math.Min(stoneAvail, blockNeed), preferUnprefixed: true);
                        if (w != null && !w.IsAir) blocksConsumed = w.stack;
                    }
                    else if (ashAvail > 0)
                    {
                        bridgeTileType = TileID.Ash;
                        Item w = MagicStorageBridge.WithdrawExact(heart, ItemID.AshBlock, Math.Min(ashAvail, blockNeed), preferUnprefixed: true);
                        if (w != null && !w.IsAir) blocksConsumed = w.stack;
                    }

                    int torchNeed = Math.Max(1, (endX - startX) / 20);
                    if (counts.TryGetValue(ItemID.Torch, out int tv) && tv > 0)
                    {
                        Item wt = MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, Math.Min(tv, torchNeed), preferUnprefixed: true);
                        if (wt != null && !wt.IsAir) torchesConsumed = wt.stack;
                    }

                    int campNeed = Math.Max(1, (endX - startX) / 90);
                    if (counts.TryGetValue(ItemID.Campfire, out int cv) && cv > 0)
                    {
                        Item wc = MagicStorageBridge.WithdrawExact(heart, ItemID.Campfire, Math.Min(cv, campNeed), preferUnprefixed: true);
                        if (wc != null && !wc.IsAir)
                        {
                            campfiresReserved = wc.stack;
                            reservedBuffs[ItemID.Campfire] = wc.stack;
                        }
                    }
                }
            }
            catch { }

            var actions = new List<BuildAction>((endX - startX) * 3);
            int campfiresScheduled = 0;

            for (int x = startX; x <= endX; x++)
            {
                int rel = x - startX;
                bool isDrainGap = (rel % 24 == 23); // Expert Lava-Slime-proof 1-tile lava drain gap every 24 tiles!

                // Clear 6 tiles of headroom (skipping Hellforges, Shadow Chests, TileEntities, unbreakable tiles!)
                for (int dy = -6; dy <= -1; dy++)
                {
                    int cy = bridgeY + dy;
                    Tile t = Framing.GetTileSafely(x, cy);
                    if (t.HasTile && !IsTileProtectedAtRuntime(x, cy, false))
                        actions.Add(MakeAction(BuildOp.ClearTile, "Headroom", x, cy, 0, 0, 0));
                }

                // Floor line at bridgeY
                if (!IsTileProtectedAtRuntime(x, bridgeY, false))
                {
                    if (isDrainGap)
                    {
                        Tile ft = Framing.GetTileSafely(x, bridgeY);
                        if (ft.HasTile)
                            actions.Add(MakeAction(BuildOp.ClearTile, "Drain Gap", x, bridgeY, 0, 0, 0));
                    }
                    else
                    {
                        Tile ft = Framing.GetTileSafely(x, bridgeY);
                        if (!ft.HasTile || !Main.tileSolid[ft.TileType] || Main.tileSolidTop[ft.TileType])
                            actions.Add(MakeAction(BuildOp.PlaceTile, "Bridge", x, bridgeY, bridgeTileType, 0, 0));
                    }
                }

                // Torch every 20 tiles (on a safe solid segment)
                if (!isDrainGap && rel % 20 == 10 && !IsTileProtectedAtRuntime(x, bridgeY - 1, false))
                {
                    actions.Add(MakeAction(BuildOp.PlaceWall, "Lighting", x, bridgeY - 1, WallID.GrayBrick, 0, 0));
                    actions.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", x, bridgeY - 1, TileID.Torches, 0, 0));
                }

                // Campfire every 90 tiles if stocked in Magic Storage — placed at (x - 2) AFTER all 3 floor columns (x-2, x-1, x) are cleared & built!
                int campLeftX = x - 2;
                int campRel = campLeftX - startX;
                if (campfiresScheduled < campfiresReserved && campRel >= 45 && campRel % 90 == 45 &&
                    (campRel % 24) < 20 && campLeftX >= startX &&
                    !IsTileProtectedAtRuntime(campLeftX, bridgeY - 1, false) &&
                    !IsTileProtectedAtRuntime(campLeftX + 1, bridgeY - 1, false) &&
                    !IsTileProtectedAtRuntime(campLeftX + 2, bridgeY - 1, false))
                {
                    actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", campLeftX, bridgeY - 2, TileID.Campfire, 0, ItemID.Campfire));
                    campfiresScheduled++;
                }
            }

            if (actions.Count == 0)
            {
                if (data != null)
                {
                    data.HellbridgeLastX = endX;
                    if (endX >= Math.Min(Main.maxTilesX - 200, defaultStartX + 1380))
                        data.HellbridgeDone = true;
                }
                return false;
            }

            activeProject = new ActiveBuildProject
            {
                Id = "hellbridge",
                Kind = "hellbridge",
                BiomeKey = "Underworld",
                Title = "WoF Hellbridge (" + (endX - startX) + "t East)",
                AssigneeStableId = builder.StableId,
                AssigneeName = builder.Name,
                AssigneeSlotIndex = builder.SlotIndex,
                OriginX = startX,
                OriginY = bridgeY,
                HellbridgeTargetEndX = endX,
                Actions = actions,
                ActionIndex = 0,
                ExecutedActions = 0,
                ReservedBuffItems = reservedBuffs
            };
            actionTickCounter = 0;

            if (ShowChatUpdates())
            {
                string blockLabel = bridgeTileType == TileID.Stone ? "Stone" : "Ash";
                Main.NewText(
                    "[Architect] " + builder.Name + " is extending the lava-drain WoF Hellbridge (" +
                    (endX - startX) + " tiles East using " + (blocksConsumed > 0 ? (blocksConsumed + " " + blockLabel) : blockLabel) +
                    (torchesConsumed > 0 ? (" + " + torchesConsumed + " Torches") : "") + ")!",
                    BuildChatColor);
            }

            return true;
        }

        private static int PickSafeHellbridgeY(int startX, int sampleEndX)
        {
            int bestY = Main.maxTilesY - 125;
            int bestScore = int.MinValue;

            for (int y = Main.maxTilesY - 145; y <= Main.maxTilesY - 105; y += 4)
            {
                int score = 0;
                for (int x = startX; x <= sampleEndX; x += 8)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    Tile above = Framing.GetTileSafely(x, y - 3);
                    if (t.LiquidAmount > 40 && t.LiquidType == LiquidID.Lava) score -= 8;
                    if (above.LiquidAmount > 40 && above.LiquidType == LiquidID.Lava) score -= 12;
                    if (!t.HasTile && !above.HasTile) score += 3;
                    if (t.HasTile && (t.TileType == TileID.ObsidianBrick || t.TileType == TileID.HellstoneBrick)) score -= 4;
                }
                score -= Math.Abs(y - (Main.maxTilesY - 125));
                if (score > bestScore)
                {
                    bestScore = score;
                    bestY = y;
                }
            }
            return bestY;
        }

        public bool QueueBuildArena(Player owner, string assigneeName = "")
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (activeProject != null)
                return false;

            GuildMember builder = PickBuilderMember(owner, assigneeName, preferFortifier: true);
            if (builder == null)
                return false;

            WorldBiomeLocator.EnsureScanned();

            if (!TryFindSafeArenaOrigin(out int x0, out int tier0Y))
                return false;

            int tier1Y = tier0Y - ArenaTierSpacing;
            int tier2Y = tier0Y - ArenaTierSpacing * 2;
            int[] tiers = new int[] { tier0Y, tier1Y, tier2Y };

            // Withdraw real platforms/wood/torches + unfavorited buff stations from Magic Storage
            int platConsumed = 0;
            int torchConsumed = 0;
            var reservedBuffs = new Dictionary<int, int>();

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    int needPlat = ArenaWidth * 3;
                    if (counts.TryGetValue(ItemID.WoodPlatform, out int pv) && pv > 0)
                    {
                        Item wp = MagicStorageBridge.WithdrawExact(heart, ItemID.WoodPlatform, Math.Min(pv, needPlat), preferUnprefixed: true);
                        if (wp != null && !wp.IsAir) platConsumed += wp.stack;
                    }
                    if (platConsumed < needPlat && counts.TryGetValue(ItemID.Wood, out int wv) && wv > 0)
                    {
                        int woodNeed = (needPlat - platConsumed + 1) / 2;
                        Item ww = MagicStorageBridge.WithdrawExact(heart, ItemID.Wood, Math.Min(wv, woodNeed), preferUnprefixed: true);
                        if (ww != null && !ww.IsAir) platConsumed += ww.stack * 2;
                    }
                    if (counts.TryGetValue(ItemID.Torch, out int tv) && tv > 0)
                    {
                        Item wt = MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, Math.Min(tv, 24), preferUnprefixed: true);
                        if (wt != null && !wt.IsAir) torchConsumed = wt.stack;
                    }

                    WithdrawBuffStation(heart, counts, ItemID.Campfire, 3, reservedBuffs);
                    WithdrawBuffStation(heart, counts, ItemID.HeartLantern, 3, reservedBuffs);
                    WithdrawBuffStation(heart, counts, ItemID.StarinaBottle, 3, reservedBuffs);
                    WithdrawBuffStation(heart, counts, ItemID.Sunflower, 3, reservedBuffs);
                    WithdrawBuffStation(heart, counts, ItemID.CatBast, 2, reservedBuffs);
                }
            }
            catch { }

            var actions = new List<BuildAction>(640);

            // 3 horizontal platform tiers (150 tiles wide, spaced 14 tiles vertically)
            for (int ti = 0; ti < tiers.Length; ti++)
            {
                int ty = tiers[ti];
                string phase = "Tier " + (ti + 1);
                for (int dx = 0; dx < ArenaWidth; dx++)
                {
                    int tx = x0 + dx;
                    if (IsTileProtectedAtRuntime(tx, ty, false))
                        continue;

                    Tile existing = Framing.GetTileSafely(tx, ty);
                    if (existing.HasTile && existing.TileType != TileID.Platforms)
                        actions.Add(MakeAction(BuildOp.ClearTile, phase, tx, ty, 0, 0, 0));

                    actions.Add(MakeAction(BuildOp.PlaceTile, phase, tx, ty, TileID.Platforms, 0, 0));

                    // Torches every 20 tiles on tiers 1 and 2 (at 10,30,50,70,90,110,130 — cleanly clear of buff station offsets!)
                    if (ti < 2 && dx >= 10 && dx <= ArenaWidth - 10 && dx % 20 == 10 && !IsTileProtectedAtRuntime(tx, ty - 1, false))
                    {
                        actions.Add(MakeAction(BuildOp.PlaceWall, "Lighting", tx, ty - 1, WallID.Wood, 0, 0));
                        actions.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", tx, ty - 1, TileID.Torches, 0, 0));
                    }
                }
            }

            // Place withdrawn Arena Buff Stations cleanly!
            int[] stationOffsets = new int[] { 75, 35, 115 };

            // Campfires (3x2 on solid 3-tile pads on Tier 1)
            int camps = reservedBuffs.TryGetValue(ItemID.Campfire, out int cc) ? cc : 0;
            for (int i = 0; i < camps && i < stationOffsets.Length; i++)
            {
                int sx = x0 + stationOffsets[i] - 1;
                for (int b = 0; b < 3; b++)
                    actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx + b, tier0Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", sx, tier0Y - 2, TileID.Campfire, 0, ItemID.Campfire));
            }

            // Heart Lanterns (1x2 hanging under solid WoodBlock on Tier 2)
            int hearts = reservedBuffs.TryGetValue(ItemID.HeartLantern, out int hc) ? hc : 0;
            for (int i = 0; i < hearts && i < stationOffsets.Length; i++)
            {
                int sx = x0 + stationOffsets[i] - 4;
                actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx, tier1Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", sx, tier1Y + 1, TileID.HangingLanterns, 9, ItemID.HeartLantern));
            }

            // Star in a Bottles (1x2 hanging under solid WoodBlock on Tier 2)
            int stars = reservedBuffs.TryGetValue(ItemID.StarinaBottle, out int sc) ? sc : 0;
            for (int i = 0; i < stars && i < stationOffsets.Length; i++)
            {
                int sx = x0 + stationOffsets[i] + 4;
                actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx, tier1Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", sx, tier1Y + 1, TileID.HangingLanterns, 7, ItemID.StarinaBottle));
            }

            // Bast Statues (2x3 on solid 2-tile pads on Tier 2)
            int basts = reservedBuffs.TryGetValue(ItemID.CatBast, out int bc) ? bc : 0;
            int[] bastOffsets = new int[] { 55, 95 };
            for (int i = 0; i < basts && i < bastOffsets.Length; i++)
            {
                int sx = x0 + bastOffsets[i];
                actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx, tier1Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx + 1, tier1Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", sx, tier1Y - 3, TileID.CatBast, 0, ItemID.CatBast));
            }

            // Sunflowers (2x4 on natural grass beneath the arena!)
            int flowers = reservedBuffs.TryGetValue(ItemID.Sunflower, out int fc) ? fc : 0;
            for (int i = 0; i < flowers && i < stationOffsets.Length; i++)
            {
                if (TryFindGrassSpot(x0 + stationOffsets[i], 14, out int gx, out int gy))
                    actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", gx, gy - 4, TileID.Sunflower, 0, ItemID.Sunflower));
            }

            activeProject = new ActiveBuildProject
            {
                Id = "surface_arena",
                Kind = "surface_arena",
                BiomeKey = "Forest",
                Title = "Surface 3-Tier Boss Arena",
                AssigneeStableId = builder.StableId,
                AssigneeName = builder.Name,
                AssigneeSlotIndex = builder.SlotIndex,
                OriginX = x0 + ArenaWidth / 2,
                OriginY = tier0Y,
                Actions = actions,
                ActionIndex = 0,
                ExecutedActions = 0,
                ReservedBuffItems = reservedBuffs
            };
            actionTickCounter = 0;

            if (ShowChatUpdates())
            {
                Main.NewText(
                    "[Architect] " + builder.Name + " is building the 150-tile 3-tier Surface Boss Arena (" +
                    (platConsumed > 0 ? (platConsumed + " Platforms") : "Wood Platforms") +
                    (torchConsumed > 0 ? (" + " + torchConsumed + " Torches") : "") + ")!",
                    BuildChatColor);
            }

            return true;
        }

        private bool TryFindSafeArenaOrigin(out int x0, out int tier0Y)
        {
            x0 = 0;
            tier0Y = 0;

            int spawnX = Main.spawnTileX;
            int minWorldX = 430;
            int maxWorldX = Main.maxTilesX - 430 - ArenaWidth;
            if (maxWorldX <= minWorldX)
                return false;

            // Search outward from spawn (outside 125-tile base bubble!), trying strict flatness <= 7 first, then <= 16
            int[] deltaPasses = new int[] { 7, 16 };
            for (int p = 0; p < deltaPasses.Length; p++)
            {
                int maxDelta = deltaPasses[p];
                for (int dist = 160; dist <= Main.maxTilesX / 2; dist += 40)
                {
                    for (int dir = -1; dir <= 1; dir += 2)
                    {
                        int candX0 = spawnX + dir * dist - (ArenaWidth / 2);
                        if (candX0 < minWorldX || candX0 > maxWorldX)
                            continue;

                        int minSurfY = int.MaxValue;
                        for (int x = candX0; x <= candX0 + ArenaWidth; x += 3)
                        {
                            int sy = WorldBiomeLocator.FindSurfaceY(x);
                            if (sy < minSurfY) minSurfY = sy;
                        }
                        int candTier0Y = Math.Max(95, minSurfY - 4);
                        int boxY0 = candTier0Y - ArenaTierSpacing * 2 - 4;
                        int boxH = ArenaTierSpacing * 2 + 8;

                        if (!IsSiteSafeInternal(candX0, boxY0, ArenaWidth, boxH, false, maxDelta, ""))
                            continue;

                        x0 = candX0;
                        tier0Y = candTier0Y;
                        return true;
                    }
                }
            }
            return false;
        }

        private static void WithdrawBuffStation(TileEntity heart, Dictionary<int, int> counts, int itemId, int maxQty, Dictionary<int, int> reserved)
        {
            if (counts.TryGetValue(itemId, out int avail) && avail > 0)
            {
                Item w = MagicStorageBridge.WithdrawExact(heart, itemId, Math.Min(avail, maxQty), preferUnprefixed: true);
                if (w != null && !w.IsAir && w.stack > 0)
                    reserved[itemId] = w.stack;
            }
        }

        private static bool TryFindGrassSpot(int centerX, int radius, out int grassX, out int grassY)
        {
            grassX = 0;
            grassY = 0;
            for (int dx = 0; dx <= radius; dx++)
            {
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int tx = Math.Clamp(centerX + dx * sign, 60, Main.maxTilesX - 62);
                    int sy = WorldBiomeLocator.FindSurfaceY(tx) + 3;
                    for (int dy = -2; dy <= 5; dy++)
                    {
                        int gy = sy + dy;
                        if (!WorldGen.InWorld(tx, gy, 45)) continue;
                        Tile t0 = Framing.GetTileSafely(tx, gy);
                        Tile t1 = Framing.GetTileSafely(tx + 1, gy);
                        if (t0.HasTile && t1.HasTile &&
                            (t0.TileType == TileID.Grass || t0.TileType == TileID.HallowedGrass) &&
                            (t1.TileType == TileID.Grass || t1.TileType == TileID.HallowedGrass))
                        {
                            bool clear = true;
                            for (int cx = tx; cx <= tx + 1 && clear; cx++)
                                for (int cy = gy - 4; cy <= gy - 1 && clear; cy++)
                                    if (Framing.GetTileSafely(cx, cy).HasTile) clear = false;
                            if (clear)
                            {
                                grassX = tx;
                                grassY = gy;
                                return true;
                            }
                        }
                    }
                    if (dx == 0) break;
                }
            }
            return false;
        }

        // =========================================================================
        // 6. CONTINUOUS AUTO-BUILD SELECTOR
        // =========================================================================

        public bool TryStartNextAutoBuild(Player owner)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (HasActiveProject || FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            if (GuildAIConfig.Instance != null && !GuildAIConfig.Instance.EnableLivingWorldBuilder)
                return false;

            GuildWorldData data = GuildWorldData.Instance;
            if (data == null)
                return false;

            WorldBiomeLocator.EnsureScanned();

            // Priority 1: Missing priority Biome Towns (Cavern -> Snow -> Jungle -> Desert -> Forest -> Ocean -> Hallow -> Mushroom)
            for (int i = 0; i < AutoTownOrder.Length; i++)
            {
                string biome = AutoTownOrder[i];
                if (biome == "Hallow" && !Main.hardMode)
                    continue;
                if (data.HasCompletedTown(biome))
                    continue;
                string cdKey = "town:" + biome;
                if (IsOnCooldown(cdKey))
                    continue;

                int rooms = (biome == "Desert" || biome == "Mushroom") ? 2 : 3;
                if (QueueBuildTown(owner, biome, "", rooms, true))
                    return true;

                SetCooldown(cdKey);
            }

            // Priority 2: Surface Boss Arena if not built
            if (!data.ArenaBuilt && !IsOnCooldown("arena"))
            {
                if (QueueBuildArena(owner, ""))
                    return true;
                SetCooldown("arena");
            }

            // Priority 3: WoF Hellbridge (in 350-tile chunks so the builder doesn't lock forever!)
            if (!Main.hardMode && !data.HellbridgeDone && !IsOnCooldown("hellbridge"))
            {
                if (QueueBuildHellbridge(owner, "", 350))
                    return true;
                SetCooldown("hellbridge");
            }

            // Priority 4: Install missing Pylons on any already-completed town once gold & NPCs allow!
            for (int i = 0; i < data.BuiltTowns.Count; i++)
            {
                BuiltTownRecord town = data.BuiltTowns[i];
                if (town != null && town.Completed && !town.PylonPlaced)
                {
                    if (TryInstallTownPylon(owner, town.BiomeKey))
                        return true;
                }
            }

            return false;
        }

        private bool IsOnCooldown(string key)
        {
            return autoFailCooldownUntil.TryGetValue(key, out uint until) && Main.GameUpdateCount < until;
        }

        private void SetCooldown(string key)
        {
            autoFailCooldownUntil[key] = Main.GameUpdateCount + FailedAutoCooldownTicks;
        }

        // =========================================================================
        // 7. LIVE ACTION EXECUTION, ANIMATION & FINALIZATION
        // =========================================================================

        private static BuildAction MakeAction(BuildOp op, string phase, int x, int y, int typeId, int style, int dir)
        {
            return new BuildAction
            {
                Op = op,
                PhaseName = phase,
                X = x,
                Y = y,
                TypeId = typeId,
                Style = style,
                Direction = dir
            };
        }

        private static bool IsActionNoOp(BuildAction act)
        {
            if (!WorldGen.InWorld(act.X, act.Y, 40))
                return true;

            Tile t = Framing.GetTileSafely(act.X, act.Y);
            if (act.Op == BuildOp.ClearTile)
                return !t.HasTile;
            if (act.Op == BuildOp.PlaceTile)
                return t.HasTile && t.TileType == act.TypeId && act.TypeId != TileID.Platforms;
            if (act.Op == BuildOp.PlaceWall)
                return t.WallType == act.TypeId;
            return false;
        }

        private static bool ExecuteBuildAction(BuildAction act, Player owner, ActiveBuildProject proj)
        {
            bool isTown = proj.Kind == "biome_town";
            if (!WorldGen.InWorld(act.X, act.Y, 40))
                return false;

            try
            {
                if (act.Op == BuildOp.ClearTile)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, isTown))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (!t.HasTile)
                        return false;

                    // Terramate-inspired Falling Sand/Silt/Slush stabilization: solidify ceiling tile above so sand never pours into cleared rooms!
                    if (isTown && WorldGen.InWorld(act.X, act.Y - 1, 42))
                    {
                        Tile above = Framing.GetTileSafely(act.X, act.Y - 1);
                        if (above.HasTile && above.TileType < TileID.Sets.Falling.Length && TileID.Sets.Falling[above.TileType] &&
                            !IsTileProtectedAtRuntime(act.X, act.Y - 1, true))
                        {
                            above.TileType = (above.TileType == TileID.Sand || above.TileType == TileID.HardenedSand)
                                ? TileID.Sandstone
                                : TileID.Stone;
                            WorldGen.SquareTileFrame(act.X, act.Y - 1, true);
                        }
                    }

                    WorldGen.KillTile(act.X, act.Y, false, false, true);
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    return true;
                }

                if (act.Op == BuildOp.PlaceTile)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, isTown))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.HasTile && t.TileType != act.TypeId)
                        WorldGen.KillTile(act.X, act.Y, false, false, true);

                    bool ok = WorldGen.PlaceTile(act.X, act.Y, act.TypeId, true, true, -1, act.Style);
                    if (!ok && act.Style != 0)
                        ok = WorldGen.PlaceTile(act.X, act.Y, act.TypeId, true, true, -1, 0);
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    return ok;
                }

                if (act.Op == BuildOp.PlaceWall)
                {
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.WallType > 0 && Main.wallDungeon[t.WallType])
                        return false;
                    if (t.WallType == act.TypeId)
                        return false;
                    if (t.WallType > 0)
                        WorldGen.KillWall(act.X, act.Y, false);

                    WorldGen.PlaceWall(act.X, act.Y, act.TypeId, true);
                    WorldGen.SquareWallFrame(act.X, act.Y, true);
                    return true;
                }

                if (act.Op == BuildOp.PlaceTorch)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, isTown))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.HasTile)
                        return false;
                    bool ok = WorldGen.PlaceTile(act.X, act.Y, TileID.Torches, true, false, -1, act.Style);
                    if (!ok && act.Style != 0)
                        ok = WorldGen.PlaceTile(act.X, act.Y, TileID.Torches, true, false, -1, 0);
                    return ok;
                }

                if (act.Op == BuildOp.PlaceObject)
                {
                    return TryPlaceObjectAtTopLeft(act.X, act.Y, act.TypeId, act.Style, act.Direction, isTown);
                }

                if (act.Op == BuildOp.PlaceBuffItem)
                {
                    int buffItemId = act.Direction;
                    if (!proj.ReservedBuffItems.TryGetValue(buffItemId, out int rem) || rem <= 0)
                        return false;

                    int createTile = act.TypeId;
                    int placeStyle = act.Style;
                    try
                    {
                        Item sample = new Item();
                        sample.SetDefaults(buffItemId);
                        if (sample.createTile >= 0)
                        {
                            createTile = sample.createTile;
                            placeStyle = sample.placeStyle;
                        }
                    }
                    catch { }

                    bool placed = TryPlaceObjectAtTopLeft(act.X, act.Y, createTile, placeStyle, 1, false);
                    if (placed)
                    {
                        proj.ReservedBuffItems[buffItemId] = rem - 1;
                        return true;
                    }
                    return false;
                }

                if (act.Op == BuildOp.SlopeTile)
                {
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (!t.HasTile || !Main.tileSolid[t.TileType])
                        return false;
                    WorldGen.SlopeTile(act.X, act.Y, act.Direction, true);
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    return true;
                }
            }
            catch { }

            return false;
        }

        private static bool TryPlaceObjectAtTopLeft(int tlX, int tlY, int tileType, int style, int direction, bool allowBlueprintReplace)
        {
            try
            {
                TileObjectData tod = TileObjectData.GetTileData(tileType, style, 0);
                int w = tod != null ? tod.Width : 1;
                int h = tod != null ? tod.Height : 1;
                int ox = tlX + (tod != null ? tod.Origin.X : 0);
                int oy = tlY + (tod != null ? tod.Origin.Y : 0);

                // Protect existing chests / TileEntities across the object's entire footprint
                for (int x = tlX; x < tlX + w; x++)
                {
                    for (int y = tlY; y < tlY + h; y++)
                    {
                        if (IsTileProtectedAtRuntime(x, y, allowBlueprintReplace))
                            return false;
                        Tile t = Framing.GetTileSafely(x, y);
                        if (t.HasTile)
                            WorldGen.KillTile(x, y, false, false, true);
                    }
                }

                if (tileType == TileID.ClosedDoor)
                {
                    // Terraria WorldGen.PlaceDoor expects middle tile y = tlY + 1 (solid at y-2 and y+2)
                    bool okDoor = WorldGen.PlaceDoor(tlX, tlY + 1, TileID.ClosedDoor, style);
                    if (!okDoor)
                        okDoor = WorldGen.PlaceObject(ox, oy, tileType, true, style, 0, -1, direction);
                    if (!okDoor && style != 0)
                        okDoor = WorldGen.PlaceDoor(tlX, tlY + 1, TileID.ClosedDoor, 0);
                    return okDoor;
                }

                bool ok = WorldGen.PlaceObject(ox, oy, tileType, true, style, 0, -1, direction);
                if (!ok && style != 0)
                {
                    int fbType = tileType == TileID.Tables2 ? TileID.Tables : tileType;
                    TileObjectData tod0 = TileObjectData.GetTileData(fbType, 0, 0);
                    int ox0 = tlX + (tod0 != null ? tod0.Origin.X : 0);
                    int oy0 = tlY + (tod0 != null ? tod0.Origin.Y : 0);
                    ok = WorldGen.PlaceObject(ox0, oy0, fbType, true, 0, 0, -1, direction);
                }
                return ok;
            }
            catch
            {
                return false;
            }
        }

        private static void AnimateBuilderSwing(GuildMember builder, Vector2 targetWorld, BuildOp op)
        {
            try
            {
                Player body = builder.Body;
                if (body == null || !body.active)
                    return;

                body.direction = (targetWorld.X >= body.Center.X) ? 1 : -1;
                body.itemAnimationMax = 12;
                body.itemAnimation = 12;

                // Play native dig/place sound & subtle Smoke dust when reasonably close to Kirito
                Player local = Main.LocalPlayer;
                if (local != null && local.active && Vector2.Distance(local.Center, targetWorld) <= 95f * 16f)
                {
                    if (op == BuildOp.SlopeTile)
                        SoundEngine.PlaySound(SoundID.Tink, targetWorld);
                    else
                        SoundEngine.PlaySound(SoundID.Dig, targetWorld);
                    for (int d = 0; d < 2; d++)
                    {
                        Dust dust = Dust.NewDustDirect(targetWorld - new Vector2(8f, 8f), 16, 16, DustID.Smoke, 0f, -0.4f, 120, default(Color), 0.75f);
                        dust.velocity *= 0.35f;
                    }
                }
            }
            catch { }
        }

        private void FinalizeActiveProject(Player owner, GuildMember builder)
        {
            ActiveBuildProject done = activeProject;
            activeProject = null;
            actionTickCounter = 0;

            if (done == null)
                return;

            try
            {
                // Return any buff station items that couldn't be placed back into Magic Storage!
                RefundUnusedBuffItems(done, owner);

                GuildWorldData data = GuildWorldData.Instance;

                if (done.Kind == "biome_town")
                {
                    BuiltTownRecord rec = data != null ? data.FindTown(done.BiomeKey) : null;
                    if (rec != null)
                        rec.Completed = true;

                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Architect] " + done.AssigneeName + " finished building the " + done.Title + "!",
                            BuildChatColor);
                    }

                    RelocateHappyNpcsToTown(owner, done.BiomeKey, null);
                    if (done.PlacePylon)
                        TryInstallTownPylon(owner, done.BiomeKey);
                }
                else if (done.Kind == "hellbridge")
                {
                    if (data != null)
                    {
                        if (done.HellbridgeTargetEndX > data.HellbridgeLastX)
                            data.HellbridgeLastX = done.HellbridgeTargetEndX;

                        int fullTargetX = Math.Min(Main.maxTilesX - 180, Math.Max(120, Main.maxTilesX / 2 - 700) + 1380);
                        if (data.HellbridgeLastX >= fullTargetX)
                            data.HellbridgeDone = true;
                    }

                    if (ShowChatUpdates())
                    {
                        bool finishedAll = data != null && data.HellbridgeDone;
                        Main.NewText(
                            "[Architect] " + done.AssigneeName +
                            (finishedAll
                                ? " completed the full Expert-safe WoF Hellbridge across the Underworld!"
                                : (" finished a WoF Hellbridge stretch (reached X=" + done.HellbridgeTargetEndX + ")!")),
                            BuildChatColor);
                    }
                }
                else if (done.Kind == "surface_arena")
                {
                    if (data != null)
                    {
                        data.ArenaBuilt = true;
                        data.ArenaX = done.OriginX;
                        data.ArenaY = done.OriginY;
                    }

                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Architect] " + done.AssigneeName + " finished the 150-tile 3-tier Surface Boss Arena!",
                            BuildChatColor);
                    }
                }
            }
            catch { }
        }

        private static void RefundUnusedBuffItems(ActiveBuildProject proj, Player owner)
        {
            if (proj == null || proj.ReservedBuffItems == null || proj.ReservedBuffItems.Count == 0)
                return;
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                foreach (var kv in proj.ReservedBuffItems)
                {
                    int qty = kv.Value;
                    if (qty <= 0) continue;
                    Item refund = new Item();
                    refund.SetDefaults(kv.Key);
                    if (refund.IsAir) continue;
                    refund.stack = qty;
                    MagicStorageBridge.DepositOrDrop(heart, refund, owner);
                }
                proj.ReservedBuffItems.Clear();
            }
            catch { }
        }

        // =========================================================================
        // 8. BUILDER MEMBER SELECTION & UTILITIES
        // =========================================================================

        private static GuildMember PickBuilderMember(Player owner, string requestedName, bool preferFortifier)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members == null || members.Count == 0)
                return null;

            // 1. Explicit requested companion name
            if (!string.IsNullOrWhiteSpace(requestedName))
            {
                string q = requestedName.Trim();
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m.Body != null && m.Body.active && !m.Body.dead &&
                        (string.Equals(m.Name, q, StringComparison.OrdinalIgnoreCase) ||
                         m.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)))
                    {
                        return m;
                    }
                }
            }

            // 2. Prefer hobby-matched companion (Asuna = "architect", Alice = "fortifier")
            string primaryHobby = preferFortifier ? "fortifier" : "architect";
            string secondaryHobby = preferFortifier ? "architect" : "fortifier";

            GuildMember fallbackAlive = null;
            GuildMember secondary = null;

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m == null || m.Body == null || !m.Body.active || m.Body.dead)
                    continue;

                if (fallbackAlive == null)
                    fallbackAlive = m;

                MemberRecord rec = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(m) : null;
                string hobby = rec != null ? (rec.HobbyId ?? "") : "";
                if (string.Equals(hobby, primaryHobby, StringComparison.OrdinalIgnoreCase))
                    return m;
                if (secondary == null && string.Equals(hobby, secondaryHobby, StringComparison.OrdinalIgnoreCase))
                    secondary = m;
            }

            return secondary != null ? secondary : fallbackAlive;
        }

        private static GuildMember ResolveAssignedBuilder(Player owner, ActiveBuildProject proj)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members == null || members.Count == 0)
                return null;

            // Match by StableId first
            if (!string.IsNullOrEmpty(proj.AssigneeStableId))
            {
                for (int i = 0; i < members.Count; i++)
                {
                    if (string.Equals(members[i].StableId, proj.AssigneeStableId, StringComparison.OrdinalIgnoreCase))
                        return members[i];
                }
            }

            // Match by Name
            if (!string.IsNullOrEmpty(proj.AssigneeName))
            {
                for (int i = 0; i < members.Count; i++)
                {
                    if (string.Equals(members[i].Name, proj.AssigneeName, StringComparison.OrdinalIgnoreCase))
                        return members[i];
                }
            }

            // If original assignee was dismissed, hand off seamlessly to next available builder
            GuildMember replacement = PickBuilderMember(owner, "", proj.Kind != "biome_town");
            if (replacement != null)
            {
                proj.AssigneeStableId = replacement.StableId;
                proj.AssigneeName = replacement.Name;
            }
            return replacement;
        }

        private static bool ShowChatUpdates()
        {
            var cfg = GuildAIConfig.Instance;
            return cfg == null || cfg.ShowGuildChatUpdates;
        }

        private static string FormatCoins(long copper)
        {
            long plat = copper / 1000000L; copper %= 1000000L;
            long gold = copper / 10000L; copper %= 10000L;
            long silv = copper / 100L; copper %= 100L;
            var parts = new List<string>();
            if (plat > 0) parts.Add(plat + "p");
            if (gold > 0) parts.Add(gold + "g");
            if (silv > 0) parts.Add(silv + "s");
            if (parts.Count == 0 || copper > 0) parts.Add(copper + "c");
            return string.Join(" ", parts);
        }
    }
}
