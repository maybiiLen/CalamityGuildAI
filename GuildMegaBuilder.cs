using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace CalamityGuildAI19
{
    /// <summary>
    /// Monumental Khaios-Style Home Base Megabuild Architect (v5.1.0):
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

        private const int MagicStorageShield = 12;

        public bool ImperialCastleBuilt { get; private set; }
        public bool RomanColosseumBuilt { get; private set; }
        public bool CelestialObservatoryBuilt { get; private set; }
        public bool CrystalConservatoryBuilt { get; private set; }

        public Rectangle CastleBounds { get; private set; } = Rectangle.Empty;
        public Rectangle ColosseumBounds { get; private set; } = Rectangle.Empty;
        public Rectangle ObservatoryBounds { get; private set; } = Rectangle.Empty;
        public Rectangle ConservatoryBounds { get; private set; } = Rectangle.Empty;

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
            CastleBounds = Rectangle.Empty;
            ColosseumBounds = Rectangle.Empty;
            ObservatoryBounds = Rectangle.Empty;
            ConservatoryBounds = Rectangle.Empty;
            failCooldownUntil.Clear();
        }

        public bool IsInsideAnyMegaStructure(int x, int y, int pad = 3)
        {
            return ContainsPad(CastleBounds, x, y, pad) ||
                   ContainsPad(ColosseumBounds, x, y, pad) ||
                   ContainsPad(ObservatoryBounds, x, y, pad) ||
                   ContainsPad(ConservatoryBounds, x, y, pad);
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
            WriteRect(tag, "mc", CastleBounds);
            WriteRect(tag, "co", ColosseumBounds);
            WriteRect(tag, "ob", ObservatoryBounds);
            WriteRect(tag, "cn", ConservatoryBounds);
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
                    CastleBounds = ReadRect(tag, "mc");
                    ColosseumBounds = ReadRect(tag, "co");
                    ObservatoryBounds = ReadRect(tag, "ob");
                    ConservatoryBounds = ReadRect(tag, "cn");
                }
                catch { }
            }

            if (!ImperialCastleBuilt && !RomanColosseumBuilt && !CelestialObservatoryBuilt && !CrystalConservatoryBuilt)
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
            public int[] Mc { get; set; }
            public int[] Co { get; set; }
            public int[] Ob { get; set; }
            public int[] Cn { get; set; }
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
                    Mc = new int[] { CastleBounds.X, CastleBounds.Y, CastleBounds.Width, CastleBounds.Height },
                    Co = new int[] { ColosseumBounds.X, ColosseumBounds.Y, ColosseumBounds.Width, ColosseumBounds.Height },
                    Ob = new int[] { ObservatoryBounds.X, ObservatoryBounds.Y, ObservatoryBounds.Width, ObservatoryBounds.Height },
                    Cn = new int[] { ConservatoryBounds.X, ConservatoryBounds.Y, ConservatoryBounds.Width, ConservatoryBounds.Height }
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
                CastleBounds = ArrRect(dto.Mc);
                ColosseumBounds = ArrRect(dto.Co);
                ObservatoryBounds = ArrRect(dto.Ob);
                ConservatoryBounds = ArrRect(dto.Cn);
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

            // 2. MONUMENTAL ARENA OVERHAUL: Imperial Roman Colosseum Boss Arena (184x54 — replaces plain Spawn platforms!)
            if (!RomanColosseumBuilt && !arch.HasActiveProjectWithId("mega_roman_colosseum") && !IsOnCd("mega_colosseum"))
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

            // 4. ROYAL COURTYARD CRYSTAL PALACE: Grand Botanical Conservatory (104x36!)
            if (!CrystalConservatoryBuilt && !arch.HasActiveProjectWithId("mega_crystal_conservatory") && !IsOnCd("mega_conservatory"))
            {
                if (QueueCrystalConservatory(owner, "Argo"))
                    return true;
                SetCd("mega_conservatory");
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

        private static int ComputeNaturalFloorY(int ox, int width)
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

        private static bool CanSafelyEditTile(int x, int y)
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
            return true;
        }

        private static void AddTile(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, int tileType, int style = 0)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, phase, x, y, tileType, style, 0));
        }

        private static void AddWall(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, int wallType)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, phase, x, y, wallType, 0, 0));
        }

        private static void AddClearTile(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y)
        {
            if (!CanSafelyEditTile(x, y)) return;
            if (Framing.GetTileSafely(x, y).HasTile)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, phase, x, y, 0, 0, 0));
        }

        private static void AddClearWall(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y)
        {
            if (!CanSafelyEditTile(x, y)) return;
            if (Framing.GetTileSafely(x, y).WallType > 0)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearWall, phase, x, y, 0, 0, 0));
        }

        private static void AddObj(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, int tileType, int style = 0, int dir = 1)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, phase, x, y, tileType, style, dir));
        }

        private static void AddSlope(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, int slope)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, phase, x, y, 0, 0, slope));
        }

        private static void AddPaintTile(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, byte paintId)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PaintTile, phase, x, y, paintId, 0, 0));
        }

        private static void AddPaintWall(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y, byte paintId)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PaintWall, phase, x, y, paintId, 0, 0));
        }

        private static void AddActuate(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ActuateTile, phase, x, y, 0, 0, 0));
        }

        private static void AddWater(List<GuildArchitectSystem.BuildAction> list, string phase, int x, int y)
        {
            if (!CanSafelyEditTile(x, y)) return;
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWaterLiquid, phase, x, y, 0, 0, 0));
        }

        // Khaios-style weathered masonry stone blend (deterministic hash so texture looks hand-crafted!)
        private static int KhaiosStone(int x, int y)
        {
            int h = Math.Abs((x * 73856093) ^ (y * 19349663)) % 10;
            if (h <= 2) return TileID.StoneSlab;
            if (h == 3) return TileID.MarbleBlock;
            return TileID.GrayBrick;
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
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + CastleWidth / 2, oy - 24, "MegaCastle", "Grand Aincrad Imperial Castle", manual: false, widthTiles: 148, heightTiles: 74);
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

            return list;
        }

        // =========================================================================
        // MEGABUILD #2: THE IMPERIAL ROMAN COLOSSEUM BOSS ARENA (184x54!)
        // Replaces plain boring Spawn arena platforms right above Spawn while keeping Magic Storage 100% untouched!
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
            int ox = Math.Clamp(spawnX - ColosseumWidth / 2, 70, Main.maxTilesX - ColosseumWidth - 70);

            int minSurfY = WorldBiomeLocator.FindSurfaceY(spawnX);
            int highestProtectedY = minSurfY;
            for (int x = ox; x <= ox + ColosseumWidth; x += 2)
            {
                int sy = WorldBiomeLocator.FindSurfaceY(x);
                if (sy < minSurfY) minSurfY = sy;

                // Keep Colosseum Tier 1 cleanly ABOVE Kirito's Magic Storage & Chests!
                for (int y = Math.Max(70, sy - 38); y <= sy; y++)
                {
                    if (IsMagicStorageOrContainerProtected(x, y, 4))
                    {
                        if (y < highestProtectedY) highestProtectedY = y;
                        break;
                    }
                }
            }

            int oy = Math.Clamp(Math.Min(minSurfY - 12, highestProtectedY - 7), 130, Main.maxTilesY - 90);
            if (oy - ColosseumHeight < 58)
                return false;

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

            List<GuildArchitectSystem.BuildAction> actions = GenerateRomanColosseumBlueprint(ox, oy, reservedBuffs);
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
                            "[MEGA ARCHITECT] " + who + " & the SAO Guild replaced the plain platforms with THE IMPERIAL ROMAN COLOSSEUM BOSS ARENA (184x54)!",
                            MegaChatColor);
                    }
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + ColosseumWidth / 2, oy - 22, "RomanColosseum", "Imperial Roman Colosseum Arena", manual: false, widthTiles: 165, heightTiles: 70);
                });
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateRomanColosseumBlueprint(int ox, int oy, Dictionary<int, int> buffs)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(7200);
            int sand = TileID.SmoothSandstone;
            int sBrick = TileID.SandstoneBrick;
            int marble = TileID.MarbleBlock;
            int sCol = TileID.SandstoneColumn;
            int mCol = TileID.MarbleColumn;
            int gold = TileID.GoldBrick;

            // --- PHASE 1: CLEAR OLD PLAIN BORING WOOD ARENA PLATFORMS & SCRAPS (NEVER TOUCHES MAGIC STORAGE!) ---
            for (int dy = -ColosseumHeight; dy <= 3; dy++)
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

            // --- PHASE 2: GRAND ROMAN COLONNADE FLANKS (LEFT dx=0..22 & RIGHT dx=161..183, 38 TILES TALL!) ---
            // Curved stepped Amphitheater outer profile + 3 stories of Roman Arches (Actuated columns = zero fight snag!)
            for (int side = 0; side < 2; side++)
            {
                bool isLeft = side == 0;
                int xStart = isLeft ? 0 : (ColosseumWidth - 23);
                int xEnd = isLeft ? 22 : (ColosseumWidth - 1);

                // Heavy Marble/Sandstone Colosseum Plinth & Supporting Foundation Columns down to ground
                for (int dx = xStart; dx <= xEnd; dx++)
                    AddTile(list, "Colosseum Flanks", ox + dx, oy, (dx % 3 == 0) ? marble : sBrick);

                int[] supportXs = isLeft ? new int[] { 1, 10, 21 } : new int[] { ColosseumWidth - 22, ColosseumWidth - 11, ColosseumWidth - 2 };
                for (int si = 0; si < supportXs.Length; si++)
                {
                    int sx = ox + supportXs[si];
                    for (int d = 1; d <= 36; d++)
                    {
                        int fy = oy + d;
                        if (fy >= Main.maxTilesY - 50) break;
                        if (!CanSafelyEditTile(sx, fy)) break;
                        Tile ft = Framing.GetTileSafely(sx, fy);
                        if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                            break;
                        AddTile(list, "Colosseum Piers", sx, fy, sCol);
                        AddActuate(list, "Colosseum Piers", sx, fy);
                    }
                }

                // 3-Story Arched Sandstone Colosseum Wall (dy = -1..-38) with Stepped Spectator Seating facing inward!
                for (int story = 0; story < 3; story++)
                {
                    int yBase = -story * 12;
                    int yTop = yBase - 12;

                    // Horizontal cornice ledge between stories (platforms on inner half so you can jump/fly right through!)
                    for (int dx = xStart; dx <= xEnd; dx++)
                    {
                        int distFromOuter = isLeft ? dx : (ColosseumWidth - 1 - dx);
                        if (story == 2 && distFromOuter > 14) continue; // Iconic stepped Roman tier silhouette!
                        if (story == 1 && distFromOuter > 18) continue;
                        AddTile(list, "Colosseum Arches", ox + dx, oy + yTop, (distFromOuter <= 5) ? sand : TileID.Platforms);
                    }

                    // Arched background walls + actuated Sandstone pillars (completely walkable/flyable!)
                    for (int dy = yBase - 1; dy >= yTop + 1; dy--)
                    {
                        for (int dx = xStart + 1; dx <= xEnd - 1; dx++)
                        {
                            int distFromOuter = isLeft ? dx : (ColosseumWidth - 1 - dx);
                            if (story == 2 && distFromOuter > 13) continue;
                            if (story == 1 && distFromOuter > 17) continue;

                            int localMod = distFromOuter % 6;
                            bool isArchOpening = localMod >= 2 && localMod <= 4 && dy > yTop + 2 && dy < yBase;
                            int wt = isArchOpening ? WallID.IronFence : ((dy == yBase - 1) ? WallID.MarbleBlock : WallID.SmoothSandstone);
                            AddWall(list, "Colosseum Facade", ox + dx, oy + dy, wt);

                            // Actuated foreground Roman pilasters every 6 tiles!
                            if (localMod == 0)
                            {
                                AddTile(list, "Colosseum Arches", ox + dx, oy + dy, (story == 2) ? mCol : sCol);
                                AddActuate(list, "Colosseum Arches", ox + dx, oy + dy);
                            }
                        }
                    }
                }

                // Rooftop Imperial Gold Trim + Blazing Flame Braziers!
                int brazierX = isLeft ? 6 : (ColosseumWidth - 7);
                for (int dx = brazierX - 2; dx <= brazierX + 2; dx++)
                    AddTile(list, "Flame Braziers", ox + dx, oy - 37, gold);
                AddObj(list, "Flame Braziers", ox + brazierX - 1, oy - 39, TileID.Campfire, 0, 1);

                // Fluttering Crimson & Gold Roman Banners along the inner spectator decks
                int banX = isLeft ? 15 : (ColosseumWidth - 16);
                AddObj(list, "Roman Banners", ox + banX, oy - 11, TileID.Banners, 0, 1);
                AddObj(list, "Roman Banners", ox + banX, oy - 23, TileID.Banners, 1, 1);
                AddObj(list, "Roman Banners", ox + (isLeft ? 9 : ColosseumWidth - 10), oy - 35, TileID.Banners, 2, 1);
            }

            // --- PHASE 3: GRAND ACTUATED TRIUMPHAL ARCH BACKGROUND COLONNADE ACROSS THE ARENA FLOOR ---
            // Creates jaw-dropping Roman aqueduct/colosseum arches behind the fight while 100% actuated (ZERO collision!)
            for (int dx = 24; dx <= ColosseumWidth - 25; dx++)
            {
                int m = (dx - 24) % 16;
                if (m == 0 || m == 1)
                {
                    for (int dy = -1; dy >= -13; dy--)
                    {
                        AddTile(list, "Triumphal Pillars", ox + dx, oy + dy, (m == 0) ? mCol : sCol);
                        AddActuate(list, "Triumphal Pillars", ox + dx, oy + dy);
                    }
                }
                // Curved triumphal arch crown spanning between pillars at dy = -12..-14 (actuated!)
                if (m >= 2 && m <= 14)
                {
                    int distMid = Math.Abs(m - 8);
                    int archY = distMid <= 2 ? -14 : (distMid <= 4 ? -13 : -12);
                    AddTile(list, "Triumphal Pillars", ox + dx, oy + archY, marble);
                    AddActuate(list, "Triumphal Pillars", ox + dx, oy + archY);
                }
                // Decorative low marble wall trim along bottom parapet (dy = -1..-2)
                AddWall(list, "Arena Parapet", ox + dx, oy - 1, WallID.MarbleBlock);
                AddWall(list, "Arena Parapet", ox + dx, oy - 2, WallID.IronFence);
            }

            // --- PHASE 4: 4 WIDE UNOBSTRUCTED BOSS FIGHTING PLATFORM TIERS (dx = 19..164, 146 TILES WIDE!) ---
            int[] tierYs = new int[] { oy, oy - 14, oy - 28, oy - 42 };
            for (int ti = 0; ti < tierYs.Length; ti++)
            {
                int ty = tierYs[ti];
                int padIn = (ti == 0) ? 23 : ((ti == 3) ? 14 : 18);
                string phase = "Combat Deck " + (ti + 1);
                for (int dx = padIn; dx <= ColosseumWidth - 1 - padIn; dx++)
                {
                    AddTile(list, phase, ox + dx, ty, TileID.Platforms, 0);
                    if (ti < 3 && dx % 20 == 10)
                    {
                        AddWall(list, "Arena Lighting", ox + dx, ty - 1, WallID.MarbleBlock);
                        AddObj(list, "Arena Lighting", ox + dx, ty - 1, TileID.Torches, 0, 0);
                    }
                }
            }

            // --- PHASE 5: REAL ARENA BUFFS (CAMPFIRES, HEART LANTERNS, STARS, BAST STATUES & HONEY DIP POOLS!) ---
            int[] bOffs = new int[] { 92, 56, 128, 36, 148 };
            int camps = buffs.TryGetValue(ItemID.Campfire, out int cc) ? cc : 0;
            for (int i = 0; i < camps && i < bOffs.Length; i++)
            {
                int sx = ox + bOffs[i] - 1;
                for (int b = 0; b < 3; b++) AddTile(list, "Arena Buffs", sx + b, oy, marble);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Arena Buffs", sx, oy - 2, TileID.Campfire, 0, ItemID.Campfire));
            }
            int hearts = buffs.TryGetValue(ItemID.HeartLantern, out int hc) ? hc : 0;
            for (int i = 0; i < hearts && i < 4; i++)
            {
                int sx = ox + bOffs[i] - 5;
                AddTile(list, "Arena Buffs", sx, oy - 14, marble);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Arena Buffs", sx, oy - 13, TileID.HangingLanterns, 9, ItemID.HeartLantern));
            }
            int stars = buffs.TryGetValue(ItemID.StarinaBottle, out int sc) ? sc : 0;
            for (int i = 0; i < stars && i < 4; i++)
            {
                int sx = ox + bOffs[i] + 5;
                AddTile(list, "Arena Buffs", sx, oy - 14, marble);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Arena Buffs", sx, oy - 13, TileID.HangingLanterns, 7, ItemID.StarinaBottle));
            }
            int basts = buffs.TryGetValue(ItemID.CatBast, out int bc) ? bc : 0;
            for (int i = 0; i < basts && i < 3; i++)
            {
                int sx = ox + bOffs[i];
                AddTile(list, "Arena Buffs", sx, oy - 14, marble);
                AddTile(list, "Arena Buffs", sx + 1, oy - 14, marble);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Arena Buffs", sx, oy - 17, TileID.CatBast, 0, ItemID.CatBast));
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
                    SaveMegaJsonMirror();
                    int moved = RelocateHomelessIntoMegaRooms(roomCenters);
                    if (ShowChat())
                    {
                        Main.NewText(
                            "[MEGA ARCHITECT] " + who + " completed THE CELESTIAL ASTRONOMY OBSERVATORY & WIZARD SPIRE (92x66) in the sky above Base!" +
                            (moved > 0 ? (" (" + moved + " scholars moved in!)") : ""),
                            MegaChatColor);
                    }
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + ObservatoryWidth / 2, skyY - 22, "CelestialObservatory", "Celestial Astronomy Observatory", manual: false, widthTiles: 110, heightTiles: 74);
                });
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

            return list;
        }

        // =========================================================================
        // MEGABUILD #4: GRAND CRYSTAL BOTANICAL CONSERVATORY (104x36!)
        // Triple-Arch Victorian Glass Dome Palace + 160+ Herb Planter Boxes + Courtyard Fountain + 4 NPC Suites!
        // =========================================================================

        public bool QueueCrystalConservatory(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("mega_crystal_conservatory"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            if (!TryFindConservatorySite(out int ox, out int oy))
                return false;

            var roomCenters = new List<Point>();
            List<GuildArchitectSystem.BuildAction> actions = GenerateConservatoryBlueprint(ox, oy, roomCenters);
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
                            "[MEGA ARCHITECT] " + who + " completed THE GRAND CRYSTAL BOTANICAL CONSERVATORY (104x36) with 160+ Herb Planters, Marble Fountain & 4 Garden Suites!" +
                            (moved > 0 ? (" (" + moved + " villagers moved in!)") : ""),
                            MegaChatColor);
                    }
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + ConservatoryWidth / 2, oy - 14, "CrystalConservatory", "Grand Crystal Botanical Conservatory", manual: false, widthTiles: 118, heightTiles: 56);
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

            // Hanging Crystal Chandeliers under the Dome
            int[] chXs = new int[] { 38, 52, 66 };
            for (int i = 0; i < chXs.Length; i++)
                AddObj(list, "Atrium Lighting", ox + chXs[i], oy - 22, TileID.Chandeliers, 0, 1);

            return list;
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

        private static int RelocateHomelessIntoMegaRooms(List<Point> roomCenters)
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

        private static bool ShowChat()
        {
            var cfg = GuildAIConfig.Instance;
            return cfg == null || cfg.ShowGuildChatUpdates;
        }
    }
}
