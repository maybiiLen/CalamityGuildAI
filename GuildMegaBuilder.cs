using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace CalamityGuildAI20
{
    /// <summary>
    /// Monumental Khaios-Style Home Base Megabuild Architect (v5.2.0):
    /// 1. Grand Aincrad Imperial Castle (144x62, ~8,500 actions) — 3-Tower Gothic Citadel with Stained-Glass
    ///    Cathedral Throne Hall, Courtyard Water Fountain, Actuated Portcullis Archway, 40x11 Marble Magic Storage
    ///    & Artisan Cathedral Vault, Subterranean Vaulted Undercroft, and 10 Royal NPC Suites!
    /// 2. Imperial Roman Colosseum Boss Arena (184x54, ~6,500 actions) — Replaces plain Spawn platforms right above
    ///    Spawn (strictly shielding Magic Storage, Chests & Boss Relics!) with curved multi-story Sandstone/Marble
    ///    Roman Arches, Actuated walk-through Triumphal Pillars, Spectator Galleries, Rooftop Flame Braziers, and
    ///    4 full-width buffed Boss Combat Platform Tiers + Honey Dip Pools!
    /// 3. Celestial Astronomy Observatory & Wizard Spire (92x66, ~4,200 actions) — Floating Cloud & Sunplate Island
    ///    high above Base with Cascading Sky-Waterfalls, 36-tile Pixel-Circle Glass Dome, Giant Gold/Meteorite
    ///    Telescope angled toward space, and 4 Wizard/Touhou Scholar Suites!
    /// 4. Grand Crystal Botanical Conservatory (104x36, ~3,800 actions) — Triple-Arch Victorian Glass Dome Palace
    ///    with Iron-Fence Trusses, 160+ Herb Planter Boxes, Central Marble Fountain, and 4 Garden Pavilion Suites!
    /// </summary>
    public class GuildMegaBuilder : ModSystem
    {
        public static GuildMegaBuilder Instance { get; private set; }

        private static readonly Color MegaChatColor = new Color(255, 224, 130);

        public const int CastleWidth = 144;        // dx = 0..143
        public const int CastleHeight = 62;        // dy = -61..0 (plus 12-tile vaulted undercroft below!)
        public const int ColosseumWidth = 184;     // dx = 0..183
        public const int ColosseumHeight = 54;     // dy = -53..0
        public const int ObservatoryWidth = 92;    // dx = 0..91
        public const int ObservatoryHeight = 66;   // dy = -56..+10
        public const int ConservatoryWidth = 104;  // dx = 0..103
        public const int ConservatoryHeight = 36;  // dy = -35..0
        public const int TreeHotelWidth = 112;     // dx = 0..111 (Giant Yggdrasil World-Tree House Hotel — 14 Cozy NPC Suites!)
        public const int TreeHotelHeight = 86;     // dy = -85..0

        private const int MagicStorageShield = 12;

        public bool ImperialCastleBuilt { get; private set; }
        public bool RomanColosseumBuilt { get; private set; }
        public bool CelestialObservatoryBuilt { get; private set; }
        public bool CrystalConservatoryBuilt { get; private set; }
        public bool YggdrasilTreeHotelBuilt { get; private set; }
        public bool CastleEntryBlended { get; private set; }
        public bool ObservatoryLitAndRail { get; private set; }
        public bool OutOfPlaceBoxesCleaned { get; private set; }

        public Rectangle CastleBounds { get; private set; } = Rectangle.Empty;
        public Rectangle ColosseumBounds { get; private set; } = Rectangle.Empty;
        public Rectangle ObservatoryBounds { get; private set; } = Rectangle.Empty;
        public Rectangle ConservatoryBounds { get; private set; } = Rectangle.Empty;
        public Rectangle TreeHotelBounds { get; private set; } = Rectangle.Empty;

        private readonly Dictionary<string, uint> failCooldownUntil = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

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
            ImperialCastleBuilt = false;
            RomanColosseumBuilt = false;
            CelestialObservatoryBuilt = false;
            CrystalConservatoryBuilt = false;
            YggdrasilTreeHotelBuilt = false;
            CastleEntryBlended = false;
            ObservatoryLitAndRail = false;
            OutOfPlaceBoxesCleaned = false;
            CastleBounds = Rectangle.Empty;
            ColosseumBounds = Rectangle.Empty;
            ObservatoryBounds = Rectangle.Empty;
            ConservatoryBounds = Rectangle.Empty;
            TreeHotelBounds = Rectangle.Empty;
            failCooldownUntil.Clear();
        }

        public bool IsInsideAnyMegaStructure(int x, int y, int pad = 3)
        {
            return ContainsPad(CastleBounds, x, y, pad) ||
                   ContainsPad(ColosseumBounds, x, y, pad) ||
                   ContainsPad(ObservatoryBounds, x, y, pad) ||
                   ContainsPad(ConservatoryBounds, x, y, pad) ||
                   ContainsPad(TreeHotelBounds, x, y, pad) ||
                   (GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.IsInsideAnyCapital(x, y, pad));
        }

        private static bool ContainsPad(Rectangle r, int x, int y, int pad)
        {
            return r.Width > 0 && x >= r.X - pad && x <= r.Right + pad && y >= r.Y - pad && y <= r.Bottom + pad;
        }

        // =========================================================================
        // CROSS-MOD JSON + TAGCOMPOUND PERSISTENCE
        // =========================================================================

        public override void SaveWorldData(TagCompound tag)
        {
            tag["megaCastle"] = ImperialCastleBuilt;
            tag["megaColosseum"] = RomanColosseumBuilt;
            tag["megaObservatory"] = CelestialObservatoryBuilt;
            tag["megaConservatory"] = CrystalConservatoryBuilt;
            tag["megaTreeHotel"] = YggdrasilTreeHotelBuilt;
            tag["megaCastleBlend"] = CastleEntryBlended;
            tag["megaObsRail"] = ObservatoryLitAndRail;
            tag["megaBoxClean"] = OutOfPlaceBoxesCleaned;
            WriteRect(tag, "mc", CastleBounds);
            WriteRect(tag, "co", ColosseumBounds);
            WriteRect(tag, "ob", ObservatoryBounds);
            WriteRect(tag, "cn", ConservatoryBounds);
            WriteRect(tag, "th", TreeHotelBounds);
            SaveMegaJsonMirror();
        }

        public override void LoadWorldData(TagCompound tag)
        {
            ResetState();
            if (tag != null)
            {
                try
                {
                    if (tag.ContainsKey("megaCastle")) ImperialCastleBuilt = tag.GetBool("megaCastle");
                    if (tag.ContainsKey("megaColosseum")) RomanColosseumBuilt = tag.GetBool("megaColosseum");
                    if (tag.ContainsKey("megaObservatory")) CelestialObservatoryBuilt = tag.GetBool("megaObservatory");
                    if (tag.ContainsKey("megaConservatory")) CrystalConservatoryBuilt = tag.GetBool("megaConservatory");
                    if (tag.ContainsKey("megaTreeHotel")) YggdrasilTreeHotelBuilt = tag.GetBool("megaTreeHotel");
                    if (tag.ContainsKey("megaCastleBlend")) CastleEntryBlended = tag.GetBool("megaCastleBlend");
                    if (tag.ContainsKey("megaObsRail")) ObservatoryLitAndRail = tag.GetBool("megaObsRail");
                    if (tag.ContainsKey("megaBoxClean")) OutOfPlaceBoxesCleaned = tag.GetBool("megaBoxClean");
                    CastleBounds = ReadRect(tag, "mc");
                    ColosseumBounds = ReadRect(tag, "co");
                    ObservatoryBounds = ReadRect(tag, "ob");
                    ConservatoryBounds = ReadRect(tag, "cn");
                    TreeHotelBounds = ReadRect(tag, "th");
                }
                catch { }
            }

            if (!ImperialCastleBuilt && !RomanColosseumBuilt && !CelestialObservatoryBuilt && !CrystalConservatoryBuilt && !YggdrasilTreeHotelBuilt)
                TryLoadMegaJsonMirror();
        }

        private static void WriteRect(TagCompound tag, string p, Rectangle r)
        {
            tag[p + "X"] = r.X; tag[p + "Y"] = r.Y; tag[p + "W"] = r.Width; tag[p + "H"] = r.Height;
        }

        private static Rectangle ReadRect(TagCompound tag, string p)
        {
            if (tag.ContainsKey(p + "W") && tag.GetInt(p + "W") > 0)
                return new Rectangle(tag.GetInt(p + "X"), tag.GetInt(p + "Y"), tag.GetInt(p + "W"), tag.GetInt(p + "H"));
            return Rectangle.Empty;
        }

        private sealed class MegaCacheDto
        {
            public bool ImperialCastleBuilt { get; set; }
            public bool RomanColosseumBuilt { get; set; }
            public bool CelestialObservatoryBuilt { get; set; }
            public bool CrystalConservatoryBuilt { get; set; }
            public bool YggdrasilTreeHotelBuilt { get; set; }
            public bool CastleEntryBlended { get; set; }
            public bool ObservatoryLitAndRail { get; set; }
            public bool OutOfPlaceBoxesCleaned { get; set; }
            public int[] Mc { get; set; }
            public int[] Co { get; set; }
            public int[] Ob { get; set; }
            public int[] Cn { get; set; }
            public int[] Th { get; set; }
        }

        private static string GetMegaMirrorPath()
        {
            string wname = string.IsNullOrWhiteSpace(Main.worldName) ? "default" : Main.worldName.Trim();
            char[] bad = Path.GetInvalidFileNameChars();
            for (int i = 0; i < bad.Length; i++) wname = wname.Replace(bad[i], '_');
            wname = wname.Replace(' ', '_');
            return Path.Combine(Main.SavePath, "CalamityGuildBridge", "mega_cache_" + wname + ".json");
        }

        public void SaveMegaJsonMirror()
        {
            try
            {
                string path = GetMegaMirrorPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var dto = new MegaCacheDto
                {
                    ImperialCastleBuilt = ImperialCastleBuilt,
                    RomanColosseumBuilt = RomanColosseumBuilt,
                    CelestialObservatoryBuilt = CelestialObservatoryBuilt,
                    CrystalConservatoryBuilt = CrystalConservatoryBuilt,
                    YggdrasilTreeHotelBuilt = YggdrasilTreeHotelBuilt,
                    CastleEntryBlended = CastleEntryBlended,
                    ObservatoryLitAndRail = ObservatoryLitAndRail,
                    OutOfPlaceBoxesCleaned = OutOfPlaceBoxesCleaned,
                    Mc = new int[] { CastleBounds.X, CastleBounds.Y, CastleBounds.Width, CastleBounds.Height },
                    Co = new int[] { ColosseumBounds.X, ColosseumBounds.Y, ColosseumBounds.Width, ColosseumBounds.Height },
                    Ob = new int[] { ObservatoryBounds.X, ObservatoryBounds.Y, ObservatoryBounds.Width, ObservatoryBounds.Height },
                    Cn = new int[] { ConservatoryBounds.X, ConservatoryBounds.Y, ConservatoryBounds.Width, ConservatoryBounds.Height },
                    Th = new int[] { TreeHotelBounds.X, TreeHotelBounds.Y, TreeHotelBounds.Width, TreeHotelBounds.Height }
                };
                File.WriteAllText(path, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        private void TryLoadMegaJsonMirror()
        {
            try
            {
                string path = GetMegaMirrorPath();
                if (!File.Exists(path)) return;
                MegaCacheDto dto = JsonSerializer.Deserialize<MegaCacheDto>(File.ReadAllText(path));
                if (dto == null) return;
                ImperialCastleBuilt = dto.ImperialCastleBuilt;
                RomanColosseumBuilt = dto.RomanColosseumBuilt;
                CelestialObservatoryBuilt = dto.CelestialObservatoryBuilt;
                CrystalConservatoryBuilt = dto.CrystalConservatoryBuilt;
                YggdrasilTreeHotelBuilt = dto.YggdrasilTreeHotelBuilt;
                CastleEntryBlended = dto.CastleEntryBlended;
                ObservatoryLitAndRail = dto.ObservatoryLitAndRail;
                OutOfPlaceBoxesCleaned = dto.OutOfPlaceBoxesCleaned;
                CastleBounds = ArrRect(dto.Mc);
                ColosseumBounds = ArrRect(dto.Co);
                ObservatoryBounds = ArrRect(dto.Ob);
                ConservatoryBounds = ArrRect(dto.Cn);
                TreeHotelBounds = ArrRect(dto.Th);
            }
            catch { }
        }

        private static Rectangle ArrRect(int[] a)
        {
            return (a != null && a.Length == 4 && a[2] > 0) ? new Rectangle(a[0], a[1], a[2], a[3]) : Rectangle.Empty;
        }

        // =========================================================================
        // AUTONOMOUS MEGABUILD QUEUE ENTRYPOINT (CALLED AT PRIORITY 0 BY RENOVATOR!)
        // =========================================================================

        public bool TryQueueNextMegaBuild(Player owner)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch == null || !arch.CanAcceptMoreProjects)
                return false;

            // 1. MONUMENTAL HOME BASE CROWN JEWEL: Grand Aincrad Imperial Castle (144x62!)
            if (!ImperialCastleBuilt && !arch.HasActiveProjectWithId("mega_aincrad_castle") && !IsOnCd("mega_castle"))
            {
                if (QueueImperialCastle(owner, "Asuna"))
                    return true;
                SetCd("mega_castle");
            }

            // 1B. TERRAIN-BLEND & GRAND ENTRYWAYS FOR EXISTING IMPERIAL CASTLE (fixes hill-buried East/West doors + floor footing!)
            if (ImperialCastleBuilt && !CastleEntryBlended && CastleBounds.Width > 0 && !arch.HasActiveProjectWithId("mega_castle_blend") && !IsOnCd("mega_castle_blend"))
            {
                if (QueueRepairCastleTerrainBlend(owner, "Asuna"))
                    return true;
                SetCd("mega_castle_blend");
            }

            // 2. MONUMENTAL ARENA OVERHAUL: Imperial Roman Colosseum Boss Arena (184x54 — auto-relocates if old sky copy was at Y < 350!)
            bool colosseumNeedsRelocate = RomanColosseumBuilt && ColosseumBounds.Width > 0 && ColosseumBounds.Y < 350;
            if ((!RomanColosseumBuilt || colosseumNeedsRelocate) && !arch.HasActiveProjectWithId("mega_roman_colosseum") && !IsOnCd("mega_colosseum"))
            {
                if (QueueRomanColosseumArena(owner, "Eugeo"))
                    return true;
                SetCd("mega_colosseum");
            }

            // 3. FLOATING SKY LANDMARK: Celestial Astronomy Observatory & Wizard Spire (92x66!)
            if (!CelestialObservatoryBuilt && !arch.HasActiveProjectWithId("mega_celestial_observatory") && !IsOnCd("mega_observatory"))
            {
                if (QueueCelestialObservatory(owner, "Alice"))
                    return true;
                SetCd("mega_observatory");
            }

            // 3B. OBSERVATORY LIGHTING MAKEOVER + 45-DEGREE MINECART SKY-RAIL EXPRESS & GLOWING CLOUD STAIRS!
            if (CelestialObservatoryBuilt && !ObservatoryLitAndRail && ObservatoryBounds.Width > 0 && !arch.HasActiveProjectWithId("mega_observatory_rail") && !IsOnCd("mega_obs_rail"))
            {
                if (QueueObservatoryPolishAndSkyRail(owner, "Alice"))
                    return true;
                SetCd("mega_obs_rail");
            }

            // 4. ROYAL COURTYARD CRYSTAL PALACE: Grand Botanical Conservatory (104x36 — auto-relocates to natural ground if sky copy was at Y < 350!)
            bool conservNeedsRelocate = CrystalConservatoryBuilt && ConservatoryBounds.Width > 0 && ConservatoryBounds.Y < 350;
            if ((!CrystalConservatoryBuilt || conservNeedsRelocate) && !arch.HasActiveProjectWithId("mega_crystal_conservatory") && !IsOnCd("mega_conservatory"))
            {
                if (QueueCrystalConservatory(owner, "Argo"))
                    return true;
                SetCd("mega_conservatory");
            }

            // 5. GIANT LIVING WORLD-TREE HOUSE HOTEL (112x86, 14 Bright Living-Wood NPC Suites for ALL Town & Touhou Villagers!)
            if (!YggdrasilTreeHotelBuilt && !arch.HasActiveProjectWithId("mega_tree_hotel") && !IsOnCd("mega_tree_hotel"))
            {
                if (QueueYggdrasilTreeHotel(owner, "Leafa"))
                    return true;
                SetCd("mega_tree_hotel");
            }

            // 6. RETIRED OUT-OF-PLACE LEGACY BOXES & MISMATCHED SMALL STILT HOUSES DEMOLITION (runs after Treehouse Hotel gives plenty of luxury rooms!)
            if (YggdrasilTreeHotelBuilt && !OutOfPlaceBoxesCleaned && !arch.HasActiveProjectWithId("mega_retired_boxes") && !IsOnCd("mega_retired_boxes"))
            {
                if (QueueCleanOutOfPlaceBoxes(owner, "Yuuki"))
                    return true;
                SetCd("mega_retired_boxes");
            }

            return false;
        }

        private bool IsOnCd(string key)
        {
            return failCooldownUntil.TryGetValue(key, out uint u) && Main.GameUpdateCount < u;
        }

        private void SetCd(string key)
        {
            failCooldownUntil[key] = Main.GameUpdateCount + 1800u; // 30s retry
        }

        // =========================================================================
        // IRONCLAD MAGIC STORAGE + CHEST + RELIC SHIELD FOR MEGABUILD PLACEMENT
        // (Explicitly lets megabuilds replace old plain starter platforms/boxes while NEVER touching Magic Storage!)
        // =========================================================================

        private static bool IsMagicStorageOrContainerProtected(int x, int y, int msRad = MagicStorageShield)
        {
            try
            {
                if (GuildTileSafety.IsMagicStorageShielded(x, y, msRad))
                    return true;
            }
            catch { }

            try
            {
                foreach (KeyValuePair<Point16, TileEntity> kv in TileEntity.ByPosition)
                {
                    Point16 p = kv.Key;
                    if (Math.Abs(p.X - x) <= msRad && Math.Abs(p.Y - y) <= msRad)
                    {
                        string fn = kv.Value != null ? (kv.Value.GetType().FullName ?? "") : "";
                        if (fn.IndexOf("MagicStorage", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                    if (Math.Abs(p.X - x) <= 3 && Math.Abs(p.Y - y) <= 3)
                        return true;
                }
            }
            catch { }

            return false;
        }

        private bool IsSiteClearForMegaSurface(int x0, int y0, int w, int h)
        {
            int x1 = x0 + w;
            int y1 = y0 + h;
            if (!WorldGen.InWorld(x0 - 12, y0 - 12, 50) || !WorldGen.InWorld(x1 + 12, y1 + 12, 50))
                return false;
            if (y0 < 62 || y1 > Main.maxTilesY - 90)
                return false;

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch != null && arch.OverlapsAnyActiveProject(x0, x1, y0, y1, 8))
                return false;

            if (ContainsPad(CastleBounds, x0 + w / 2, y0 + h / 2, w / 2 + 8) ||
                ContainsPad(ConservatoryBounds, x0 + w / 2, y0 + h / 2, w / 2 + 8))
                return false;

            // Strict Magic Storage shield (14 tiles) across entire megabuild box!
            try
            {
                foreach (KeyValuePair<Point16, TileEntity> kv in TileEntity.ByPosition)
                {
                    Point16 p = kv.Key;
                    string fn = kv.Value != null ? (kv.Value.GetType().FullName ?? "") : "";
                    int pad = fn.IndexOf("MagicStorage", StringComparison.OrdinalIgnoreCase) >= 0 ? 14 : 4;
                    if (p.X >= x0 - pad && p.X <= x1 + pad && p.Y >= y0 - pad && p.Y <= y1 + pad)
                        return false;
                }
            }
            catch { }

            for (int x = x0 - 4; x <= x1 + 4; x += 2)
            {
                for (int y = y0 - 4; y <= y1 + 4; y += 2)
                {
                    if (IsInsideAnyMegaStructure(x, y, 4))
                        return false;
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.LiquidAmount > 40 && (t.LiquidType == LiquidID.Lava || t.LiquidType == LiquidID.Shimmer))
                        return false;
                    if (t.HasTile)
                    {
                        int tt = t.TileType;
                        if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t) ||
                            tt == TileID.TeleportationPylon || tt == TileID.MasterTrophyBase ||
                            tt == TileID.BlueDungeonBrick || tt == TileID.GreenDungeonBrick || tt == TileID.PinkDungeonBrick ||
                            tt == TileID.LihzahrdBrick || tt == TileID.DemonAltar ||
                            TileID.Sets.Corrupt[tt] || TileID.Sets.Crimson[tt] || WorldBiomeLocator.IsSulphurousTile(tt))
                        {
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        internal static int ComputeNaturalFloorY(int ox, int width)
        {
            int sum = 0;
            int count = 0;
            int highest = int.MaxValue;
            for (int dx = 0; dx < width; dx += 3)
            {
                int sy = WorldBiomeLocator.FindSurfaceY(ox + dx) + 3;
                sum += sy;
                count++;
                if (sy < highest) highest = sy;
            }
            int avg = count > 0 ? (sum / count) : (int)(Main.worldSurface * 0.72f);
            // Anchor cleanly near the higher natural ground so foundation piers seat deeply into hills without burying doors!
            int oy = Math.Min(avg, highest + 3);
            return Math.Clamp(oy, 130, Main.maxTilesY - 120);
        }

        internal static bool CanSafelyEditTile(int x, int y)
        {
            if (!WorldGen.InWorld(x, y, 45))
                return false;
            if (IsMagicStorageOrContainerProtected(x, y, MagicStorageShield))
                return false;
            Tile t = Framing.GetTileSafely(x, y);
            if (t.HasTile)
            {
                int tt = t.TileType;
                if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t) ||
                    tt == TileID.TeleportationPylon || tt == TileID.MasterTrophyBase ||
                    tt == TileID.DemonAltar || tt == TileID.LihzahrdAltar || tt == TileID.Larva || tt == TileID.PlanteraBulb)
                    return false;
            }
            // Also protect the supporting floor tile directly beneath any Pylon, Chest, Container, or Boss Relic!
            if (y > 46)
            {
                Tile above = Framing.GetTileSafely(x, y - 1);
                if (above.HasTile)
                {
                    int att = above.TileType;
                    if (TileID.Sets.BasicChest[att] || Main.tileContainer[att] || WorldGen.IsAContainer(above) ||
                        att == TileID.TeleportationPylon || att == TileID.MasterTrophyBase ||
                        att == TileID.DemonAltar || att == TileID.LihzahrdAltar)
                        return false;
                }
            }
            return true;
        }

        internal static void AddTile(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, int tileType, int style = 0)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, phase, x, y, tileType, style, 0));
        }

        internal static void AddWall(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, int wallType)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, phase, x, y, wallType, 0, 0));
        }

        internal static void AddClearTile(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y)
        {
            if (!CanSafelyEditTile(x, y)) return;
            if (Framing.GetTileSafely(x, y).HasTile)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, phase, x, y, 0, 0, 0));
        }

        internal static void AddClearWall(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y)
        {
            if (!CanSafelyEditTile(x, y)) return;
            if (Framing.GetTileSafely(x, y).WallType > 0)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearWall, phase, x, y, 0, 0, 0));
        }

        internal static void AddObj(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, int tileType, int style = 0, int dir = 1)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, phase, x, y, tileType, style, dir));
        }

        internal static void AddSlope(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, int slope)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, phase, x, y, 0, 0, slope));
        }

        internal static void AddPaintTile(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, byte paintId)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PaintTile, phase, x, y, paintId, 0, 0));
        }

        internal static void AddPaintWall(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, byte paintId)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PaintWall, phase, x, y, paintId, 0, 0));
        }

        internal static void AddActuate(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ActuateTile, phase, x, y, 0, 0, 0));
        }

        internal static void AddWater(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWaterLiquid, phase, x, y, 0, 0, 0));
        }

        // Khaios-style weathered masonry stone blend (deterministic hash so texture looks hand-crafted!)
        internal static int KhaiosStone(int x, int y)
        {
            int h = Math.Abs((x * 73856093) ^ (y * 19349663)) % 10;
            if (h <= 2) return TileID.StoneSlab;
            if (h == 3) return TileID.MarbleBlock;
            return TileID.GrayBrick;
        }

        /// <summary>
        /// Universal Khaios Solid 2-Tile Masonry Foundation Skirt + Deep Bedrock Piers:
        /// Seals oy+1 & oy+2 completely solid across the building width so zero sand/dirt/sky bleeds under the floor,
        /// and extends deep structural support piers down into natural terrain!
        /// </summary>
        internal static void AddSolidFoundationSkirt(List<GuildArchitectSystem.BuildAction> list, int ox, int oy, int width, int mainStone, int accentSlab, int skipInnerMin = -1, int skipInnerMax = -1)
        {
            for (int dx = -1; dx <= width; dx++)
            {
                int wx = ox + dx;
                bool inSkip = skipInnerMin >= 0 && dx >= skipInnerMin && dx <= skipInnerMax;
                if (!inSkip)
                {
                    AddTile(list, "Foundation Skirt", wx, oy + 1, (dx % 3 == 0) ? accentSlab : mainStone);
                    AddTile(list, "Foundation Skirt", wx, oy + 2, (dx % 4 == 0) ? mainStone : accentSlab);
                    if (dx == -1) AddSlope(list, "Foundation Skirt", wx, oy + 1, 2);
                    if (dx == width) AddSlope(list, "Foundation Skirt", wx, oy + 1, 1);
                }

                bool isPier = dx == 0 || dx == 1 || dx == width - 2 || dx == width - 1 || (dx > 0 && dx < width && dx % 8 == 0);
                if (!isPier || inSkip) continue;

                int pTile = (dx % 2 == 0) ? accentSlab : mainStone;
                for (int d = 3; d <= 20; d++)
                {
                    int fy = oy + d;
                    if (fy >= Main.maxTilesY - 50) break;
                    Tile ft = Framing.GetTileSafely(wx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    AddTile(list, "Bedrock Piers", wx, fy, pTile);
                }
            }
        }

        /// <summary>
        /// Universal Khaios Terrain-Blended Grand Entryway & Sloped Staircase:
        /// Carves a full 7-tile-high walk-through approach corridor 18 tiles outward from either East or West gate,
        /// steps smoothly up or down to meet the exact natural terrain elevation with hammered slopes,
        /// adds stone retaining walls + wrought-iron fence balustrades + flanking warm Floor Lamps!
        /// </summary>
        internal static void AddTerrainBlendedEntryway(List<GuildArchitectSystem.BuildAction> list, int ox, int oy, int width, bool isEastSide, int mainStone, int accentSlab, int wallBacking = WallID.StoneSlab)
        {
            int dir = isEastSide ? 1 : -1;
            int gateEdgeX = isEastSide ? (ox + width) : (ox - 1);
            int curY = oy;

            for (int step = 0; step < 18; step++)
            {
                int wx = gateEdgeX + dir * step;
                if (!WorldGen.InWorld(wx, curY, 50)) break;

                int natY = WorldBiomeLocator.FindSurfaceY(wx) + 3;
                // First 4 tiles right outside the TallGate form a flat level stone welcome porch at oy!
                if (step >= 4)
                {
                    if (natY < curY) curY--;       // Smooth 45-deg ascending staircase up into hills (like the East desert dune!)
                    else if (natY > curY) curY++;  // Smooth 45-deg descending grand steps down into valleys!
                }

                // Carve 7-tile headroom open corridor above the staircase so hills/sand/cacti NEVER block the doorway!
                for (int clearDy = -1; clearDy >= -9; clearDy--)
                {
                    int cy = curY + clearDy;
                    Tile ct = Framing.GetTileSafely(wx, cy);
                    if (ct.HasTile && (ct.WallType == 0 || !Main.wallHouse[ct.WallType]))
                        AddClearTile(list, "Entryway Grading", wx, cy);
                }

                // Solid 2-tile-thick stepped stone promenade tread + deep support column underneath
                int treadTile = (step % 3 == 0) ? accentSlab : mainStone;
                AddTile(list, "Entryway Stairs", wx, curY, treadTile);
                AddTile(list, "Entryway Stairs", wx, curY + 1, mainStone);

                // Hammer slope on staircase transitions for buttery smooth walking!
                if (step >= 4 && step < 16)
                {
                    int nextNatY = WorldBiomeLocator.FindSurfaceY(wx + dir) + 3;
                    if (nextNatY < curY)
                        AddSlope(list, "Entryway Stairs", wx, curY, isEastSide ? 2 : 1);
                    else if (nextNatY > curY)
                        AddSlope(list, "Entryway Stairs", wx, curY, isEastSide ? 1 : 2);
                }

                // Retaining skirt beneath steps down to natural ground (so stairs never float in air!)
                for (int d = 2; d <= 14; d++)
                {
                    int fy = curY + d;
                    if (fy >= Main.maxTilesY - 50) break;
                    Tile ft = Framing.GetTileSafely(wx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    AddTile(list, "Entryway Footing", wx, fy, (d == 2) ? accentSlab : mainStone);
                }

                // Decorative wrought-iron balustrade fence along the approach steps
                if (step <= 12)
                {
                    AddWall(list, "Entryway Rail", wx, curY - 1, wallBacking);
                    AddWall(list, "Entryway Rail", wx, curY - 2, WallID.WroughtIronFence);
                }

                // Twin welcoming Floor Lamps flanking the gate porch
                if (step == 2 || step == 9)
                    AddObj(list, "Entryway Lamps", wx, curY - 3, TileID.Lamps, 0, dir);
            }
        }

        // =========================================================================
        // MEGABUILD #1: THE GRAND AINCRAD IMPERIAL CASTLE (144x62 + UNDERCROFT!)
        // =========================================================================

        public bool QueueImperialCastle(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_aincrad_castle"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            if (!TryFindImperialCastleSite(out int ox, out int oy))
                return false;

            var roomCenters = new List<Point>();
            List<GuildArchitectSystem.BuildAction> actions = GenerateImperialCastleBlueprint(ox, oy, roomCenters);
            if (actions.Count == 0)
                return false;

            CastleBounds = new Rectangle(ox - 2, oy - CastleHeight - 2, CastleWidth + 4, CastleHeight + 16);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Asuna";

            return arch.QueueExternalProject(
                owner,
                "mega_aincrad_castle",
                "megabuild",
                "Grand Aincrad Imperial Castle (144x62)",
                builderPref,
                ox + CastleWidth / 2,
                oy - 10,
                actions,
                null,
                (pOwner, who) =>
                {
                    ImperialCastleBuilt = true;
                    CastleEntryBlended = true;
                    SaveMegaJsonMirror();
                    int moved = RelocateHomelessIntoMegaRooms(roomCenters);
                    if (ShowChat())
                    {
                        Main.NewText(
                            "[MEGA ARCHITECT] " + who + " & the SAO Guild completed THE GRAND AINCRAD IMPERIAL CASTLE (144x62)! " +
                            "Features Cathedral Throne Hall, Fountain Courtyard, Vaulted Undercroft, 40x11 Marble Storage Vault & 10 Royal Suites" +
                            (moved > 0 ? (" (" + moved + " NPCs moved in)!") : "!"),
                            MegaChatColor);
                    }
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + CastleWidth / 2, oy - 24, "MegaCastle", "Grand Aincrad Imperial Castle", manual: true, widthTiles: 148, heightTiles: 74);
                });
        }

        /// <summary>
        /// Repairs BOTH West & East doors + floor foundation skirt of an already-built Imperial Castle so hills/sand dunes
        /// step smoothly into grand stone staircases with lamps & balustrades instead of blocking the gate!
        /// </summary>
        public bool QueueRepairCastleTerrainBlend(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_castle_blend") || CastleBounds.Width <= 0)
                return false;

            int ox = CastleBounds.X + 2;
            int oy = CastleBounds.Y + CastleHeight + 2;
            var actions = new List<GuildArchitectSystem.BuildAction>(1600);

            // Seal 2-tile-thick masonry foundation skirt under the castle (skipping the vaulted undercroft dx=41..97!)
            AddSolidFoundationSkirt(actions, ox, oy, CastleWidth, TileID.GrayBrick, TileID.StoneSlab, skipInnerMin: 40, skipInnerMax: 98);
            // Carve & grade majestic sloped stone entry staircases on BOTH West & East Castle gates!
            AddTerrainBlendedEntryway(actions, ox, oy, CastleWidth, isEastSide: false, TileID.GrayBrick, TileID.StoneSlab, WallID.StoneSlab);
            AddTerrainBlendedEntryway(actions, ox, oy, CastleWidth, isEastSide: true, TileID.GrayBrick, TileID.StoneSlab, WallID.StoneSlab);
            // Re-ensure TallGates at West (dx=0) and East (dx=142..143) have clear 5-tile walk-through portals!
            for (int dy = -5; dy <= -1; dy++)
            {
                AddClearTile(actions, "Clearing Gateways", ox - 1, oy + dy);
                AddClearTile(actions, "Clearing Gateways", ox + 143, oy + dy);
                AddClearTile(actions, "Clearing Gateways", ox + 144, oy + dy);
            }
            AddObj(actions, "Castle Gates", ox + 0, oy - 5, TileID.TallGateClosed, 0, 1);
            AddObj(actions, "Castle Gates", ox + 142, oy - 5, TileID.TallGateClosed, 0, 1);

            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Asuna";
            return arch.QueueExternalProject(
                owner,
                "mega_castle_blend",
                "megabuild",
                "Imperial Castle Terrain-Blended Grand Entryways",
                builderPref,
                ox + CastleWidth - 4,
                oy - 4,
                actions,
                null,
                (pOwner, who) =>
                {
                    CastleEntryBlended = true;
                    SaveMegaJsonMirror();
                    if (ShowChat())
                        Main.NewText("[MEGA ARCHITECT] " + who + " blended both Imperial Castle gates into sloped stone staircases & sealed the bedrock footing!", MegaChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + CastleWidth / 2, oy - 22, "MegaCastleBlended", "Grand Aincrad Imperial Castle (Blended)", manual: true, widthTiles: 155, heightTiles: 74);
                });
        }

        private bool TryFindImperialCastleSite(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;
            int spawnX = Main.spawnTileX;

            // Search East & West of Spawn (dist 88..420 so the 144-tile-wide Castle sits majestically right beside Home Base!)
            for (int dist = 88; dist <= 420; dist += 10)
            {
                for (int dir = 1; dir >= -1; dir -= 2)
                {
                    int ox = spawnX + dir * dist - CastleWidth / 2;
                    if (ox < 120 || ox + CastleWidth >= Main.maxTilesX - 120)
                        continue;
                    int oy = ComputeNaturalFloorY(ox, CastleWidth);
                    if (!IsSiteClearForMegaSurface(ox, oy - CastleHeight, CastleWidth, CastleHeight + 12))
                        continue;
                    originX = ox;
                    originY = oy;
                    return true;
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateImperialCastleBlueprint(int ox, int oy, List<Point> roomCenters)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(9200);
            int brick = TileID.GrayBrick;
            int slab = TileID.StoneSlab;
            int marble = TileID.MarbleBlock;
            int roofRed = TileID.RedDynastyShingles;
            int gold = TileID.GoldBrick;
            int dynasty = TileID.DynastyWood;

            // --- PHASE 1: CLEAR FOOTPRINT (INCLUDING UNDERCROFT CELLAR AT dx=42..96, dy=+1..+10!) ---
            for (int dy = -CastleHeight; dy <= 0; dy++)
            {
                for (int dx = 0; dx < CastleWidth; dx++)
                {
                    AddClearTile(list, "Site Clearing", ox + dx, oy + dy);
                    AddClearWall(list, "Site Clearing", ox + dx, oy + dy);
                }
            }
            for (int dy = 1; dy <= 10; dy++)
            {
                for (int dx = 42; dx <= 96; dx++)
                    AddClearTile(list, "Carving Undercroft", ox + dx, oy + dy);
            }

            // --- PHASE 2: DEEP KHAIOS FOUNDATION PIERS & VAULTED SUBTERRANEAN UNDERCROFT ---
            for (int dx = 0; dx < CastleWidth; dx++)
            {
                bool majorPier = dx == 0 || dx == 1 || dx == 13 || dx == 38 || dx == 41 || dx == 97 || dx == 100 || dx == 142 || dx == 143 || (dx % 10 == 0);
                if (!majorPier) continue;
                int fTile = (dx % 2 == 0) ? slab : brick;
                for (int d = 1; d <= 18; d++)
                {
                    int fy = oy + d;
                    if (dx >= 43 && dx <= 95 && d <= 10) continue; // Keep undercroft cellar open!
                    if (fy >= Main.maxTilesY - 50) break;
                    Tile ft = Framing.GetTileSafely(ox + dx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    AddTile(list, "Bedrock Foundations", ox + dx, fy, fTile);
                }
            }

            // Undercroft floor, walls & actuated vaulted arches (dx = 41..97, dy = +1..+11)
            for (int dx = 40; dx <= 98; dx++)
                AddTile(list, "Undercroft Vault", ox + dx, oy + 11, (dx % 3 == 0) ? slab : brick);
            for (int dy = 1; dy <= 10; dy++)
            {
                AddTile(list, "Undercroft Vault", ox + 40, oy + dy, slab);
                AddTile(list, "Undercroft Vault", ox + 41, oy + dy, brick);
                AddTile(list, "Undercroft Vault", ox + 97, oy + dy, brick);
                AddTile(list, "Undercroft Vault", ox + 98, oy + dy, slab);
                for (int dx = 42; dx <= 96; dx++)
                {
                    int uw = (dy >= 9) ? WallID.StoneSlab : ((dx % 9 == 0) ? WallID.MarbleBlock : WallID.GrayBrick);
                    AddWall(list, "Undercroft Walls", ox + dx, oy + dy, uw);
                }
            }
            // Actuated stone support arches inside undercroft (walk right through!)
            int[] uCols = new int[] { 51, 60, 69, 78, 87 };
            for (int c = 0; c < uCols.Length; c++)
            {
                int cx = uCols[c];
                for (int dy = 1; dy <= 10; dy++)
                {
                    AddTile(list, "Undercroft Arches", ox + cx, oy + dy, TileID.MarbleColumn);
                    AddActuate(list, "Undercroft Arches", ox + cx, oy + dy);
                }
                AddTile(list, "Undercroft Arches", ox + cx - 1, oy + 1, slab);
                AddActuate(list, "Undercroft Arches", ox + cx - 1, oy + 1);
                AddTile(list, "Undercroft Arches", ox + cx + 1, oy + 1, slab);
                AddActuate(list, "Undercroft Arches", ox + cx + 1, oy + 1);
                AddObj(list, "Undercroft Lighting", ox + cx + 4, oy + 1, TileID.HangingLanterns, 0, 1);
            }

            // --- PHASE 3: GRAND GROUND FLOOR PROMENADE (dy = 0, with undercroft stairs at dx = 66..71!) ---
            for (int dx = 0; dx < CastleWidth; dx++)
            {
                bool cellarHatch = dx >= 66 && dx <= 71;
                int floorT = cellarHatch
                    ? TileID.Platforms
                    : ((dx >= 41 && dx <= 97) ? ((dx % 4 == 0) ? gold : marble) : ((dx >= 98) ? ((dx % 5 == 0) ? slab : marble) : KhaiosStone(ox + dx, oy)));
                AddTile(list, "Imperial Foundation Floor", ox + dx, oy, floorT);
            }

            // --- PHASE 4: SECTION A — WEST KNIGHT'S GATEHOUSE TOWER (dx = 0..14, height 48!) & FOUNTAIN COURTYARD (dx = 15..38) ---
            // Double-thick Khaios castle walls on West Gatehouse Tower (dx=0..1 and dx=13..14, Tall Gate entrance at dy=-5..-1!)
            for (int dy = -6; dy >= -36; dy--)
            {
                AddTile(list, "West Gatehouse", ox + 0, oy + dy, KhaiosStone(ox, oy + dy));
                AddTile(list, "West Gatehouse", ox + 1, oy + dy, brick);
                AddTile(list, "West Gatehouse", ox + 13, oy + dy, brick);
                AddTile(list, "West Gatehouse", ox + 14, oy + dy, KhaiosStone(ox + 14, oy + dy));
            }
            // West Tower floors (dy = -10, -20, -28, -36) with 3-tile platform stairs!
            int[] wFloors = new int[] { -10, -20, -28, -36 };
            for (int f = 0; f < wFloors.Length; f++)
            {
                int fy = wFloors[f];
                for (int dx = 2; dx <= 12; dx++)
                    AddTile(list, "West Gatehouse", ox + dx, oy + fy, (f < 3 && dx >= 6 && dx <= 8) ? TileID.Platforms : slab);
            }
            // West Tower Walls + Arched Windows + 2 Guard Suites (dy = -19..-11 & -27..-21)
            for (int dy = -35; dy <= -1; dy++)
            {
                for (int dx = 2; dx <= 12; dx++)
                {
                    if (dy == -10 || dy == -20 || dy == -28) continue;
                    bool isWin = dx >= 6 && dx <= 8 && ((dy >= -16 && dy <= -13) || (dy >= -25 && dy <= -22) || (dy >= -33 && dy <= -30));
                    int wt = isWin ? WallID.BlueStainedGlass : ((dy == -1 || dy == -11 || dy == -21) ? WallID.StoneSlab : WallID.GrayBrick);
                    AddWall(list, "West Tower Walls", ox + dx, oy + dy, wt);
                }
            }
            // West Tower Conical Red Dynasty Spire Roof (dy = -37..-48!) + Gold Finial!
            for (int step = 0; step < 9; step++)
            {
                int dy = -37 - step;
                int xL = Math.Max(0, -1 + step);
                int xR = Math.Min(16, 15 - step);
                for (int dx = xL; dx <= xR; dx++)
                    AddTile(list, "West Spire Roof", ox + dx, oy + dy, (step == 0) ? slab : roofRed);
                AddSlope(list, "West Spire Roof", ox + xL, oy + dy, 2);
                AddSlope(list, "West Spire Roof", ox + xR, oy + dy, 1);
            }
            for (int dy = -46; dy >= -49; dy--)
                AddTile(list, "West Spire Roof", ox + 7, oy + dy, (dy == -49) ? TileID.DiamondGemspark : gold);

            // Courtyard Grand Portcullis Backdrop & Marble Water Fountain (dx = 15..38)
            // Background battlements wall along Courtyard (dy = -1..-10) with open wrought-iron arches!
            for (int dx = 15; dx <= 38; dx++)
            {
                AddTile(list, "Fountain Courtyard", ox + dx, oy - 11, slab);
                if (dx % 3 == 0)
                    AddTile(list, "Fountain Courtyard", ox + dx, oy - 12, brick);
                for (int dy = -10; dy <= -1; dy++)
                {
                    bool archWindow = dy >= -8 && dy <= -3 && ((dx >= 17 && dx <= 21) || (dx >= 24 && dx <= 29) || (dx >= 32 && dx <= 36));
                    AddWall(list, "Fountain Courtyard", ox + dx, oy + dy, archWindow ? WallID.WroughtIronFence : WallID.StoneSlab);
                }
            }
            // Marble Water Fountain Basin (dx = 21..32, dy = -1..-2) + Central Cascading Waterfall Pillar (dx = 26..27, dy = -3..-8)!
            AddTile(list, "Royal Fountain", ox + 21, oy - 1, marble);
            AddTile(list, "Royal Fountain", ox + 21, oy - 2, marble);
            AddTile(list, "Royal Fountain", ox + 32, oy - 1, marble);
            AddTile(list, "Royal Fountain", ox + 32, oy - 2, marble);
            for (int dx = 22; dx <= 31; dx++)
                AddWater(list, "Royal Fountain", ox + dx, oy - 1);
            for (int dy = -1; dy >= -7; dy--)
            {
                AddTile(list, "Royal Fountain", ox + 26, oy + dy, TileID.Waterfall);
                AddTile(list, "Royal Fountain", ox + 27, oy + dy, TileID.Waterfall);
                AddActuate(list, "Royal Fountain", ox + 26, oy + dy);
                AddActuate(list, "Royal Fountain", ox + 27, oy + dy);
            }
            AddTile(list, "Royal Fountain", ox + 25, oy - 4, marble);
            AddTile(list, "Royal Fountain", ox + 28, oy - 4, marble);
            AddTile(list, "Royal Fountain", ox + 26, oy - 8, gold);
            AddTile(list, "Royal Fountain", ox + 27, oy - 8, gold);

            // --- PHASE 5: SECTION B — CENTRAL SOARING ROYAL KEEP & GOTHIC CATHEDRAL THRONE HALL (dx = 39..98, height 62!) ---
            // Double-thick Load-Bearing Cathedral Buttress Walls (dx = 39..40 & dx = 97..98, Tall Gates at dy = -5..-1!)
            for (int dy = -6; dy >= -42; dy--)
            {
                AddTile(list, "Royal Keep Walls", ox + 39, oy + dy, KhaiosStone(ox + 39, oy + dy));
                AddTile(list, "Royal Keep Walls", ox + 40, oy + dy, marble);
                AddTile(list, "Royal Keep Walls", ox + 97, oy + dy, marble);
                AddTile(list, "Royal Keep Walls", ox + 98, oy + dy, KhaiosStone(ox + 98, oy + dy));
            }
            // Actuated interior Gothic Marble Columns rising 22 tiles inside the Cathedral Throne Hall!
            int[] naveCols = new int[] { 49, 58, 79, 88 };
            for (int c = 0; c < naveCols.Length; c++)
            {
                int cx = naveCols[c];
                for (int dy = -1; dy >= -21; dy--)
                {
                    AddTile(list, "Gothic Columns", ox + cx, oy + dy, TileID.MarbleColumn);
                    AddActuate(list, "Gothic Columns", ox + cx, oy + dy);
                }
                // Arched capital curves at top of each column (actuated so players fly right through!)
                for (int s = -2; s <= 2; s++)
                {
                    if (s == 0) continue;
                    int ay = Math.Abs(s) == 1 ? -21 : -20;
                    AddTile(list, "Gothic Columns", ox + cx + s, oy + ay, marble);
                    AddActuate(list, "Gothic Columns", ox + cx + s, oy + ay);
                }
            }
            // Raised Kirito Royal Throne Dais (dx = 63..74, dy = -1..-2, stepped Marble + Gold!)
            for (int dx = 63; dx <= 74; dx++)
                AddTile(list, "Throne Dais", ox + dx, oy - 1, marble);
            for (int dx = 65; dx <= 72; dx++)
                AddTile(list, "Throne Dais", ox + dx, oy - 2, gold);
            AddSlope(list, "Throne Dais", ox + 63, oy - 1, 2);
            AddSlope(list, "Throne Dais", ox + 74, oy - 1, 1);

            // Upper Keep Decks: 2nd Floor Council Gallery (dy = -22), 3rd Floor Royal Library (dy = -32), Cathedral Roof Deck (dy = -42)
            int[] kDecks = new int[] { -22, -32, -42 };
            for (int d = 0; d < kDecks.Length; d++)
            {
                int fy = kDecks[d];
                for (int dx = 41; dx <= 96; dx++)
                {
                    bool stair = d < 2 && ((dx >= 43 && dx <= 47) || (dx >= 90 && dx <= 94));
                    int ft = stair ? TileID.Platforms : ((dx % 5 == 0) ? gold : slab);
                    AddTile(list, "Keep Galleries", ox + dx, oy + fy, ft);
                }
            }

            // Cathedral Stained-Glass Rose Window & Tall Lancet Windows + Rich Layered Walls!
            for (int dy = -21; dy <= -1; dy++)
            {
                for (int dx = 41; dx <= 96; dx++)
                {
                    // Giant Central Circular Rose Stained-Glass Window centered at (69, -13), radius 6!
                    int rdx = dx - 69;
                    int rdy = dy - (-13);
                    int r2 = rdx * rdx + rdy * rdy;
                    bool inRose = r2 <= 36;
                    bool isRoseFrame = r2 <= 42 && r2 > 32;
                    // Flanking tall Gothic Lancet Stained-Glass Windows
                    bool isLancetL = (dx >= 52 && dx <= 55) && (dy >= -18 && dy <= -5);
                    bool isLancetR = (dx >= 82 && dx <= 85) && (dy >= -18 && dy <= -5);
                    int wt;
                    if (inRose)
                        wt = (r2 <= 10) ? WallID.YellowStainedGlass : ((r2 <= 22) ? WallID.PurpleStainedGlass : WallID.BlueStainedGlass);
                    else if (isRoseFrame)
                        wt = WallID.WroughtIronFence;
                    else if (isLancetL || isLancetR)
                        wt = (dy <= -15) ? WallID.YellowStainedGlass : WallID.PurpleStainedGlass;
                    else if (dy >= -3)
                        wt = WallID.StoneSlab;
                    else
                        wt = ((dx + dy) % 7 == 0) ? WallID.GrayBrick : WallID.MarbleBlock;
                    AddWall(list, "Cathedral Stained Glass", ox + dx, oy + dy, wt);
                }
            }
            // 2nd & 3rd Floor Royal Council & Library Walls (dy = -41..-23)
            for (int dy = -41; dy <= -23; dy++)
            {
                if (dy == -32) continue;
                for (int dx = 41; dx <= 96; dx++)
                {
                    bool isWin = ((dy >= -29 && dy <= -25) || (dy >= -39 && dy <= -35)) &&
                                 ((dx >= 51 && dx <= 56) || (dx >= 66 && dx <= 71) || (dx >= 81 && dx <= 86));
                    int wt = isWin ? WallID.BlueStainedGlass : ((dy == -23 || dy == -33) ? WallID.Planked : WallID.WhiteDynasty);
                    AddWall(list, "Keep Gallery Walls", ox + dx, oy + dy, wt);
                }
            }

            // Soaring Central Curved Gothic Cathedral Roof & Bell-Spire (dy = -43..-62!)
            for (int step = 0; step < 12; step++)
            {
                int dy = -43 - step;
                int shrink = (step < 6) ? (step * 2) : (12 + (step - 6) * 3);
                int xL = 37 + shrink;
                int xR = 100 - shrink;
                if (xL > xR) break;
                for (int dx = xL; dx <= xR; dx++)
                {
                    int rt = (step == 0) ? slab : ((dx == xL || dx == xR) ? gold : roofRed);
                    AddTile(list, "Cathedral Roof Spire", ox + dx, oy + dy, rt);
                }
                AddSlope(list, "Cathedral Roof Spire", ox + xL, oy + dy, 2);
                AddSlope(list, "Cathedral Roof Spire", ox + xR, oy + dy, 1);
            }
            // Crown spire pinnacle (dy = -55..-62) with glowing Diamond Gemspark beacon!
            for (int dy = -55; dy >= -61; dy--)
            {
                int hw = dy >= -57 ? 2 : (dy >= -59 ? 1 : 0);
                for (int dx = 69 - hw; dx <= 69 + hw; dx++)
                    AddTile(list, "Cathedral Roof Spire", ox + dx, oy + dy, (dy == -61) ? TileID.DiamondGemspark : gold);
            }

            // --- PHASE 6: SECTION C — EAST GRAND 40x11 MARBLE STORAGE VAULT + 8 ROYAL NPC SUITES (dx = 99..143) ---
            // Outer East Fortress Wall (Tall Gate at dy = -5..-1!)
            for (int dy = -6; dy >= -34; dy--)
            {
                AddTile(list, "East Vault Wing", ox + 142, oy + dy, brick);
                AddTile(list, "East Vault Wing", ox + 143, oy + dy, KhaiosStone(ox + 143, oy + dy));
            }
            // Vault Ceiling & 2 Upper NPC Residential Floors (dy = -12, -20, -28, -34)
            // Ground floor (dx = 99..141, dy = -11..-1) stays 100% OPEN 42x11 MARBLE VAULT for Magic Storage & Crafting Stations!
            int[] eDecks = new int[] { -12, -20, -28, -34 };
            for (int d = 0; d < eDecks.Length; d++)
            {
                int fy = eDecks[d];
                for (int dx = 99; dx <= 141; dx++)
                {
                    bool stair = d < 3 && (dx >= 118 && dx <= 122);
                    AddTile(list, "East Vault & Suites", ox + dx, oy + fy, stair ? TileID.Platforms : ((d == 0) ? marble : dynasty));
                }
            }
            // Upper Royal Suite vertical dividers (4 rooms per floor x 2 floors = 8 spacious 10-wide suites!)
            int[] suiteDivs = new int[] { 109, 120, 131 };
            for (int s = 0; s < suiteDivs.Length; s++)
            {
                int wx = suiteDivs[s];
                for (int dy = -19; dy <= -16; dy++) AddTile(list, "Royal Suites", ox + wx, oy + dy, dynasty);
                for (int dy = -27; dy <= -24; dy++) AddTile(list, "Royal Suites", ox + wx, oy + dy, dynasty);
            }
            // East Vault Marble Walls + Arched Glass Skylights (dy = -11..-1)
            for (int dy = -11; dy <= -1; dy++)
            {
                for (int dx = 99; dx <= 141; dx++)
                {
                    bool skyWin = dy >= -9 && dy <= -5 && ((dx >= 103 && dx <= 108) || (dx >= 116 && dx <= 124) || (dx >= 132 && dx <= 137));
                    int wt = skyWin ? WallID.Glass : ((dy >= -2) ? WallID.StoneSlab : WallID.MarbleBlock);
                    AddWall(list, "Vault Marble Walls", ox + dx, oy + dy, wt);
                }
            }
            // East Upper Suites Walls (dy = -33..-13)
            for (int dy = -33; dy <= -13; dy++)
            {
                if (dy == -20 || dy == -28) continue;
                for (int dx = 99; dx <= 141; dx++)
                {
                    bool win = ((dy >= -17 && dy <= -15) || (dy >= -25 && dy <= -23)) && (dx % 11 >= 4 && dx % 11 <= 6);
                    int wt = win ? WallID.Glass : ((dy == -13 || dy == -21 || dy == -29) ? WallID.Planked : WallID.WhiteDynasty);
                    AddWall(list, "Royal Suite Walls", ox + dx, oy + dy, wt);
                }
            }
            // East Wing Stepped Curved Mansard Roof (dy = -35..-45!)
            for (int step = 0; step < 9; step++)
            {
                int dy = -35 - step;
                int xL = 99 + step * 2;
                int xR = 144 - step * 2;
                if (xL > xR) break;
                for (int dx = xL; dx <= xR; dx++)
                    AddTile(list, "East Wing Roof", ox + dx, oy + dy, (step == 0) ? slab : roofRed);
                AddSlope(list, "East Wing Roof", ox + xL, oy + dy, 2);
                AddSlope(list, "East Wing Roof", ox + xR, oy + dy, 1);
            }

            // --- PHASE 7: GATES, THRONE ROOM FURNISHINGS, CHANDELIERS, LIBRARY & 10 VALID NPC SUITES! ---
            // Tall Walk-Through Castle Gates
            int[] gateXs = new int[] { 0, 14, 39, 98, 142 };
            for (int g = 0; g < gateXs.Length; g++)
                AddObj(list, "Castle Gates", ox + gateXs[g], oy - 5, TileID.TallGateClosed, 0, 1);

            // Cathedral Throne Hall Royal Furniture (Kirito's Throne, Twin Fireplaces, Clock, Piano, Chandeliers, Banners!)
            AddObj(list, "Throne Room", ox + 68, oy - 6, TileID.Thrones, 0, 1);
            AddObj(list, "Throne Room", ox + 52, oy - 2, TileID.Fireplace, 0, 1);
            AddObj(list, "Throne Room", ox + 83, oy - 2, TileID.Fireplace, 0, 1);
            AddObj(list, "Throne Room", ox + 45, oy - 5, TileID.GrandfatherClocks, 0, 1);
            AddObj(list, "Throne Room", ox + 90, oy - 2, TileID.Pianos, 0, 1);
            int[] throneChands = new int[] { 46, 56, 68, 80, 91 };
            for (int i = 0; i < throneChands.Length; i++)
                AddObj(list, "Chandeliers", ox + throneChands[i], oy - 21, TileID.Chandeliers, 0, 1);
            int[] throneBanners = new int[] { 43, 50, 60, 78, 88, 95 };
            for (int i = 0; i < throneBanners.Length; i++)
                AddObj(list, "Banners", ox + throneBanners[i], oy - 21, TileID.Banners, i % 4, 1);

            // 2nd Floor Council Banquet & 3rd Floor Royal Library
            for (int dx = 50; dx <= 86; dx += 9)
            {
                AddObj(list, "Council & Library", ox + dx, oy - 24, TileID.Tables, 0, 1);
                AddObj(list, "Council & Library", ox + dx - 1, oy - 24, TileID.Chairs, 0, 1);
                AddObj(list, "Council & Library", ox + dx + 3, oy - 24, TileID.Chairs, 0, -1);
                AddObj(list, "Council & Library", ox + dx, oy - 36, TileID.Bookcases, 0, 1);
                AddObj(list, "Lighting", ox + dx + 1, oy - 31, TileID.Chandeliers, 0, 1);
                AddObj(list, "Lighting", ox + dx + 1, oy - 41, TileID.HangingLanterns, 0, 1);
            }

            // Vault High-Ceiling Chandeliers (floor left 100% open for Magic Storage!)
            for (int dx = 104; dx <= 136; dx += 8)
                AddObj(list, "Vault Lighting", ox + dx, oy - 11, TileID.Chandeliers, 0, 1);

            // 8 East Wing Royal NPC Suites (doors, tables, chairs, lanterns, banners)
            int[] rX0 = new int[] { 99, 110, 121, 132 };
            int[] suiteFloorYs = new int[] { oy - 12, oy - 20 };
            for (int f = 0; f < suiteFloorYs.Length; f++)
            {
                int fy = suiteFloorYs[f];
                for (int s = 0; s < suiteDivs.Length; s++)
                    AddObj(list, "Suite Furniture", ox + suiteDivs[s], fy - 3, TileID.ClosedDoor, 0, 1);

                for (int r = 0; r < rX0.Length; r++)
                {
                    int rx = ox + rX0[r];
                    AddObj(list, "Suite Furniture", rx + 3, fy - 2, TileID.Tables, 0, 1);
                    AddObj(list, "Suite Furniture", rx + 2, fy - 2, TileID.Chairs, 0, 1);
                    AddObj(list, "Suite Furniture", rx + 6, fy - 2, TileID.Chairs, 0, -1);
                    AddObj(list, "Suite Lighting", rx + 5, fy - 7, TileID.HangingLanterns, 0, 1);
                    AddObj(list, "Suite Lighting", rx + 2, fy - 6, TileID.Torches, 0, 0);
                    roomCenters.Add(new Point(rx + 5, fy - 4));
                }
            }
            // 2 West Gatehouse Tower Suites
            int[] westSuiteYs = new int[] { oy - 10, oy - 20 };
            for (int f = 0; f < westSuiteYs.Length; f++)
            {
                int fy = westSuiteYs[f];
                AddObj(list, "Suite Furniture", ox + 4, fy - 2, TileID.Tables, 0, 1);
                AddObj(list, "Suite Furniture", ox + 3, fy - 2, TileID.Chairs, 0, 1);
                AddObj(list, "Suite Lighting", ox + 7, fy - 7, TileID.HangingLanterns, 0, 1);
                roomCenters.Add(new Point(ox + 7, fy - 4));
            }

            // Courtyard Statues & Lampposts
            AddObj(list, "Courtyard Decor", ox + 17, oy - 3, TileID.Statues, 0, 1);
            AddObj(list, "Courtyard Decor", ox + 35, oy - 3, TileID.Statues, 1, -1);
            AddObj(list, "Courtyard Decor", ox + 19, oy - 3, TileID.Lamps, 0, 1);
            AddObj(list, "Courtyard Decor", ox + 34, oy - 3, TileID.Lamps, 0, 1);

            // Subtle Khaios Roof Deep Red Paint Trim on Central Spire & Watchtowers
            for (int dx = 41; dx <= 96; dx += 4)
                AddPaintWall(list, "Khaios Weathering", ox + dx, oy - 2, PaintID.GrayPaint);

            // Universal Khaios 2-Tile Solid Footing + Sloped Terrain-Blended Grand Entryways on BOTH flanks!
            AddSolidFoundationSkirt(list, ox, oy, CastleWidth, brick, slab, skipInnerMin: 40, skipInnerMax: 98);
            AddTerrainBlendedEntryway(list, ox, oy, CastleWidth, isEastSide: false, brick, slab, WallID.StoneSlab);
            AddTerrainBlendedEntryway(list, ox, oy, CastleWidth, isEastSide: true, brick, slab, WallID.StoneSlab);

            return list;
        }

        // =========================================================================
        // MEGABUILD #2: THE IMPERIAL ROMAN COLOSSEUM BOSS ARENA (184x54!)
        // Relocates any accidental Space-layer copy, sweeps ALL uneven Spawn platforms,
        // and builds majestically right above Spawn (strictly shielding Magic Storage & Imperial Castle!)
        // =========================================================================

        public bool QueueRomanColosseumArena(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_roman_colosseum"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            int spawnX = Main.spawnTileX;
            // Anchor cleanly right West of Imperial Castle (covering Kirito's Spawn with ZERO Castle overlap!)
            int ox = (CastleBounds.Width > 0 && CastleBounds.X > spawnX - 30)
                ? Math.Clamp(CastleBounds.X - ColosseumWidth - 6, 70, Main.maxTilesX - ColosseumWidth - 70)
                : Math.Clamp(spawnX - ColosseumWidth / 2, 70, Main.maxTilesX - ColosseumWidth - 70);

            int minSurfY = WorldBiomeLocator.FindSurfaceY(spawnX);
            int highestProtectedY = minSurfY;
            for (int x = ox; x <= ox + ColosseumWidth; x += 2)
            {
                int sy = WorldBiomeLocator.FindSurfaceY(x);
                if (sy < minSurfY) minSurfY = sy;

                // Keep Colosseum Tier 1 cleanly ABOVE Kirito's Magic Storage & Chests!
                for (int y = Math.Max(120, sy - 38); y <= sy; y++)
                {
                    if (IsMagicStorageOrContainerProtected(x, y, 4))
                    {
                        if (y < highestProtectedY) highestProtectedY = y;
                        break;
                    }
                }
            }

            int oy = Math.Clamp(Math.Min(minSurfY - 12, highestProtectedY - 7), 360, Main.maxTilesY - 90);
            if (oy - ColosseumHeight < 220)
                oy = Math.Max(oy, 360);

            // Withdraw real arena buffs from Magic Storage (Campfires, Heart Lanterns, Stars, Bast Statues, Honey Buckets)
            var reservedBuffs = new Dictionary<int, int>();
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    TakeBuff(heart, counts, ItemID.Campfire, 6, reservedBuffs);
                    TakeBuff(heart, counts, ItemID.HeartLantern, 4, reservedBuffs);
                    TakeBuff(heart, counts, ItemID.StarinaBottle, 4, reservedBuffs);
                    TakeBuff(heart, counts, ItemID.CatBast, 3, reservedBuffs);
                    TakeBuff(heart, counts, ItemID.HoneyBucket, 2, reservedBuffs);
                }
            }
            catch { }

            var actions = new List<GuildArchitectSystem.BuildAction>(9600);

            // If an old Space-layer Colosseum exists at Y < 350, completely demolish it & its long hanging stilts FIRST!
            if (ColosseumBounds.Width > 0 && ColosseumBounds.Y < 350)
            {
                int oldX0 = Math.Max(50, ColosseumBounds.X - 6);
                int oldX1 = Math.Min(Main.maxTilesX - 50, ColosseumBounds.Right + 6);
                int oldY0 = Math.Max(50, ColosseumBounds.Y - 8);
                int oldY1 = Math.Min(355, ColosseumBounds.Bottom + 42);
                for (int y = oldY0; y <= oldY1; y++)
                {
                    for (int x = oldX0; x <= oldX1; x++)
                    {
                        if (!CanSafelyEditTile(x, y)) continue;
                        Tile t = Framing.GetTileSafely(x, y);
                        if (t.HasTile && (t.TileType == TileID.Cloud || t.TileType == TileID.RainCloud))
                            continue;
                        if (t.HasTile) AddClearTile(actions, "Removing Space Colosseum", x, y);
                        if (t.WallType > 0) AddClearWall(actions, "Removing Space Colosseum", x, y);
                    }
                }
            }

            // Sweep ALL ugly old uneven wooden Spawn platforms & stray torches across Spawn (strictly sparing Castle, Observatory & Magic Storage!)
            int sweepX0 = Math.Max(60, Math.Min(ox - 50, spawnX - 180));
            int sweepX1 = Math.Min(Main.maxTilesX - 60, Math.Max(ox + ColosseumWidth + 20, (CastleBounds.Width > 0 ? CastleBounds.X - 2 : spawnX + 180)));
            int sweepY0 = Math.Max(ObservatoryBounds.Width > 0 ? ObservatoryBounds.Bottom + 4 : 360, oy - ColosseumHeight - 14);
            int sweepY1 = Math.Min(Main.maxTilesY - 70, oy + 14);
            for (int y = sweepY0; y <= sweepY1; y++)
            {
                for (int x = sweepX0; x <= sweepX1; x++)
                {
                    if (!CanSafelyEditTile(x, y)) continue;
                    if (ContainsPad(CastleBounds, x, y, 2) || ContainsPad(ObservatoryBounds, x, y, 3)) continue;
                    Tile t = Framing.GetTileSafely(x, y);
                    if (!t.HasTile) continue;
                    if (t.WallType > 0 && Main.wallHouse[t.WallType]) continue;
                    int tt = t.TileType;
                    if (tt == TileID.Platforms || tt == TileID.Torches || tt == TileID.Campfire ||
                        tt == TileID.HangingLanterns || tt == TileID.Rope || tt == TileID.VineRope || tt == TileID.SilkRope)
                    {
                        AddClearTile(actions, "Sweeping Old Platforms", x, y);
                    }
                }
            }

            actions.AddRange(GenerateRomanColosseumBlueprint(ox, oy, reservedBuffs));
            if (actions.Count == 0)
                return false;

            ColosseumBounds = new Rectangle(ox - 2, oy - ColosseumHeight, ColosseumWidth + 4, ColosseumHeight + 4);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Eugeo";

            return arch.QueueExternalProject(
                owner,
                "mega_roman_colosseum",
                "megabuild",
                "Imperial Roman Colosseum Boss Arena (184x54)",
                builderPref,
                ox + ColosseumWidth / 2,
                oy,
                actions,
                reservedBuffs,
                (pOwner, who) =>
                {
                    RomanColosseumBuilt = true;
                    SaveMegaJsonMirror();
                    if (GuildWorldData.Instance != null)
                    {
                        GuildWorldData.Instance.ArenaBuilt = true;
                        GuildWorldData.Instance.ArenaX = ox + ColosseumWidth / 2;
                        GuildWorldData.Instance.ArenaY = oy;
                    }
                    if (ShowChat())
                    {
                        Main.NewText(
                            "[MEGA ARCHITECT] " + who + " & the SAO Guild rebuilt THE IMPERIAL ROMAN COLOSSEUM BOSS ARENA (184x54) cleanly above Spawn!",
                            MegaChatColor);
                    }
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + ColosseumWidth / 2, oy - 22, "RomanColosseum", "Imperial Roman Colosseum Arena", manual: true, widthTiles: 165, heightTiles: 70);
                });
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateRomanColosseumBlueprint(int ox, int oy, Dictionary<int, int> buffs)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(8400);
            int slab = TileID.StoneSlab;
            int brick = TileID.GrayBrick;
            int marble = TileID.MarbleBlock;
            int leaf = TileID.LeafBlock;
            int sand = TileID.SmoothSandstone;
            int cx = ColosseumWidth / 2; // 92

            // =========================================================================
            // HANGING GARDENS OF AINCRAD — 4-TIER AQUEDUCT WATERFALL RUINS BOSS ARENA (184x54!)
            // Inspired by the Hanging Gardens Aqueduct Ruins design:
            //   - Soaring Central Sky-Aqueduct Waterfall Chalice Spire pouring TWIN shimmering waterfalls
            //     cleanly down through ALL 4 combat decks into a Tiered Marble Oasis Altar!
            //   - Twin Outer Flank Waterfall Fountain Towers pouring curtain waterfalls down both edges!
            //   - Actuated vine-wrapped stone ruin pillars, weathered broken arches & lush leaf overgrowth
            //     (100% actuated = ZERO boss-fight collision snagging!)
            //   - 4 wide unobstructed combat decks with intermittent wrought-iron fences, torches & real Arena Buffs!
            // =========================================================================

            // --- PHASE 1: CLEAR OLD PLAIN BORING WOOD ARENA PLATFORMS & SCRAPS (NEVER TOUCHES MAGIC STORAGE!) ---
            for (int dy = -ColosseumHeight - 4; dy <= 3; dy++)
            {
                for (int dx = -16; dx <= ColosseumWidth + 16; dx++)
                {
                    int tx = ox + dx;
                    int ty = oy + dy;
                    if (!CanSafelyEditTile(tx, ty)) continue;
                    Tile t = Framing.GetTileSafely(tx, ty);
                    if (!t.HasTile && t.WallType == 0) continue;
                    if (t.WallType > 0 && Main.wallHouse[t.WallType]) continue;
                    if (t.HasTile && (t.TileType == TileID.Platforms || t.TileType == TileID.Torches ||
                                      t.TileType == TileID.GrayBrick || t.TileType == TileID.WoodBlock ||
                                      t.TileType == TileID.Dirt || t.TileType == TileID.Trees || t.TileType == TileID.Vines))
                    {
                        AddClearTile(list, "Replacing Old Arena", tx, ty);
                    }
                }
            }

            int[] tierYs = new int[] { oy, oy - 13, oy - 26, oy - 39 };

            // --- PHASE 2: SOARING CENTRAL SKY-AQUEDUCT WATERFALL CHALICE SPIRE (dx = cx, rising to dy = -52!) ---
            // Central 4-tile-wide vine-wrapped stone ruin pillar (100% actuated so players fly straight through!)
            for (int dy = 14; dy >= -49; dy--)
            {
                int ty = oy + dy;
                if (dy > 0)
                {
                    Tile ft = Framing.GetTileSafely(ox + cx, ty);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType]) continue;
                }
                for (int w = -2; w <= 1; w++)
                {
                    int pt = ((Math.Abs(dy) + Math.Abs(w)) % 3 == 0) ? slab : brick;
                    AddTile(list, "Central Aqueduct Spire", ox + cx + w, ty, pt);
                    AddActuate(list, "Central Aqueduct Spire", ox + cx + w, ty);
                }
                // Lush organic leaf vines spiraling gently up the central spire!
                int vineSide = ((Math.Abs(dy) / 5) % 2 == 0) ? -3 : 2;
                if (dy <= -1 && dy >= -46 && (Math.Abs(dy) % 3 != 0))
                {
                    AddTile(list, "Hanging Vines", ox + cx + vineSide, ty, leaf);
                    AddActuate(list, "Hanging Vines", ox + cx + vineSide, ty);
                }
            }
            // Grand Flared Sky-Aqueduct Chalice Basin atop the Central Spire (dy = -50..-53, filled with glowing water!)
            for (int dx = -8; dx <= 7; dx++)
            {
                int rimY = (Math.Abs(dx) >= 6) ? -52 : ((Math.Abs(dx) >= 4) ? -51 : -50);
                AddTile(list, "Aqueduct Chalice", ox + cx + dx, oy + rimY, (Math.Abs(dx) % 2 == 0) ? sand : marble);
                AddActuate(list, "Aqueduct Chalice", ox + cx + dx, oy + rimY);
                if (Math.Abs(dx) <= 5)
                    AddTile(list, "Aqueduct Chalice", ox + cx + dx, oy - 52, TileID.Waterfall);
            }
            AddTile(list, "Aqueduct Chalice", ox + cx - 1, oy - 53, TileID.DiamondGemspark);
            AddTile(list, "Aqueduct Chalice", ox + cx, oy - 53, TileID.DiamondGemspark);

            // Twin Shimmering Curtain Waterfalls pouring all the way down from the Central Chalice (dx = cx-8 & cx+7, dy = -52..+4)!
            int[] centralFalls = new int[] { cx - 8, cx + 7 };
            for (int fi = 0; fi < centralFalls.Length; fi++)
            {
                int fx = ox + centralFalls[fi];
                for (int dy = -51; dy <= 4; dy++)
                {
                    AddTile(list, "Aqueduct Waterfalls", fx, oy + dy, TileID.Waterfall);
                    AddActuate(list, "Aqueduct Waterfalls", fx, oy + dy);
                }
            }

            // --- PHASE 3: TWIN OUTER FLANK WATERFALL FOUNTAIN TOWERS (dx = 1..5 & dx = W-6..W-2, rising to dy = -48!) ---
            int[] outerTowerXs = new int[] { 2, ColosseumWidth - 5 };
            for (int ti = 0; ti < 2; ti++)
            {
                bool isLeft = ti == 0;
                int tx0 = outerTowerXs[ti];
                for (int dy = 24; dy >= -46; dy--)
                {
                    int ty = oy + dy;
                    if (dy > 0)
                    {
                        Tile ft = Framing.GetTileSafely(ox + tx0 + 1, ty);
                        if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType]) continue;
                    }
                    for (int w = 0; w <= 2; w++)
                    {
                        AddTile(list, "Outer Aqueduct Towers", ox + tx0 + w, ty, (dy % 2 == 0) ? slab : brick);
                        AddActuate(list, "Outer Aqueduct Towers", ox + tx0 + w, ty);
                    }
                    if (dy <= -2 && dy >= -42 && Math.Abs(dy) % 4 < 2)
                    {
                        int vx = isLeft ? (tx0 - 1) : (tx0 + 3);
                        AddTile(list, "Hanging Vines", ox + vx, ty, leaf);
                        AddActuate(list, "Hanging Vines", ox + vx, ty);
                    }
                }
                // Flared rooftop fountain spout & outer curtain waterfall pouring down!
                int spoutDir = isLeft ? 1 : -1;
                for (int s = -2; s <= 3; s++)
                {
                    AddTile(list, "Outer Aqueduct Towers", ox + tx0 + 1 + s * spoutDir, oy - 47, (s % 2 == 0) ? sand : marble);
                    AddActuate(list, "Outer Aqueduct Towers", ox + tx0 + 1 + s * spoutDir, oy - 47);
                }
                int fallX = ox + (isLeft ? (tx0 + 3) : (tx0 - 1));
                for (int dy = -46; dy <= 6; dy++)
                {
                    AddTile(list, "Aqueduct Waterfalls", fallX, oy + dy, TileID.Waterfall);
                    AddActuate(list, "Aqueduct Waterfalls", fallX, oy + dy);
                }
            }

            // --- PHASE 4: ACTUATED OVERGROWN RUIN COLONNADE PILLARS & BROKEN STONE ARCHES BETWEEN DECKS! ---
            // Creates the iconic weathered Hanging Gardens silhouette behind the combat decks (100% walk/fly-through!)
            int[] ruinCols = new int[] { 22, 42, 62, 121, 141, 161 };
            for (int ci = 0; ci < ruinCols.Length; ci++)
            {
                int rx = ox + ruinCols[ci];
                int topDeck = (ci == 1 || ci == 4) ? 2 : ((ci == 0 || ci == 5) ? 3 : 1);
                int maxUp = (topDeck == 3) ? -38 : ((topDeck == 2) ? -25 : -12);
                for (int dy = 20; dy >= maxUp; dy--)
                {
                    if (dy > 0)
                    {
                        Tile ft = Framing.GetTileSafely(rx, oy + dy);
                        if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType]) continue;
                    }
                    // Organic weathered gaps near pillar tops so it feels like ancient ruins!
                    if (dy <= maxUp + 3 && ci % 2 == 1) continue;
                    int pWidth = (ci % 2 == 0) ? 2 : 1;
                    for (int pw = 0; pw < pWidth; pw++)
                    {
                        AddTile(list, "Ruin Pillars", rx + pw, oy + dy, ((dy + pw) % 3 == 0) ? slab : brick);
                        AddActuate(list, "Ruin Pillars", rx + pw, oy + dy);
                    }
                }
                // Crumbled hanging corbel ledges under each deck along the ruin pillars!
                for (int ti = 1; ti < tierYs.Length; ti++)
                {
                    int ty = tierYs[ti];
                    if (ty < oy + maxUp - 1) continue;
                    for (int s = -3; s <= 4; s++)
                    {
                        int drop = (Math.Abs(s) <= 1) ? 2 : 1;
                        for (int dd = 1; dd <= drop; dd++)
                        {
                            AddTile(list, "Ruin Corbels", rx + s, ty + dd, (s % 2 == 0) ? slab : brick);
                            AddActuate(list, "Ruin Corbels", rx + s, ty + dd);
                        }
                    }
                    AddTile(list, "Hanging Vines", rx - 1, ty + 1, leaf);
                    AddActuate(list, "Hanging Vines", rx - 1, ty + 1);
                }
            }

            // Central Stepped Marble Oasis Altar Pavilion & Cozy Buff Station Gazebo on Deck 1 (actuated!)
            for (int dx = -14; dx <= 13; dx++)
            {
                int archY = (Math.Abs(dx) <= 6) ? -4 : -2;
                AddTile(list, "Oasis Altar", ox + cx + dx, oy + archY, (Math.Abs(dx) % 2 == 0) ? sand : marble);
                AddActuate(list, "Oasis Altar", ox + cx + dx, oy + archY);
            }
            // Cozy Teal-Roof Arena Buff Gazebo on Deck 1 East-of-Center (just like the Buff Arena inspo!)
            int gzX = ox + cx + 22;
            for (int dx = -6; dx <= 6; dx++) AddTile(list, "Buff Gazebo", gzX + dx, oy, marble);
            for (int dy = -1; dy >= -6; dy--)
            {
                AddTile(list, "Buff Gazebo", gzX - 5, oy + dy, TileID.MarbleColumn);
                AddActuate(list, "Buff Gazebo", gzX - 5, oy + dy);
                AddTile(list, "Buff Gazebo", gzX + 5, oy + dy, TileID.MarbleColumn);
                AddActuate(list, "Buff Gazebo", gzX + 5, oy + dy);
            }
            for (int dx = -7; dx <= 7; dx++) AddTile(list, "Buff Gazebo", gzX + dx, oy - 7, TileID.BlueDynastyShingles);
            for (int dx = -5; dx <= 5; dx++) AddTile(list, "Buff Gazebo", gzX + dx, oy - 8, TileID.BlueDynastyShingles);
            AddSlope(list, "Buff Gazebo", gzX - 7, oy - 7, 2);
            AddSlope(list, "Buff Gazebo", gzX + 7, oy - 7, 1);
            AddObj(list, "Buff Gazebo", gzX, oy - 6, TileID.HangingLanterns, 0, 1);
            AddObj(list, "Buff Gazebo", gzX - 3, oy - 2, TileID.Tables, 0, 1);
            AddObj(list, "Buff Gazebo", gzX + 2, oy - 2, TileID.Banners, 0, 1);
            // Decorative hanging combat Banners beneath central & outer deck corbels!
            int[] banXs = new int[] { 22, 42, 90, 93, 141, 161 };
            for (int bi = 0; bi < banXs.Length; bi++)
                AddObj(list, "Arena Banners", ox + banXs[bi], oy - 12, TileID.Banners, bi % 4, 1);

            // --- PHASE 5: 4 WIDE UNOBSTRUCTED COMBAT PLATFORM TIERS + WROUGHT-IRON BALUSTRADES & TORCHES! ---
            for (int ti = 0; ti < tierYs.Length; ti++)
            {
                int ty = tierYs[ti];
                string phase = "Combat Deck " + (ti + 1);
                for (int dx = 5; dx <= ColosseumWidth - 6; dx++)
                {
                    AddTile(list, phase, ox + dx, ty, TileID.Platforms, 0);
                    // Intermittent weathered wrought-iron fence balustrades & lush moss tufts along the platform edges!
                    int mod = dx % 18;
                    if (mod >= 2 && mod <= 9)
                        AddWall(list, "Arena Railings", ox + dx, ty - 1, WallID.WroughtIronFence);
                    if (mod == 13)
                    {
                        AddWall(list, "Arena Lighting", ox + dx, ty - 1, WallID.StoneSlab);
                        AddObj(list, "Arena Lighting", ox + dx, ty - 1, TileID.Torches, 0, 0);
                    }
                }
            }

            // --- PHASE 6: REAL ARENA BUFFS (CAMPFIRES, HEART LANTERNS, STARS, BAST STATUES & HONEY DIP POOLS!) ---
            int[] bOffs = new int[] { 92, 54, 130, 30, 154 };
            int camps = buffs.TryGetValue(ItemID.Campfire, out int cc) ? cc : 0;
            for (int i = 0; i < camps && i < bOffs.Length; i++)
            {
                int sx = ox + bOffs[i] - 1;
                int cTier = (i % 2 == 0) ? oy : (oy - 26);
                for (int b = 0; b < 3; b++) AddTile(list, "Arena Buffs", sx + b, cTier, marble);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Arena Buffs", sx, cTier - 2, TileID.Campfire, 0, ItemID.Campfire));
            }
            int hearts = buffs.TryGetValue(ItemID.HeartLantern, out int hc) ? hc : 0;
            for (int i = 0; i < hearts && i < 4; i++)
            {
                int sx = ox + bOffs[i] - 5;
                AddTile(list, "Arena Buffs", sx, oy - 13, marble);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Arena Buffs", sx, oy - 12, TileID.HangingLanterns, 9, ItemID.HeartLantern));
            }
            int stars = buffs.TryGetValue(ItemID.StarinaBottle, out int sc) ? sc : 0;
            for (int i = 0; i < stars && i < 4; i++)
            {
                int sx = ox + bOffs[i] + 5;
                AddTile(list, "Arena Buffs", sx, oy - 13, marble);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Arena Buffs", sx, oy - 12, TileID.HangingLanterns, 7, ItemID.StarinaBottle));
            }
            int basts = buffs.TryGetValue(ItemID.CatBast, out int bc) ? bc : 0;
            for (int i = 0; i < basts && i < 3; i++)
            {
                int sx = ox + bOffs[i];
                AddTile(list, "Arena Buffs", sx, oy - 13, marble);
                AddTile(list, "Arena Buffs", sx + 1, oy - 13, marble);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Arena Buffs", sx, oy - 16, TileID.CatBast, 0, ItemID.CatBast));
            }

            // 2 Marble-Rimmed Shallow Honey Dip Pools on Combat Deck 1
            int honeyCnt = buffs.TryGetValue(ItemID.HoneyBucket, out int hbc) ? hbc : 0;
            int[] hOffs = new int[] { 70, 110 };
            for (int i = 0; i < hOffs.Length; i++)
            {
                int hx = ox + hOffs[i];
                for (int dx = 0; dx <= 4; dx++) AddTile(list, "Honey Pools", hx + dx, oy + 1, marble);
                AddTile(list, "Honey Pools", hx, oy, marble);
                AddTile(list, "Honey Pools", hx + 4, oy, marble);
                if (i < honeyCnt)
                {
                    for (int dx = 1; dx <= 3; dx++) AddClearTile(list, "Honey Pools", hx + dx, oy);
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceHoneyLiquid, "Honey Pools", hx + 1, oy, 0, 0, ItemID.HoneyBucket));
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceHoneyLiquid, "Honey Pools", hx + 2, oy, 0, 0, 0));
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceHoneyLiquid, "Honey Pools", hx + 3, oy, 0, 0, 0));
                }
            }

            return list;
        }

        // =========================================================================
        // MEGABUILD #3: CELESTIAL ASTRONOMY OBSERVATORY & WIZARD SPIRE (92x66!)
        // Floating Sky-Island Landmark high above Home Base with 36-Tile Pixel-Circle Glass Dome & Giant Telescope!
        // =========================================================================

        public bool QueueCelestialObservatory(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_celestial_observatory"))
                return false;

            int spawnX = Main.spawnTileX;
            int surfY = WorldBiomeLocator.FindSurfaceY(spawnX);
            int skyY = Math.Max(128, surfY - 108);
            int ox = Math.Clamp(spawnX - 140 - ObservatoryWidth / 2, 110, Main.maxTilesX - ObservatoryWidth - 110);

            if (arch.OverlapsAnyActiveProject(ox, ox + ObservatoryWidth, skyY - 56, skyY + 12, 8))
                ox = Math.Clamp(spawnX + 140 - ObservatoryWidth / 2, 110, Main.maxTilesX - ObservatoryWidth - 110);

            var roomCenters = new List<Point>();
            List<GuildArchitectSystem.BuildAction> actions = GenerateObservatoryBlueprint(ox, skyY, roomCenters);
            if (actions.Count == 0)
                return false;

            ObservatoryBounds = new Rectangle(ox - 2, skyY - 56, ObservatoryWidth + 4, 68);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Alice";

            return arch.QueueExternalProject(
                owner,
                "mega_celestial_observatory",
                "megabuild",
                "Celestial Astronomy Observatory & Spire (92x66)",
                builderPref,
                ox + ObservatoryWidth / 2,
                skyY,
                actions,
                null,
                (pOwner, who) =>
                {
                    CelestialObservatoryBuilt = true;
                    ObservatoryLitAndRail = true;
                    SaveMegaJsonMirror();
                    int moved = RelocateHomelessIntoMegaRooms(roomCenters);
                    if (ShowChat())
                    {
                        Main.NewText(
                            "[MEGA ARCHITECT] " + who + " completed THE CELESTIAL ASTRONOMY OBSERVATORY & SKY-RAIL EXPRESS (92x66)!" +
                            (moved > 0 ? (" (" + moved + " scholars moved in!)") : ""),
                            MegaChatColor);
                    }
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + ObservatoryWidth / 2, skyY - 22, "CelestialObservatory", "Celestial Astronomy Observatory", manual: true, widthTiles: 110, heightTiles: 74);
                });
        }

        /// <summary>
        /// Brightens EVERY floor & glass dome of the existing Celestial Observatory with Chandeliers, Candelabras,
        /// Floor Lamps, Starlight Gemspark & Royal Scholar Furniture AND constructs a 45-degree Minecart Sky-Rail Express
        /// + Glowing Cloud Stepping Terraces from Home Base straight up onto the floating sky island (ZERO ugly ropes)!
        /// </summary>
        public bool QueueObservatoryPolishAndSkyRail(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_observatory_rail") || ObservatoryBounds.Width <= 0)
                return false;

            int ox = ObservatoryBounds.X + 2;
            int oy = ObservatoryBounds.Y + 56;
            var actions = new List<GuildArchitectSystem.BuildAction>(1800);

            AddObservatoryWarmLightingAndDecor(actions, ox, oy);
            AddObservatorySkyRailAndCloudTerraces(actions, ox, oy);

            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Alice";
            return arch.QueueExternalProject(
                owner,
                "mega_observatory_rail",
                "megabuild",
                "Observatory Bright Lighting & 45-Deg Sky-Rail Express",
                builderPref,
                ox + 16,
                oy + 12,
                actions,
                null,
                (pOwner, who) =>
                {
                    ObservatoryLitAndRail = true;
                    SaveMegaJsonMirror();
                    if (ShowChat())
                        Main.NewText("[MEGA ARCHITECT] " + who + " illuminated the Celestial Observatory & built the 45-Deg Minecart Sky-Rail Express + Cloud Terraces up to the sky island!", MegaChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + ObservatoryWidth / 2, oy - 18, "ObservatoryLit", "Celestial Observatory & Sky-Rail", manual: true, widthTiles: 120, heightTiles: 78);
                });
        }

        private static void AddObservatoryWarmLightingAndDecor(List<GuildArchitectSystem.BuildAction> list, int ox, int oy)
        {
            // Brighten Central Tower Ground Hall (dx=29..63, dy=-1..-11) & Mezzanine (dy=-13..-23) & Glass Dome (dy=-25..-40)!
            int[] centralChands = new int[] { 34, 46, 58 };
            for (int i = 0; i < centralChands.Length; i++)
            {
                AddObj(list, "Observatory Lighting", ox + centralChands[i], oy - 11, TileID.Chandeliers, 0, 1);
                AddObj(list, "Observatory Lighting", ox + centralChands[i], oy - 23, TileID.Chandeliers, 0, 1);
            }
            int[] centralLamps = new int[] { 31, 39, 53, 61 };
            for (int i = 0; i < centralLamps.Length; i++)
            {
                AddObj(list, "Observatory Lighting", ox + centralLamps[i], oy - 3, TileID.Lamps, 0, 1);
                AddObj(list, "Observatory Lighting", ox + centralLamps[i], oy - 15, TileID.Lamps, 0, 1);
                AddObj(list, "Observatory Lighting", ox + centralLamps[i], oy - 27, TileID.Lamps, 0, 1);
            }
            // Royal Scholar Furniture & Candelabras in Central Observatory Hall
            AddObj(list, "Observatory Decor", ox + 44, oy - 2, TileID.Pianos, 0, 1);
            AddObj(list, "Observatory Decor", ox + 35, oy - 5, TileID.GrandfatherClocks, 0, 1);
            AddObj(list, "Observatory Decor", ox + 55, oy - 4, TileID.Bookcases, 0, 1);
            AddObj(list, "Observatory Decor", ox + 37, oy - 14, TileID.Tables, 0, 1);
            AddObj(list, "Observatory Decor", ox + 38, oy - 15, TileID.Candelabras, 0, 1);
            AddObj(list, "Observatory Decor", ox + 54, oy - 14, TileID.Tables, 0, 1);
            AddObj(list, "Observatory Decor", ox + 55, oy - 15, TileID.Candelabras, 0, 1);

            // Radiant Starlight Gemspark Trim & Wall Torches inside the Glass Dome + Wings!
            for (int dx = 32; dx <= 60; dx += 4)
            {
                AddTile(list, "Starlight Trim", ox + dx, oy - 24, TileID.DiamondGemspark);
                AddObj(list, "Observatory Lighting", ox + dx, oy - 27, TileID.Torches, 5, 0); // Blue celestial torches
            }
            int[] wingXs = new int[] { 10, 16, 22, 27, 62, 68, 74, 80 };
            for (int i = 0; i < wingXs.Length; i++)
            {
                AddObj(list, "Wing Lighting", ox + wingXs[i], oy - 5, TileID.Torches, 5, 0);
                AddObj(list, "Wing Lighting", ox + wingXs[i], oy - 14, TileID.Torches, 5, 0);
                AddObj(list, "Wing Lighting", ox + wingXs[i], oy - 3, TileID.Lamps, 0, 1);
            }
            // Outer sky deck glowing beacon lampposts
            AddObj(list, "Deck Lamps", ox + 3, oy - 3, TileID.Lamps, 0, 1);
            AddObj(list, "Deck Lamps", ox + ObservatoryWidth - 4, oy - 3, TileID.Lamps, 0, 1);
        }

        private static void AddObservatorySkyRailAndCloudTerraces(List<GuildArchitectSystem.BuildAction> list, int ox, int oy)
        {
            // Sweep a crisp 45-degree Minecart Sky-Rail Express diagonally down-and-West from Observatory West deck (ox, oy-1)
            // straight down to a grand Marble Sky-Rail Boarding Station on natural Forest ground (cleanly avoiding Colosseum to the East!)
            int curX = ox;
            int curY = oy - 1;
            int steps = 0;
            int groundX = ox - 100;
            int groundY = oy + 100;

            // Level boarding deck connecting Observatory West porch onto the Sky-Rail
            for (int dx = 0; dx <= 6; dx++)
                AddTile(list, "Sky-Rail Express", ox + dx, oy - 1, TileID.MinecartTrack);

            while (steps < 165 && curX > 85 && curY < Main.maxTilesY - 120)
            {
                int natY = WorldBiomeLocator.FindSurfaceY(curX) + 3;
                if (curY >= natY - 2)
                {
                    groundX = curX;
                    groundY = natY;
                    break;
                }

                // Clear 4-tile sky corridor above the rail so nothing blocks the minecart ride!
                for (int cy = curY - 4; cy <= curY - 1; cy++)
                {
                    Tile ct = Framing.GetTileSafely(curX, cy);
                    if (ct.HasTile && (ct.WallType == 0 || !Main.wallHouse[ct.WallType]))
                        AddClearTile(list, "Sky-Rail Express", curX, cy);
                }

                AddTile(list, "Sky-Rail Express", curX, curY, TileID.MinecartTrack);

                // Every 14 tiles, sculpt a Glowing Floating Cloud Stepping Terrace + Marble Arch + Warm Floor Lamp!
                if (steps > 6 && steps % 14 == 0)
                {
                    int platY = curY + 3;
                    for (int px = curX - 5; px <= curX + 5; px++)
                    {
                        AddTile(list, "Cloud Terraces", px, platY, (Math.Abs(px - curX) <= 2) ? TileID.Sunplate : TileID.MarbleBlock);
                        AddTile(list, "Cloud Terraces", px, platY + 1, TileID.Cloud);
                        if (Math.Abs(px - curX) <= 3)
                            AddTile(list, "Cloud Terraces", px, platY + 2, TileID.RainCloud);
                    }
                    AddTile(list, "Cloud Terraces", curX, platY + 1, TileID.DiamondGemspark);
                    AddObj(list, "Cloud Terraces", curX - 4, platY - 3, TileID.Lamps, 0, 1);
                    AddObj(list, "Cloud Terraces", curX + 4, platY - 3, TileID.Lamps, 0, 1);
                }

                curX--;
                curY++;
                steps++;
            }

            // Build the Grand Marble & Gold Sky-Rail Boarding Station Pavilion on natural Forest ground at (groundX, groundY)!
            for (int dx = -10; dx <= 8; dx++)
            {
                int sx = groundX + dx;
                AddTile(list, "Sky-Rail Station", sx, groundY, (dx % 3 == 0) ? TileID.GoldBrick : TileID.MarbleBlock);
                AddTile(list, "Sky-Rail Station", sx, groundY + 1, TileID.StoneSlab);
                for (int cy = groundY - 8; cy <= groundY - 1; cy++)
                {
                    Tile ct = Framing.GetTileSafely(sx, cy);
                    if (ct.HasTile && (ct.WallType == 0 || !Main.wallHouse[ct.WallType]))
                        AddClearTile(list, "Sky-Rail Station", sx, cy);
                }
                if (dx >= -6 && dx <= 4)
                    AddTile(list, "Sky-Rail Station", sx, groundY - 1, TileID.MinecartTrack);
            }
            // Actuated Station Pillars + Imperial Curved Canopy Roof
            int[] stCols = new int[] { -8, 6 };
            for (int c = 0; c < stCols.Length; c++)
            {
                for (int dy = -1; dy >= -7; dy--)
                {
                    AddTile(list, "Sky-Rail Station", groundX + stCols[c], groundY + dy, TileID.MarbleColumn);
                    AddActuate(list, "Sky-Rail Station", groundX + stCols[c], groundY + dy);
                }
            }
            for (int dx = -9; dx <= 7; dx++)
                AddTile(list, "Sky-Rail Station", groundX + dx, groundY - 8, TileID.BlueDynastyShingles);
            for (int dx = -6; dx <= 4; dx++)
                AddTile(list, "Sky-Rail Station", groundX + dx, groundY - 9, TileID.GoldBrick);
            AddObj(list, "Sky-Rail Station", groundX - 1, groundY - 7, TileID.Chandeliers, 0, 1);
            AddObj(list, "Sky-Rail Station", groundX - 7, groundY - 3, TileID.Lamps, 0, 1);
            AddObj(list, "Sky-Rail Station", groundX + 5, groundY - 3, TileID.Lamps, 0, 1);
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateObservatoryBlueprint(int ox, int oy, List<Point> roomCenters)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(4800);
            int sun = TileID.Sunplate;
            int marble = TileID.MarbleBlock;
            int glass = TileID.Glass;
            int gold = TileID.GoldBrick;
            int meteor = TileID.MeteoriteBrick;
            int cx = ObservatoryWidth / 2; // 46

            // --- PHASE 1: SCULPTED FLOATING CLOUD ISLAND BELLY + CASCADING SKY-WATERFALLS! ---
            for (int dx = 0; dx < ObservatoryWidth; dx++)
            {
                float norm = (dx - cx) / (ObservatoryWidth * 0.5f);
                int belly = (int)Math.Round((1f - norm * norm) * 11f);
                for (int dy = 1; dy <= belly; dy++)
                {
                    int ct = (dy >= belly - 1) ? TileID.RainCloud : TileID.Cloud;
                    AddTile(list, "Floating Cloud Island", ox + dx, oy + dy, ct);
                }
                AddTile(list, "Sunplate Deck", ox + dx, oy, (dx % 4 == 0) ? gold : sun);
            }
            // Twin Cascading Sky-Waterfalls pouring gracefully off the cloud island flanks!
            int[] fallXs = new int[] { 12, ObservatoryWidth - 13 };
            for (int f = 0; f < fallXs.Length; f++)
            {
                int fx = ox + fallXs[f];
                for (int dy = 1; dy <= 16; dy++)
                {
                    AddTile(list, "Sky Waterfalls", fx, oy + dy, TileID.Waterfall);
                    AddActuate(list, "Sky Waterfalls", fx, oy + dy);
                }
            }

            // --- PHASE 2: WEST & EAST WIZARD LIBRARY WINGS (4 VALID SCHOLAR NPC ROOMS!) ---
            int[] wingStarts = new int[] { 8, 60 };
            for (int w = 0; w < wingStarts.Length; w++)
            {
                int wx0 = wingStarts[w];
                int wx1 = wx0 + 23;
                for (int dy = -1; dy >= -18; dy--)
                {
                    if (dy <= -4 || dy >= -6 || (dy <= -11 && dy >= -18))
                    {
                        if (dy <= -4 && dy >= -18)
                        {
                            AddTile(list, "Wizard Wings", ox + wx0, oy + dy, sun);
                            AddTile(list, "Wizard Wings", ox + wx1, oy + dy, sun);
                        }
                    }
                }
                // Divider & 2nd floor
                for (int dy = -18; dy <= -1; dy++)
                {
                    if (dy == -1 || dy == -2 || dy == -3 || dy == -10 || dy == -11 || dy == -12) continue;
                    AddTile(list, "Wizard Wings", ox + wx0 + 11, oy + dy, marble);
                }
                for (int dx = wx0; dx <= wx1; dx++)
                {
                    AddTile(list, "Wizard Wings", ox + dx, oy - 9, (dx >= wx0 + 4 && dx <= wx0 + 7) ? TileID.Platforms : sun);
                    AddTile(list, "Wizard Wings", ox + dx, oy - 19, gold);
                }
                // Starlight Blue Stained Glass & Marble Walls
                for (int dy = -18; dy <= -1; dy++)
                {
                    if (dy == -9) continue;
                    for (int dx = wx0 + 1; dx <= wx1 - 1; dx++)
                    {
                        bool win = ((dy >= -6 && dy <= -3) || (dy >= -16 && dy <= -13)) && ((dx >= wx0 + 4 && dx <= wx0 + 7) || (dx >= wx0 + 16 && dx <= wx0 + 19));
                        AddWall(list, "Wing Walls", ox + dx, oy + dy, win ? WallID.BlueStainedGlass : WallID.MarbleBlock);
                    }
                }
                // Doors, Bookcases, Tables, Chairs & Chandeliers (2 rooms per wing = 4 total)
                int[] floors = new int[] { oy, oy - 9 };
                for (int f = 0; f < floors.Length; f++)
                {
                    int fy = floors[f];
                    AddObj(list, "Library Furniture", ox + wx0, fy - 3, TileID.ClosedDoor, 0, 1);
                    AddObj(list, "Library Furniture", ox + wx0 + 11, fy - 3, TileID.ClosedDoor, 0, 1);
                    AddObj(list, "Library Furniture", ox + wx1, fy - 3, TileID.ClosedDoor, 0, 1);
                    AddObj(list, "Library Furniture", ox + wx0 + 3, fy - 2, TileID.Tables, 0, 1);
                    AddObj(list, "Library Furniture", ox + wx0 + 2, fy - 2, TileID.Chairs, 0, 1);
                    AddObj(list, "Library Furniture", ox + wx0 + 14, fy - 4, TileID.Bookcases, 0, 1);
                    AddObj(list, "Library Furniture", ox + wx0 + 18, fy - 2, TileID.Tables, 0, 1);
                    AddObj(list, "Library Furniture", ox + wx0 + 21, fy - 2, TileID.Chairs, 0, -1);
                    AddObj(list, "Lighting", ox + wx0 + 5, fy - 8, TileID.Chandeliers, 0, 1);
                    AddObj(list, "Lighting", ox + wx0 + 17, fy - 8, TileID.Chandeliers, 0, 1);
                    roomCenters.Add(new Point(ox + wx0 + 5, fy - 4));
                    roomCenters.Add(new Point(ox + wx0 + 17, fy - 4));
                }
            }

            // --- PHASE 3: CENTRAL TOWER SHAFT + GIANT 36-TILE PIXEL-CIRCLE GLASS OBSERVATORY DOME! ---
            int domeCenterY = oy - 24;
            int domeRadius = 18;

            // Central Observatory Tower Drum (dx = 28..64, dy = -24..-1)
            for (int dy = -24; dy <= -1; dy++)
            {
                if (dy <= -6)
                {
                    AddTile(list, "Observatory Tower", ox + 28, oy + dy, sun);
                    AddTile(list, "Observatory Tower", ox + 64, oy + dy, sun);
                }
                for (int dx = 29; dx <= 63; dx++)
                {
                    bool starPanel = (dx >= 40 && dx <= 52 && dy >= -20 && dy <= -8);
                    AddWall(list, "Observatory Walls", ox + dx, oy + dy, starPanel ? WallID.PurpleStainedGlass : WallID.MarbleBlock);
                }
            }
            for (int dx = 29; dx <= 63; dx++)
            {
                AddTile(list, "Observatory Decks", ox + dx, oy - 12, (dx >= 42 && dx <= 50) ? TileID.Platforms : marble);
                AddTile(list, "Observatory Decks", ox + dx, oy - 24, (dx >= 42 && dx <= 50) ? TileID.Platforms : gold);
            }

            // Pixel-Circle Curved Glass & Gold Dome (radius 18 -> 37 tiles wide, rising to dy = -42!)
            for (int dy = -domeRadius; dy <= 0; dy++)
            {
                for (int dx = -domeRadius; dx <= domeRadius; dx++)
                {
                    int d2 = dx * dx + dy * dy;
                    int tx = ox + cx + dx;
                    int ty = domeCenterY + dy;
                    if (d2 <= (domeRadius - 1) * (domeRadius - 1))
                    {
                        bool rib = (dx == 0 || Math.Abs(dx) == 9 || dy == -9);
                        AddWall(list, "Glass Dome", tx, ty, rib ? WallID.WroughtIronFence : WallID.BlueStainedGlass);
                    }
                    if (d2 <= domeRadius * domeRadius && d2 >= (domeRadius - 2) * (domeRadius - 2))
                    {
                        // Leave diagonal telescope slit open on the upper-right quadrant!
                        if (dx >= 6 && dx <= 15 && dy <= -6 && dy >= -15)
                            continue;
                        int shellT = (Math.Abs(dx) % 5 == 0 || dy == 0) ? gold : glass;
                        AddTile(list, "Glass Dome", tx, ty, shellT);
                    }
                }
            }

            // Giant Angled Brass & Meteorite Telescope poking cleanly out through the Dome Slit toward space!
            for (int t = 0; t <= 22; t++)
            {
                int bx = ox + cx - 2 + t;
                int by = domeCenterY - 2 - t;
                for (int w = -1; w <= 1; w++)
                {
                    int tt = (t >= 20) ? TileID.DiamondGemspark : ((t % 5 == 0) ? gold : meteor);
                    AddTile(list, "Giant Telescope", bx + w, by, tt);
                    AddActuate(list, "Giant Telescope", bx + w, by);
                }
            }
            // Telescope Brass Pedestal Mount
            for (int dy = 0; dy <= 5; dy++)
            {
                AddTile(list, "Giant Telescope", ox + cx - 2, domeCenterY - dy, gold);
                AddTile(list, "Giant Telescope", ox + cx - 1, domeCenterY - dy, gold);
                AddActuate(list, "Giant Telescope", ox + cx - 2, domeCenterY - dy);
                AddActuate(list, "Giant Telescope", ox + cx - 1, domeCenterY - dy);
            }

            // Observatory Spire Pinnacle Beacon (above dome top)
            for (int dy = 1; dy <= 8; dy++)
                AddTile(list, "Spire Beacon", ox + cx, domeCenterY - domeRadius - dy, (dy == 8) ? TileID.DiamondGemspark : gold);

            AddObservatoryWarmLightingAndDecor(list, ox, oy);
            AddObservatorySkyRailAndCloudTerraces(list, ox, oy);

            return list;
        }

        // =========================================================================
        // MEGABUILD #4: GRAND CRYSTAL BOTANICAL CONSERVATORY (104x36!)
        // Relocates any accidental Space-layer copy & old tiny SkyHouse, then builds on natural Forest ground
        // with full Khaios terrain-blended entryways, 160+ Herb Planters, Marble Fountain & 4 Bright Garden Suites!
        // =========================================================================

        public bool QueueCrystalConservatory(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_crystal_conservatory"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            Rectangle oldSkyCn = (ConservatoryBounds.Width > 0 && ConservatoryBounds.Y < 350) ? ConservatoryBounds : Rectangle.Empty;
            if (oldSkyCn.Width > 0)
                ConservatoryBounds = Rectangle.Empty; // Clear stale space bounds before site scan!

            if (!TryFindConservatorySite(out int ox, out int oy))
            {
                if (oldSkyCn.Width > 0) ConservatoryBounds = oldSkyCn;
                return false;
            }

            var actions = new List<GuildArchitectSystem.BuildAction>(6200);

            // Clean up old Space-layer Conservatory + tiny old yellow-roof SkyHouse beside it (relocating NPCs safely first!)
            if (oldSkyCn.Width > 0)
            {
                int cleanX0 = Math.Max(50, oldSkyCn.X - 88);
                int cleanX1 = Math.Min(Main.maxTilesX - 50, oldSkyCn.Right + 8);
                int cleanY0 = Math.Max(50, oldSkyCn.Y - 10);
                int cleanY1 = Math.Min(340, oldSkyCn.Bottom + 30);
                RelocateNpcsOutOfBox(cleanX0, cleanY0, cleanX1, cleanY1);
                for (int y = cleanY0; y <= cleanY1; y++)
                {
                    for (int x = cleanX0; x <= cleanX1; x++)
                    {
                        if (!CanSafelyEditTile(x, y)) continue;
                        if (ContainsPad(ObservatoryBounds, x, y, 4)) continue;
                        Tile t = Framing.GetTileSafely(x, y);
                        if (t.HasTile && (t.TileType == TileID.Cloud || t.TileType == TileID.RainCloud))
                            continue;
                        if (t.HasTile) AddClearTile(actions, "Removing Space Conservatory", x, y);
                        if (t.WallType > 0) AddClearWall(actions, "Removing Space Conservatory", x, y);
                    }
                }
            }

            var roomCenters = new List<Point>();
            actions.AddRange(GenerateConservatoryBlueprint(ox, oy, roomCenters));
            if (actions.Count == 0)
                return false;

            ConservatoryBounds = new Rectangle(ox - 2, oy - ConservatoryHeight - 2, ConservatoryWidth + 4, ConservatoryHeight + 6);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Argo";

            return arch.QueueExternalProject(
                owner,
                "mega_crystal_conservatory",
                "megabuild",
                "Grand Crystal Botanical Conservatory (104x36)",
                builderPref,
                ox + ConservatoryWidth / 2,
                oy - 6,
                actions,
                null,
                (pOwner, who) =>
                {
                    CrystalConservatoryBuilt = true;
                    SaveMegaJsonMirror();
                    int moved = RelocateHomelessIntoMegaRooms(roomCenters);
                    if (ShowChat())
                    {
                        Main.NewText(
                            "[MEGA ARCHITECT] " + who + " completed THE GRAND CRYSTAL BOTANICAL CONSERVATORY (104x36) on natural ground with sloped entryways, 160+ Herb Planters & 4 Garden Suites!" +
                            (moved > 0 ? (" (" + moved + " villagers moved in!)") : ""),
                            MegaChatColor);
                    }
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + ConservatoryWidth / 2, oy - 14, "CrystalConservatory", "Grand Crystal Botanical Conservatory", manual: true, widthTiles: 118, heightTiles: 56);
                });
        }

        private bool TryFindConservatorySite(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;
            int spawnX = Main.spawnTileX;

            for (int dist = 85; dist <= 460; dist += 10)
            {
                for (int dir = -1; dir <= 1; dir += 2)
                {
                    int ox = spawnX + dir * dist - ConservatoryWidth / 2;
                    if (ox < 120 || ox + ConservatoryWidth >= Main.maxTilesX - 120)
                        continue;
                    int oy = ComputeNaturalFloorY(ox, ConservatoryWidth);
                    if (!IsSiteClearForMegaSurface(ox, oy - ConservatoryHeight, ConservatoryWidth, ConservatoryHeight + 4))
                        continue;
                    originX = ox;
                    originY = oy;
                    return true;
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateConservatoryBlueprint(int ox, int oy, List<Point> roomCenters)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(4200);
            int marble = TileID.MarbleBlock;
            int slab = TileID.StoneSlab;
            int glass = TileID.Glass;
            int mCol = TileID.MarbleColumn;

            // Phase 1: Clear footprint
            for (int dy = -ConservatoryHeight; dy <= 0; dy++)
                for (int dx = 0; dx < ConservatoryWidth; dx++)
                {
                    AddClearTile(list, "Site Clearing", ox + dx, oy + dy);
                    AddClearWall(list, "Site Clearing", ox + dx, oy + dy);
                }

            // Phase 2: Marble foundation piers + grand promenade floor
            for (int dx = 0; dx < ConservatoryWidth; dx++)
            {
                AddTile(list, "Marble Floor", ox + dx, oy, (dx % 4 == 0) ? slab : marble);
                if (dx == 0 || dx == 20 || dx == 52 || dx == 83 || dx == 103 || dx % 12 == 0)
                {
                    for (int d = 1; d <= 14; d++)
                    {
                        int fy = oy + d;
                        if (fy >= Main.maxTilesY - 50) break;
                        Tile ft = Framing.GetTileSafely(ox + dx, fy);
                        if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType]) break;
                        AddTile(list, "Foundations", ox + dx, fy, slab);
                    }
                }
            }

            // Phase 3: Flanking Marble Garden Pavilions (West dx=0..20 & East dx=83..103 — 4 cozy NPC Suites!)
            int[] pavStarts = new int[] { 0, 83 };
            for (int p = 0; p < pavStarts.Length; p++)
            {
                int px0 = pavStarts[p];
                int px1 = px0 + 20;
                for (int dy = -16; dy <= -1; dy++)
                {
                    if (dy <= -6 || dy >= -1)
                    {
                        if (dy <= -6)
                        {
                            AddTile(list, "Garden Pavilions", ox + px0, oy + dy, marble);
                            AddTile(list, "Garden Pavilions", ox + px1, oy + dy, marble);
                        }
                    }
                    if (dy != -8 && dy != -1 && dy != -2 && dy != -3 && dy != -9 && dy != -10 && dy != -11)
                        AddTile(list, "Garden Pavilions", ox + px0 + 10, oy + dy, marble);
                }
                for (int dx = px0; dx <= px1; dx++)
                {
                    AddTile(list, "Garden Pavilions", ox + dx, oy - 8, (dx >= px0 + 4 && dx <= px0 + 6) ? TileID.Platforms : marble);
                    AddTile(list, "Garden Pavilions", ox + dx, oy - 16, slab);
                }
                // Curved glass-and-marble pavilion roof
                for (int step = 0; step < 5; step++)
                {
                    int dy = -17 - step;
                    for (int dx = px0 + step * 2; dx <= px1 - step * 2; dx++)
                        AddTile(list, "Pavilion Roof", ox + dx, oy + dy, (step % 2 == 0) ? TileID.BlueDynastyShingles : glass);
                }
                for (int dy = -15; dy <= -1; dy++)
                {
                    if (dy == -8) continue;
                    for (int dx = px0 + 1; dx <= px1 - 1; dx++)
                    {
                        bool win = (dx % 10 >= 3 && dx % 10 <= 7) && ((dy >= -6 && dy <= -3) || (dy >= -14 && dy <= -11));
                        AddWall(list, "Pavilion Walls", ox + dx, oy + dy, win ? WallID.Glass : WallID.MarbleBlock);
                    }
                }
                // Doors & furniture for 2 rooms per pavilion (4 rooms total)
                int[] fyArr = new int[] { oy, oy - 8 };
                for (int f = 0; f < fyArr.Length; f++)
                {
                    int fy = fyArr[f];
                    AddObj(list, "Pavilion Decor", ox + px0, fy - 3, TileID.ClosedDoor, 0, 1);
                    AddObj(list, "Pavilion Decor", ox + px0 + 10, fy - 3, TileID.ClosedDoor, 0, 1);
                    AddObj(list, "Pavilion Decor", ox + px1, fy - 3, TileID.ClosedDoor, 0, 1);
                    AddObj(list, "Pavilion Decor", ox + px0 + 3, fy - 2, TileID.Tables, 0, 1);
                    AddObj(list, "Pavilion Decor", ox + px0 + 2, fy - 2, TileID.Chairs, 0, 1);
                    AddObj(list, "Pavilion Decor", ox + px0 + 14, fy - 2, TileID.Tables, 0, 1);
                    AddObj(list, "Pavilion Decor", ox + px0 + 17, fy - 2, TileID.Chairs, 0, -1);
                    AddObj(list, "Lighting", ox + px0 + 5, fy - 7, TileID.HangingLanterns, 0, 1);
                    AddObj(list, "Lighting", ox + px0 + 15, fy - 7, TileID.HangingLanterns, 0, 1);
                    roomCenters.Add(new Point(ox + px0 + 5, fy - 4));
                    roomCenters.Add(new Point(ox + px0 + 15, fy - 4));
                }
            }

            // Phase 4: Central Triple-Arch Victorian Glass Dome Conservatory (dx = 21..82, height 34!)
            int atriumBaseY = oy - 12;
            int mainR = 20;
            int midX = 52;
            // Lower Atrium Glass Wall + Iron Truss Ribs
            for (int dy = -12; dy <= -1; dy++)
            {
                for (int dx = 21; dx <= 82; dx++)
                {
                    bool rib = (dx % 10 == 2);
                    AddWall(list, "Crystal Atrium", ox + dx, oy + dy, rib ? WallID.WroughtIronFence : WallID.Glass);
                    if (rib && dy >= -11)
                    {
                        AddTile(list, "Crystal Atrium", ox + dx, oy + dy, mCol);
                        AddActuate(list, "Crystal Atrium", ox + dx, oy + dy);
                    }
                }
            }
            // Grand Central Pixel-Circle Glass Dome (radius 20 -> 41 tiles wide, apex at dy = -32!) + Flanking Side Domes!
            for (int dy = -mainR; dy <= 0; dy++)
            {
                for (int dx = -mainR; dx <= mainR; dx++)
                {
                    int d2 = dx * dx + dy * dy;
                    int tx = ox + midX + dx;
                    int ty = atriumBaseY + dy;
                    if (d2 <= (mainR - 1) * (mainR - 1))
                        AddWall(list, "Crystal Dome", tx, ty, (Math.Abs(dx) % 8 == 0) ? WallID.WroughtIronFence : WallID.Glass);
                    if (d2 <= mainR * mainR && d2 >= (mainR - 1) * (mainR - 1))
                        AddTile(list, "Crystal Dome", tx, ty, (Math.Abs(dx) % 6 == 0) ? marble : glass);
                }
            }
            // Side arched glass roofs connecting Pavilions (dx=21..32 and dx=72..82)
            for (int dx = 21; dx <= 32; dx++)
            {
                int archH = 12 + (int)Math.Round(Math.Sin(((dx - 21) / 11.0) * Math.PI) * 5.0);
                AddTile(list, "Crystal Dome", ox + dx, oy - archH, glass);
                for (int dy = -archH + 1; dy <= -12; dy++)
                    AddWall(list, "Crystal Dome", ox + dx, oy + dy, WallID.Glass);
            }
            for (int dx = 72; dx <= 82; dx++)
            {
                int archH = 12 + (int)Math.Round(Math.Sin(((dx - 72) / 10.0) * Math.PI) * 5.0);
                AddTile(list, "Crystal Dome", ox + dx, oy - archH, glass);
                for (int dy = -archH + 1; dy <= -12; dy++)
                    AddWall(list, "Crystal Dome", ox + dx, oy + dy, WallID.Glass);
            }

            // Phase 5: 3-Tier Herb Planter Box Rows (160+ Planters!) + Central Atrium Marble Water Fountain!
            int[] planterYs = new int[] { oy - 6, oy - 11, oy - 16 };
            for (int p = 0; p < planterYs.Length; p++)
            {
                int py = planterYs[p];
                int spanMin = (p == 2) ? 35 : 23;
                int spanMax = (p == 2) ? 69 : 80;
                for (int dx = spanMin; dx <= spanMax; dx++)
                {
                    if (p == 0 && dx >= 46 && dx <= 58) continue; // Open space above Central Atrium Fountain!
                    AddTile(list, "Herb Planters", ox + dx, py, TileID.PlanterBox, p % 7);
                }
            }
            // Central Atrium Marble Fountain (dx = 48..56)
            AddTile(list, "Atrium Fountain", ox + 48, oy - 1, marble);
            AddTile(list, "Atrium Fountain", ox + 56, oy - 1, marble);
            for (int dx = 49; dx <= 55; dx++) AddWater(list, "Atrium Fountain", ox + dx, oy - 1);
            for (int dy = -1; dy >= -5; dy--)
            {
                AddTile(list, "Atrium Fountain", ox + 52, oy + dy, TileID.Waterfall);
                AddActuate(list, "Atrium Fountain", ox + 52, oy + dy);
            }

            // Hanging Crystal Chandeliers under the Dome + Universal Terrain Blending!
            int[] chXs = new int[] { 38, 52, 66 };
            for (int i = 0; i < chXs.Length; i++)
                AddObj(list, "Atrium Lighting", ox + chXs[i], oy - 22, TileID.Chandeliers, 0, 1);

            AddSolidFoundationSkirt(list, ox, oy, ConservatoryWidth, marble, slab);
            AddTerrainBlendedEntryway(list, ox, oy, ConservatoryWidth, isEastSide: false, marble, slab, WallID.MarbleBlock);
            AddTerrainBlendedEntryway(list, ox, oy, ConservatoryWidth, isEastSide: true, marble, slab, WallID.MarbleBlock);

            return list;
        }

        // =========================================================================
        // MEGABUILD #5: GRAND YGGDRASIL WORLD-TREE HOUSE HOTEL (112x86 — 14 COZY SUITES!)
        // Sweeping Living-Wood World-Tree integrated with Grand Aincrad Imperial framing:
        // Flared Roots gripping hills, Arched Root Lobby, Carved Trunk Spiral Core, 5 Sculpted Leaf Canopy Clusters,
        // Hanging Branch Sky-Bridges, Warm Chandeliers/Lanterns, and 14 Spacious NPC & Touhou Suites!
        // =========================================================================

        public bool QueueYggdrasilTreeHotel(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_tree_hotel"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            if (!TryFindTreeHotelSite(out int ox, out int oy))
                return false;

            var roomCenters = new List<Point>();
            List<GuildArchitectSystem.BuildAction> actions = GenerateYggdrasilTreeHotelBlueprint(ox, oy, roomCenters);
            if (actions.Count == 0)
                return false;

            TreeHotelBounds = new Rectangle(ox - 2, oy - TreeHotelHeight - 2, TreeHotelWidth + 4, TreeHotelHeight + 6);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Leafa";

            return arch.QueueExternalProject(
                owner,
                "mega_tree_hotel",
                "megabuild",
                "Grand Yggdrasil World-Tree House Hotel (112x86, 14 Suites)",
                builderPref,
                ox + TreeHotelWidth / 2,
                oy - 14,
                actions,
                null,
                (pOwner, who) =>
                {
                    YggdrasilTreeHotelBuilt = true;
                    SaveMegaJsonMirror();
                    int moved = RelocateHomelessIntoMegaRooms(roomCenters);
                    if (ShowChat())
                    {
                        Main.NewText(
                            "[MEGA ARCHITECT] " + who + " & the SAO Guild completed THE GRAND YGGDRASIL WORLD-TREE HOUSE HOTEL (112x86, 14 Suites)!" +
                            (moved > 0 ? (" (" + moved + " villagers moved in!)") : " Plenty of cozy treehouse rooms ready for Town & Touhou NPCs!"),
                            MegaChatColor);
                    }
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + TreeHotelWidth / 2, oy - 36, "YggdrasilTreeHotel", "Grand Yggdrasil World-Tree Hotel", manual: true, widthTiles: 130, heightTiles: 96);
                });
        }

        private bool TryFindTreeHotelSite(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;
            int spawnX = Main.spawnTileX;

            // Search West & East of Home Base on lush natural ground (clear of Castle, Conservatory, Forest Pylon & Magic Storage!)
            for (int dist = 140; dist <= 620; dist += 12)
            {
                for (int dir = -1; dir <= 1; dir += 2)
                {
                    int ox = spawnX + dir * dist - TreeHotelWidth / 2;
                    if (ox < 140 || ox + TreeHotelWidth >= Main.maxTilesX - 140)
                        continue;
                    int oy = ComputeNaturalFloorY(ox, TreeHotelWidth);
                    if (oy < 360 || oy - TreeHotelHeight < 75)
                        continue;
                    if (!IsSiteClearForMegaSurface(ox, oy - TreeHotelHeight, TreeHotelWidth, TreeHotelHeight + 4))
                        continue;
                    originX = ox;
                    originY = oy;
                    return true;
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateYggdrasilTreeHotelBlueprint(int ox, int oy, List<Point> roomCenters)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(8600);
            int wood = TileID.LivingWood;
            int leaf = TileID.LeafBlock;
            int stone = TileID.StoneSlab;
            int marble = TileID.MarbleBlock;
            int beam = TileID.WoodenBeam;
            int roof = TileID.RedDynastyShingles;
            int cx = TreeHotelWidth / 2; // 56

            // --- PHASE 1: CLEAR FOOTPRINT ---
            for (int dy = -TreeHotelHeight; dy <= 0; dy++)
            {
                for (int dx = 0; dx < TreeHotelWidth; dx++)
                {
                    AddClearTile(list, "Clearing Glade", ox + dx, oy + dy);
                    AddClearWall(list, "Clearing Glade", ox + dx, oy + dy);
                }
            }

            // --- PHASE 2: SOLID ROOT FOUNDATION SKIRT + FLARED LIVING-WOOD BUTTRESS ROOTS ---
            AddSolidFoundationSkirt(list, ox + 12, oy, TreeHotelWidth - 24, wood, stone);
            for (int dx = 12; dx <= TreeHotelWidth - 13; dx++)
                AddTile(list, "Root Deck", ox + dx, oy, (dx >= 44 && dx <= 68 && dx % 4 == 0) ? marble : wood);

            // Sweeping flared tree roots gripping ground from dx=4..28 (West) & dx=84..107 (East)!
            for (int i = 0; i < 20; i++)
            {
                int rh = Math.Max(1, (20 - i) / 3);
                for (int dy = -rh; dy <= 2; dy++)
                {
                    AddTile(list, "Flared Roots", ox + 26 - i, oy + dy, wood);
                    AddTile(list, "Flared Roots", ox + 85 + i, oy + dy, wood);
                }
                AddSlope(list, "Flared Roots", ox + 26 - i, oy - rh, 2);
                AddSlope(list, "Flared Roots", ox + 85 + i, oy - rh, 1);
            }

            // --- PHASE 3: 5 SCULPTED LUSH LEAF CANOPY CLUSTERS (BACKDROP WALLS + CURVED LEAF SILHOUETTE!) ---
            // (cx, cy, rx, ry)
            int[,] lobes = new int[,]
            {
                { cx, -64, 34, 21 },      // Towering Central Crown
                { cx - 28, -50, 24, 16 }, // West Upper Bough Canopy
                { cx + 28, -50, 24, 16 }, // East Upper Bough Canopy
                { cx - 36, -34, 19, 13 }, // West Lower Bough Canopy
                { cx + 36, -34, 19, 13 }  // East Lower Bough Canopy
            };
            for (int li = 0; li < lobes.GetLength(0); li++)
            {
                int lx = lobes[li, 0];
                int ly = lobes[li, 1];
                int rx = lobes[li, 2];
                int ry = lobes[li, 3];
                for (int dy = -ry; dy <= ry; dy++)
                {
                    for (int dx = -rx; dx <= rx; dx++)
                    {
                        float nx = dx / (float)rx;
                        float ny = dy / (float)ry;
                        float d2 = nx * nx + ny * ny;
                        int tx = ox + lx + dx;
                        int ty = oy + ly + dy;
                        if (d2 <= 0.96f)
                            AddWall(list, "World-Tree Canopy", tx, ty, WallID.LivingLeaf);
                        if (d2 <= 1.04f && d2 >= 0.72f)
                            AddTile(list, "World-Tree Canopy", tx, ty, leaf);
                    }
                }
            }

            // --- PHASE 4: MASSIVE CARVED LIVING-WOOD TRUNK (dx = 34..78, dy = 0..-54) + 5 STORY HOTEL FLOORS! ---
            // 2-tile-thick Living Wood outer trunk walls with gentle organic taper + open TallGate root entrances!
            for (int dy = -52; dy <= -1; dy++)
            {
                int pinch = (dy <= -12 && dy >= -36) ? 2 : 0;
                int xL = 34 + pinch;
                int xR = 78 - pinch;
                bool isGate = dy >= -5;
                if (!isGate)
                {
                    AddTile(list, "Carved Trunk", ox + xL, oy + dy, wood);
                    AddTile(list, "Carved Trunk", ox + xL + 1, oy + dy, wood);
                    AddTile(list, "Carved Trunk", ox + xR - 1, oy + dy, wood);
                    AddTile(list, "Carved Trunk", ox + xR, oy + dy, wood);
                }
                for (int dx = xL + 2; dx <= xR - 2; dx++)
                {
                    bool isWin = (dx >= cx - 2 && dx <= cx + 2 && (dy == -5 || dy == -4 || dy == -15 || dy == -14 || dy == -25 || dy == -24 || dy == -35 || dy == -34 || dy == -45 || dy == -44))
                                 || ((dx >= 41 && dx <= 43 || dx >= 69 && dx <= 71) && (dy % 10 == -4 || dy % 10 == -5));
                    int wt = isWin ? WallID.YellowStainedGlass : ((Math.Abs(dy) % 10 == 1) ? WallID.Planked : WallID.LivingWood);
                    AddWall(list, "Trunk Interior", ox + dx, oy + dy, wt);
                }
            }

            // Grand Spiral Staircase Core & 5 Trunk Floor Decks (dy = -10, -20, -30, -40, -50) -> 8 Trunk Suites + Grand Lobby!
            int[] trunkFloors = new int[] { -10, -20, -30, -40, -50 };
            for (int f = 0; f < trunkFloors.Length; f++)
            {
                int fy = trunkFloors[f];
                for (int dx = 36; dx <= 76; dx++)
                {
                    bool stair = f < 4 && (dx >= cx - 3 && dx <= cx + 3);
                    AddTile(list, "Hotel Decks", ox + dx, oy + fy, stair ? TileID.Platforms : wood);
                }
            }
            // Actuated central spiral wooden-beam core column + vertical dividers on floors 1..4 (2 wide suites per floor = 8 suites!)
            for (int dy = -1; dy >= -49; dy--)
            {
                AddTile(list, "Spiral Core", ox + cx - 4, oy + dy, beam);
                AddActuate(list, "Spiral Core", ox + cx - 4, oy + dy);
                AddTile(list, "Spiral Core", ox + cx + 4, oy + dy, beam);
                AddActuate(list, "Spiral Core", ox + cx + 4, oy + dy);
            }
            // Ground Floor Grand Root Lobby (Fireplace, Piano, Clock, Chandeliers, TallGates!)
            AddObj(list, "Root Lobby", ox + 34, oy - 5, TileID.TallGateClosed, 0, 1);
            AddObj(list, "Root Lobby", ox + 77, oy - 5, TileID.TallGateClosed, 0, 1);
            AddObj(list, "Root Lobby", ox + cx - 1, oy - 2, TileID.Fireplace, 0, 1);
            AddObj(list, "Root Lobby", ox + 42, oy - 2, TileID.Pianos, 0, 1);
            AddObj(list, "Root Lobby", ox + 68, oy - 5, TileID.GrandfatherClocks, 0, 1);
            AddObj(list, "Lobby Lighting", ox + 43, oy - 9, TileID.Chandeliers, 0, 1);
            AddObj(list, "Lobby Lighting", ox + cx, oy - 9, TileID.Chandeliers, 0, 1);
            AddObj(list, "Lobby Lighting", ox + 69, oy - 9, TileID.Chandeliers, 0, 1);

            // 8 Spacious Trunk Hotel Suites (Floors dy=-10, -20, -30, -40; Left wing dx=37..51 & Right wing dx=61..75!)
            for (int f = 0; f < 4; f++)
            {
                int fy = oy + trunkFloors[f];
                // Divider walls framing central spiral atrium (with open walk-through doors!)
                for (int d = -9; d <= -4; d++)
                {
                    AddTile(list, "Trunk Suites", ox + 51, fy + d, wood);
                    AddTile(list, "Trunk Suites", ox + 61, fy + d, wood);
                }
                AddObj(list, "Trunk Suites", ox + 51, fy - 3, TileID.ClosedDoor, 0, 1);
                AddObj(list, "Trunk Suites", ox + 61, fy - 3, TileID.ClosedDoor, 0, 1);

                // Left Suite (dx = 38..50)
                AddObj(list, "Suite Furniture", ox + 42, fy - 2, TileID.Tables, 0, 1);
                AddObj(list, "Suite Furniture", ox + 41, fy - 2, TileID.Chairs, 0, 1);
                AddObj(list, "Suite Furniture", ox + 46, fy - 4, TileID.Bookcases, 0, 1);
                AddObj(list, "Suite Lighting", ox + 44, fy - 9, TileID.Chandeliers, 0, 1);
                AddObj(list, "Suite Lighting", ox + 39, fy - 6, TileID.Torches, 0, 0);
                roomCenters.Add(new Point(ox + 44, fy - 4));

                // Right Suite (dx = 62..74)
                AddObj(list, "Suite Furniture", ox + 67, fy - 2, TileID.Tables, 0, 1);
                AddObj(list, "Suite Furniture", ox + 70, fy - 2, TileID.Chairs, 0, -1);
                AddObj(list, "Suite Furniture", ox + 63, fy - 4, TileID.Bookcases, 0, 1);
                AddObj(list, "Suite Lighting", ox + 68, fy - 9, TileID.Chandeliers, 0, 1);
                AddObj(list, "Suite Lighting", ox + 73, fy - 6, TileID.Torches, 0, 0);
                roomCenters.Add(new Point(ox + 68, fy - 4));
            }

            // --- PHASE 5: 6 CANTILEVERED CANOPY BOUGH TREEHOUSE SUITES (3 WEST BOUGHS + 3 EAST BOUGHS = 14 TOTAL SUITES!) ---
            // Each bough has an arched Imperial Red Dynasty Shingles gable cap + glowing windows + sky-bridge to trunk!
            int[,] boughs = new int[,]
            {
                { 10, -20, 18 }, // West Lower Bough Suite
                { 84, -20, 18 }, // East Lower Bough Suite
                { 12, -34, 18 }, // West Mid Bough Suite
                { 82, -34, 18 }, // East Mid Bough Suite
                { 20, -48, 18 }, // West Crown Bough Suite
                { 74, -48, 18 }  // East Crown Bough Suite
            };
            for (int b = 0; b < boughs.GetLength(0); b++)
            {
                int bx0 = boughs[b, 0];
                int by = oy + boughs[b, 1];
                int bw = boughs[b, 2];
                int bx1 = bx0 + bw - 1;
                bool isWest = bx0 < cx;

                // Heavy living-wood bough branch connecting suite cleanly back into the main trunk!
                int bridgeStart = isWest ? bx1 : 76;
                int bridgeEnd = isWest ? 36 : bx0;
                for (int dx = bridgeStart; dx <= bridgeEnd; dx++)
                {
                    AddTile(list, "Treehouse Boughs", ox + dx, by, TileID.Platforms);
                    AddTile(list, "Treehouse Boughs", ox + dx, by + 1, wood);
                    AddWall(list, "Treehouse Boughs", ox + dx, by - 1, WallID.WroughtIronFence);
                }
                // Clear door opening into trunk on bough bridge level
                int trunkEdge = isWest ? 36 : 76;
                for (int dy = -3; dy <= -1; dy++)
                {
                    AddClearTile(list, "Bough Doors", ox + trunkEdge, by + dy);
                    AddClearTile(list, "Bough Doors", ox + trunkEdge + (isWest ? 1 : -1), by + dy);
                }

                // Clear interior of this treehouse suite so leaf canopy never blocks room validity!
                for (int dy = -8; dy <= -1; dy++)
                    for (int dx = bx0 + 1; dx <= bx1 - 1; dx++)
                        AddClearTile(list, "Canopy Suites", ox + dx, by + dy);

                // Floor, walls, curved Aincrad Imperial roof eaves, stained glass & cozy furnishings!
                for (int dx = bx0; dx <= bx1; dx++)
                {
                    AddTile(list, "Canopy Suites", ox + dx, by, wood);
                    AddTile(list, "Canopy Suites", ox + dx, by + 1, wood);
                    AddTile(list, "Canopy Suites", ox + dx, by - 9, wood);
                }
                for (int dy = -8; dy <= -4; dy++)
                {
                    AddTile(list, "Canopy Suites", ox + bx0, by + dy, wood);
                    AddTile(list, "Canopy Suites", ox + bx1, by + dy, wood);
                }
                // Matching Aincrad Red Dynasty Shingles sloped gable roof crowning every treehouse bough!
                for (int step = 0; step < 4; step++)
                {
                    int ry = by - 10 - step;
                    for (int dx = bx0 - 1 + step * 2; dx <= bx1 + 1 - step * 2; dx++)
                        AddTile(list, "Bough Roofs", ox + dx, ry, roof);
                    AddSlope(list, "Bough Roofs", ox + bx0 - 1 + step * 2, ry, 2);
                    AddSlope(list, "Bough Roofs", ox + bx1 + 1 - step * 2, ry, 1);
                }
                for (int dy = -8; dy <= -1; dy++)
                {
                    for (int dx = bx0 + 1; dx <= bx1 - 1; dx++)
                    {
                        bool win = dy >= -6 && dy <= -3 && dx >= bx0 + 6 && dx <= bx1 - 6;
                        AddWall(list, "Canopy Suites", ox + dx, by + dy, win ? WallID.YellowStainedGlass : WallID.LivingWood);
                    }
                }
                AddObj(list, "Canopy Suites", ox + bx0, by - 3, TileID.ClosedDoor, 0, 1);
                AddObj(list, "Canopy Suites", ox + bx1, by - 3, TileID.ClosedDoor, 0, 1);
                AddObj(list, "Canopy Suites", ox + bx0 + 5, by - 2, TileID.Tables, 0, 1);
                AddObj(list, "Canopy Suites", ox + bx0 + 4, by - 2, TileID.Chairs, 0, 1);
                AddObj(list, "Canopy Suites", ox + bx0 + 11, by - 2, TileID.Chairs, 0, -1);
                AddObj(list, "Canopy Suites", ox + bx0 + 9, by - 8, TileID.Chandeliers, 0, 1);
                AddObj(list, "Canopy Suites", ox + bx0 + 2, by - 6, TileID.Torches, 0, 0);
                AddObj(list, "Canopy Suites", ox + bx1 - 2, by - 6, TileID.Torches, 0, 0);
                roomCenters.Add(new Point(ox + bx0 + bw / 2, by - 4));
            }

            // Hanging Golden Lanterns under canopy boughs + Grand Terrain-Blended Entryways on BOTH root flanks!
            int[] glowXs = new int[] { 22, 32, 80, 90 };
            for (int i = 0; i < glowXs.Length; i++)
                AddObj(list, "Canopy Glow", ox + glowXs[i], oy - 18, TileID.HangingLanterns, 0, 1);

            AddTerrainBlendedEntryway(list, ox + 12, oy, TreeHotelWidth - 24, isEastSide: false, stone, wood, WallID.LivingWood);
            AddTerrainBlendedEntryway(list, ox + 12, oy, TreeHotelWidth - 24, isEastSide: true, stone, wood, WallID.LivingWood);

            return list;
        }

        // =========================================================================
        // RETIRED LEGACY BOX & MISMATCHED SMALL STILT-HOUSE CLEANUP CREW
        // Safely relocates NPCs into our grand new Imperial suites first, NEVER touches Pylons,
        // Magic Storage, Chests, Crafting Stations, Boss Relics, or Megabuilds!
        // =========================================================================

        public bool QueueCleanOutOfPlaceBoxes(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_retired_boxes"))
                return false;

            var actions = new List<GuildArchitectSystem.BuildAction>(2200);
            int boxesFound = 0;

            // 1. Scan Home Base West/East corridor (spawnX - 420 .. spawnX + 320) for mismatched legacy blue-roof stilt inns & tiny wood shoeboxes
            //    (strictly skipping a 26-tile shield around EVERY active Pylon, 14-tile shield around Magic Storage, and ALL Megabuilds!)
            var pylonCoords = new List<Point>();
            if (Main.PylonSystem != null && Main.PylonSystem.Pylons != null)
            {
                foreach (TeleportPylonInfo pi in Main.PylonSystem.Pylons)
                    pylonCoords.Add(new Point(pi.PositionInTiles.X, pi.PositionInTiles.Y));
            }

            // Collect candidate search windows: Home Base corridor + 24..95t flanks around each surface Pylon (catches hilltop wood boxes like Jungle!)
            var scanBands = new List<Point>();
            scanBands.Add(new Point(Math.Max(80, Main.spawnTileX - 420), Math.Min(Main.maxTilesX - 80, Main.spawnTileX + 180)));
            for (int p = 0; p < pylonCoords.Count; p++)
            {
                Point pp = pylonCoords[p];
                if (pp.Y > (int)Main.worldSurface + 40) continue; // Surface pylons only
                scanBands.Add(new Point(Math.Max(80, pp.X - 96), Math.Min(Main.maxTilesX - 80, pp.X + 96)));
            }

            var visitedSeeds = new HashSet<long>();
            for (int bi = 0; bi < scanBands.Count; bi++)
            {
                int sx0 = scanBands[bi].X;
                int sx1 = scanBands[bi].Y;
                for (int x = sx0; x <= sx1; x += 6)
                {
                    int sy = WorldBiomeLocator.FindSurfaceY(x);
                    for (int y = Math.Max(80, sy - 26); y <= Math.Min((int)Main.worldSurface + 10, sy + 4); y += 4)
                    {
                        if (IsInsideAnyMegaStructure(x, y, 6)) continue;
                        if (IsNearAnyPylon(pylonCoords, x, y, 22)) continue;
                        if (IsMagicStorageOrContainerProtected(x, y, 14)) continue;

                        Tile t = Framing.GetTileSafely(x, y);
                        bool isLegacyBoxWall = t.WallType == WallID.Wood || t.WallType == WallID.Planked || t.WallType == WallID.GrayBrick;
                        if (!isLegacyBoxWall) continue;

                        // Flood-find the bounding box of this small isolated legacy house!
                        if (!TryMeasureSmallLegacyBox(x, y, pylonCoords, visitedSeeds, out Rectangle box))
                            continue;

                        // Must be a retired small box / stilt inn (width 8..42, height 5..24) with ZERO chests/stations/pylons!
                        if (box.Width < 7 || box.Width > 44 || box.Height < 5 || box.Height > 26)
                            continue;

                        boxesFound++;
                        RelocateNpcsOutOfBox(box.X - 2, box.Y - 2, box.Right + 2, box.Bottom + 2);

                        // Clear the house + any skinny support stilts hanging directly beneath it!
                        int clearBot = Math.Min((int)Main.worldSurface + 24, box.Bottom + 14);
                        for (int cy = box.Y - 5; cy <= clearBot; cy++)
                        {
                            for (int cx = box.X - 2; cx <= box.Right + 2; cx++)
                            {
                                if (!CanSafelyEditTile(cx, cy) || IsNearAnyPylon(pylonCoords, cx, cy, 18) || IsInsideAnyMegaStructure(cx, cy, 4))
                                    continue;
                                Tile ct = Framing.GetTileSafely(cx, cy);
                                if (cy <= box.Bottom + 1)
                                {
                                    // Preserve natural earth below the floor!
                                    if (ct.HasTile && (ct.TileType == TileID.Dirt || ct.TileType == TileID.Grass || ct.TileType == TileID.Stone ||
                                                       ct.TileType == TileID.Mud || ct.TileType == TileID.JungleGrass || ct.TileType == TileID.Sand || ct.TileType == TileID.SnowBlock))
                                        continue;
                                    if (ct.HasTile) AddClearTile(actions, "Retiring Old Box", cx, cy);
                                    if (ct.WallType > 0) AddClearWall(actions, "Retiring Old Box", cx, cy);
                                }
                                else if (ct.HasTile && (ct.TileType == TileID.WoodenBeam || ct.TileType == TileID.GrayBrick || ct.TileType == TileID.WoodBlock))
                                {
                                    AddClearTile(actions, "Clearing Old Stilts", cx, cy);
                                }
                            }
                        }
                    }
                }
            }

            if (actions.Count < 8)
            {
                OutOfPlaceBoxesCleaned = true;
                SaveMegaJsonMirror();
                return false;
            }

            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Yuuki";
            return arch.QueueExternalProject(
                owner,
                "mega_retired_boxes",
                "base_demolish",
                "Retiring Out-of-Place Legacy Boxes (" + boxesFound + " cleared)",
                builderPref,
                Main.spawnTileX - 120,
                WorldBiomeLocator.FindSurfaceY(Main.spawnTileX - 120),
                actions,
                null,
                (pOwner, who) =>
                {
                    OutOfPlaceBoxesCleaned = true;
                    SaveMegaJsonMirror();
                    if (ShowChat())
                        Main.NewText("[Architect Cleanup] " + who + " safely retired " + boxesFound + " mismatched legacy wooden box/stilt house(s) (all NPCs & Pylons safe)!", MegaChatColor);
                });
        }

        private static bool IsNearAnyPylon(List<Point> pylons, int x, int y, int radius)
        {
            for (int i = 0; i < pylons.Count; i++)
                if (Math.Abs(pylons[i].X - x) <= radius && Math.Abs(pylons[i].Y - y) <= radius)
                    return true;
            return false;
        }

        private bool TryMeasureSmallLegacyBox(int seedX, int seedY, List<Point> pylons, HashSet<long> globalVisited, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            long seedKey = ((long)seedX << 16) | (uint)seedY;
            if (globalVisited.Contains(seedKey))
                return false;

            var q = new Queue<Point>();
            q.Enqueue(new Point(seedX, seedY));
            globalVisited.Add(seedKey);

            int minX = seedX, maxX = seedX, minY = seedY, maxY = seedY;
            int count = 0;
            bool unsafeFound = false;

            while (q.Count > 0 && count < 950)
            {
                Point p = q.Dequeue();
                count++;
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;

                if (maxX - minX > 46 || maxY - minY > 28)
                {
                    unsafeFound = true;
                    break;
                }
                if (IsInsideAnyMegaStructure(p.X, p.Y, 4) || IsNearAnyPylon(pylons, p.X, p.Y, 18) || IsMagicStorageOrContainerProtected(p.X, p.Y, 12))
                {
                    unsafeFound = true;
                    break;
                }

                Tile t = Framing.GetTileSafely(p.X, p.Y);
                if (t.HasTile)
                {
                    int tt = t.TileType;
                    if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t) ||
                        tt == TileID.TeleportationPylon || tt == TileID.Furnaces || tt == TileID.Anvils ||
                        tt == TileID.MythrilAnvil || tt == TileID.TinkerersWorkbench || tt == TileID.AlchemyTable ||
                        tt == TileID.Hellforge || tt == TileID.MasterTrophyBase || tt == TileID.Beds)
                    {
                        unsafeFound = true;
                        break;
                    }
                }

                int[] dxs = new int[] { -1, 1, 0, 0 };
                int[] dys = new int[] { 0, 0, -1, 1 };
                for (int k = 0; k < 4; k++)
                {
                    int nx = p.X + dxs[k];
                    int ny = p.Y + dys[k];
                    if (!WorldGen.InWorld(nx, ny, 45)) continue;
                    long nk = ((long)nx << 16) | (uint)ny;
                    if (globalVisited.Contains(nk)) continue;
                    Tile nt = Framing.GetTileSafely(nx, ny);
                    bool partOfHouse = (nt.WallType > 0 && Main.wallHouse[nt.WallType]) ||
                                       (nt.HasTile && (nt.TileType == TileID.WoodBlock || nt.TileType == TileID.GrayBrick ||
                                                       nt.TileType == TileID.BlueDynastyShingles || nt.TileType == TileID.RedDynastyShingles ||
                                                       nt.TileType == TileID.ClosedDoor || nt.TileType == TileID.OpenDoor ||
                                                       nt.TileType == TileID.Platforms || nt.TileType == TileID.Tables || nt.TileType == TileID.Chairs));
                    if (partOfHouse)
                    {
                        globalVisited.Add(nk);
                        q.Enqueue(new Point(nx, ny));
                    }
                }
            }

            if (unsafeFound || count < 24 || count >= 950)
                return false;

            // Extra check around bounding box border for any chest/pylon/station/trophy!
            for (int x = minX - 3; x <= maxX + 3; x++)
            {
                for (int y = minY - 3; y <= maxY + 3; y++)
                {
                    if (!CanSafelyEditTile(x, y) || IsNearAnyPylon(pylons, x, y, 16) || IsInsideAnyMegaStructure(x, y, 3))
                        return false;
                    Tile bt = Framing.GetTileSafely(x, y);
                    if (bt.HasTile && (bt.TileType == TileID.Furnaces || bt.TileType == TileID.Anvils ||
                                       bt.TileType == TileID.TinkerersWorkbench || bt.TileType == TileID.AlchemyTable ||
                                       bt.TileType == TileID.Hellforge || bt.TileType == TileID.Beds ||
                                       bt.TileType == TileID.TeleportationPylon || TileID.Sets.BasicChest[bt.TileType]))
                        return false;
                }
            }

            bounds = new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
            return true;
        }

        internal static void RelocateNpcsOutOfBox(int x0, int y0, int x1, int y1)
        {
            try
            {
                for (int i = 0; i < Main.maxNPCs; i++)
                {
                    NPC npc = Main.npc[i];
                    if (npc == null || !npc.active || !npc.isLikeATownNPC)
                        continue;
                    bool homeInBox = !npc.homeless && npc.homeTileX >= x0 && npc.homeTileX <= x1 && npc.homeTileY >= y0 && npc.homeTileY <= y1;
                    int tx = (int)(npc.Center.X / 16f);
                    int ty = (int)(npc.Center.Y / 16f);
                    bool bodyInBox = tx >= x0 && tx <= x1 && ty >= y0 && ty <= y1;
                    if (!homeInBox && !bodyInBox) continue;

                    npc.homeless = true;
                    npc.homeTileX = -1;
                    npc.homeTileY = -1;
                    // Move them safely to Spawn surface so they instantly claim a luxury suite in Castle / Treehouse Hotel!
                    int safeX = Main.spawnTileX;
                    int safeY = WorldBiomeLocator.FindSurfaceY(safeX);
                    npc.position = new Vector2(safeX * 16f, (safeY - 2) * 16f);
                    npc.velocity = Vector2.Zero;
                }
            }
            catch { }
        }

        // =========================================================================
        // SHARED HELPERS
        // =========================================================================

        private static void TakeBuff(TileEntity heart, Dictionary<int, int> counts, int itemId, int maxQty, Dictionary<int, int> reserved)
        {
            if (counts != null && counts.TryGetValue(itemId, out int avail) && avail > 0)
            {
                Item w = MagicStorageBridge.WithdrawExact(heart, itemId, Math.Min(avail, maxQty), preferUnprefixed: true);
                if (w != null && !w.IsAir && w.stack > 0)
                    reserved[itemId] = w.stack;
            }
        }

        internal static int RelocateHomelessIntoMegaRooms(List<Point> roomCenters)
        {
            if (roomCenters == null || roomCenters.Count == 0)
                return 0;
            int moved = 0;
            var used = new HashSet<int>();
            for (int i = 0; i < Main.maxNPCs && used.Count < roomCenters.Count; i++)
            {
                NPC npc = Main.npc[i];
                if (npc == null || !npc.active || !npc.isLikeATownNPC || NPCID.Sets.IsTownPet[npc.type] || !npc.homeless)
                    continue;
                for (int r = 0; r < roomCenters.Count; r++)
                {
                    if (used.Contains(r)) continue;
                    int rx = roomCenters[r].X;
                    int ry = roomCenters[r].Y;
                    try
                    {
                        if (!WorldGen.InWorld(rx, ry, 30)) continue;
                        if (!WorldGen.StartRoomCheck(rx, ry) || !WorldGen.RoomNeeds(npc.type)) continue;
                        WorldGen.ScoreRoom(-1, npc.type);
                        if (WorldGen.hiScore <= 0) continue;
                        WorldGen.moveRoom(rx, ry, npc.whoAmI);
                        npc.position = new Vector2(rx * 16f, (ry - 1) * 16f);
                        npc.velocity = Vector2.Zero;
                        npc.homeless = false;
                        used.Add(r);
                        moved++;
                        break;
                    }
                    catch { }
                }
            }
            if (moved > 0)
                TownShopBridge.ClearCache();
            return moved;
        }

        internal static bool ShowChat()
        {
            var cfg = GuildAIConfig.Instance;
            return cfg == null || cfg.ShowGuildChatUpdates;
        }
    }
}
