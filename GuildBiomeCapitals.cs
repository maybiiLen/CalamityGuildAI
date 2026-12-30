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
    /// THE GRAND AINCRAD LIVING VILLAGES & PAVED ROYAL HIGHWAY (v5.2.0):
    /// Every biome realm is a cohesive, asymmetric, densely-furnished MULTI-COTTAGE VILLAGE
    /// (NO giant empty square boxes!) sharing ONE unified warm Terraria village craft language:
    ///   - 3-4 cozy staggered split-level cottages per village (each packed with Bookcases, Tables, Chairs,
    ///     Beds, Kegs, Fireplaces, Pianos, Clocks, Banners, Chandeliers, Candelabras, Lamps & Planters!)
    ///   - Continuous fence-lined boardwalk/cobble street promenade with Khaios sloped Terrain-Blended Entryways
    ///   - Curved suspension / arched stair bridges strung with Banners & Lanterns linking staggered cottages
    ///   - Custom sculpted biome trees, cozy Pergola Gazebo benches & cascading stepped Waterfalls
    ///   - The Imperial Paved Royal Highway connecting Home Base & EVERY surface biome village with smooth roads & bridges!
    /// </summary>
    public class GuildBiomeCapitals : ModSystem
    {
        public static GuildBiomeCapitals Instance { get; private set; }

        private static readonly Color CapitalChatColor = new Color(170, 232, 255);

        public const int VillageWidth = 96;
        public const int VillageHeight = 52;
        public const int OceanWidth = 96;
        public const int OceanHeight = 56;
        public const int ShimmerWidth = 84;
        public const int ShimmerHeight = 44;
        public const int MushroomWidth = 82;
        public const int MushroomHeight = 38;

        public bool OceanHarborBuilt { get; private set; }
        public bool JunglePalaceBuilt { get; private set; }
        public bool SnowCitadelBuilt { get; private set; }
        public bool DesertPalaceBuilt { get; private set; }
        public bool ShimmerSanctuaryBuilt { get; private set; }
        public bool MushroomSanctuaryBuilt { get; private set; }
        public bool HiddenGrottoBuilt { get; private set; }
        public bool SkullHellevatorBuilt { get; private set; }
        public bool GothicHellbridgeBuilt { get; private set; }
        public bool SakuraPagodaBuilt { get; private set; }
        public bool RoyalHighwayBuilt { get; private set; }

        public Rectangle OceanBounds { get; private set; } = Rectangle.Empty;
        public Rectangle JungleBounds { get; private set; } = Rectangle.Empty;
        public Rectangle SnowBounds { get; private set; } = Rectangle.Empty;
        public Rectangle DesertBounds { get; private set; } = Rectangle.Empty;
        public Rectangle ShimmerBounds { get; private set; } = Rectangle.Empty;
        public Rectangle MushroomBounds { get; private set; } = Rectangle.Empty;
        public Rectangle GrottoBounds { get; private set; } = Rectangle.Empty;
        public Rectangle SkullBounds { get; private set; } = Rectangle.Empty;
        public Rectangle SakuraBounds { get; private set; } = Rectangle.Empty;

        private readonly Dictionary<string, uint> failCd = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

        public override void Load() { Instance = this; }
        public override void Unload() { Instance = null; ResetState(); }
        public override void OnWorldLoad() { ResetState(); }
        public override void OnWorldUnload() { ResetState(); }

        private void ResetState()
        {
            OceanHarborBuilt = false;
            JunglePalaceBuilt = false;
            SnowCitadelBuilt = false;
            DesertPalaceBuilt = false;
            ShimmerSanctuaryBuilt = false;
            MushroomSanctuaryBuilt = false;
            HiddenGrottoBuilt = false;
            SkullHellevatorBuilt = false;
            GothicHellbridgeBuilt = false;
            SakuraPagodaBuilt = false;
            RoyalHighwayBuilt = false;
            OceanBounds = Rectangle.Empty;
            JungleBounds = Rectangle.Empty;
            SnowBounds = Rectangle.Empty;
            DesertBounds = Rectangle.Empty;
            ShimmerBounds = Rectangle.Empty;
            MushroomBounds = Rectangle.Empty;
            GrottoBounds = Rectangle.Empty;
            SkullBounds = Rectangle.Empty;
            SakuraBounds = Rectangle.Empty;
            failCd.Clear();
        }

        public bool IsInsideAnyCapital(int x, int y, int pad = 3)
        {
            return ContainsPad(OceanBounds, x, y, pad) ||
                   ContainsPad(JungleBounds, x, y, pad) ||
                   ContainsPad(SnowBounds, x, y, pad) ||
                   ContainsPad(DesertBounds, x, y, pad) ||
                   ContainsPad(ShimmerBounds, x, y, pad) ||
                   ContainsPad(MushroomBounds, x, y, pad) ||
                   ContainsPad(GrottoBounds, x, y, pad) ||
                   ContainsPad(SkullBounds, x, y, pad) ||
                   ContainsPad(SakuraBounds, x, y, pad);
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
            tag["capOcean"] = OceanHarborBuilt;
            tag["capJungle"] = JunglePalaceBuilt;
            tag["capSnow"] = SnowCitadelBuilt;
            tag["capDesert"] = DesertPalaceBuilt;
            tag["capShimmer"] = ShimmerSanctuaryBuilt;
            tag["capMushroom"] = MushroomSanctuaryBuilt;
            tag["capGrotto"] = HiddenGrottoBuilt;
            tag["capSkull"] = SkullHellevatorBuilt;
            tag["capHellbridge"] = GothicHellbridgeBuilt;
            tag["capSakura"] = SakuraPagodaBuilt;
            tag["capHighway"] = RoyalHighwayBuilt;
            WriteRect(tag, "co_oc", OceanBounds);
            WriteRect(tag, "co_jg", JungleBounds);
            WriteRect(tag, "co_sn", SnowBounds);
            WriteRect(tag, "co_ds", DesertBounds);
            WriteRect(tag, "co_sh", ShimmerBounds);
            WriteRect(tag, "co_mu", MushroomBounds);
            WriteRect(tag, "co_gr", GrottoBounds);
            WriteRect(tag, "co_sk", SkullBounds);
            WriteRect(tag, "co_sa", SakuraBounds);
            SaveCapitalsJsonMirror();
        }

        public override void LoadWorldData(TagCompound tag)
        {
            ResetState();
            if (tag != null)
            {
                try
                {
                    if (tag.ContainsKey("capOcean")) OceanHarborBuilt = tag.GetBool("capOcean");
                    if (tag.ContainsKey("capJungle")) JunglePalaceBuilt = tag.GetBool("capJungle");
                    if (tag.ContainsKey("capSnow")) SnowCitadelBuilt = tag.GetBool("capSnow");
                    if (tag.ContainsKey("capDesert")) DesertPalaceBuilt = tag.GetBool("capDesert");
                    if (tag.ContainsKey("capShimmer")) ShimmerSanctuaryBuilt = tag.GetBool("capShimmer");
                    if (tag.ContainsKey("capMushroom")) MushroomSanctuaryBuilt = tag.GetBool("capMushroom");
                    if (tag.ContainsKey("capGrotto")) HiddenGrottoBuilt = tag.GetBool("capGrotto");
                    if (tag.ContainsKey("capSkull")) SkullHellevatorBuilt = tag.GetBool("capSkull");
                    if (tag.ContainsKey("capHellbridge")) GothicHellbridgeBuilt = tag.GetBool("capHellbridge");
                    if (tag.ContainsKey("capSakura")) SakuraPagodaBuilt = tag.GetBool("capSakura");
                    if (tag.ContainsKey("capHighway")) RoyalHighwayBuilt = tag.GetBool("capHighway");
                    OceanBounds = ReadRect(tag, "co_oc");
                    JungleBounds = ReadRect(tag, "co_jg");
                    SnowBounds = ReadRect(tag, "co_sn");
                    DesertBounds = ReadRect(tag, "co_ds");
                    ShimmerBounds = ReadRect(tag, "co_sh");
                    MushroomBounds = ReadRect(tag, "co_mu");
                    GrottoBounds = ReadRect(tag, "co_gr");
                    SkullBounds = ReadRect(tag, "co_sk");
                    SakuraBounds = ReadRect(tag, "co_sa");
                }
                catch { }
            }

            if (!OceanHarborBuilt && !JunglePalaceBuilt && !SnowCitadelBuilt && !DesertPalaceBuilt && !ShimmerSanctuaryBuilt && !MushroomSanctuaryBuilt && !HiddenGrottoBuilt && !SkullHellevatorBuilt && !SakuraPagodaBuilt)
                TryLoadCapitalsJsonMirror();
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

        private sealed class CapitalsCacheDto
        {
            public bool OceanHarborBuilt { get; set; }
            public bool JunglePalaceBuilt { get; set; }
            public bool SnowCitadelBuilt { get; set; }
            public bool DesertPalaceBuilt { get; set; }
            public bool ShimmerSanctuaryBuilt { get; set; }
            public bool MushroomSanctuaryBuilt { get; set; }
            public bool HiddenGrottoBuilt { get; set; }
            public bool SkullHellevatorBuilt { get; set; }
            public bool GothicHellbridgeBuilt { get; set; }
            public bool SakuraPagodaBuilt { get; set; }
            public bool RoyalHighwayBuilt { get; set; }
            public int[] Oc { get; set; }
            public int[] Jg { get; set; }
            public int[] Sn { get; set; }
            public int[] Ds { get; set; }
            public int[] Sh { get; set; }
            public int[] Mu { get; set; }
            public int[] Gr { get; set; }
            public int[] Sk { get; set; }
            public int[] Sa { get; set; }
        }

        private static string GetMirrorPath()
        {
            string wname = string.IsNullOrWhiteSpace(Main.worldName) ? "default" : Main.worldName.Trim();
            char[] bad = Path.GetInvalidFileNameChars();
            for (int i = 0; i < bad.Length; i++) wname = wname.Replace(bad[i], '_');
            wname = wname.Replace(' ', '_');
            return Path.Combine(Main.SavePath, "CalamityGuildBridge", "capitals_cache_" + wname + ".json");
        }

        public void SaveCapitalsJsonMirror()
        {
            try
            {
                string path = GetMirrorPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var dto = new CapitalsCacheDto
                {
                    OceanHarborBuilt = OceanHarborBuilt,
                    JunglePalaceBuilt = JunglePalaceBuilt,
                    SnowCitadelBuilt = SnowCitadelBuilt,
                    DesertPalaceBuilt = DesertPalaceBuilt,
                    ShimmerSanctuaryBuilt = ShimmerSanctuaryBuilt,
                    MushroomSanctuaryBuilt = MushroomSanctuaryBuilt,
                    HiddenGrottoBuilt = HiddenGrottoBuilt,
                    SkullHellevatorBuilt = SkullHellevatorBuilt,
                    GothicHellbridgeBuilt = GothicHellbridgeBuilt,
                    SakuraPagodaBuilt = SakuraPagodaBuilt,
                    RoyalHighwayBuilt = RoyalHighwayBuilt,
                    Oc = RectArr(OceanBounds),
                    Jg = RectArr(JungleBounds),
                    Sn = RectArr(SnowBounds),
                    Ds = RectArr(DesertBounds),
                    Sh = RectArr(ShimmerBounds),
                    Mu = RectArr(MushroomBounds),
                    Gr = RectArr(GrottoBounds),
                    Sk = RectArr(SkullBounds),
                    Sa = RectArr(SakuraBounds)
                };
                File.WriteAllText(path, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        private void TryLoadCapitalsJsonMirror()
        {
            try
            {
                string path = GetMirrorPath();
                if (!File.Exists(path)) return;
                var dto = JsonSerializer.Deserialize<CapitalsCacheDto>(File.ReadAllText(path));
                if (dto == null) return;
                OceanHarborBuilt = dto.OceanHarborBuilt;
                JunglePalaceBuilt = dto.JunglePalaceBuilt;
                SnowCitadelBuilt = dto.SnowCitadelBuilt;
                DesertPalaceBuilt = dto.DesertPalaceBuilt;
                ShimmerSanctuaryBuilt = dto.ShimmerSanctuaryBuilt;
                MushroomSanctuaryBuilt = dto.MushroomSanctuaryBuilt;
                HiddenGrottoBuilt = dto.HiddenGrottoBuilt;
                SkullHellevatorBuilt = dto.SkullHellevatorBuilt;
                GothicHellbridgeBuilt = dto.GothicHellbridgeBuilt;
                SakuraPagodaBuilt = dto.SakuraPagodaBuilt;
                RoyalHighwayBuilt = dto.RoyalHighwayBuilt;
                OceanBounds = ArrRect(dto.Oc);
                JungleBounds = ArrRect(dto.Jg);
                SnowBounds = ArrRect(dto.Sn);
                DesertBounds = ArrRect(dto.Ds);
                ShimmerBounds = ArrRect(dto.Sh);
                MushroomBounds = ArrRect(dto.Mu);
                GrottoBounds = ArrRect(dto.Gr);
                SkullBounds = ArrRect(dto.Sk);
                SakuraBounds = ArrRect(dto.Sa);
            }
            catch { }
        }

        private static int[] RectArr(Rectangle r) => new int[] { r.X, r.Y, r.Width, r.Height };
        private static Rectangle ArrRect(int[] a) => (a != null && a.Length == 4 && a[2] > 0) ? new Rectangle(a[0], a[1], a[2], a[3]) : Rectangle.Empty;

        private bool IsOnCd(string key) => failCd.TryGetValue(key, out uint u) && Main.GameUpdateCount < u;
        private void SetCd(string key) => failCd[key] = Main.GameUpdateCount + 2400u;

        // =========================================================================
        // AUTONOMOUS "BUILDING NIGHT" VILLAGE QUEUE
        // =========================================================================

        public bool TryQueueNextBiomeCapital(Player owner)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch == null || !arch.CanAcceptMoreProjects)
                return false;

            // 1. AETHER SHIMMER FLOATING CRYSTAL VILLAGE (replaces old boxy Dwarven Keep cleanly, keeping Cavern Pylon safe!)
            if (!ShimmerSanctuaryBuilt && GuildWorldData.Instance != null && GuildWorldData.Instance.AetherFound &&
                !arch.HasActiveProjectWithId("cap_shimmer_sanctuary") && !IsOnCd("cap_shimmer"))
            {
                if (QueueShimmerCrystalSanctuary(owner, "Yui"))
                    return true;
                SetCd("cap_shimmer");
            }

            // 2. JUNGLE CANOPY TREEHOUSE VILLAGE (staggered treehouses, spiral stairs, banner bridges & cascading waterfall!)
            if (!JunglePalaceBuilt && !arch.HasActiveProjectWithId("cap_jungle_palace") && !IsOnCd("cap_jungle"))
            {
                if (QueueJungleCanopyCapital(owner, "Lisbeth"))
                    return true;
                SetCd("cap_jungle");
            }

            // 3. OCEAN COASTAL HARBOR VILLAGE & LIGHTHOUSE (stilt boardwalk cottages, harbor pier, gazebo & lighthouse!)
            if (!OceanHarborBuilt && !arch.HasActiveProjectWithId("cap_ocean_harbor") && !IsOnCd("cap_ocean"))
            {
                if (QueueOceanHarborCapital(owner, "Silica"))
                    return true;
                SetCd("cap_ocean");
            }

            // 4. SNOW FROSTSPIRE ALPINE VILLAGE (cozy asymmetric Nordic chalets, roaring chimneys, curved bridge & pines!)
            if (!SnowCitadelBuilt && !arch.HasActiveProjectWithId("cap_snow_citadel") && !IsOnCd("cap_snow"))
            {
                if (QueueSnowFrostspireCapital(owner, "Klein"))
                    return true;
                SetCd("cap_snow");
            }

            // 5. DESERT SUNSTONE OASIS VILLAGE (staggered shaded oasis villas, turquoise waterfall pool & arched bridges!)
            if (!DesertPalaceBuilt && !arch.HasActiveProjectWithId("cap_desert_palace") && !IsOnCd("cap_desert"))
            {
                if (QueueDesertOasisCapital(owner, "Argo"))
                    return true;
                SetCd("cap_desert");
            }

            // 6. LUMINOUS MYCELIUM GROTTO VILLAGE (staggered glowing mushroom-cap cottages + bridges + Mushroom Pylon!)
            if (!MushroomSanctuaryBuilt && !arch.HasActiveProjectWithId("cap_mushroom_sanctuary") && !IsOnCd("cap_mushroom"))
            {
                if (QueueMushroomSanctuary(owner, "Eugeo"))
                    return true;
                SetCd("cap_mushroom");
            }

            // 6B. HIDDEN SUBTERRANEAN WATERFALL FISHING GROTTO + SURFACE GAZEBO (Photo B inspiration!)
            if (!HiddenGrottoBuilt && !arch.HasActiveProjectWithId("cap_hidden_grotto") && !IsOnCd("cap_grotto"))
            {
                if (QueueHiddenGrottoVillage(owner, "Alice"))
                    return true;
                SetCd("cap_grotto");
            }

            // 6C. GIANT CARVED STONE SKULL HELLEVATOR ENTRANCE (built directly over Spawn's real Hellevator!)
            if (!SkullHellevatorBuilt && !arch.HasActiveProjectWithId("cap_skull_hellevator") && !IsOnCd("cap_skull"))
            {
                if (QueueSkullHellevatorEntrance(owner, "Yuuki"))
                    return true;
                SetCd("cap_skull");
            }

            // 6D. GIANT SAKURA CHERRY-BLOSSOM TREE, CRIMSON PAGODA & TWIN-ARCHED BRIDGE!
            if (!SakuraPagodaBuilt && !arch.HasActiveProjectWithId("cap_sakura_pagoda") && !IsOnCd("cap_sakura"))
            {
                if (QueueSakuraPagodaBridge(owner, "Asuna"))
                    return true;
                SetCd("cap_sakura");
            }

            // 6E. GOTHIC ARCHED HELLBRIDGE ARCHITECTURAL UPGRADE (carved obsidian/stone piers, recessed campfires & iron railings!)
            if (!GothicHellbridgeBuilt && GuildWorldData.Instance != null && GuildWorldData.Instance.HellbridgeDone &&
                !arch.HasActiveProjectWithId("cap_gothic_hellbridge") && !IsOnCd("cap_hellbridge"))
            {
                if (QueueGothicHellbridgeUpgrade(owner, "Klein"))
                    return true;
                SetCd("cap_hellbridge");
            }

            // 7. THE IMPERIAL PAVED ROYAL HIGHWAY (smooth biome-paved roads, overgrown viaduct bridges & lampposts connecting EVERY base!)
            bool surfaceReady = OceanHarborBuilt && JunglePalaceBuilt && SnowCitadelBuilt && DesertPalaceBuilt;
            if (surfaceReady && !RoyalHighwayBuilt && !arch.HasActiveProjectWithId("cap_royal_highway") && !IsOnCd("cap_highway"))
            {
                if (QueueImperialRoyalHighway(owner, "Asuna"))
                    return true;
                SetCd("cap_highway");
            }

            return false;
        }

        // =========================================================================
        // UNIFIED COZY VILLAGE PALETTE & REUSABLE VILLAGE BUILDING PRIMITIVES
        // =========================================================================

        private sealed class VillageTheme
        {
            public string Key;
            public int WoodFrame;       // Primary timber / masonry frame
            public int StoneBase;       // Foundation stone & chimney masonry
            public int RoofTile;        // Shingles / roof blocks
            public int BeamTile;        // Support stilt beams / columns
            public int WallMain;        // Warm main cottage interior wall
            public int WallLower;       // Wainscoting / lower trim wall
            public int WindowGlass;     // Window stained glass / clear glass
            public int FenceWall;       // Boardwalk & bridge railings
            public int LeafTile;        // Tree canopy tile (0 = no leaves)
            public int LeafWall;        // Tree canopy backdrop wall (0 = none)
            public int TrunkTile;       // Sculpted tree trunk tile
            public int TorchStyle;
            public int AccentGem;       // Subtle beacon / lantern accent
            public bool ElevatedTreehouseStyle; // Raises Cottage A on stilts + puts Cottage C high in canopy like Jungle Treehouse ref!
            public bool HasWaterfallTerrace;    // Cascading 3-tier waterfall down mossy/stone ledges into village pond!
            public bool HasLighthouseWing;      // Adds slender Coastal Lighthouse tower on seaward cottage!
            public bool LighthouseOnEast;
            public bool HasChimneys;            // Roaring hearths + tall smoking stone chimneys!
            public bool BlendTerrain;
        }

        /// <summary>
        /// Builds a cozy, ASYMMETRIC SPLIT-LEVEL 2-TIER COTTAGE (never a boring square box!):
        /// Left section is 2 stories tall with overhanging sloped roof; Right section is a cozy 1-story wing/porch
        /// with its own stepped roof, diagonal interior platform stairs, framed windows, and PACKED lived-in decor!
        /// </summary>
        private static void AddCozySplitLevelCottage(
            List<GuildArchitectSystem.BuildAction> list,
            int x0, int floorY, int mainW, int wingW,
            VillageTheme th, List<Point> roomCenters, bool mirrorRightTall = false, bool addLeafCanopyOnTop = false)
        {
            int totalW = mainW + wingW;
            int x1 = x0 + totalW - 1;
            int splitX = mirrorRightTall ? (x0 + wingW) : (x0 + mainW - 1);
            int tallX0 = mirrorRightTall ? splitX : x0;
            int tallX1 = mirrorRightTall ? x1 : splitX;
            int lowX0 = mirrorRightTall ? x0 : splitX;
            int lowX1 = mirrorRightTall ? splitX : x1;

            int h1 = 7;  // Ground floor height (dy = -7..0 -> spacious yet cozy!)
            int h2 = 14; // Upper floor height (dy = -14..-7)

            // 1. Stone-trimmed foundation base (2 tiles thick so cottage seats solidly!)
            for (int dx = x0 - 1; dx <= x1 + 1; dx++)
            {
                GuildMegaBuilder.AddTile(list, "Cottage Base", dx, floorY, (dx % 3 == 0) ? th.StoneBase : th.WoodFrame);
                GuildMegaBuilder.AddTile(list, "Cottage Base", dx, floorY + 1, th.StoneBase);
            }
            GuildMegaBuilder.AddSlope(list, "Cottage Base", x0 - 1, floorY, 2);
            GuildMegaBuilder.AddSlope(list, "Cottage Base", x1 + 1, floorY, 1);

            // 2. Ground floor walls (x0..x1, dy = -h1..-1) with cozy framed windows & warm lower wainscoting!
            for (int dy = -h1 + 1; dy <= -1; dy++)
            {
                for (int dx = x0 + 1; dx <= x1 - 1; dx++)
                {
                    bool win = (dy >= -5 && dy <= -3) &&
                               ((dx >= x0 + 3 && dx <= x0 + 5) || (dx >= x1 - 5 && dx <= x1 - 3));
                    int wt = win ? th.WindowGlass : ((dy >= -2) ? th.WallLower : th.WallMain);
                    GuildMegaBuilder.AddWall(list, "Cottage Walls", dx, floorY + dy, wt);
                }
            }
            // Outer & divider walls (leaving 3-tile door openings at dy=-3..-1)
            for (int dy = -h1; dy <= -4; dy++)
            {
                GuildMegaBuilder.AddTile(list, "Cottage Frame", x0, floorY + dy, th.WoodFrame);
                GuildMegaBuilder.AddTile(list, "Cottage Frame", x1, floorY + dy, th.WoodFrame);
                GuildMegaBuilder.AddTile(list, "Cottage Frame", splitX, floorY + dy, th.WoodFrame);
            }
            // Ceiling of ground floor / floor of 2nd story (with cozy diagonal staircase opening inside the tall half!)
            int stairX = (tallX0 + tallX1) / 2 - 1;
            for (int dx = x0; dx <= x1; dx++)
            {
                bool isStair = dx >= stairX && dx <= stairX + 2;
                GuildMegaBuilder.AddTile(list, "Cottage Frame", dx, floorY - h1, isStair ? TileID.Platforms : th.WoodFrame);
            }
            // Diagonal platform stair steps + Dedicated Photo-A Vertical Spiral Staircase Core (actuated beam + alternating platforms!)
            int shaftX = mirrorRightTall ? (tallX1 - 3) : (tallX0 + 2);
            for (int dy = -h2 + 1; dy <= -1; dy++)
            {
                GuildMegaBuilder.AddTile(list, "Spiral Stair Tower", shaftX, floorY + dy, th.BeamTile);
                GuildMegaBuilder.AddActuate(list, "Spiral Stair Tower", shaftX, floorY + dy);
                if (dy % 2 == 0)
                {
                    int rungDir = ((Math.Abs(dy) / 2) % 2 == 0) ? -1 : 1;
                    GuildMegaBuilder.AddTile(list, "Spiral Stair Tower", shaftX + rungDir, floorY + dy, TileID.Platforms);
                    GuildMegaBuilder.AddTile(list, "Spiral Stair Tower", shaftX, floorY + dy, TileID.Platforms);
                }
            }
            // Peaked Nordic/Townhouse A-Frame Gable Crest crowning the Spiral Staircase Tower (Photo A signature silhouette!)
            for (int gs = 0; gs < 5; gs++)
            {
                int gy = floorY - h2 - 3 - gs;
                int gL = shaftX - 3 + gs;
                int gR = shaftX + 3 - gs;
                if (gL <= gR)
                {
                    for (int gx = gL; gx <= gR; gx++)
                        GuildMegaBuilder.AddTile(list, "Stair Gable Crest", gx, gy, (gs == 4) ? th.StoneBase : th.RoofTile);
                    GuildMegaBuilder.AddSlope(list, "Stair Gable Crest", gL, gy, 2);
                    GuildMegaBuilder.AddSlope(list, "Stair Gable Crest", gR, gy, 1);
                }
            }

            // 3. Upper 2nd-story loft over the tall section ONLY (gives authentic asymmetric silhouette!)
            for (int dy = -h2 + 1; dy <= -h1 - 1; dy++)
            {
                for (int dx = tallX0 + 1; dx <= tallX1 - 1; dx++)
                {
                    bool win = (dy >= -h2 + 2 && dy <= -h2 + 4) && (dx >= tallX0 + 4 && dx <= tallX1 - 4);
                    int wt = win ? th.WindowGlass : ((dy == -h1 - 1) ? th.WallLower : th.WallMain);
                    GuildMegaBuilder.AddWall(list, "Upper Loft Walls", dx, floorY + dy, wt);
                }
            }
            for (int dy = -h2; dy <= -h1 - 1; dy++)
            {
                bool doorGap = dy >= -h1 - 3;
                if (!doorGap)
                {
                    GuildMegaBuilder.AddTile(list, "Upper Loft", tallX0, floorY + dy, th.WoodFrame);
                    GuildMegaBuilder.AddTile(list, "Upper Loft", tallX1, floorY + dy, th.WoodFrame);
                }
            }
            for (int dx = tallX0 - 1; dx <= tallX1 + 1; dx++)
                GuildMegaBuilder.AddTile(list, "Upper Loft", dx, floorY - h2, th.WoodFrame);

            // 4. Stepped Overhanging Sloped Shingle Roofs on BOTH the tall loft AND the lower side wing!
            for (int step = 0; step < 4; step++)
            {
                int ry = floorY - h2 - 1 - step;
                int rxL = tallX0 - 2 + step * 2;
                int rxR = tallX1 + 2 - step * 2;
                if (rxL <= rxR)
                {
                    for (int dx = rxL; dx <= rxR; dx++)
                        GuildMegaBuilder.AddTile(list, "Cottage Roof", dx, ry, th.RoofTile);
                    GuildMegaBuilder.AddSlope(list, "Cottage Roof", rxL, ry, 2);
                    GuildMegaBuilder.AddSlope(list, "Cottage Roof", rxR, ry, 1);
                }
            }
            for (int step = 0; step < 3; step++)
            {
                int ry = floorY - h1 - 1 - step;
                int rxL = mirrorRightTall ? (lowX0 - 2 + step) : (lowX0 + 1);
                int rxR = mirrorRightTall ? (lowX1 - 1) : (lowX1 + 2 - step);
                if (rxL <= rxR)
                {
                    for (int dx = rxL; dx <= rxR; dx++)
                        GuildMegaBuilder.AddTile(list, "Wing Roof", dx, ry, th.RoofTile);
                    GuildMegaBuilder.AddSlope(list, "Wing Roof", mirrorRightTall ? rxL : rxR, ry, mirrorRightTall ? 2 : 1);
                }
            }

            // Optional lush organic leaf canopy draped right over the cottage roof (like Jungle Treehouses in Photo 1!)
            if (addLeafCanopyOnTop && th.LeafTile > 0)
            {
                int lx = (tallX0 + tallX1) / 2;
                int ly = floorY - h2 - 6;
                int rx = (tallX1 - tallX0) / 2 + 5;
                int ry = 7;
                for (int dy = -ry; dy <= ry; dy++)
                {
                    for (int dx = -rx; dx <= rx; dx++)
                    {
                        float d2 = (dx * dx) / (float)(rx * rx) + (dy * dy) / (float)(ry * ry);
                        if (d2 <= 0.92f && dy <= 2)
                            GuildMegaBuilder.AddWall(list, "Canopy Leaves", lx + dx, ly + dy, th.LeafWall);
                        if (d2 <= 1.05f && d2 >= 0.58f && dy <= 1)
                            GuildMegaBuilder.AddTile(list, "Canopy Leaves", lx + dx, ly + dy, th.LeafTile);
                    }
                }
            }

            // 5. PACKED COZY LIVED-IN INTERIORS (Zero giant empty spaces — Bookcases, Fireplace, Tables, Chairs, Lamps, Banners!)
            GuildMegaBuilder.AddObj(list, "Cottage Doors", x0, floorY - 3, TileID.ClosedDoor, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cottage Doors", splitX, floorY - 3, TileID.ClosedDoor, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cottage Doors", x1, floorY - 3, TileID.ClosedDoor, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cottage Doors", tallX0, floorY - h1 - 3, TileID.ClosedDoor, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cottage Doors", tallX1, floorY - h1 - 3, TileID.ClosedDoor, 0, 1);

            // Ground Tall Room (cozy hearth lounge)
            int gtMid = (tallX0 + tallX1) / 2;
            GuildMegaBuilder.AddObj(list, "Cozy Decor", tallX0 + 3, floorY - 2, TileID.Tables, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", tallX0 + 2, floorY - 2, TileID.Chairs, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", tallX0 + 6, floorY - 2, TileID.Chairs, 0, -1);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", tallX1 - 4, floorY - 2, TileID.Fireplace, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Lighting", gtMid, floorY - h1 + 1, TileID.Chandeliers, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Lighting", tallX0 + 2, floorY - 5, TileID.Torches, th.TorchStyle, 0);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", tallX1 - 2, floorY - h1 + 1, TileID.Banners, 0, 1);
            roomCenters.Add(new Point(gtMid, floorY - 3));

            // Ground Low Side Wing (cozy study / workshop / bar!)
            int lwMid = (lowX0 + lowX1) / 2;
            GuildMegaBuilder.AddObj(list, "Cozy Decor", lowX0 + 2, floorY - 4, TileID.Bookcases, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", lwMid, floorY - 2, TileID.Tables, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", lwMid + 3, floorY - 2, TileID.Chairs, 0, -1);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", lowX1 - 2, floorY - 2, TileID.Kegs, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Lighting", lwMid, floorY - h1 + 1, TileID.HangingLanterns, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Lighting", lowX1 - 2, floorY - 5, TileID.Torches, th.TorchStyle, 0);
            if (lowX1 - lowX0 >= 7)
                roomCenters.Add(new Point(lwMid, floorY - 3));

            // Upper 2nd Story Loft (cozy bedroom/study with Beds, Bookcase, Clock, Candelabra & Banners!)
            int loftY = floorY - h1;
            GuildMegaBuilder.AddObj(list, "Cozy Loft", tallX0 + 2, loftY - 2, TileID.Beds, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Loft", gtMid, loftY - 2, TileID.Tables, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Loft", gtMid + 3, loftY - 2, TileID.Chairs, 0, -1);
            GuildMegaBuilder.AddObj(list, "Cozy Loft", tallX1 - 4, loftY - 4, TileID.Bookcases, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Lighting", gtMid, floorY - h2 + 1, TileID.Chandeliers, 0, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Lighting", tallX0 + 2, loftY - 5, TileID.Torches, th.TorchStyle, 0);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", tallX0 + 4, floorY - h2 + 1, TileID.Banners, 1, 1);
            GuildMegaBuilder.AddObj(list, "Cozy Decor", tallX1 - 4, floorY - h2 + 1, TileID.Banners, 2, 1);
            roomCenters.Add(new Point(gtMid, loftY - 3));

            if (th.HasChimneys)
                GuildMegaBuilder.AddObj(list, "Chimneys", tallX1 - 4, floorY - h2 - 5, TileID.Chimney, 0, 1);
        }

        /// <summary>
        /// Draws a CURVED SUSPENSION / STEPPED ARCHED VILLAGE BRIDGE (just like Photo 1 & Photo 2!)
        /// with gentle catenary dip, wrought-iron/wood handrail, glowing lamps, and colorful hanging Banners!
        /// </summary>
        private static void AddCurvedVillageBridge(
            List<GuildArchitectSystem.BuildAction> list,
            int xStart, int yStart, int xEnd, int yEnd, int sagTiles, VillageTheme th, bool hangBanners = true)
        {
            if (xEnd < xStart)
            {
                int tx = xStart; xStart = xEnd; xEnd = tx;
                int ty = yStart; yStart = yEnd; yEnd = ty;
            }
            int span = Math.Max(1, xEnd - xStart);
            int prevY = yStart;
            for (int x = xStart; x <= xEnd; x++)
            {
                float t = (x - xStart) / (float)span;
                float sag = (float)Math.Sin(t * Math.PI) * sagTiles;
                int y = (int)Math.Round(MathHelper.Lerp(yStart, yEnd, t) + sag);
                // Keep slope butter-smooth!
                if (y > prevY + 1) y = prevY + 1;
                if (y < prevY - 1) y = prevY - 1;

                GuildMegaBuilder.AddTile(list, "Curved Bridge", x, y, (x % 3 == 0) ? th.WoodFrame : TileID.Platforms);
                GuildMegaBuilder.AddWall(list, "Curved Bridge", x, y - 1, th.FenceWall);
                if (y < prevY) GuildMegaBuilder.AddSlope(list, "Curved Bridge", x, y, 2);
                else if (y > prevY) GuildMegaBuilder.AddSlope(list, "Curved Bridge", x, y, 1);

                if ((x - xStart) % 7 == 3)
                    GuildMegaBuilder.AddObj(list, "Bridge Lamps", x, y - 3, TileID.Lamps, 0, 1);
                if (hangBanners && (x - xStart) % 4 == 2 && x > xStart + 1 && x < xEnd - 1)
                    GuildMegaBuilder.AddObj(list, "Bridge Banners", x, y + 1, TileID.Banners, (x / 4) % 4, 1);

                prevY = y;
            }
        }

        /// <summary>
        /// Sculpts a lush custom hand-built Village Tree (curved Living/Biome Wood trunk + organic spherical leaf crown!)
        /// </summary>
        private static void AddSculptedVillageTree(List<GuildArchitectSystem.BuildAction> list, int baseX, int groundY, int trunkH, int canopyR, VillageTheme th)
        {
            if (th.TrunkTile <= 0 || th.LeafTile <= 0) return;
            for (int dy = 1; dy <= trunkH; dy++)
            {
                int bend = (dy > trunkH / 2) ? 1 : 0;
                GuildMegaBuilder.AddTile(list, "Village Trees", baseX + bend, groundY - dy, th.TrunkTile);
                GuildMegaBuilder.AddActuate(list, "Village Trees", baseX + bend, groundY - dy);
                if (dy <= 3)
                {
                    GuildMegaBuilder.AddTile(list, "Village Trees", baseX - 1, groundY - dy, th.TrunkTile);
                    GuildMegaBuilder.AddActuate(list, "Village Trees", baseX - 1, groundY - dy);
                    GuildMegaBuilder.AddTile(list, "Village Trees", baseX + 1, groundY - dy, th.TrunkTile);
                    GuildMegaBuilder.AddActuate(list, "Village Trees", baseX + 1, groundY - dy);
                }
            }
            int cy = groundY - trunkH - 1;
            int cx = baseX + 1;
            for (int dy = -canopyR; dy <= canopyR; dy++)
            {
                for (int dx = -canopyR - 2; dx <= canopyR + 2; dx++)
                {
                    float d2 = (dx * dx) / (float)((canopyR + 2) * (canopyR + 2)) + (dy * dy) / (float)(canopyR * canopyR);
                    if (d2 <= 0.90f)
                        GuildMegaBuilder.AddWall(list, "Village Trees", cx + dx, cy + dy, th.LeafWall);
                    if (d2 <= 1.02f && d2 >= 0.58f)
                        GuildMegaBuilder.AddTile(list, "Village Trees", cx + dx, cy + dy, th.LeafTile);
                }
            }
        }

        /// <summary>
        /// Builds a cozy open-air Village Pergola Gazebo (just like Photo 2's garden overlook!) with Table, Chairs & Lantern!
        /// </summary>
        private static void AddCozyVillageGazebo(List<GuildArchitectSystem.BuildAction> list, int cx, int floorY, VillageTheme th)
        {
            for (int dx = -5; dx <= 5; dx++)
                GuildMegaBuilder.AddTile(list, "Village Gazebo", cx + dx, floorY, (Math.Abs(dx) % 2 == 0) ? th.StoneBase : th.WoodFrame);
            for (int dy = -1; dy >= -6; dy--)
            {
                GuildMegaBuilder.AddTile(list, "Village Gazebo", cx - 4, floorY + dy, th.BeamTile);
                GuildMegaBuilder.AddActuate(list, "Village Gazebo", cx - 4, floorY + dy);
                GuildMegaBuilder.AddTile(list, "Village Gazebo", cx + 4, floorY + dy, th.BeamTile);
                GuildMegaBuilder.AddActuate(list, "Village Gazebo", cx + 4, floorY + dy);
            }
            for (int dx = -6; dx <= 6; dx++)
                GuildMegaBuilder.AddTile(list, "Village Gazebo", cx + dx, floorY - 7, th.RoofTile);
            for (int dx = -4; dx <= 4; dx++)
                GuildMegaBuilder.AddTile(list, "Village Gazebo", cx + dx, floorY - 8, th.LeafTile > 0 ? th.LeafTile : th.RoofTile);
            GuildMegaBuilder.AddSlope(list, "Village Gazebo", cx - 6, floorY - 7, 2);
            GuildMegaBuilder.AddSlope(list, "Village Gazebo", cx + 6, floorY - 7, 1);
            GuildMegaBuilder.AddObj(list, "Village Gazebo", cx - 1, floorY - 2, TileID.Tables, 0, 1);
            GuildMegaBuilder.AddObj(list, "Village Gazebo", cx - 2, floorY - 2, TileID.Chairs, 0, 1);
            GuildMegaBuilder.AddObj(list, "Village Gazebo", cx + 2, floorY - 2, TileID.Chairs, 0, -1);
            GuildMegaBuilder.AddObj(list, "Village Gazebo", cx, floorY - 6, TileID.HangingLanterns, 0, 1);
        }

        // =========================================================================
        // MASTER MULTI-COTTAGE VILLAGE GENERATOR (COHESIVE VILLAGE CLUSTER — 96 TILES WIDE!)
        // =========================================================================

        private static List<GuildArchitectSystem.BuildAction> GenerateCozyMultiCottageVillage(
            int ox, int oy, int width, VillageTheme th, List<Point> roomCenters)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(6400);
            int w = width;

            // Phase 1: Clear build sky pocket gently (keeping natural ground below oy!)
            int clearH = th.HasLighthouseWing ? 52 : 48;
            for (int dy = -clearH; dy <= -1; dy++)
            {
                for (int dx = 0; dx < w; dx++)
                {
                    GuildMegaBuilder.AddClearTile(list, "Preparing Village", ox + dx, oy + dy);
                    GuildMegaBuilder.AddClearWall(list, "Preparing Village", ox + dx, oy + dy);
                }
            }

            // Phase 2: Continuous Fence-Lined Boardwalk / Cobble Street Promenade (dx = 0..w-1) + Deep Support Pilings!
            for (int dx = 0; dx < w; dx++)
            {
                int walkT = (dx % 4 == 0) ? th.StoneBase : th.WoodFrame;
                GuildMegaBuilder.AddTile(list, "Village Boardwalk", ox + dx, oy, walkT);
                GuildMegaBuilder.AddWall(list, "Village Boardwalk", ox + dx, oy - 1, th.FenceWall);

                if (dx == 1 || dx == w - 2 || dx % 8 == 0)
                {
                    for (int d = 1; d <= 18; d++)
                    {
                        int fy = oy + d;
                        if (fy >= Main.maxTilesY - 50) break;
                        Tile ft = Framing.GetTileSafely(ox + dx, fy);
                        if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType]) break;
                        GuildMegaBuilder.AddTile(list, "Boardwalk Pilings", ox + dx, fy, th.BeamTile);
                        GuildMegaBuilder.AddActuate(list, "Boardwalk Pilings", ox + dx, fy);
                    }
                }
                if (dx % 14 == 4)
                    GuildMegaBuilder.AddObj(list, "Street Lamps", ox + dx, oy - 3, TileID.Lamps, 0, 1);
            }

            // Phase 3: 3 STAGGERED, ASYMMETRIC COZY COTTAGES + CURVED BRIDGES + WATERFALLS + GAZEBO!
            if (th.ElevatedTreehouseStyle)
            {
                // --- TREEHOUSE CANOPY VILLAGE LAYOUT (INSPIRED BY USER'S JUNGLE TREEHOUSE PHOTO!) ---
                // 1. Left Stilt Treehouse Villa perched at dy = -11 (with spiral platform staircase + stilt legs beneath!)
                int leftX0 = ox + 4;
                int leftY = oy - 11;
                for (int s = 0; s < 4; s++)
                {
                    int sx = leftX0 + 2 + s * 6;
                    for (int dy = 1; dy <= 11; dy++)
                    {
                        GuildMegaBuilder.AddTile(list, "Treehouse Stilts", sx, leftY + dy, th.BeamTile);
                        GuildMegaBuilder.AddActuate(list, "Treehouse Stilts", sx, leftY + dy);
                    }
                }
                // Spiral platform staircase climbing up beneath the Left Treehouse!
                for (int step = 0; step <= 10; step++)
                {
                    int sx = leftX0 + 9 + ((step % 4 < 2) ? (step % 2) : (2 - step % 2));
                    GuildMegaBuilder.AddTile(list, "Spiral Stairs", sx, oy - step, TileID.Platforms);
                    GuildMegaBuilder.AddTile(list, "Spiral Stairs", sx + 1, oy - step, TileID.Platforms);
                }
                AddCozySplitLevelCottage(list, leftX0, leftY, mainW: 13, wingW: 8, th, roomCenters, mirrorRightTall: false, addLeafCanopyOnTop: true);

                // 2. Center Ground Cottage tucked RIGHT UNDER a massive sculpted Tree Trunk + High Canopy Treehouse at dy = -22!
                int midX0 = ox + 38;
                AddCozySplitLevelCottage(list, midX0, oy, mainW: 13, wingW: 8, th, roomCenters, mirrorRightTall: true, addLeafCanopyOnTop: false);

                // Massive carved central tree trunk rising straight behind the ground cottage up into the Canopy Treehouse!
                for (int dy = -1; dy >= -23; dy--)
                {
                    for (int tx = midX0 + 8; tx <= midX0 + 13; tx++)
                    {
                        GuildMegaBuilder.AddTile(list, "Great Tree Trunk", tx, oy + dy, th.TrunkTile);
                        GuildMegaBuilder.AddActuate(list, "Great Tree Trunk", tx, oy + dy);
                    }
                }
                // High Canopy Treehouse perched at dy = -22!
                AddCozySplitLevelCottage(list, midX0 - 2, oy - 22, mainW: 14, wingW: 9, th, roomCenters, mirrorRightTall: false, addLeafCanopyOnTop: true);

                // Curved Banner-Draped Suspension Bridge linking Left Treehouse (x=25, y=-11) up to High Canopy Treehouse (x=36, y=-22)!
                AddCurvedVillageBridge(list, leftX0 + 21, leftY, midX0 - 3, oy - 22, sagTiles: 3, th, hangBanners: true);

                // 3. East Rocky Terraced Waterfall & Scenic Overlook Gazebo (x = ox+70..ox+93)!
                AddCurvedVillageBridge(list, midX0 + 21, oy - 22, ox + 75, oy - 14, sagTiles: 2, th, hangBanners: true);
                AddCozyVillageGazebo(list, ox + 81, oy - 14, th);
                // 3-Tier Cascading Waterfall tumbling from the Gazebo cliff down mossy rock ledges into the village pond!
                int[,] ledges = new int[,] { { 74, -13 }, { 70, -8 }, { 66, -4 } };
                for (int li = 0; li < ledges.GetLength(0); li++)
                {
                    int lx = ox + ledges[li, 0];
                    int ly = oy + ledges[li, 1];
                    for (int dx = -2; dx <= 3; dx++)
                        GuildMegaBuilder.AddTile(list, "Waterfall Terrace", lx + dx, ly, (dx == 0) ? th.LeafTile : th.StoneBase);
                    for (int wy = ly; wy <= oy - 1; wy++)
                    {
                        GuildMegaBuilder.AddTile(list, "Cascading Waterfall", lx - 1, wy, TileID.Waterfall);
                        GuildMegaBuilder.AddActuate(list, "Cascading Waterfall", lx - 1, wy);
                    }
                }
                // Village reflection pond under the boardwalk (dx = 60..78)
                for (int dx = 60; dx <= 78; dx++)
                {
                    GuildMegaBuilder.AddTile(list, "Village Pond", ox + dx, oy + 3, th.StoneBase);
                    GuildMegaBuilder.AddWater(list, "Village Pond", ox + dx, oy + 1);
                    GuildMegaBuilder.AddWater(list, "Village Pond", ox + dx, oy + 2);
                }
            }
            else
            {
                // --- PHOTO-A INSPIRED ELEVATED MULTI-LEVEL TOWNHOUSE VILLAGE! ---
                // 1. West Ground-Level 2-Story Townhouse (x = ox+3..ox+24, floor = oy)
                AddCozySplitLevelCottage(list, ox + 3, oy, mainW: 13, wingW: 8, th, roomCenters, mirrorRightTall: false, addLeafCanopyOnTop: false);

                // 2. High-Stilt Elevated Center-West Townhouse perched dramatically at dy = -16 on tall timber/stone piers (Photo A!)
                int highX0 = ox + 28;
                int highY = oy - 16;
                int[] stiltXs = new int[] { highX0 + 1, highX0 + 7, highX0 + 14, highX0 + 20 };
                for (int si = 0; si < stiltXs.Length; si++)
                {
                    for (int dy = 1; dy <= 16; dy++)
                    {
                        GuildMegaBuilder.AddTile(list, "Townhouse Stilts", stiltXs[si], highY + dy, th.BeamTile);
                        GuildMegaBuilder.AddActuate(list, "Townhouse Stilts", stiltXs[si], highY + dy);
                    }
                }
                // Cozy Open-Air Village Plaza Gazebo tucked right underneath the tall stilts!
                AddCozyVillageGazebo(list, highX0 + 10, oy, th);
                AddCozySplitLevelCottage(list, highX0, highY, mainW: 13, wingW: 8, th, roomCenters, mirrorRightTall: true, addLeafCanopyOnTop: false);

                // 3. East Mid-Elevation Stilt Townhouse perched at dy = -8 (Photo A stepped 3-house silhouette!)
                int eastX0 = ox + 66;
                int eastY = oy - 8;
                int[] eStilts = new int[] { eastX0 + 1, eastX0 + 9, eastX0 + 19 };
                for (int si = 0; si < eStilts.Length; si++)
                {
                    for (int dy = 1; dy <= 8; dy++)
                    {
                        GuildMegaBuilder.AddTile(list, "Townhouse Stilts", eStilts[si], eastY + dy, th.BeamTile);
                        GuildMegaBuilder.AddActuate(list, "Townhouse Stilts", eStilts[si], eastY + dy);
                    }
                }
                AddCozySplitLevelCottage(list, eastX0, eastY, mainW: 13, wingW: 8, th, roomCenters, mirrorRightTall: false, addLeafCanopyOnTop: false);

                // Angled Stepped Lantern-Lit Zig-Zag Timber Bridges connecting all 3 staggered Townhouses (Photo A!)
                AddCurvedVillageBridge(list, ox + 24, oy - 7, highX0 - 1, highY, sagTiles: 1, th, hangBanners: false);
                AddCurvedVillageBridge(list, highX0 + 21, highY, eastX0 - 1, eastY, sagTiles: 2, th, hangBanners: true);
                AddCurvedVillageBridge(list, ox + 55, oy, eastX0 - 1, eastY, sagTiles: 1, th, hangBanners: false);

                // Optional Center Oasis / Waterfall Pool tucked right under the village plaza!
                if (th.HasWaterfallTerrace)
                {
                    for (int dy = -15; dy <= -1; dy++)
                    {
                        GuildMegaBuilder.AddTile(list, "Plaza Waterfall", ox + 52, oy + dy, TileID.Waterfall);
                        GuildMegaBuilder.AddActuate(list, "Plaza Waterfall", ox + 52, oy + dy);
                    }
                    for (int dx = 47; dx <= 58; dx++)
                    {
                        GuildMegaBuilder.AddTile(list, "Plaza Basin", ox + dx, oy + 2, th.StoneBase);
                        GuildMegaBuilder.AddWater(list, "Plaza Basin", ox + dx, oy + 1);
                    }
                }

                AddSculptedVillageTree(list, ox + 59, oy, trunkH: 11, canopyR: 5, th);

                if (th.HasLighthouseWing)
                {
                    int lhX0 = th.LighthouseOnEast ? (eastX0 + 4) : (ox + 6);
                    int lhBaseY = th.LighthouseOnEast ? eastY : oy;
                    int lhX1 = lhX0 + 8;
                    int lhMid = (lhX0 + lhX1) / 2;
                    for (int dy = -15; dy >= -36; dy--)
                    {
                        int stripe = ((Math.Abs(dy) / 4) % 2 == 0) ? TileID.MarbleBlock : TileID.RedDynastyShingles;
                        GuildMegaBuilder.AddTile(list, "Coastal Lighthouse", lhX0, lhBaseY + dy, stripe);
                        GuildMegaBuilder.AddTile(list, "Coastal Lighthouse", lhX1, lhBaseY + dy, stripe);
                        for (int dx = lhX0 + 1; dx <= lhX1 - 1; dx++)
                            GuildMegaBuilder.AddWall(list, "Coastal Lighthouse", dx, lhBaseY + dy, (dy <= -31) ? WallID.Glass : WallID.MarbleBlock);
                        if (dy == -22 || dy == -29)
                        {
                            for (int dx = lhX0 + 1; dx <= lhX1 - 1; dx++)
                                GuildMegaBuilder.AddTile(list, "Coastal Lighthouse", dx, lhBaseY + dy, (Math.Abs(dx - lhMid) <= 1) ? TileID.Platforms : TileID.MarbleBlock);
                        }
                    }
                    for (int dy = -34; dy <= -32; dy++)
                        for (int dx = lhMid - 1; dx <= lhMid + 1; dx++)
                            GuildMegaBuilder.AddTile(list, "Lighthouse Beacon", dx, lhBaseY + dy, TileID.DiamondGemspark);
                    for (int step = 0; step < 5; step++)
                    {
                        int ry = lhBaseY - 37 - step;
                        for (int dx = lhX0 - 1 + step; dx <= lhX1 + 1 - step; dx++)
                            GuildMegaBuilder.AddTile(list, "Lighthouse Dome", dx, ry, (step == 0) ? TileID.GoldBrick : TileID.BlueDynastyShingles);
                        GuildMegaBuilder.AddSlope(list, "Lighthouse Dome", lhX0 - 1 + step, ry, 2);
                        GuildMegaBuilder.AddSlope(list, "Lighthouse Dome", lhX1 + 1 - step, ry, 1);
                    }
                }
            }

            // Phase 4: Universal Khaios Sloped Terrain-Blended Approach Stairs on BOTH ends!
            if (th.BlendTerrain)
            {
                GuildMegaBuilder.AddTerrainBlendedEntryway(list, ox, oy, w, isEastSide: false, th.StoneBase, th.WoodFrame, th.WallLower);
                GuildMegaBuilder.AddTerrainBlendedEntryway(list, ox, oy, w, isEastSide: true, th.StoneBase, th.WoodFrame, th.WallLower);
            }

            return list;
        }

        // =========================================================================
        // VILLAGE #1: OCEAN COASTAL HARBOR VILLAGE & LIGHTHOUSE (96x56!)
        // =========================================================================

        public bool QueueOceanHarborCapital(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_ocean_harbor"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            bool oceanIsEast = !WorldBiomeLocator.SulphurousSideDetected || !WorldBiomeLocator.SulphurousSideIsEast;
            if (!TryFindOceanHarborSite(oceanIsEast, out int ox, out int oy))
                return false;

            var theme = new VillageTheme
            {
                Key = "Ocean",
                WoodFrame = TileID.PalmWood,
                StoneBase = TileID.MarbleBlock,
                RoofTile = TileID.BlueDynastyShingles,
                BeamTile = TileID.WoodenBeam,
                WallMain = WallID.WhiteDynasty,
                WallLower = WallID.PalmWood,
                WindowGlass = WallID.BlueStainedGlass,
                FenceWall = WallID.WroughtIronFence,
                LeafTile = TileID.LeafBlock,
                LeafWall = WallID.LivingLeaf,
                TrunkTile = TileID.PalmWood,
                TorchStyle = 5,
                AccentGem = TileID.DiamondGemspark,
                HasWaterfallTerrace = true,
                HasLighthouseWing = true,
                LighthouseOnEast = oceanIsEast,
                BlendTerrain = true
            };

            var roomCenters = new List<Point>();
            var actions = GenerateCozyMultiCottageVillage(ox, oy, OceanWidth, theme, roomCenters);

            // Extend a scenic stilt Harbor Fishing Pier + Cozy Sea Gazebo 24 tiles out over the ocean!
            int pierDir = oceanIsEast ? 1 : -1;
            int pierStart = oceanIsEast ? (ox + OceanWidth) : (ox - 1);
            for (int step = 0; step < 24; step++)
            {
                int px = pierStart + pierDir * step;
                if (!WorldGen.InWorld(px, oy, 55)) break;
                GuildMegaBuilder.AddTile(actions, "Harbor Pier", px, oy, (step % 4 == 0) ? TileID.MarbleBlock : TileID.PalmWood);
                GuildMegaBuilder.AddWall(actions, "Harbor Pier", px, oy - 1, WallID.WroughtIronFence);
                if (step % 6 == 0)
                {
                    for (int d = 1; d <= 26; d++)
                    {
                        int fy = oy + d;
                        if (fy >= Main.maxTilesY - 50) break;
                        Tile ft = Framing.GetTileSafely(px, fy);
                        if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType]) break;
                        GuildMegaBuilder.AddTile(actions, "Pier Pilings", px, fy, TileID.WoodenBeam);
                    }
                    if (step > 0)
                        GuildMegaBuilder.AddObj(actions, "Pier Lamps", px, oy - 3, TileID.Lamps, 0, pierDir);
                }
            }

            OceanBounds = new Rectangle(ox - 2, oy - OceanHeight, OceanWidth + 4, OceanHeight + 8);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Silica";

            return arch.QueueExternalProject(
                owner,
                "cap_ocean_harbor",
                "megabuild",
                "Ocean Coastal Harbor Village & Lighthouse (96x56)",
                builderPref,
                ox + OceanWidth / 2,
                oy - 8,
                actions,
                null,
                (pOwner, who) =>
                {
                    OceanHarborBuilt = true;
                    SaveCapitalsJsonMirror();
                    int moved = GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[VILLAGE ARCHITECT] " + who + " & crew completed the OCEAN COASTAL HARBOR VILLAGE & LIGHTHOUSE!" + (moved > 0 ? (" (" + moved + " villagers moved in!)") : ""), CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + OceanWidth / 2, oy - 18, "OceanHarborVillage", "Ocean Coastal Harbor Village & Lighthouse", manual: true, widthTiles: 120, heightTiles: 70);
                });
        }

        private bool TryFindOceanHarborSite(bool oceanIsEast, out int ox, out int oy)
        {
            ox = 0; oy = 0;
            int startX = oceanIsEast ? (Main.maxTilesX - 460) : 340;
            int step = oceanIsEast ? -14 : 14;
            for (int tries = 0; tries < 24; tries++)
            {
                int candX = Math.Clamp(startX + tries * step, 110, Main.maxTilesX - OceanWidth - 110);
                if (WorldBiomeLocator.IsSulphurousOceanCoord(candX) || WorldBiomeLocator.IsSulphurousOceanCoord(candX + OceanWidth))
                    continue;
                int candY = GuildMegaBuilder.ComputeNaturalFloorY(candX, OceanWidth);
                if (candY < 320 || candY > (int)Main.worldSurface + 45)
                    continue;
                if (!IsCapitalSiteSafe(candX, candY - OceanHeight, OceanWidth, OceanHeight + 6))
                    continue;
                ox = candX; oy = candY;
                return true;
            }
            return false;
        }

        // =========================================================================
        // VILLAGE #2: JUNGLE TREEHOUSE CANOPY VILLAGE (96x52 — INSPIRED BY PHOTO 1!)
        // =========================================================================

        public bool QueueJungleCanopyCapital(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_jungle_palace"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            if (!TryFindBiomeSurfaceCapitalSite("Jungle", TeleportPylonType.Jungle, VillageWidth, VillageHeight, out int ox, out int oy))
                return false;

            var theme = new VillageTheme
            {
                Key = "Jungle",
                WoodFrame = TileID.RichMahogany,
                StoneBase = TileID.GrayBrick,
                RoofTile = TileID.RedDynastyShingles,
                BeamTile = TileID.RichMahoganyBeam,
                WallMain = WallID.RichMaogany,
                WallLower = WallID.Planked,
                WindowGlass = WallID.Glass,
                FenceWall = WallID.WroughtIronFence,
                LeafTile = TileID.LeafBlock,
                LeafWall = WallID.LivingLeaf,
                TrunkTile = TileID.LivingWood,
                TorchStyle = 3,
                AccentGem = TileID.DiamondGemspark,
                ElevatedTreehouseStyle = true,
                HasWaterfallTerrace = true,
                BlendTerrain = true
            };

            var roomCenters = new List<Point>();
            var actions = GenerateCozyMultiCottageVillage(ox, oy, VillageWidth, theme, roomCenters);

            JungleBounds = new Rectangle(ox - 2, oy - VillageHeight - 2, VillageWidth + 4, VillageHeight + 8);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Lisbeth";

            return arch.QueueExternalProject(
                owner,
                "cap_jungle_palace",
                "megabuild",
                "Jungle Treehouse Canopy Village & Waterfalls (96x52)",
                builderPref,
                ox + VillageWidth / 2,
                oy - 12,
                actions,
                null,
                (pOwner, who) =>
                {
                    JunglePalaceBuilt = true;
                    SaveCapitalsJsonMirror();
                    int moved = GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[VILLAGE ARCHITECT] " + who + " & crew completed the JUNGLE TREEHOUSE CANOPY VILLAGE with Banner Bridges & Cascading Waterfalls!" + (moved > 0 ? (" (" + moved + " villagers moved in!)") : ""), CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + VillageWidth / 2, oy - 18, "JungleTreehouseVillage", "Jungle Treehouse Canopy Village", manual: true, widthTiles: 120, heightTiles: 68);
                });
        }

        // =========================================================================
        // VILLAGE #3: SNOW FROSTSPIRE ALPINE CHALET VILLAGE (96x48!)
        // =========================================================================

        public bool QueueSnowFrostspireCapital(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_snow_citadel"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            if (!TryFindBiomeSurfaceCapitalSite("Snow", TeleportPylonType.Snow, VillageWidth, VillageHeight, out int ox, out int oy))
                return false;

            var theme = new VillageTheme
            {
                Key = "Snow",
                WoodFrame = TileID.BorealWood,
                StoneBase = TileID.SnowBrick,
                RoofTile = TileID.BlueDynastyShingles,
                BeamTile = TileID.BorealBeam,
                WallMain = WallID.BorealWood,
                WallLower = WallID.SnowBrick,
                WindowGlass = WallID.BlueStainedGlass,
                FenceWall = WallID.WroughtIronFence,
                LeafTile = TileID.SnowBlock,
                LeafWall = WallID.SnowBrick,
                TrunkTile = TileID.BorealWood,
                TorchStyle = 9,
                AccentGem = TileID.SapphireGemspark,
                HasChimneys = true,
                BlendTerrain = true
            };

            var roomCenters = new List<Point>();
            var actions = GenerateCozyMultiCottageVillage(ox, oy, VillageWidth, theme, roomCenters);

            SnowBounds = new Rectangle(ox - 2, oy - VillageHeight - 2, VillageWidth + 4, VillageHeight + 8);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Klein";

            return arch.QueueExternalProject(
                owner,
                "cap_snow_citadel",
                "megabuild",
                "Frostspire Alpine Chalet Village (96x48)",
                builderPref,
                ox + VillageWidth / 2,
                oy - 8,
                actions,
                null,
                (pOwner, who) =>
                {
                    SnowCitadelBuilt = true;
                    SaveCapitalsJsonMirror();
                    int moved = GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[VILLAGE ARCHITECT] " + who + " & crew completed the FROSTSPIRE ALPINE CHALET VILLAGE in the Snow Tundra!" + (moved > 0 ? (" (" + moved + " villagers moved in!)") : ""), CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + VillageWidth / 2, oy - 16, "SnowAlpineVillage", "Frostspire Alpine Chalet Village", manual: true, widthTiles: 118, heightTiles: 64);
                });
        }

        // =========================================================================
        // VILLAGE #4: DESERT SUNSTONE OASIS VILLAGE (96x48!)
        // =========================================================================

        public bool QueueDesertOasisCapital(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_desert_palace"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            if (!TryFindBiomeSurfaceCapitalSite("Desert", TeleportPylonType.Desert, VillageWidth, VillageHeight, out int ox, out int oy))
                return false;

            var theme = new VillageTheme
            {
                Key = "Desert",
                WoodFrame = TileID.SandstoneBrick,
                StoneBase = TileID.SmoothSandstone,
                RoofTile = TileID.RedDynastyShingles,
                BeamTile = TileID.SandstoneColumn,
                WallMain = WallID.SmoothSandstone,
                WallLower = WallID.SandstoneBrick,
                WindowGlass = WallID.YellowStainedGlass,
                FenceWall = WallID.WroughtIronFence,
                LeafTile = TileID.LeafBlock,
                LeafWall = WallID.LivingLeaf,
                TrunkTile = TileID.PalmWood,
                TorchStyle = 16,
                AccentGem = TileID.DiamondGemspark,
                HasWaterfallTerrace = true,
                BlendTerrain = true
            };

            var roomCenters = new List<Point>();
            var actions = GenerateCozyMultiCottageVillage(ox, oy, VillageWidth, theme, roomCenters);

            DesertBounds = new Rectangle(ox - 2, oy - VillageHeight - 2, VillageWidth + 4, VillageHeight + 8);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Argo";

            return arch.QueueExternalProject(
                owner,
                "cap_desert_palace",
                "megabuild",
                "Sunstone Desert Oasis Village (96x48)",
                builderPref,
                ox + VillageWidth / 2,
                oy - 8,
                actions,
                null,
                (pOwner, who) =>
                {
                    DesertPalaceBuilt = true;
                    SaveCapitalsJsonMirror();
                    int moved = GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[VILLAGE ARCHITECT] " + who + " & crew completed the SUNSTONE DESERT OASIS VILLAGE!" + (moved > 0 ? (" (" + moved + " villagers moved in!)") : ""), CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + VillageWidth / 2, oy - 16, "DesertOasisVillage", "Sunstone Desert Oasis Village", manual: true, widthTiles: 118, heightTiles: 64);
                });
        }

        // =========================================================================
        // VILLAGE #5: AETHER SHIMMER FLOATING CRYSTAL VILLAGE (84x44 — INSPIRED BY PHOTO 2!)
        // Replaces Eugeo's medieval stone castle in the Shimmer with 3 delicate floating Crystal & Marble
        // split-level pavilions linked by curved arched stair bridges, keeping the live Cavern Pylon 100% safe!
        // =========================================================================

        public bool QueueShimmerCrystalSanctuary(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            GuildWorldData wd = GuildWorldData.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null || wd == null || !wd.AetherFound)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_shimmer_sanctuary"))
                return false;

            int aetherX = wd.AetherX;
            int aetherY = wd.AetherY;
            int ox = Math.Clamp(aetherX - ShimmerWidth - 8, 90, Main.maxTilesX - ShimmerWidth - 90);
            int oy = Math.Clamp(aetherY, (int)Main.rockLayer + 40, Main.maxTilesY - 260);

            GuildMegaBuilder.RelocateNpcsOutOfBox(ox - 10, oy - ShimmerHeight - 6, ox + ShimmerWidth + 10, oy + 8);

            var roomCenters = new List<Point>();
            var actions = GenerateShimmerFloatingVillageBlueprint(ox, oy, roomCenters);

            // ALSO build the Iconic Shimmer Arched Pool Bridge Pagoda Shrine DIRECTLY OVER the glowing purple Shimmer pool!
            AddShimmerPoolArchedShrineOverLiquid(actions, aetherX, aetherY, roomCenters);

            ShimmerBounds = new Rectangle(ox - 2, oy - ShimmerHeight - 2, ShimmerWidth + 86, ShimmerHeight + 8);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Yui";

            return arch.QueueExternalProject(
                owner,
                "cap_shimmer_sanctuary",
                "megabuild",
                "Aether Shimmer Arched Pool Shrine & Crystal Cavern Village",
                builderPref,
                aetherX,
                aetherY - 8,
                actions,
                null,
                (pOwner, who) =>
                {
                    ShimmerSanctuaryBuilt = true;
                    SaveCapitalsJsonMirror();
                    if (GuildWorldData.Instance != null)
                    {
                        var rec = GuildWorldData.Instance.GetOrCreateTown("Cavern");
                        rec.OriginX = ox;
                        rec.OriginY = oy;
                        rec.Completed = true;
                        rec.RoomCentersX.Clear();
                        rec.RoomCentersY.Clear();
                        for (int r = 0; r < roomCenters.Count; r++)
                        {
                            rec.RoomCentersX.Add(roomCenters[r].X);
                            rec.RoomCentersY.Add(roomCenters[r].Y);
                        }
                    }
                    int moved = GuildArchitectSystem.Instance != null
                        ? GuildArchitectSystem.Instance.RelocateHappyNpcsToTown(pOwner, "Cavern", null)
                        : GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    if (moved < 2)
                        moved += GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    bool pylonOk = GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.TryInstallTownPylon(pOwner, "Cavern");

                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[AETHER SHRINE] " + who + " built the ARCHED SHIMMER POOL PAGODA SHRINE & CRYSTAL CAVERN VILLAGE over the Aether!" + (pylonOk ? " Cavern Pylon active!" : ""), CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(aetherX, aetherY - 12, "ShimmerPoolShrine", "Aether Shimmer Arched Pool Shrine", manual: true, widthTiles: 100, heightTiles: 56);
                });
        }

        /// <summary>
        /// Builds the iconic Shimmer Arched Bridge Pagoda Shrine DIRECTLY OVER the glowing purple Shimmer Pool:
        /// Twin curved lamp-lit ShimmerBrick arched bridges rising from BOTH pool banks to a cozy 2-story
        /// steep-spired Pagoda Shrine centered above the pool + a wooden dipping dock right over the liquid!
        /// </summary>
        private static void AddShimmerPoolArchedShrineOverLiquid(List<GuildArchitectSystem.BuildAction> list, int aetherX, int aetherY, List<Point> roomCenters)
        {
            // Scan actual Shimmer liquid surface span horizontally around (aetherX, aetherY)!
            int poolY = aetherY;
            int leftBank = aetherX - 30;
            int rightBank = aetherX + 30;
            int minShimX = int.MaxValue, maxShimX = int.MinValue, topShimY = int.MaxValue;
            for (int x = Math.Max(60, aetherX - 55); x <= Math.Min(Main.maxTilesX - 60, aetherX + 55); x++)
            {
                for (int y = Math.Max(100, aetherY - 18); y <= Math.Min(Main.maxTilesY - 120, aetherY + 24); y++)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    if (!t.HasTile && t.LiquidAmount > 64 && t.LiquidType == LiquidID.Shimmer)
                    {
                        if (x < minShimX) minShimX = x;
                        if (x > maxShimX) maxShimX = x;
                        if (y < topShimY) topShimY = y;
                        break;
                    }
                }
            }
            if (minShimX < maxShimX && maxShimX - minShimX >= 14)
            {
                leftBank = minShimX - 6;
                rightBank = maxShimX + 6;
                poolY = topShimY;
            }
            int midX = (leftBank + rightBank) / 2;
            int houseY = poolY - 10; // Floats gracefully 10 tiles above the shimmering purple water!
            int houseW = 18;
            int hx0 = midX - houseW / 2;
            int hx1 = hx0 + houseW - 1;

            // Clear gentle starry cavern headroom directly above the Shrine House
            for (int dy = -26; dy <= -1; dy++)
                for (int dx = hx0 - 8; dx <= hx1 + 8; dx++)
                    GuildMegaBuilder.AddClearTile(list, "Shimmer Shrine Space", dx, houseY + dy);

            // 1. Twin Sweeping Arched Shimmer-Brick Bridges climbing from West & East banks up to the Center Shrine!
            int leftSpan = Math.Max(8, hx0 - leftBank);
            for (int x = leftBank; x <= hx0; x++)
            {
                float t = (x - leftBank) / (float)leftSpan;
                int by = (int)Math.Round(MathHelper.Lerp(poolY - 1, houseY, t * t));
                GuildMegaBuilder.AddTile(list, "Shimmer Arched Bridge", x, by, (x % 3 == 0) ? TileID.AmethystGemspark : TileID.ShimmerBrick);
                GuildMegaBuilder.AddTile(list, "Shimmer Arched Bridge", x, by + 1, TileID.ShimmerBrick);
                GuildMegaBuilder.AddWall(list, "Shimmer Arched Bridge", x, by - 1, WallID.WroughtIronFence);
                if (x > leftBank && x < hx0 && by < (int)Math.Round(MathHelper.Lerp(poolY - 1, houseY, ((x - 1 - leftBank) / (float)leftSpan) * ((x - 1 - leftBank) / (float)leftSpan))))
                    GuildMegaBuilder.AddSlope(list, "Shimmer Arched Bridge", x, by, 2);
                if ((x - leftBank) % 10 == 4)
                    GuildMegaBuilder.AddObj(list, "Shimmer Lamps", x, by - 3, TileID.Lamps, 0, 1);
            }
            int rightSpan = Math.Max(8, rightBank - hx1);
            for (int x = hx1; x <= rightBank; x++)
            {
                float t = 1f - ((x - hx1) / (float)rightSpan);
                int by = (int)Math.Round(MathHelper.Lerp(poolY - 1, houseY, t * t));
                GuildMegaBuilder.AddTile(list, "Shimmer Arched Bridge", x, by, (x % 3 == 0) ? TileID.AmethystGemspark : TileID.ShimmerBrick);
                GuildMegaBuilder.AddTile(list, "Shimmer Arched Bridge", x, by + 1, TileID.ShimmerBrick);
                GuildMegaBuilder.AddWall(list, "Shimmer Arched Bridge", x, by - 1, WallID.WroughtIronFence);
                if ((x - hx1) % 10 == 5)
                    GuildMegaBuilder.AddObj(list, "Shimmer Lamps", x, by - 3, TileID.Lamps, 0, -1);
            }

            // 2. Delicate Wooden Shimmer-Dipping Dock hovering 2 tiles above the purple water directly beneath the house!
            for (int dx = midX - 5; dx <= midX + 5; dx++)
            {
                GuildMegaBuilder.AddTile(list, "Shimmer Dip Dock", dx, poolY - 2, TileID.DynastyWood);
                GuildMegaBuilder.AddWall(list, "Shimmer Dip Dock", dx, poolY - 3, WallID.WroughtIronFence);
            }
            for (int y = houseY + 1; y <= poolY - 2; y++)
            {
                GuildMegaBuilder.AddTile(list, "Shimmer Dock Pillars", midX - 3, y, TileID.WoodenBeam);
                GuildMegaBuilder.AddActuate(list, "Shimmer Dock Pillars", midX - 3, y);
                GuildMegaBuilder.AddTile(list, "Shimmer Dock Pillars", midX + 3, y, TileID.WoodenBeam);
                GuildMegaBuilder.AddActuate(list, "Shimmer Dock Pillars", midX + 3, y);
                if (y == poolY - 4)
                {
                    GuildMegaBuilder.AddObj(list, "Shimmer Lamps", midX - 3, y, TileID.Torches, 23, 0);
                    GuildMegaBuilder.AddObj(list, "Shimmer Lamps", midX + 3, y, TileID.Torches, 23, 0);
                }
            }

            // 3. Cozy 2-Story Steep-Spired Shimmer Pagoda Shrine House (exact match to Shimmer reference photo!)
            for (int dx = hx0; dx <= hx1; dx++)
            {
                GuildMegaBuilder.AddTile(list, "Shimmer Shrine", dx, houseY, TileID.ShimmerBrick);
                GuildMegaBuilder.AddTile(list, "Shimmer Shrine", dx, houseY - 6, (dx >= midX - 1 && dx <= midX + 1) ? TileID.Platforms : TileID.ShimmerBrick);
                GuildMegaBuilder.AddTile(list, "Shimmer Shrine", dx, houseY - 12, TileID.ShimmerBrick);
            }
            for (int dy = -12; dy <= -1; dy++)
            {
                if (dy == -1 || dy == -2 || dy == -3 || dy == -7 || dy == -8 || dy == -9) continue;
                GuildMegaBuilder.AddTile(list, "Shimmer Shrine", hx0, houseY + dy, TileID.ShimmerBrick);
                GuildMegaBuilder.AddTile(list, "Shimmer Shrine", hx1, houseY + dy, TileID.ShimmerBrick);
            }
            for (int dy = -11; dy <= -1; dy++)
            {
                if (dy == -6) continue;
                for (int dx = hx0 + 1; dx <= hx1 - 1; dx++)
                {
                    bool win = (dx >= midX - 2 && dx <= midX + 2) && (dy == -4 || dy == -3 || dy == -10 || dy == -9);
                    GuildMegaBuilder.AddWall(list, "Shimmer Shrine", dx, houseY + dy, win ? WallID.PurpleStainedGlass : WallID.Planked);
                }
            }
            // Flared sweeping steep Shimmer-Brick pagoda spire roof rising 11 tiles above the house!
            for (int step = 0; step < 10; step++)
            {
                int ry = houseY - 13 - step;
                int shrink = (step == 0) ? -3 : ((step == 1) ? -1 : step - 1);
                int rL = hx0 + shrink;
                int rR = hx1 - shrink;
                if (rL > rR) break;
                for (int dx = rL; dx <= rR; dx++)
                    GuildMegaBuilder.AddTile(list, "Shimmer Spire", dx, ry, (step == 9) ? TileID.AmethystGemspark : TileID.ShimmerBrick);
                GuildMegaBuilder.AddSlope(list, "Shimmer Spire", rL, ry, 2);
                GuildMegaBuilder.AddSlope(list, "Shimmer Spire", rR, ry, 1);
            }
            // Hanging warm eaves lanterns & cozy Shrine furnishings (Clock, Bed, Table, Chairs, Bookcase, Chandeliers!)
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx0 - 2, houseY - 12, TileID.HangingLanterns, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx1 + 2, houseY - 12, TileID.HangingLanterns, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx0, houseY - 3, TileID.ClosedDoor, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx1, houseY - 3, TileID.ClosedDoor, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx0 + 3, houseY - 2, TileID.Tables, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx0 + 2, houseY - 2, TileID.Chairs, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", midX, houseY - 5, TileID.HangingLanterns, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", midX, houseY - 11, TileID.GrandfatherClocks, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx1 - 5, houseY - 8, TileID.Beds, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx0 + 3, houseY - 10, TileID.Bookcases, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx0 + 6, houseY - 11, TileID.HangingLanterns, 0, 1);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx0 + 2, houseY - 4, TileID.Torches, 23, 0);
            GuildMegaBuilder.AddObj(list, "Shimmer Shrine", hx1 - 2, houseY - 10, TileID.Torches, 23, 0);
            roomCenters.Add(new Point(midX, houseY - 3));
            roomCenters.Add(new Point(midX, houseY - 9));
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateShimmerFloatingVillageBlueprint(int ox, int oy, List<Point> roomCenters)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(5200);
            int w = ShimmerWidth; // 84
            int cx = w / 2;

            var th = new VillageTheme
            {
                Key = "Shimmer",
                WoodFrame = TileID.ShimmerBrick,
                StoneBase = TileID.MarbleBlock,
                RoofTile = TileID.CrystalBlock,
                BeamTile = TileID.MarbleColumn,
                WallMain = WallID.MarbleBlock,
                WallLower = WallID.PurpleStainedGlass,
                WindowGlass = WallID.BlueStainedGlass,
                FenceWall = WallID.WroughtIronFence,
                LeafTile = TileID.CrystalBlock,
                LeafWall = WallID.PurpleStainedGlass,
                TrunkTile = TileID.MarbleColumn,
                TorchStyle = 23, // Shimmer Torch!
                AccentGem = TileID.AmethystGemspark,
                BlendTerrain = false
            };

            // Phase 1: Carve a graceful glowing crystal cavern grotto clearing the old boxy Dwarven Keep (leaving any live Pylon & its floor untouched!)
            for (int dy = -38; dy <= 0; dy++)
            {
                for (int dx = -4; dx < w + 4; dx++)
                {
                    float nx = (dx - cx) / (w * 0.56f);
                    float ny = (dy + 15) / 24f;
                    if (nx * nx + ny * ny <= 1.15f)
                    {
                        GuildMegaBuilder.AddClearTile(list, "Carving Crystal Grotto", ox + dx, oy + dy);
                        GuildMegaBuilder.AddClearWall(list, "Carving Crystal Grotto", ox + dx, oy + dy);
                    }
                }
            }

            // Phase 2: PHOTO-C MULTI-TIERED STALACTITE CAVERN VILLAGE!
            // 1. High Central Floating Stalactite Crystal Island (perched at oy - 22 with jagged 14-tile crystal stalactite underneath!)
            SculptStalactiteIsland(list, ox + 29, oy - 22, 26, TileID.ShimmerBrick, TileID.AmethystGemspark, TileID.MarbleBlock);
            AddSmallDynastyCavernPavilion(list, ox + 32, oy - 22, 20, th, roomCenters);

            // 2. Mid-Left Glowing Crystal Ledge Pavilion (oy - 12) + Lower-Left Pavilion (oy)
            SculptCrystalIslandUnder(list, ox + 2, oy - 12, 22);
            AddSmallDynastyCavernPavilion(list, ox + 3, oy - 12, 18, th, roomCenters);

            // 3. Center-Lower Shimmer Pylon Gazebo Shrine (oy — frames the live Cavern Pylon at oy 100% safely!)
            SculptCrystalIslandUnder(list, ox + 28, oy, 26);
            AddCozyVillageGazebo(list, ox + 41, oy, th);
            for (int dx = 31; dx <= 51; dx += 4)
                GuildMegaBuilder.AddTile(list, "Shimmer Shrine", ox + dx, oy, TileID.AmethystGemspark);

            // 4. Mid-Right Glowing Crystal Ledge Pavilion overlooking the Aether Shimmer pool (oy - 10)!
            SculptCrystalIslandUnder(list, ox + 59, oy - 10, 23);
            AddSmallDynastyCavernPavilion(list, ox + 61, oy - 10, 18, th, roomCenters);

            // Graceful Diagonal Glowing Bridges & Stairs linking ALL cavern tiers!
            AddCurvedVillageBridge(list, ox + 22, oy - 12, ox + 29, oy - 22, sagTiles: 0, th, hangBanners: false);
            AddCurvedVillageBridge(list, ox + 22, oy - 12, ox + 29, oy, sagTiles: 0, th, hangBanners: false);
            AddCurvedVillageBridge(list, ox + 53, oy, ox + 60, oy - 10, sagTiles: 0, th, hangBanners: false);
            AddCurvedVillageBridge(list, ox + 55, oy - 22, ox + 61, oy - 10, sagTiles: 0, th, hangBanners: false);

            // Ambient glowing neon Amethyst & Sapphire crystal starlights rimming the cavern arch ceiling!
            for (int dx = 6; dx <= w - 6; dx += 8)
                GuildMegaBuilder.AddTile(list, "Crystal Starlight", ox + dx, oy - 36, (dx % 16 == 0) ? TileID.SapphireGemspark : TileID.AmethystGemspark);

            return list;
        }

        private static void SculptStalactiteIsland(List<GuildArchitectSystem.BuildAction> list, int x0, int y, int width, int bodyTile, int rimGem, int topTile)
        {
            int mid = width / 2;
            for (int dx = 0; dx < width; dx++)
            {
                float norm = Math.Abs(dx - mid) / (float)mid;
                // Dramatic jagged Photo-C central stalactite tapering down 14 tiles!
                int depth = (Math.Abs(dx - mid) <= 2) ? 14 : Math.Max(2, (int)Math.Round((1f - norm) * 8f) + ((dx % 5 == 0) ? 3 : 0));
                for (int dy = 0; dy <= depth; dy++)
                {
                    int tt = (dy == 0) ? topTile : ((dy == depth) ? rimGem : bodyTile);
                    GuildMegaBuilder.AddTile(list, "Stalactite Island", x0 + dx, y + dy, tt);
                }
            }
        }

        private static void AddSmallDynastyCavernPavilion(List<GuildArchitectSystem.BuildAction> list, int x0, int oy, int w, VillageTheme th, List<Point> roomCenters)
        {
            int x1 = x0 + w - 1;
            int mid = (x0 + x1) / 2;
            // Raised stilt porch + compact 1-story Dynasty Pavilion (exact Photo-C silhouette!)
            for (int dx = x0; dx <= x1; dx++)
                GuildMegaBuilder.AddTile(list, "Cavern Pavilion", dx, oy, th.StoneBase);
            for (int dy = -7; dy <= -4; dy++)
            {
                GuildMegaBuilder.AddTile(list, "Cavern Pavilion", x0 + 1, oy + dy, th.WoodFrame);
                GuildMegaBuilder.AddTile(list, "Cavern Pavilion", x1 - 1, oy + dy, th.WoodFrame);
            }
            for (int dy = -6; dy <= -1; dy++)
            {
                for (int dx = x0 + 2; dx <= x1 - 2; dx++)
                {
                    bool win = dy >= -5 && dy <= -3 && dx >= mid - 2 && dx <= mid + 2;
                    GuildMegaBuilder.AddWall(list, "Cavern Pavilion", dx, oy + dy, win ? th.WindowGlass : th.WallMain);
                }
            }
            // Sweeping curved Blue Dynasty Shingle roof with flared upturned eaves (Photo C!)
            for (int step = 0; step < 4; step++)
            {
                int ry = oy - 7 - step;
                int rL = x0 - 1 + step * 2;
                int rR = x1 + 1 - step * 2;
                if (rL <= rR)
                {
                    for (int dx = rL; dx <= rR; dx++)
                        GuildMegaBuilder.AddTile(list, "Pavilion Roof", dx, ry, (step == 0) ? th.StoneBase : TileID.BlueDynastyShingles);
                    GuildMegaBuilder.AddSlope(list, "Pavilion Roof", rL, ry, 2);
                    GuildMegaBuilder.AddSlope(list, "Pavilion Roof", rR, ry, 1);
                }
            }
            GuildMegaBuilder.AddObj(list, "Pavilion Decor", x0 + 1, oy - 3, TileID.ClosedDoor, 0, 1);
            GuildMegaBuilder.AddObj(list, "Pavilion Decor", x1 - 1, oy - 3, TileID.ClosedDoor, 0, 1);
            GuildMegaBuilder.AddObj(list, "Pavilion Decor", mid - 1, oy - 2, TileID.Tables, 0, 1);
            GuildMegaBuilder.AddObj(list, "Pavilion Decor", mid - 2, oy - 2, TileID.Chairs, 0, 1);
            GuildMegaBuilder.AddObj(list, "Pavilion Decor", x0 + 3, oy - 4, TileID.Bookcases, 0, 1);
            GuildMegaBuilder.AddObj(list, "Pavilion Lighting", mid, oy - 6, TileID.Chandeliers, 0, 1);
            GuildMegaBuilder.AddObj(list, "Pavilion Lighting", x0 + 2, oy - 5, TileID.Torches, th.TorchStyle, 0);
            GuildMegaBuilder.AddObj(list, "Pavilion Lighting", x1 - 2, oy - 5, TileID.Torches, th.TorchStyle, 0);
            roomCenters.Add(new Point(mid, oy - 3));
        }

        // =========================================================================
        // PHOTO-B INSPIRED: HIDDEN SUBTERRANEAN WATERFALL FISHING GROTTO + SURFACE GAZEBO!
        // Surface Dynasty Gazebo over a carved mossy shaft dropping into a hidden cave lake with a
        // 4-tile-wide cascading glowing waterfall, cozy cliffside cabin & lantern-lit fishing dock!
        // =========================================================================

        public bool QueueHiddenGrottoVillage(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_hidden_grotto"))
                return false;

            int spawnX = Main.spawnTileX;
            int ox = 0, oy = 0;
            bool found = false;
            for (int dist = 160; dist <= 580 && !found; dist += 18)
            {
                for (int dir = -1; dir <= 1 && !found; dir += 2)
                {
                    int candX = Math.Clamp(spawnX + dir * dist - 34, 140, Main.maxTilesX - 220);
                    int candY = WorldBiomeLocator.FindSurfaceY(candX + 34) + 3;
                    if (candY < 340 || candY > (int)Main.worldSurface + 20) continue;
                    if (!IsCapitalSiteSafe(candX, candY - 16, 68, 52)) continue;
                    ox = candX; oy = candY; found = true;
                }
            }
            if (!found) return false;

            var th = new VillageTheme
            {
                Key = "Grotto",
                WoodFrame = TileID.LivingWood,
                StoneBase = TileID.GrayBrick,
                RoofTile = TileID.BlueDynastyShingles,
                BeamTile = TileID.WoodenBeam,
                WallMain = WallID.Planked,
                WallLower = WallID.StoneSlab,
                WindowGlass = WallID.Glass,
                FenceWall = WallID.WroughtIronFence,
                LeafTile = TileID.LeafBlock,
                LeafWall = WallID.LivingLeaf,
                TrunkTile = TileID.LivingWood,
                TorchStyle = 5,
                AccentGem = TileID.DiamondGemspark
            };

            var roomCenters = new List<Point>();
            var list = new List<GuildArchitectSystem.BuildAction>(4200);
            int cx = ox + 34;
            int caveFloorY = oy + 26;

            // 1. Charming Surface Dynasty Well-Gazebo directly over the secret grotto shaft!
            AddCozyVillageGazebo(list, cx, oy, th);
            // Carve mossy vertical shaft down into the subterranean lake (dx = cx-2..cx+2, dy = oy..oy+18) with rope ladder!
            for (int y = oy; y <= oy + 18; y++)
            {
                for (int x = cx - 2; x <= cx + 2; x++)
                {
                    GuildMegaBuilder.AddClearTile(list, "Grotto Shaft", x, y);
                    GuildMegaBuilder.AddWall(list, "Grotto Shaft", x, y, WallID.LivingLeaf);
                }
                GuildMegaBuilder.AddTile(list, "Grotto Shaft", cx - 3, y, TileID.GrayBrick);
                GuildMegaBuilder.AddTile(list, "Grotto Shaft", cx + 3, y, TileID.GrayBrick);
                GuildMegaBuilder.AddTile(list, "Grotto Shaft", cx, y, TileID.Platforms);
            }

            // 2. Carve Hidden Lush Leaf-Walled Subterranean Cavern (ox+2..ox+66, oy+14..oy+36)!
            for (int y = oy + 13; y <= oy + 35; y++)
            {
                for (int x = ox + 2; x <= ox + 66; x++)
                {
                    float nx = (x - cx) / 33f;
                    float ny = (y - (oy + 24)) / 12f;
                    if (nx * nx + ny * ny <= 1.08f)
                    {
                        GuildMegaBuilder.AddClearTile(list, "Carving Hidden Grotto", x, y);
                        GuildMegaBuilder.AddWall(list, "Grotto Moss Walls", x, y, (y > oy + 24) ? WallID.StoneSlab : WallID.LivingLeaf);
                    }
                }
            }
            // Subterranean Fishing Pond Lake (ox+18..ox+60, y = caveFloorY+1..caveFloorY+8)!
            for (int x = ox + 17; x <= ox + 61; x++)
            {
                GuildMegaBuilder.AddTile(list, "Grotto Lake", x, caveFloorY + 8, TileID.StoneSlab);
                for (int y = caveFloorY + 1; y <= caveFloorY + 7; y++)
                    GuildMegaBuilder.AddWater(list, "Grotto Lake", x, y);
            }
            // Wide 4-Tile-Wide Glowing Cascading Waterfall pouring right into the subterranean lake (Photo B!)
            for (int x = cx + 10; x <= cx + 13; x++)
            {
                for (int y = oy + 13; y <= caveFloorY + 1; y++)
                {
                    GuildMegaBuilder.AddTile(list, "Grotto Waterfall", x, y, TileID.Waterfall);
                    GuildMegaBuilder.AddActuate(list, "Grotto Waterfall", x, y);
                }
            }
            // Cozy Cliffside Fisherman's Cabin perched on the West grotto ledge + Suspension Fishing Dock Bridge!
            AddSmallDynastyCavernPavilion(list, ox + 5, caveFloorY - 2, 18, th, roomCenters);
            AddCurvedVillageBridge(list, ox + 23, caveFloorY - 2, ox + 54, caveFloorY - 1, sagTiles: 2, th, hangBanners: false);
            for (int x = ox + 12; x <= ox + 58; x += 10)
                GuildMegaBuilder.AddObj(list, "Grotto Lanterns", x, oy + 15, TileID.HangingLanterns, 0, 1);

            GrottoBounds = new Rectangle(ox - 2, oy - 14, 72, 54);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Alice";

            return arch.QueueExternalProject(
                owner,
                "cap_hidden_grotto",
                "megabuild",
                "Hidden Waterfall Fishing Grotto & Surface Gazebo (68x50)",
                builderPref,
                cx,
                oy,
                list,
                null,
                (pOwner, who) =>
                {
                    HiddenGrottoBuilt = true;
                    SaveCapitalsJsonMirror();
                    int moved = GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[HIDDEN GROTTO] " + who + " completed the SUBTERRANEAN WATERFALL FISHING GROTTO & SURFACE GAZEBO!" + (moved > 0 ? (" (" + moved + " villager moved in!)") : ""), CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(cx, oy + 16, "HiddenWaterfallGrotto", "Subterranean Waterfall Fishing Grotto", manual: true, widthTiles: 82, heightTiles: 56);
                });
        }

        private static void SculptCrystalIslandUnder(List<GuildArchitectSystem.BuildAction> list, int x0, int y, int width)
        {
            int mid = width / 2;
            for (int dx = 0; dx < width; dx++)
            {
                float norm = (dx - mid) / (width * 0.5f);
                int depth = Math.Max(2, (int)Math.Round((1f - norm * norm) * 7f));
                for (int dy = 0; dy <= depth; dy++)
                {
                    int tt = (dy == 0) ? TileID.MarbleBlock : ((dy >= depth - 1) ? TileID.AmethystGemspark : TileID.ShimmerBrick);
                    GuildMegaBuilder.AddTile(list, "Floating Crystal Island", x0 + dx, y + dy, tt);
                }
            }
        }

        // =========================================================================
        // VILLAGE #6: LUMINOUS MYCELIUM GROTTO VILLAGE (82x38 — UNDERGROUND MUSHROOM!)
        // =========================================================================

        public bool QueueMushroomSanctuary(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_mushroom_sanctuary"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            var cands = WorldBiomeLocator.GetTownCandidates("Mushroom");
            if (cands == null || cands.Count == 0)
                return false;

            int ox = 0, oy = 0;
            bool found = false;
            for (int i = 0; i < Math.Min(cands.Count, 24); i++)
            {
                Point p = cands[i];
                int cx = Math.Clamp(p.X - MushroomWidth / 2, 95, Main.maxTilesX - MushroomWidth - 95);
                int cy = Math.Clamp(p.Y + 4, (int)Main.rockLayer + 20, Main.maxTilesY - 260);
                if (IsCapitalSiteSafe(cx, cy - MushroomHeight, MushroomWidth, MushroomHeight + 4))
                {
                    ox = cx; oy = cy; found = true;
                    break;
                }
            }
            if (!found) return false;

            var th = new VillageTheme
            {
                Key = "Mushroom",
                WoodFrame = TileID.MushroomBlock,
                StoneBase = TileID.MarbleBlock,
                RoofTile = TileID.BlueDynastyShingles,
                BeamTile = TileID.MushroomBeam,
                WallMain = WallID.Mushroom,
                WallLower = WallID.MarbleBlock,
                WindowGlass = WallID.BlueStainedGlass,
                FenceWall = WallID.WroughtIronFence,
                LeafTile = TileID.MushroomBlock,
                LeafWall = WallID.Mushroom,
                TrunkTile = TileID.MushroomBeam,
                TorchStyle = 22,
                AccentGem = TileID.SapphireGemspark,
                BlendTerrain = false
            };

            var roomCenters = new List<Point>();
            var list = new List<GuildArchitectSystem.BuildAction>(4600);
            int w = MushroomWidth;
            int mid = w / 2;
            // Carve glowing arched cavern grotto
            for (int dy = -32; dy <= 0; dy++)
            {
                for (int dx = 0; dx < w; dx++)
                {
                    float nx = (dx - mid) / (w * 0.54f);
                    float ny = (dy + 13) / 21f;
                    if (nx * nx + ny * ny <= 1.15f)
                    {
                        GuildMegaBuilder.AddClearTile(list, "Carving Mushroom Grotto", ox + dx, oy + dy);
                        GuildMegaBuilder.AddClearWall(list, "Carving Mushroom Grotto", ox + dx, oy + dy);
                    }
                }
            }
            // PHOTO-C MULTI-TIERED STALACTITE GLOWING MUSHROOM CAVERN VILLAGE!
            // 1. High Central Floating Stalactite Mushroom Island (perched at oy - 18 with glowing Sapphire stalactite!)
            SculptStalactiteIsland(list, ox + mid - 12, oy - 18, 24, TileID.MushroomBlock, TileID.SapphireGemspark, TileID.MarbleBlock);
            AddSmallDynastyCavernPavilion(list, ox + mid - 9, oy - 18, 18, th, roomCenters);

            // 2. Left & Right Staggered Glowing Mushroom Ledges + Central Pylon Gazebo on Lower Floor!
            for (int dx = 0; dx < w; dx++)
                GuildMegaBuilder.AddTile(list, "Grotto Walk", ox + dx, oy, (dx % 5 == 0) ? TileID.SapphireGemspark : TileID.MushroomBlock);
            SculptCrystalIslandUnder(list, ox + 2, oy - 9, 22);
            AddSmallDynastyCavernPavilion(list, ox + 3, oy - 9, 18, th, roomCenters);
            AddCozyVillageGazebo(list, ox + mid, oy, th);
            SculptCrystalIslandUnder(list, ox + w - 24, oy - 8, 22);
            AddSmallDynastyCavernPavilion(list, ox + w - 22, oy - 8, 18, th, roomCenters);

            // Diagonal glowing staircases connecting all 3 cavern tiers!
            AddCurvedVillageBridge(list, ox + 21, oy - 9, ox + mid - 12, oy - 18, sagTiles: 0, th, hangBanners: false);
            AddCurvedVillageBridge(list, ox + 21, oy - 9, ox + mid - 6, oy, sagTiles: 0, th, hangBanners: false);
            AddCurvedVillageBridge(list, ox + mid + 6, oy, ox + w - 23, oy - 8, sagTiles: 0, th, hangBanners: false);
            AddCurvedVillageBridge(list, ox + mid + 12, oy - 18, ox + w - 22, oy - 8, sagTiles: 0, th, hangBanners: false);
            for (int dx = 6; dx <= w - 6; dx += 9)
                GuildMegaBuilder.AddTile(list, "Mycelium Glow", ox + dx, oy - 31, TileID.SapphireGemspark);

            MushroomBounds = new Rectangle(ox - 2, oy - MushroomHeight - 2, MushroomWidth + 4, MushroomHeight + 6);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Eugeo";

            return arch.QueueExternalProject(
                owner,
                "cap_mushroom_sanctuary",
                "megabuild",
                "Luminous Mycelium Grotto Village (82x38)",
                builderPref,
                ox + MushroomWidth / 2,
                oy - 6,
                list,
                null,
                (pOwner, who) =>
                {
                    MushroomSanctuaryBuilt = true;
                    SaveCapitalsJsonMirror();
                    if (GuildWorldData.Instance != null)
                    {
                        var rec = GuildWorldData.Instance.GetOrCreateTown("Mushroom");
                        rec.OriginX = ox;
                        rec.OriginY = oy;
                        rec.PylonX = ox + mid;
                        rec.PylonY = oy - 4;
                        rec.Completed = true;
                        rec.RoomCentersX.Clear();
                        rec.RoomCentersY.Clear();
                        for (int r = 0; r < roomCenters.Count; r++)
                        {
                            rec.RoomCentersX.Add(roomCenters[r].X);
                            rec.RoomCentersY.Add(roomCenters[r].Y);
                        }
                    }
                    int moved = GuildArchitectSystem.Instance != null
                        ? GuildArchitectSystem.Instance.RelocateHappyNpcsToTown(pOwner, "Mushroom", null)
                        : GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    if (moved < 2)
                        moved += GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    bool pylonOk = GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.TryInstallTownPylon(pOwner, "Mushroom");

                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[VILLAGE ARCHITECT] " + who + " completed the LUMINOUS MYCELIUM GROTTO VILLAGE!" + (pylonOk ? " Glowing Mushroom Pylon active!" : ""), CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + mid, oy - 12, "MushroomGrottoVillage", "Luminous Mycelium Grotto Village", manual: true, widthTiles: 96, heightTiles: 52);
                });
        }

        // =========================================================================
        // ICONIC LANDMARK #1: GIANT CARVED STONE SKULL HELLEVATOR ENTRANCE!
        // Built directly over Home Base's real Hellevator shaft with hollowed dark eye sockets,
        // blazing fiery torches inside each eye, and a stone-and-beam lined descent mouth!
        // =========================================================================

        public bool QueueSkullHellevatorEntrance(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_skull_hellevator"))
                return false;

            int shaftX = GuildBaseRenovator.Instance != null ? GuildBaseRenovator.Instance.HellevatorShaftX : 0;
            if (shaftX <= 60)
                shaftX = Main.spawnTileX + 12;
            int surfY = WorldBiomeLocator.FindSurfaceY(shaftX) + 3;

            // Ensure Magic Storage is not right inside the skull footprint!
            if (GuildMegaBuilder.Instance != null && !GuildMegaBuilder.CanSafelyEditTile(shaftX, surfY - 8))
                return false;

            var list = new List<GuildArchitectSystem.BuildAction>(1600);
            int slab = TileID.StoneSlab;
            int brick = TileID.GrayBrick;

            // 1. Wide Stone Slab Entrance Plinth flanking the Hellevator mouth (shaftX-16..shaftX+16, leaving shaftX-1..shaftX+1 open!)
            for (int dx = -16; dx <= 16; dx++)
            {
                int x = shaftX + dx;
                if (Math.Abs(dx) <= 1)
                {
                    GuildMegaBuilder.AddTile(list, "Skull Mouth", x, surfY, TileID.Platforms);
                    continue;
                }
                GuildMegaBuilder.AddTile(list, "Skull Plinth", x, surfY, (dx % 2 == 0) ? slab : brick);
                GuildMegaBuilder.AddTile(list, "Skull Plinth", x, surfY + 1, brick);
            }
            // Frame the first 18 tiles of the Hellevator descent shaft with Stone Slab & Wooden Beams!
            for (int dy = 1; dy <= 18; dy++)
            {
                GuildMegaBuilder.AddTile(list, "Hellevator Shaft", shaftX - 2, surfY + dy, (dy % 2 == 0) ? slab : brick);
                GuildMegaBuilder.AddTile(list, "Hellevator Shaft", shaftX + 2, surfY + dy, (dy % 2 == 0) ? slab : brick);
                for (int sx = -1; sx <= 1; sx++)
                    GuildMegaBuilder.AddWall(list, "Hellevator Shaft", shaftX + sx, surfY + dy, WallID.Planked);
                if (dy % 6 == 3)
                    GuildMegaBuilder.AddObj(list, "Hellevator Shaft", shaftX - 1, surfY + dy, TileID.Torches, 4, 0);
            }

            // 2. Sculpted 28x24 Giant Ancient Stone Skull rising right over the Hellevator (100% actuated so you walk straight in!)
            int skullMidY = surfY - 11;
            for (int dy = -12; dy <= 10; dy++)
            {
                for (int dx = -14; dx <= 14; dx++)
                {
                    // Cranium dome (upper ellipse) + Jawbone base (lower narrower trapezoid)
                    bool inCranium = dy <= 3 && ((dx * dx) / (14.5f * 14.5f) + ((dy + 3) * (dy + 3)) / (10.5f * 10.5f) <= 1.0f);
                    bool inJaw = dy > 3 && Math.Abs(dx) <= (10 - (dy - 4) / 2);
                    if (!inCranium && !inJaw) continue;

                    int tx = shaftX + dx;
                    int ty = skullMidY + dy;

                    // Twin Deep Hollow Eye Sockets (centered at dx = -5 & +5, dy = -1, radius ~3.3)
                    bool leftEye = ((dx + 5) * (dx + 5) + (dy + 1) * (dy + 1)) <= 11;
                    bool rightEye = ((dx - 5) * (dx - 5) + (dy + 1) * (dy + 1)) <= 11;
                    // Triangular Carved Nasal Cavity (dx = -1..1, dy = 3..5)
                    bool inNose = (dy >= 3 && dy <= 5 && Math.Abs(dx) <= (dy - 3));
                    // Open Walk-In Mouth Passageway directly over the Hellevator!
                    bool inMouth = (dy >= 6 && Math.Abs(dx) <= 3);

                    if (leftEye || rightEye || inNose || inMouth)
                    {
                        GuildMegaBuilder.AddClearTile(list, "Carving Skull Eyes", tx, ty);
                        GuildMegaBuilder.AddWall(list, "Carving Skull Eyes", tx, ty, WallID.StoneSlab);
                        GuildMegaBuilder.AddPaintWall(list, "Carving Skull Eyes", tx, ty, PaintID.ShadowPaint);
                        continue;
                    }

                    int stoneT = ((Math.Abs(dx) + Math.Abs(dy)) % 3 == 0) ? slab : brick;
                    GuildMegaBuilder.AddTile(list, "Sculpting Giant Skull", tx, ty, stoneT);
                    GuildMegaBuilder.AddActuate(list, "Sculpting Giant Skull", tx, ty);
                    GuildMegaBuilder.AddWall(list, "Sculpting Giant Skull", tx, ty, WallID.GrayBrick);
                }
            }
            // Blazing Glowing Fiery Torches burning inside BOTH dark eye sockets!
            GuildMegaBuilder.AddObj(list, "Glowing Eyes", shaftX - 5, skullMidY, TileID.Torches, 4, 0);
            GuildMegaBuilder.AddObj(list, "Glowing Eyes", shaftX + 5, skullMidY, TileID.Torches, 4, 0);
            // Flanking tall Street Lamps outside the Skull entrance
            GuildMegaBuilder.AddObj(list, "Skull Lamps", shaftX - 15, surfY - 3, TileID.Lamps, 0, 1);
            GuildMegaBuilder.AddObj(list, "Skull Lamps", shaftX + 15, surfY - 3, TileID.Lamps, 0, -1);

            SkullBounds = new Rectangle(shaftX - 16, surfY - 24, 33, 28);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Yuuki";

            return arch.QueueExternalProject(
                owner,
                "cap_skull_hellevator",
                "megabuild",
                "Giant Carved Stone Skull Hellevator Shrine (32x24)",
                builderPref,
                shaftX,
                surfY - 6,
                list,
                null,
                (pOwner, who) =>
                {
                    SkullHellevatorBuilt = true;
                    SaveCapitalsJsonMirror();
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[LANDMARK] " + who + " sculpted THE GIANT STONE SKULL HELLEVATOR ENTRANCE with glowing eye sockets over the Hellevator!", CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(shaftX, surfY - 10, "SkullHellevator", "Giant Stone Skull Hellevator Shrine", manual: true, widthTiles: 54, heightTiles: 44);
                });
        }

        // =========================================================================
        // ICONIC LANDMARK #2: GIANT SAKURA CHERRY-BLOSSOM TREE, CRIMSON PAGODA & TWIN-ARCHED BRIDGE!
        // Directly inspired by the Sakura Pagoda screenshot: Pink-painted giant branching Cherry Blossom Tree,
        // floating falling pink petals, 3-tier Crimson/Black Dynasty Pagoda & Twin-Arched Stone Bridge with Gazebo!
        // =========================================================================

        public bool QueueSakuraPagodaBridge(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_sakura_pagoda"))
                return false;

            int spawnX = Main.spawnTileX;
            int ox = 0, oy = 0;
            bool found = false;
            for (int dist = 220; dist <= 740 && !found; dist += 16)
            {
                for (int dir = 1; dir >= -1 && !found; dir -= 2)
                {
                    int candX = Math.Clamp(spawnX + dir * dist - 44, 150, Main.maxTilesX - 240);
                    int candY = GuildMegaBuilder.ComputeNaturalFloorY(candX, 88);
                    if (candY < 340 || candY > (int)Main.worldSurface + 25) continue;
                    if (!IsCapitalSiteSafe(candX, candY - 58, 88, 62)) continue;
                    ox = candX; oy = candY; found = true;
                }
            }
            if (!found) return false;

            var roomCenters = new List<Point>();
            var list = new List<GuildArchitectSystem.BuildAction>(6200);
            int w = 88;

            // Phase 1: Clear build pocket
            for (int dy = -58; dy <= -1; dy++)
                for (int dx = 0; dx < w; dx++)
                {
                    GuildMegaBuilder.AddClearTile(list, "Clearing Sakura Grove", ox + dx, oy + dy);
                    GuildMegaBuilder.AddClearWall(list, "Clearing Sakura Grove", ox + dx, oy + dy);
                }

            // Phase 2: GIANT PAINTED PINK SAKURA CHERRY-BLOSSOM TREE (centered behind bridge & pagoda at ox+42!)
            int treeX = ox + 42;
            // Thick branching LivingWood trunk (actuated so players walk freely behind!)
            for (int dy = 0; dy >= -26; dy--)
            {
                int halfW = (dy > -5) ? 3 : 2;
                for (int bx = -halfW; bx <= halfW; bx++)
                {
                    GuildMegaBuilder.AddTile(list, "Sakura Trunk", treeX + bx, oy + dy, TileID.LivingWood);
                    GuildMegaBuilder.AddActuate(list, "Sakura Trunk", treeX + bx, oy + dy);
                }
            }
            // Sweeping cherry-blossom branches radiating upward & outward
            int[,] branchDirs = new int[,] { { -1, -1, 18 }, { 1, -1, 15 }, { -1, -2, 16 }, { 1, -2, 14 }, { 0, -1, 20 } };
            for (int b = 0; b < branchDirs.GetLength(0); b++)
            {
                int dxStep = branchDirs[b, 0];
                int dyStep = branchDirs[b, 1];
                int len = branchDirs[b, 2];
                for (int s = 0; s < len; s++)
                {
                    int bx = treeX + (dxStep * s * 2) / 3;
                    int by = oy - 22 + (dyStep * s) / 2;
                    GuildMegaBuilder.AddTile(list, "Sakura Branches", bx, by, TileID.LivingWood);
                    GuildMegaBuilder.AddActuate(list, "Sakura Branches", bx, by);
                    GuildMegaBuilder.AddTile(list, "Sakura Branches", bx + 1, by, TileID.LivingWood);
                    GuildMegaBuilder.AddActuate(list, "Sakura Branches", bx + 1, by);
                }
            }
            // Massive Lush Pink-Painted Cherry Blossom Leaf Canopy + Floating Falling Petals in the Sky!
            int[,] sakuraLobes = new int[,]
            {
                { treeX, oy - 42, 24, 15 },
                { treeX - 18, oy - 36, 16, 12 },
                { treeX + 16, oy - 37, 15, 11 },
                { treeX - 8, oy - 48, 15, 10 },
                { treeX + 9, oy - 47, 14, 10 }
            };
            for (int li = 0; li < sakuraLobes.GetLength(0); li++)
            {
                int lx = sakuraLobes[li, 0];
                int ly = sakuraLobes[li, 1];
                int rx = sakuraLobes[li, 2];
                int ry = sakuraLobes[li, 3];
                for (int dy = -ry; dy <= ry; dy++)
                {
                    for (int dx = -rx; dx <= rx; dx++)
                    {
                        float d2 = (dx * dx) / (float)(rx * rx) + (dy * dy) / (float)(ry * ry);
                        if (d2 <= 0.96f)
                        {
                            GuildMegaBuilder.AddWall(list, "Sakura Blossoms", lx + dx, ly + dy, WallID.LivingLeaf);
                            GuildMegaBuilder.AddPaintWall(list, "Sakura Blossoms", lx + dx, ly + dy, (Math.Abs(dx + dy) % 3 == 0) ? PaintID.DeepPinkPaint : PaintID.PinkPaint);
                        }
                        if (d2 <= 1.02f && d2 >= 0.72f)
                        {
                            GuildMegaBuilder.AddTile(list, "Sakura Blossoms", lx + dx, ly + dy, TileID.LeafBlock);
                            GuildMegaBuilder.AddActuate(list, "Sakura Blossoms", lx + dx, ly + dy);
                            GuildMegaBuilder.AddPaintTile(list, "Sakura Blossoms", lx + dx, ly + dy, (Math.Abs(dx * dy) % 2 == 0) ? PaintID.DeepPinkPaint : PaintID.PinkPaint);
                        }
                    }
                }
            }
            // Drifting falling pink cherry-blossom petals floating gently in the breeze!
            int[,] petals = new int[,] { { 12, -26 }, { 16, -18 }, { 26, -24 }, { 34, -19 }, { 52, -25 } };
            for (int pi = 0; pi < petals.GetLength(0); pi++)
            {
                GuildMegaBuilder.AddTile(list, "Falling Petals", ox + petals[pi, 0], oy + petals[pi, 1], TileID.LeafBlock);
                GuildMegaBuilder.AddActuate(list, "Falling Petals", ox + petals[pi, 0], oy + petals[pi, 1]);
                GuildMegaBuilder.AddPaintTile(list, "Falling Petals", ox + petals[pi, 0], oy + petals[pi, 1], PaintID.DeepPinkPaint);
            }

            // Phase 3: TWIN-ARCHED STONE & CRIMSON-TRIMMED BRIDGE + BRIDGE GAZEBO PAVILION (ox+0..ox+46!)
            for (int dx = 0; dx <= 46; dx++)
            {
                int wx = ox + dx;
                // Gentle central hump arch peaking at dx = 23 (dy = -4)
                int archRise = (dx >= 10 && dx <= 36) ? (int)Math.Round(Math.Sin(((dx - 10) / 26.0) * Math.PI) * 4.0) : 0;
                int by = oy - archRise;
                GuildMegaBuilder.AddTile(list, "Sakura Bridge", wx, by, TileID.GrayBrick);
                GuildMegaBuilder.AddTile(list, "Sakura Bridge", wx, by + 1, TileID.StoneSlab);
                GuildMegaBuilder.AddWall(list, "Sakura Bridge", wx, by - 1, WallID.WroughtIronFence);
                GuildMegaBuilder.AddPaintWall(list, "Sakura Bridge", wx, by - 1, PaintID.DeepRedPaint);

                // Twin semicircular stone arches & deep-red wood arch rims underneath!
                if (dx == 2 || dx == 23 || dx == 44)
                {
                    for (int d = 2; d <= 12; d++)
                    {
                        int fy = by + d;
                        if (fy >= Main.maxTilesY - 50) break;
                        GuildMegaBuilder.AddTile(list, "Bridge Piers", wx, fy, TileID.GrayBrick);
                        GuildMegaBuilder.AddTile(list, "Bridge Piers", wx + 1, fy, TileID.StoneSlab);
                    }
                }
            }
            // Crimson & Black Curved Bridge Pavilion Gazebo centered on the hump at (ox+23, oy-4)!
            int gzX = ox + 23;
            int gzY = oy - 4;
            for (int dy = -1; dy >= -7; dy--)
            {
                GuildMegaBuilder.AddTile(list, "Bridge Gazebo", gzX - 6, gzY + dy, TileID.DynastyWood);
                GuildMegaBuilder.AddPaintTile(list, "Bridge Gazebo", gzX - 6, gzY + dy, PaintID.DeepRedPaint);
                GuildMegaBuilder.AddActuate(list, "Bridge Gazebo", gzX - 6, gzY + dy);
                GuildMegaBuilder.AddTile(list, "Bridge Gazebo", gzX + 6, gzY + dy, TileID.DynastyWood);
                GuildMegaBuilder.AddPaintTile(list, "Bridge Gazebo", gzX + 6, gzY + dy, PaintID.DeepRedPaint);
                GuildMegaBuilder.AddActuate(list, "Bridge Gazebo", gzX + 6, gzY + dy);
            }
            for (int step = 0; step < 5; step++)
            {
                int ry = gzY - 8 - step;
                for (int dx = -8 + step * 2; dx <= 8 - step * 2; dx++)
                {
                    GuildMegaBuilder.AddTile(list, "Bridge Gazebo", gzX + dx, ry, TileID.BlueDynastyShingles);
                    GuildMegaBuilder.AddPaintTile(list, "Bridge Gazebo", gzX + dx, ry, PaintID.BlackPaint);
                }
            }
            GuildMegaBuilder.AddObj(list, "Bridge Gazebo", gzX - 7, gzY - 7, TileID.HangingLanterns, 0, 1);
            GuildMegaBuilder.AddObj(list, "Bridge Gazebo", gzX + 7, gzY - 7, TileID.HangingLanterns, 0, 1);

            // Phase 4: 3-TIER CRIMSON & CHARCOAL DYNASTY PAGODA (ox+54..ox+84 — 3 Cozy Warm Shoji Suites!)
            int px0 = ox + 54;
            int pw = 30;
            GuildMegaBuilder.AddSolidFoundationSkirt(list, px0, oy, pw, TileID.GrayBrick, TileID.StoneSlab);
            for (int tier = 0; tier < 3; tier++)
            {
                int inset = tier * 3;
                int tx0 = px0 + inset;
                int tx1 = px0 + pw - 1 - inset;
                int ty = oy - tier * 10;
                int tMid = (tx0 + tx1) / 2;

                // Floor & crimson pillars
                for (int dx = tx0; dx <= tx1; dx++)
                {
                    bool stair = tier > 0 && dx >= tMid - 1 && dx <= tMid + 1;
                    GuildMegaBuilder.AddTile(list, "Crimson Pagoda", dx, ty, stair ? TileID.Platforms : TileID.DynastyWood);
                    if (!stair) GuildMegaBuilder.AddPaintTile(list, "Crimson Pagoda", dx, ty, PaintID.DeepRedPaint);
                }
                for (int dy = -9; dy <= -4; dy++)
                {
                    GuildMegaBuilder.AddTile(list, "Crimson Pagoda", tx0, ty + dy, TileID.DynastyWood);
                    GuildMegaBuilder.AddPaintTile(list, "Crimson Pagoda", tx0, ty + dy, PaintID.DeepRedPaint);
                    GuildMegaBuilder.AddTile(list, "Crimson Pagoda", tx1, ty + dy, TileID.DynastyWood);
                    GuildMegaBuilder.AddPaintTile(list, "Crimson Pagoda", tx1, ty + dy, PaintID.DeepRedPaint);
                }
                // Warm White Dynasty Shoji interior walls & golden glowing windows
                for (int dy = -8; dy <= -1; dy++)
                {
                    for (int dx = tx0 + 1; dx <= tx1 - 1; dx++)
                    {
                        bool shoji = dy >= -6 && dy <= -3 && ((dx - tx0) % 7 >= 2 && (dx - tx0) % 7 <= 4);
                        GuildMegaBuilder.AddWall(list, "Pagoda Shoji", dx, ty + dy, shoji ? WallID.YellowStainedGlass : WallID.WhiteDynasty);
                    }
                }
                // Sweeping Charcoal-Black Painted Pagoda Roof with upturned eaves + Hanging Red Lanterns!
                for (int step = 0; step < 4; step++)
                {
                    int ry = ty - 9 - step;
                    int rL = tx0 - 3 + step * 2;
                    int rR = tx1 + 3 - step * 2;
                    if (rL > rR) break;
                    for (int dx = rL; dx <= rR; dx++)
                    {
                        GuildMegaBuilder.AddTile(list, "Pagoda Roofs", dx, ry, TileID.BlueDynastyShingles);
                        GuildMegaBuilder.AddPaintTile(list, "Pagoda Roofs", dx, ry, PaintID.BlackPaint);
                    }
                    GuildMegaBuilder.AddSlope(list, "Pagoda Roofs", rL, ry, 2);
                    GuildMegaBuilder.AddSlope(list, "Pagoda Roofs", rR, ry, 1);
                }
                GuildMegaBuilder.AddObj(list, "Pagoda Lanterns", tx0 - 2, ty - 8, TileID.HangingLanterns, 0, 1);
                GuildMegaBuilder.AddObj(list, "Pagoda Lanterns", tx1 + 2, ty - 8, TileID.HangingLanterns, 0, 1);
                GuildMegaBuilder.AddObj(list, "Pagoda Decor", tx0, ty - 3, TileID.ClosedDoor, 0, 1);
                GuildMegaBuilder.AddObj(list, "Pagoda Decor", tx1, ty - 3, TileID.ClosedDoor, 0, 1);
                GuildMegaBuilder.AddObj(list, "Pagoda Decor", tMid - 1, ty - 2, TileID.Tables, 0, 1);
                GuildMegaBuilder.AddObj(list, "Pagoda Decor", tMid - 2, ty - 2, TileID.Chairs, 0, 1);
                GuildMegaBuilder.AddObj(list, "Pagoda Decor", tx0 + 3, ty - 4, TileID.Bookcases, 0, 1);
                GuildMegaBuilder.AddObj(list, "Pagoda Lighting", tMid, ty - 8, TileID.Chandeliers, 0, 1);
                GuildMegaBuilder.AddObj(list, "Pagoda Lighting", tx0 + 2, ty - 6, TileID.Torches, 0, 0);
                roomCenters.Add(new Point(tMid, ty - 3));
            }
            // Pagoda Finial Crown
            for (int dy = -34; dy >= -38; dy--)
                GuildMegaBuilder.AddTile(list, "Pagoda Spire", px0 + pw / 2, oy + dy, (dy == -38) ? TileID.GoldBrick : TileID.DynastyWood);

            GuildMegaBuilder.AddTerrainBlendedEntryway(list, ox, oy, w, isEastSide: false, TileID.GrayBrick, TileID.StoneSlab, WallID.StoneSlab);
            GuildMegaBuilder.AddTerrainBlendedEntryway(list, ox, oy, w, isEastSide: true, TileID.GrayBrick, TileID.StoneSlab, WallID.StoneSlab);

            SakuraBounds = new Rectangle(ox - 2, oy - 58, w + 4, 62);
            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Asuna";

            return arch.QueueExternalProject(
                owner,
                "cap_sakura_pagoda",
                "megabuild",
                "Sakura Cherry-Blossom Tree, Crimson Pagoda & Arched Bridge (88x58)",
                builderPref,
                ox + w / 2,
                oy - 12,
                list,
                null,
                (pOwner, who) =>
                {
                    SakuraPagodaBuilt = true;
                    SaveCapitalsJsonMirror();
                    int moved = GuildMegaBuilder.RelocateHomelessIntoMegaRooms(roomCenters);
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[LANDMARK] " + who + " & crew completed THE SAKURA CHERRY-BLOSSOM PAGODA & TWIN-ARCHED BRIDGE!" + (moved > 0 ? (" (" + moved + " villagers moved in!)") : ""), CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + w / 2, oy - 24, "SakuraPagodaBridge", "Sakura Cherry-Blossom Pagoda & Bridge", manual: true, widthTiles: 105, heightTiles: 68);
                });
        }

        // =========================================================================
        // ICONIC LANDMARK #3: GOTHIC ARCHED HELLBRIDGE ARCHITECTURAL UPGRADE!
        // Upgrades our existing 1400-tile Hellbridge at HellbridgeY with massive carved Obsidian & Stone Slab
        // gothic support piers every 40 tiles dipping down toward the lava, recessed glowing Campfires/Lanterns,
        // hanging crimson Banners, and continuous Wrought-Iron Fence balustrade railings!
        // =========================================================================

        public bool QueueGothicHellbridgeUpgrade(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            GuildWorldData wd = GuildWorldData.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null || wd == null || !wd.HellbridgeDone)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_gothic_hellbridge"))
                return false;

            int hy = Math.Clamp(wd.HellbridgeY > 100 ? wd.HellbridgeY : (Main.maxTilesY - 145), Main.maxTilesY - 200, Main.maxTilesY - 75);
            int endX = Math.Clamp(wd.HellbridgeLastX > 200 ? wd.HellbridgeLastX : (Main.spawnTileX + 700), 300, Main.maxTilesX - 180);
            int startX = Math.Max(180, endX - 1400);

            var list = new List<GuildArchitectSystem.BuildAction>(7600);
            int obs = TileID.ObsidianBrick;
            int slab = TileID.StoneSlab;

            for (int x = startX; x <= endX; x++)
            {
                // Continuous gothic Wrought-Iron Fence railing & dark underside trim along the bridge deck (ZERO boss-run obstruction!)
                GuildMegaBuilder.AddWall(list, "Gothic Hellbridge Rail", x, hy - 1, WallID.WroughtIronFence);
                if (x % 2 == 0)
                {
                    GuildMegaBuilder.AddTile(list, "Gothic Bridge Trim", x, hy + 1, obs);
                    GuildMegaBuilder.AddActuate(list, "Gothic Bridge Trim", x, hy + 1);
                }

                // Every 42 tiles, sculpt a MASSIVE TAPERED GOTHIC OBSIDIAN & STONE SLAB BRIDGE PIER dipping down toward the lava!
                if ((x - startX) % 42 == 20)
                {
                    // Flared stepped corbel capital under the bridge (dx = -5..+5, tapering down 14 tiles!)
                    for (int dy = 1; dy <= 14; dy++)
                    {
                        int halfW = (dy <= 2) ? 5 : ((dy <= 5) ? 4 : ((dy <= 9) ? 3 : 2));
                        for (int dx = -halfW; dx <= halfW; dx++)
                        {
                            // Hollow Gothic Flame Alcove inside the pier (dy = 5..10, dx = -1..+1)!
                            bool inAlcove = dy >= 5 && dy <= 10 && Math.Abs(dx) <= 1;
                            if (inAlcove)
                            {
                                GuildMegaBuilder.AddClearTile(list, "Gothic Piers", x + dx, hy + dy);
                                GuildMegaBuilder.AddWall(list, "Gothic Piers", x + dx, hy + dy, WallID.StoneSlab);
                                continue;
                            }
                            int pt = (Math.Abs(dx) == halfW) ? slab : obs;
                            GuildMegaBuilder.AddTile(list, "Gothic Piers", x + dx, hy + dy, pt);
                            GuildMegaBuilder.AddActuate(list, "Gothic Piers", x + dx, hy + dy);
                        }
                    }
                    // Blazing Campfire / Hanging Lantern glowing inside the recessed Gothic Pier Arch + Crimson Banners!
                    GuildMegaBuilder.AddObj(list, "Pier Braziers", x - 1, hy + 9, TileID.Campfire, 0, 1);
                    GuildMegaBuilder.AddObj(list, "Pier Lanterns", x, hy + 5, TileID.HangingLanterns, 0, 1);
                    GuildMegaBuilder.AddObj(list, "Pier Banners", x - 4, hy + 4, TileID.Banners, 0, 1);
                    GuildMegaBuilder.AddObj(list, "Pier Banners", x + 4, hy + 4, TileID.Banners, 1, 1);
                }
            }

            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Klein";
            return arch.QueueExternalProject(
                owner,
                "cap_gothic_hellbridge",
                "hellbridge",
                "Gothic Arched Hellbridge Architectural Upgrade",
                builderPref,
                (startX + endX) / 2,
                hy - 2,
                list,
                null,
                (pOwner, who) =>
                {
                    GothicHellbridgeBuilt = true;
                    SaveCapitalsJsonMirror();
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[GOTHIC HELLBRIDGE] " + who + " & crew transformed the Underworld Hellbridge with carved Obsidian piers, glowing lava braziers & gothic railings!", CapitalChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt((startX + endX) / 2, hy, "GothicHellbridge", "Gothic Arched Underworld Hellbridge", manual: true, widthTiles: 96, heightTiles: 44);
                });
        }

        // =========================================================================
        // THE IMPERIAL PAVED ROYAL HIGHWAY (SMOOTH ROADS, OVERGROWN STONE VIADUCTS & LAMPPOSTS!)
        // Connects Home Base & EVERY surface Biome Village across the entire continent!
        // =========================================================================

        public bool QueueImperialRoyalHighway(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("cap_royal_highway"))
                return false;

            var stops = new List<Point>();
            GuildMegaBuilder mb = GuildMegaBuilder.Instance;
            if (DesertBounds.Width > 0) stops.Add(new Point(DesertBounds.Center.X, DesertBounds.Bottom - 4));
            if (mb != null && mb.TreeHotelBounds.Width > 0) stops.Add(new Point(mb.TreeHotelBounds.Center.X, mb.TreeHotelBounds.Bottom - 4));
            if (mb != null && mb.ConservatoryBounds.Width > 0) stops.Add(new Point(mb.ConservatoryBounds.Center.X, mb.ConservatoryBounds.Bottom - 4));
            if (mb != null && mb.CastleBounds.Width > 0) stops.Add(new Point(mb.CastleBounds.Center.X, mb.CastleBounds.Bottom - 12));
            else stops.Add(new Point(Main.spawnTileX, WorldBiomeLocator.FindSurfaceY(Main.spawnTileX) + 3));
            if (JungleBounds.Width > 0) stops.Add(new Point(JungleBounds.Center.X, JungleBounds.Bottom - 4));
            if (SnowBounds.Width > 0) stops.Add(new Point(SnowBounds.Center.X, SnowBounds.Bottom - 4));
            if (OceanBounds.Width > 0) stops.Add(new Point(OceanBounds.Center.X, OceanBounds.Bottom - 6));

            if (stops.Count < 2)
                return false;

            stops.Sort((a, b) => a.X.CompareTo(b.X));

            int minRoadX = Math.Max(90, stops[0].X);
            int maxRoadX = Math.Min(Main.maxTilesX - 90, stops[stops.Count - 1].X);
            if (maxRoadX - minRoadX < 80)
                return false;

            var actions = new List<GuildArchitectSystem.BuildAction>(16000);
            var pylons = new List<Point>();
            if (Main.PylonSystem != null && Main.PylonSystem.Pylons != null)
            {
                foreach (TeleportPylonInfo pi in Main.PylonSystem.Pylons)
                    pylons.Add(new Point(pi.PositionInTiles.X, pi.PositionInTiles.Y));
            }

            int curY = WorldBiomeLocator.FindSurfaceY(minRoadX) + 3;
            for (int x = minRoadX; x <= maxRoadX; x++)
            {
                if (mb != null && mb.IsInsideAnyMegaStructure(x, curY, 2))
                {
                    curY = WorldBiomeLocator.FindSurfaceY(x) + 3;
                    continue;
                }
                if (IsInsideAnyCapital(x, curY, 2))
                {
                    curY = WorldBiomeLocator.FindSurfaceY(x) + 3;
                    continue;
                }
                if (IsNearAnyPylon(pylons, x, curY, 5))
                    continue;

                int natY = WorldBiomeLocator.FindSurfaceY(x) + 3;
                Tile natTile = Framing.GetTileSafely(x, natY);
                bool isEvilGround = natTile.HasTile && (TileID.Sets.Corrupt[natTile.TileType] || TileID.Sets.Crimson[natTile.TileType]);
                bool isWaterBelow = false;
                for (int wy = Math.Max(80, curY - 2); wy <= Math.Min(Main.maxTilesY - 80, natY + 2); wy++)
                {
                    Tile wt = Framing.GetTileSafely(x, wy);
                    if (!wt.HasTile && wt.LiquidAmount > 80)
                    {
                        isWaterBelow = true;
                        break;
                    }
                }

                int desiredY = isEvilGround ? Math.Min(curY, natY - 7) : (isWaterBelow ? Math.Min(curY, natY - 3) : natY);
                int prevY = curY;
                if (desiredY < curY) curY--;
                else if (desiredY > curY) curY++;
                curY = Math.Clamp(curY, 120, (int)Main.worldSurface + 60);

                if (!GuildMegaBuilder.CanSafelyEditTile(x, curY))
                    continue;
                Tile here = Framing.GetTileSafely(x, curY);
                if (here.WallType > 0 && Main.wallHouse[here.WallType])
                    continue;

                int paveTile = PickRoadPaveTile(x, natTile.TileType);

                for (int dy = -6; dy <= -1; dy++)
                {
                    Tile ct = Framing.GetTileSafely(x, curY + dy);
                    if (ct.HasTile && (ct.WallType == 0 || !Main.wallHouse[ct.WallType]) &&
                        !TileID.Sets.BasicChest[ct.TileType] && ct.TileType != TileID.TeleportationPylon)
                    {
                        GuildMegaBuilder.AddClearTile(actions, "Grading Royal Road", x, curY + dy);
                    }
                }

                GuildMegaBuilder.AddTile(actions, "Paving Royal Road", x, curY, paveTile);
                if (curY < prevY)
                    GuildMegaBuilder.AddSlope(actions, "Paving Royal Road", x, curY, 2);
                else if (curY > prevY)
                    GuildMegaBuilder.AddSlope(actions, "Paving Royal Road", x, curY, 1);

                // Elevated Overgrown Stone Viaduct Bridge over water lakes & Crimson chasms (inspired by Overgrown Viaduct photo!)
                if (natY - curY >= 2)
                {
                    GuildMegaBuilder.AddWall(actions, "Overgrown Viaduct", x, curY - 1, WallID.WroughtIronFence);
                    GuildMegaBuilder.AddTile(actions, "Overgrown Viaduct", x, curY + 1, (x % 3 == 0) ? TileID.StoneSlab : TileID.GrayBrick);
                    GuildMegaBuilder.AddActuate(actions, "Overgrown Viaduct", x, curY + 1);
                    // Lush hanging overgrown leaf vines draped organically along the stone viaduct cornice!
                    if ((x % 11 >= 2 && x % 11 <= 6))
                    {
                        GuildMegaBuilder.AddTile(actions, "Viaduct Vines", x, curY + 2, TileID.LeafBlock);
                        GuildMegaBuilder.AddActuate(actions, "Viaduct Vines", x, curY + 2);
                    }
                    if (x % 8 == 0)
                    {
                        int colTile = (x % 16 == 0) ? TileID.MarbleColumn : TileID.WoodenBeam;
                        for (int d = 2; d <= 20; d++)
                        {
                            int fy = curY + d;
                            if (fy >= Main.maxTilesY - 50) break;
                            Tile ft = Framing.GetTileSafely(x, fy);
                            if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType]) break;
                            GuildMegaBuilder.AddTile(actions, "Overgrown Viaduct", x, fy, colTile);
                            GuildMegaBuilder.AddActuate(actions, "Overgrown Viaduct", x, fy);
                        }
                        if (x % 16 == 8)
                            GuildMegaBuilder.AddObj(actions, "Viaduct Lamps", x, curY - 3, TileID.Candelabras, 0, 1);
                    }
                }

                if (x % 26 == 0 && curY == prevY)
                    GuildMegaBuilder.AddObj(actions, "Road Lampposts", x, curY - 3, TileID.Lamps, 0, 1);
            }

            if (actions.Count < 40)
            {
                RoyalHighwayBuilt = true;
                SaveCapitalsJsonMirror();
                return false;
            }

            string builderPref = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Asuna";
            return arch.QueueExternalProject(
                owner,
                "cap_royal_highway",
                "hellbridge",
                "Imperial Paved Royal Highway (Connecting Every Base)",
                builderPref,
                Main.spawnTileX,
                WorldBiomeLocator.FindSurfaceY(Main.spawnTileX),
                actions,
                null,
                (pOwner, who) =>
                {
                    RoyalHighwayBuilt = true;
                    SaveCapitalsJsonMirror();
                    if (GuildMegaBuilder.ShowChat())
                        Main.NewText("[ROYAL HIGHWAY] " + who + " & the SAO Guild completed THE IMPERIAL PAVED ROYAL HIGHWAY — smooth lantern-lit roads & arched bridges now link EVERY surface village across the world!", CapitalChatColor);
                });
        }

        private static int PickRoadPaveTile(int x, int natTileType)
        {
            if (natTileType == TileID.Sand || natTileType == TileID.HardenedSand || natTileType == TileID.Sandstone)
                return (x % 4 == 0) ? TileID.SmoothSandstone : TileID.SandstoneBrick;
            if (natTileType == TileID.SnowBlock || natTileType == TileID.IceBlock)
                return (x % 4 == 0) ? TileID.StoneSlab : TileID.SnowBrick;
            if (natTileType == TileID.JungleGrass || natTileType == TileID.Mud)
                return (x % 4 == 0) ? TileID.StoneSlab : TileID.RichMahogany;
            if (x < 460 || x > Main.maxTilesX - 460)
                return (x % 4 == 0) ? TileID.MarbleBlock : TileID.PalmWood;
            return (x % 4 == 0) ? TileID.StoneSlab : TileID.GrayBrick;
        }

        // =========================================================================
        // SITE SELECTION & IRONCLAD SAFETY HELPERS
        // =========================================================================

        private bool TryFindBiomeSurfaceCapitalSite(string biomeKey, TeleportPylonType pylonType, int w, int h, out int ox, out int oy)
        {
            ox = 0; oy = 0;

            if (Main.PylonSystem != null && Main.PylonSystem.Pylons != null)
            {
                foreach (TeleportPylonInfo pi in Main.PylonSystem.Pylons)
                {
                    if (pi.TypeOfPylon != pylonType) continue;
                    int px = pi.PositionInTiles.X;
                    for (int dist = 46; dist <= 260; dist += 12)
                    {
                        for (int dir = 1; dir >= -1; dir -= 2)
                        {
                            int candX = Math.Clamp(px + dir * dist - w / 2, 110, Main.maxTilesX - w - 110);
                            if (Math.Abs(candX + w / 2 - Main.spawnTileX) < 220) continue;
                            int candY = GuildMegaBuilder.ComputeNaturalFloorY(candX, w);
                            if (candY < 320 || candY > (int)Main.worldSurface + 45) continue;
                            if (!IsCapitalSiteSafe(candX, candY - h, w, h + 6)) continue;
                            ox = candX; oy = candY;
                            return true;
                        }
                    }
                }
            }

            var cands = WorldBiomeLocator.GetTownCandidates(biomeKey);
            if (cands != null)
            {
                for (int i = 0; i < cands.Count; i++)
                {
                    int candX = Math.Clamp(cands[i].X - w / 2, 110, Main.maxTilesX - w - 110);
                    if (Math.Abs(candX + w / 2 - Main.spawnTileX) < 220) continue;
                    int candY = GuildMegaBuilder.ComputeNaturalFloorY(candX, w);
                    if (candY < 320 || candY > (int)Main.worldSurface + 45) continue;
                    if (!IsCapitalSiteSafe(candX, candY - h, w, h + 6)) continue;
                    ox = candX; oy = candY;
                    return true;
                }
            }
            return false;
        }

        private bool IsCapitalSiteSafe(int x0, int y0, int w, int h)
        {
            int x1 = x0 + w;
            int y1 = y0 + h;
            if (!WorldGen.InWorld(x0 - 14, y0 - 10, 55) || !WorldGen.InWorld(x1 + 14, y1 + 10, 55))
                return false;
            if (y0 < 65 || y1 > Main.maxTilesY - 90)
                return false;

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch != null && arch.OverlapsAnyActiveProject(x0, x1, y0, y1, 10))
                return false;

            GuildMegaBuilder mb = GuildMegaBuilder.Instance;
            for (int x = x0 - 4; x <= x1 + 4; x += 3)
            {
                for (int y = y0 - 4; y <= y1 + 4; y += 3)
                {
                    if (mb != null && mb.IsInsideAnyMegaStructure(x, y, 6))
                        return false;
                    if (IsInsideAnyCapital(x, y, 6))
                        return false;
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.LiquidAmount > 50 && (t.LiquidType == LiquidID.Lava || t.LiquidType == LiquidID.Shimmer))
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

        private static bool IsNearAnyPylon(List<Point> pylons, int x, int y, int radius)
        {
            for (int i = 0; i < pylons.Count; i++)
                if (Math.Abs(pylons[i].X - x) <= radius && Math.Abs(pylons[i].Y - y) <= radius)
                    return true;
            return false;
        }
    }
}
