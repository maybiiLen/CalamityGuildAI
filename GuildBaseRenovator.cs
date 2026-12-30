using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace CalamityGuildAI20
{
    public class GuildBaseRenovator : ModSystem
    {
        public static GuildBaseRenovator Instance { get; private set; }

        private const uint AutoQueueCooldownTicks = 120u;      // 2-second burst cadence so All-Hands builders immediately spin up!
        private const uint FailedBuildCooldownTicks = 1800u;   // 30-second retry cooldown per failed project key (never locks base builds for 5m!)
        private const int MagicStorageShieldRadius = 12;
        private const int StationAndChestShieldRadius = 6;

        private const int SpawnArenaWidth = 220;
        private const int SpawnArenaTierSpacing = 14;
        private const int CitadelWidth = 54;                   // dx = 0..53 (Grand Aincrad Citadel + Dedicated 28x9 Magic Storage Vault!)
        private const int CitadelHeight = 24;                  // dy = -23..0
        private const int SaoGuildHallWidth = 39;              // dx = 0..38
        private const int SaoGuildHallHeight = 20;             // dy = -19..0
        private const int GuestInnWidth = 35;                  // dx = 0..34 (6-Room 2-Story Low-Rise Aincrad Inn!)
        private const int GuestInnHeight = 19;                 // dy = -18..0
        private const int MaxGuestInnWings = 3;
        private const int GreenhouseWidth = 28;                // dx = 0..27
        private const int GreenhouseHeight = 12;               // dy = -11..0
        private const int SkyHouseWidth = 32;                  // dx = 0..31
        private const int SkyHouseHeight = 16;                 // dy = -15..0
        private const int JungleArenaWidth = 90;
        private const int JungleArenaHeight = 48;
        private const int TrophyHallWidth = 44;                // dx = 0..43 (Grand Marble Relic & Trophy Museum!)
        private const int TrophyHallHeight = 16;               // dy = -15..0

        private static readonly Color RenovatorChatColor = new Color(175, 238, 205);

        public bool AincradCitadelBuilt { get; private set; }
        public bool SurfaceCleanedUp { get; private set; }
        public bool SurfaceCleanedUpV2 { get; private set; }
        public bool SpawnArenaUpgraded { get; private set; }
        public bool GuildHallBuilt { get; private set; }
        public bool TrophyHallBuilt { get; private set; }
        public bool StarterBoxesDemolished { get; private set; }
        public bool HellevatorBuilt { get; private set; }
        public bool GreenhouseBuilt { get; private set; }
        public bool SkyHouseBuilt { get; private set; }
        public bool JungleArenaBuilt { get; private set; }
        public int GuestInnsBuilt { get; private set; }
        private readonly List<Rectangle> guestInnBounds = new List<Rectangle>(4);
        private Rectangle citadelBounds = Rectangle.Empty;

        // Protected footprints & room coordinates (persisted via SaveWorldData / LoadWorldData)
        private int guildHallMinX;
        private int guildHallMaxX;
        private int guildHallMinY;
        private int guildHallMaxY;
        private readonly List<int> guildHallRoomCentersX = new List<int>(4);
        private readonly List<int> guildHallRoomCentersY = new List<int>(4);

        private int greenhouseMinX;
        private int greenhouseMaxX;
        private int greenhouseMinY;
        private int greenhouseMaxY;

        private int trophyHallMinX;
        private int trophyHallMaxX;
        private int trophyHallMinY;
        private int trophyHallMaxY;
        private int trophyCurateTick;

        private int hellevatorShaftX;
        public int HellevatorShaftX => hellevatorShaftX;
        private int skyHouseOriginX;
        private int skyHouseOriginY;
        private int jungleArenaOriginX;
        private int jungleArenaOriginY;

        private bool worldSyncDone;
        private int autoPollTick;
        private uint nextAutoQueueAllowedTick;
        private readonly Dictionary<string, uint> projectFailCooldownUntil = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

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
            AincradCitadelBuilt = false;
            SurfaceCleanedUp = false;
            SurfaceCleanedUpV2 = false;
            SpawnArenaUpgraded = false;
            GuildHallBuilt = false;
            TrophyHallBuilt = false;
            StarterBoxesDemolished = false;
            HellevatorBuilt = false;
            GreenhouseBuilt = false;
            SkyHouseBuilt = false;
            JungleArenaBuilt = false;
            GuestInnsBuilt = 0;
            guestInnBounds.Clear();
            citadelBounds = Rectangle.Empty;

            guildHallMinX = 0;
            guildHallMaxX = 0;
            guildHallMinY = 0;
            guildHallMaxY = 0;
            guildHallRoomCentersX.Clear();
            guildHallRoomCentersY.Clear();

            greenhouseMinX = 0;
            greenhouseMaxX = 0;
            greenhouseMinY = 0;
            greenhouseMaxY = 0;

            trophyHallMinX = 0;
            trophyHallMaxX = 0;
            trophyHallMinY = 0;
            trophyHallMaxY = 0;
            trophyCurateTick = 0;

            hellevatorShaftX = 0;
            skyHouseOriginX = 0;
            skyHouseOriginY = 0;
            jungleArenaOriginX = 0;
            jungleArenaOriginY = 0;

            worldSyncDone = false;
            autoPollTick = 0;
            nextAutoQueueAllowedTick = 0u;
            projectFailCooldownUntil.Clear();
        }

        public override void SaveWorldData(TagCompound tag)
        {
            tag["aincradCitadelBuilt"] = AincradCitadelBuilt;
            tag["surfaceCleanedUp"] = SurfaceCleanedUp;
            tag["surfaceCleanedUpV2"] = SurfaceCleanedUpV2;
            tag["citX"] = citadelBounds.X;
            tag["citY"] = citadelBounds.Y;
            tag["citW"] = citadelBounds.Width;
            tag["citH"] = citadelBounds.Height;
            tag["spawnArenaUpgraded"] = SpawnArenaUpgraded;
            tag["guildHallBuilt"] = GuildHallBuilt;
            tag["trophyHallBuilt"] = TrophyHallBuilt;
            tag["starterBoxesDemolished"] = StarterBoxesDemolished;
            tag["hellevatorBuilt"] = HellevatorBuilt;
            tag["greenhouseBuilt"] = GreenhouseBuilt;
            tag["skyHouseBuilt"] = SkyHouseBuilt;
            tag["jungleArenaBuilt"] = JungleArenaBuilt;
            tag["guestInnsBuilt"] = GuestInnsBuilt;

            tag["ghMinX"] = guildHallMinX;
            tag["ghMaxX"] = guildHallMaxX;
            tag["ghMinY"] = guildHallMinY;
            tag["ghMaxY"] = guildHallMaxY;
            tag["ghRoomsX"] = new List<int>(guildHallRoomCentersX);
            tag["ghRoomsY"] = new List<int>(guildHallRoomCentersY);

            tag["grMinX"] = greenhouseMinX;
            tag["grMaxX"] = greenhouseMaxX;
            tag["grMinY"] = greenhouseMinY;
            tag["grMaxY"] = greenhouseMaxY;
            tag["thMinX"] = trophyHallMinX;
            tag["thMaxX"] = trophyHallMaxX;
            tag["thMinY"] = trophyHallMinY;
            tag["thMaxY"] = trophyHallMaxY;

            tag["hellevatorX"] = hellevatorShaftX;
            tag["skyHouseX"] = skyHouseOriginX;
            tag["skyHouseY"] = skyHouseOriginY;
            tag["jungleArenaX"] = jungleArenaOriginX;
            tag["jungleArenaY"] = jungleArenaOriginY;
            SaveBaseJsonMirror();
        }

        public override void LoadWorldData(TagCompound tag)
        {
            ResetState();
            if (tag == null)
                return;

            try
            {
                if (tag.ContainsKey("aincradCitadelBuilt")) AincradCitadelBuilt = tag.GetBool("aincradCitadelBuilt");
                if (tag.ContainsKey("surfaceCleanedUp")) SurfaceCleanedUp = tag.GetBool("surfaceCleanedUp");
                if (tag.ContainsKey("surfaceCleanedUpV2")) SurfaceCleanedUpV2 = tag.GetBool("surfaceCleanedUpV2");
                if (tag.ContainsKey("citW") && tag.GetInt("citW") > 0)
                    citadelBounds = new Rectangle(tag.GetInt("citX"), tag.GetInt("citY"), tag.GetInt("citW"), tag.GetInt("citH"));
                if (tag.ContainsKey("spawnArenaUpgraded")) SpawnArenaUpgraded = tag.GetBool("spawnArenaUpgraded");
                if (tag.ContainsKey("guildHallBuilt")) GuildHallBuilt = tag.GetBool("guildHallBuilt");
                if (tag.ContainsKey("trophyHallBuilt")) TrophyHallBuilt = tag.GetBool("trophyHallBuilt");
                if (tag.ContainsKey("starterBoxesDemolished")) StarterBoxesDemolished = tag.GetBool("starterBoxesDemolished");
                if (tag.ContainsKey("hellevatorBuilt")) HellevatorBuilt = tag.GetBool("hellevatorBuilt");
                if (tag.ContainsKey("greenhouseBuilt")) GreenhouseBuilt = tag.GetBool("greenhouseBuilt");
                if (tag.ContainsKey("skyHouseBuilt")) SkyHouseBuilt = tag.GetBool("skyHouseBuilt");
                if (tag.ContainsKey("jungleArenaBuilt")) JungleArenaBuilt = tag.GetBool("jungleArenaBuilt");
                if (tag.ContainsKey("guestInnsBuilt")) GuestInnsBuilt = tag.GetInt("guestInnsBuilt");

                if (tag.ContainsKey("ghMinX")) guildHallMinX = tag.GetInt("ghMinX");
                if (tag.ContainsKey("ghMaxX")) guildHallMaxX = tag.GetInt("ghMaxX");
                if (tag.ContainsKey("ghMinY")) guildHallMinY = tag.GetInt("ghMinY");
                if (tag.ContainsKey("ghMaxY")) guildHallMaxY = tag.GetInt("ghMaxY");
                if (tag.ContainsKey("ghRoomsX")) guildHallRoomCentersX.AddRange(tag.GetList<int>("ghRoomsX"));
                if (tag.ContainsKey("ghRoomsY")) guildHallRoomCentersY.AddRange(tag.GetList<int>("ghRoomsY"));

                if (tag.ContainsKey("grMinX")) greenhouseMinX = tag.GetInt("grMinX");
                if (tag.ContainsKey("grMaxX")) greenhouseMaxX = tag.GetInt("grMaxX");
                if (tag.ContainsKey("grMinY")) greenhouseMinY = tag.GetInt("grMinY");
                if (tag.ContainsKey("grMaxY")) greenhouseMaxY = tag.GetInt("grMaxY");
                if (tag.ContainsKey("thMinX")) trophyHallMinX = tag.GetInt("thMinX");
                if (tag.ContainsKey("thMaxX")) trophyHallMaxX = tag.GetInt("thMaxX");
                if (tag.ContainsKey("thMinY")) trophyHallMinY = tag.GetInt("thMinY");
                if (tag.ContainsKey("thMaxY")) trophyHallMaxY = tag.GetInt("thMaxY");

                if (tag.ContainsKey("hellevatorX")) hellevatorShaftX = tag.GetInt("hellevatorX");
                if (tag.ContainsKey("skyHouseX")) skyHouseOriginX = tag.GetInt("skyHouseX");
                if (tag.ContainsKey("skyHouseY")) skyHouseOriginY = tag.GetInt("skyHouseY");
                if (tag.ContainsKey("jungleArenaX")) jungleArenaOriginX = tag.GetInt("jungleArenaX");
                if (tag.ContainsKey("jungleArenaY")) jungleArenaOriginY = tag.GetInt("jungleArenaY");
            }
            catch { }

            // Cross-mod version persistence: if this mod slot has fresh empty world data, restore saved base bounds/flags from JSON mirror!
            if (!AincradCitadelBuilt && !GuildHallBuilt && !TrophyHallBuilt && GuestInnsBuilt == 0)
                TryLoadBaseJsonMirror();
        }

        private sealed class BaseCacheDto
        {
            public bool AincradCitadelBuilt { get; set; }
            public bool SurfaceCleanedUp { get; set; }
            public bool SurfaceCleanedUpV2 { get; set; }
            public bool SpawnArenaUpgraded { get; set; }
            public bool GuildHallBuilt { get; set; }
            public bool TrophyHallBuilt { get; set; }
            public bool StarterBoxesDemolished { get; set; }
            public bool HellevatorBuilt { get; set; }
            public bool GreenhouseBuilt { get; set; }
            public bool SkyHouseBuilt { get; set; }
            public bool JungleArenaBuilt { get; set; }
            public int GuestInnsBuilt { get; set; }
            public int CitX { get; set; }
            public int CitY { get; set; }
            public int CitW { get; set; }
            public int CitH { get; set; }
            public int GhMinX { get; set; }
            public int GhMaxX { get; set; }
            public int GhMinY { get; set; }
            public int GhMaxY { get; set; }
            public int ThMinX { get; set; }
            public int ThMaxX { get; set; }
            public int ThMinY { get; set; }
            public int ThMaxY { get; set; }
            public int HellevatorX { get; set; }
        }

        private static string GetBaseJsonMirrorPath()
        {
            string wname = string.IsNullOrWhiteSpace(Main.worldName) ? "default" : Main.worldName.Trim();
            char[] bad = System.IO.Path.GetInvalidFileNameChars();
            for (int i = 0; i < bad.Length; i++)
                wname = wname.Replace(bad[i], '_');
            wname = wname.Replace(' ', '_');
            return System.IO.Path.Combine(Main.SavePath, "CalamityGuildBridge", "base_cache_" + wname + ".json");
        }

        public void SaveBaseJsonMirror()
        {
            try
            {
                string path = GetBaseJsonMirrorPath();
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                    System.IO.Directory.CreateDirectory(dir);
                var dto = new BaseCacheDto
                {
                    AincradCitadelBuilt = AincradCitadelBuilt,
                    SurfaceCleanedUp = SurfaceCleanedUp,
                    SurfaceCleanedUpV2 = SurfaceCleanedUpV2,
                    SpawnArenaUpgraded = SpawnArenaUpgraded,
                    GuildHallBuilt = GuildHallBuilt,
                    TrophyHallBuilt = TrophyHallBuilt,
                    StarterBoxesDemolished = StarterBoxesDemolished,
                    HellevatorBuilt = HellevatorBuilt,
                    GreenhouseBuilt = GreenhouseBuilt,
                    SkyHouseBuilt = SkyHouseBuilt,
                    JungleArenaBuilt = JungleArenaBuilt,
                    GuestInnsBuilt = GuestInnsBuilt,
                    CitX = citadelBounds.X,
                    CitY = citadelBounds.Y,
                    CitW = citadelBounds.Width,
                    CitH = citadelBounds.Height,
                    GhMinX = guildHallMinX,
                    GhMaxX = guildHallMaxX,
                    GhMinY = guildHallMinY,
                    GhMaxY = guildHallMaxY,
                    ThMinX = trophyHallMinX,
                    ThMaxX = trophyHallMaxX,
                    ThMinY = trophyHallMinY,
                    ThMaxY = trophyHallMaxY,
                    HellevatorX = hellevatorShaftX
                };
                System.IO.File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(dto, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        private void TryLoadBaseJsonMirror()
        {
            try
            {
                string path = GetBaseJsonMirrorPath();
                if (!System.IO.File.Exists(path))
                    return;
                BaseCacheDto dto = System.Text.Json.JsonSerializer.Deserialize<BaseCacheDto>(System.IO.File.ReadAllText(path));
                if (dto == null)
                    return;
                AincradCitadelBuilt = dto.AincradCitadelBuilt;
                SurfaceCleanedUp = dto.SurfaceCleanedUp;
                SurfaceCleanedUpV2 = dto.SurfaceCleanedUpV2;
                SpawnArenaUpgraded = dto.SpawnArenaUpgraded;
                GuildHallBuilt = dto.GuildHallBuilt;
                TrophyHallBuilt = dto.TrophyHallBuilt;
                StarterBoxesDemolished = dto.StarterBoxesDemolished;
                HellevatorBuilt = dto.HellevatorBuilt;
                GreenhouseBuilt = dto.GreenhouseBuilt;
                SkyHouseBuilt = dto.SkyHouseBuilt;
                JungleArenaBuilt = dto.JungleArenaBuilt;
                GuestInnsBuilt = dto.GuestInnsBuilt;
                if (dto.CitW > 0)
                    citadelBounds = new Rectangle(dto.CitX, dto.CitY, dto.CitW, dto.CitH);
                guildHallMinX = dto.GhMinX;
                guildHallMaxX = dto.GhMaxX;
                guildHallMinY = dto.GhMinY;
                guildHallMaxY = dto.GhMaxY;
                trophyHallMinX = dto.ThMinX;
                trophyHallMaxX = dto.ThMaxX;
                trophyHallMinY = dto.ThMinY;
                trophyHallMaxY = dto.ThMaxY;
                if (dto.HellevatorX > 0)
                    hellevatorShaftX = dto.HellevatorX;
            }
            catch { }
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            if (!worldSyncDone)
            {
                worldSyncDone = true;
                SyncFlagsWithWorldTiles();
            }

            // Periodically mount newly-earned Boss Relics & Trophies from Magic Storage into the Grand Trophy Hall!
            if (TrophyHallBuilt && trophyHallMaxX > trophyHallMinX && ++trophyCurateTick >= 1800)
            {
                trophyCurateTick = 0;
                CurateTrophyHallFromStorage(Main.LocalPlayer);
            }

            // Periodically fill up to 3 concurrent builders on distinct autonomous world builds
            if (++autoPollTick >= 90)
            {
                autoPollTick = 0;
                try
                {
                    if (FastBrainRoamAndRally.IsBossCombatActive())
                        return;
                    if (GuildAIConfig.Instance != null && !GuildAIConfig.Instance.EnableLivingWorldBuilder)
                        return;

                    Player owner = Main.LocalPlayer;
                    if (owner == null || !owner.active)
                        return;

                    GuildArchitectSystem arch = GuildArchitectSystem.Instance;
                    if (arch != null && arch.CanAcceptMoreProjects)
                        TryQueueNextIdleWorldBuild(owner);
                }
                catch { }
            }
        }

        private void SyncFlagsWithWorldTiles()
        {
            try
            {
                int spawnX = Main.spawnTileX;
                int surfY = WorldBiomeLocator.FindSurfaceY(spawnX);

                // Detect existing large multi-tier platform arena above Spawn so we don't spam rebuilds
                if (!SpawnArenaUpgraded)
                {
                    int x0 = Math.Max(60, spawnX - SpawnArenaWidth / 2);
                    int x1 = Math.Min(Main.maxTilesX - 60, x0 + SpawnArenaWidth);
                    int platformRows = 0;
                    for (int y = Math.Max(70, surfY - 68); y <= Math.Max(70, surfY - 8); y++)
                    {
                        int platCount = 0;
                        for (int x = x0; x <= x1; x += 2)
                        {
                            Tile t = Framing.GetTileSafely(x, y);
                            if (t.HasTile && t.TileType == TileID.Platforms)
                                platCount++;
                        }
                        if (platCount >= 80)
                        {
                            platformRows++;
                            y += 8; // skip to next tier band
                        }
                    }
                    if (platformRows >= 3)
                        SpawnArenaUpgraded = true;
                }

                // Detect existing Hellevator shaft near spawn
                if (!HellevatorBuilt)
                {
                    int scanMinX = Math.Max(80, spawnX - 95);
                    int scanMaxX = Math.Min(Main.maxTilesX - 80, spawnX + 95);
                    int hellCheckY = Math.Min(Main.maxTilesY - 230, (int)Main.rockLayer + 420);
                    for (int x = scanMinX; x <= scanMaxX; x += 2)
                    {
                        int ropeHits = 0;
                        for (int y = surfY + 20; y < hellCheckY; y += 20)
                        {
                            Tile t = Framing.GetTileSafely(x, y);
                            if (t.HasTile && t.TileType == TileID.Rope)
                                ropeHits++;
                        }
                        if (ropeHits >= 12)
                        {
                            HellevatorBuilt = true;
                            hellevatorShaftX = x;
                            break;
                        }
                    }
                }

                // Detect existing Glass Greenhouse near spawn
                if (!GreenhouseBuilt)
                {
                    int planters = 0;
                    int scanMinX = Math.Max(60, spawnX - 125);
                    int scanMaxX = Math.Min(Main.maxTilesX - 60, spawnX + 125);
                    for (int x = scanMinX; x <= scanMaxX; x += 2)
                    {
                        for (int y = Math.Max(55, surfY - 25); y <= Math.Min(Main.maxTilesY - 60, surfY + 10); y++)
                        {
                            Tile t = Framing.GetTileSafely(x, y);
                            if (t.WallType == WallID.Glass && t.HasTile && (t.TileType == TileID.PlanterBox || t.TileType == TileID.ClayPot))
                                planters++;
                        }
                    }
                    if (planters >= 10)
                        GreenhouseBuilt = true;
                }
            }
            catch { }
        }

        // =========================================================================
        // 1. IRONCLAD MAGIC STORAGE, CHEST, CRAFTING STATION & BOSS TRIGGER SHIELDS
        // =========================================================================

        private static bool IsMagicStorageProtected(int x, int y, int radius = MagicStorageShieldRadius)
        {
            try
            {
                if (GuildTileSafety.IsMagicStorageShielded(x, y, radius))
                    return true;
            }
            catch { }

            // Explicit belt-and-suspenders scan on TileEntity.ByPosition for ANY Magic Storage TE
            try
            {
                foreach (KeyValuePair<Point16, TileEntity> kv in TileEntity.ByPosition)
                {
                    Point16 pos = kv.Key;
                    if (Math.Abs(pos.X - x) <= radius && Math.Abs(pos.Y - y) <= radius)
                    {
                        TileEntity te = kv.Value;
                        if (te != null)
                        {
                            string fn = te.GetType().FullName ?? "";
                            if (fn.IndexOf("MagicStorage", StringComparison.OrdinalIgnoreCase) >= 0)
                                return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool IsProtectedCraftingStation(int tt, bool includeWorkBenches)
        {
            if (includeWorkBenches && tt == TileID.WorkBenches)
                return true;

            switch (tt)
            {
                case TileID.Furnaces:
                case TileID.Anvils:
                case TileID.MythrilAnvil:
                case TileID.TinkerersWorkbench:
                case TileID.HeavyWorkBench:
                case TileID.AlchemyTable:
                case TileID.ImbuingStation:
                case TileID.Sawmill:
                case TileID.Loom:
                case TileID.Hellforge:
                case TileID.AdamantiteForge:
                case TileID.Kegs:
                case TileID.CrystalBall:
                case TileID.DyeVat:
                case TileID.DemonAltar:
                case TileID.TeleportationPylon:
                case TileID.Beds:
                case TileID.CookingPots:
                case TileID.BewitchingTable:
                case TileID.SharpeningStation:
                case TileID.AmmoBox:
                case TileID.WarTable:
                case TileID.SliceOfCake:
                case TileID.Extractinator:
                case TileID.ChlorophyteExtractinator:
                case TileID.Autohammer:
                case TileID.Blendomatic:
                case TileID.Solidifier:
                case TileID.MeatGrinder:
                case TileID.BoneWelder:
                case TileID.GlassKiln:
                case TileID.HoneyDispenser:
                case TileID.IceMachine:
                case TileID.LivingLoom:
                case TileID.SkyMill:
                case TileID.SteampunkBoiler:
                case TileID.LihzahrdFurnace:
                case TileID.LunarCraftingStation:
                case TileID.MasterTrophyBase:
                case TileID.Signs:
                    return true;
            }
            return false;
        }

        private static bool IsNearChestOrCraftingStation(int x, int y, int radius = StationAndChestShieldRadius, bool includeWorkBenches = false)
        {
            int x0 = Math.Max(10, x - radius);
            int x1 = Math.Min(Main.maxTilesX - 10, x + radius);
            int y0 = Math.Max(10, y - radius);
            int y1 = Math.Min(Main.maxTilesY - 10, y + radius);

            for (int cx = x0; cx <= x1; cx++)
            {
                for (int cy = y0; cy <= y1; cy++)
                {
                    if (TileEntity.ByPosition.ContainsKey(new Point16(cx, cy)))
                        return true;
                    if (Chest.FindChest(cx, cy) >= 0)
                        return true;
                    try
                    {
                        if (GuildTileSafety.IsChestOrContainer(cx, cy) || GuildTileSafety.IsOccupiedOrSupportingTileEntity(cx, cy))
                            return true;
                    }
                    catch { }

                    Tile t = Framing.GetTileSafely(cx, cy);
                    if (!t.HasTile)
                        continue;
                    int tt = t.TileType;
                    if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t))
                        return true;
                    if (IsProtectedCraftingStation(tt, includeWorkBenches))
                        return true;
                }
            }
            return false;
        }

        private bool IsInsideProtectedGuildStructure(int x, int y, int pad = 3)
        {
            if (GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.IsInsideAnyMegaStructure(x, y, pad))
                return true;

            if (guildHallMaxX > guildHallMinX &&
                x >= guildHallMinX - pad && x <= guildHallMaxX + pad &&
                y >= guildHallMinY - pad && y <= guildHallMaxY + pad)
            {
                return true;
            }

            if (greenhouseMaxX > greenhouseMinX &&
                x >= greenhouseMinX - pad && x <= greenhouseMaxX + pad &&
                y >= greenhouseMinY - pad && y <= greenhouseMaxY + pad)
            {
                return true;
            }

            if (trophyHallMaxX > trophyHallMinX &&
                x >= trophyHallMinX - pad && x <= trophyHallMaxX + pad &&
                y >= trophyHallMinY - pad && y <= trophyHallMaxY + pad)
            {
                return true;
            }

            if (citadelBounds.Width > 0 &&
                x >= citadelBounds.X - pad && x <= citadelBounds.Right + pad &&
                y >= citadelBounds.Y - pad && y <= citadelBounds.Bottom + pad)
            {
                return true;
            }

            for (int g = 0; g < guestInnBounds.Count; g++)
            {
                Rectangle r = guestInnBounds[g];
                if (x >= r.X - pad && x <= r.Right + pad && y >= r.Y - pad && y <= r.Bottom + pad)
                    return true;
            }

            if (GuildWorldData.Instance != null)
            {
                var towns = GuildWorldData.Instance.BuiltTowns;
                for (int i = 0; i < towns.Count; i++)
                {
                    BuiltTownRecord tr = towns[i];
                    if (tr == null) continue;
                    if (x >= tr.OriginX - 4 - pad && x <= tr.OriginX + 36 + pad &&
                        y >= tr.OriginY - 24 - pad && y <= tr.OriginY + 4 + pad)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool IsSafeFromBossTriggers(int x, int y)
        {
            try
            {
                if (GuildTileSafety.IsNearBossTriggerOrAltar(x, y))
                    return false;
            }
            catch { }

            // Explicit 7x7 Larva & 5x5 PlanteraBulb / Altar verification
            for (int bx = x - 7; bx <= x + 7; bx++)
            {
                for (int by = y - 7; by <= y + 7; by++)
                {
                    if (!WorldGen.InWorld(bx, by, 20))
                        continue;
                    Tile bt = Framing.GetTileSafely(bx, by);
                    if (!bt.HasTile)
                        continue;
                    int tt = bt.TileType;
                    if (tt == TileID.Larva || tt == TileID.LihzahrdAltar || tt == TileID.DemonAltar)
                        return false;
                    if (tt == TileID.PlanteraBulb && Math.Abs(bx - x) <= 5 && Math.Abs(by - y) <= 5)
                        return false;
                }
            }
            return true;
        }

        private bool IsBoxSafeForNearBaseStructure(int x0, int y0, int w, int h, int maxSurfaceDelta)
        {
            int x1 = x0 + w;
            int y1 = y0 + h;
            if (!WorldGen.InWorld(x0 - 8, y0 - 8, 45) || !WorldGen.InWorld(x1 + 8, y1 + 8, 45))
                return false;
            if (y0 < 65 || y1 > Main.maxTilesY - 70)
                return false;

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch != null && arch.OverlapsAnyActiveProject(x0, x1, y0, y1, 6))
                return false;

            if (maxSurfaceDelta >= 0)
            {
                int minSy = int.MaxValue;
                int maxSy = int.MinValue;
                for (int x = x0; x <= x1; x += 2)
                {
                    int sy = WorldBiomeLocator.FindSurfaceY(x);
                    if (sy < minSy) minSy = sy;
                    if (sy > maxSy) maxSy = sy;
                    if (maxSy - minSy > maxSurfaceDelta)
                        return false;
                }
            }

            // Reject if ANY Magic Storage TE is within 12 tiles of the footprint
            try
            {
                foreach (KeyValuePair<Point16, TileEntity> kv in TileEntity.ByPosition)
                {
                    Point16 p = kv.Key;
                    if (p.X >= x0 - MagicStorageShieldRadius && p.X <= x1 + MagicStorageShieldRadius &&
                        p.Y >= y0 - MagicStorageShieldRadius && p.Y <= y1 + MagicStorageShieldRadius)
                    {
                        return false;
                    }
                }
            }
            catch { }

            for (int x = x0 - 4; x <= x1 + 4; x++)
            {
                for (int y = y0 - 4; y <= y1 + 4; y++)
                {
                    if (IsInsideProtectedGuildStructure(x, y, 2))
                        return false;

                    if (x >= x0 && x <= x1 && y >= y0 && y <= y1 && IsMagicStorageProtected(x, y, MagicStorageShieldRadius))
                        return false;

                    bool inTightPad = x >= x0 - 2 && x <= x1 + 2 && y >= y0 - 2 && y <= y1 + 2;
                    Tile t = Framing.GetTileSafely(x, y);
                    if (inTightPad && t.WallType > 0 && (Main.wallHouse[t.WallType] || Main.wallDungeon[t.WallType]))
                        return false;
                    if (t.LiquidAmount > 40 && (t.LiquidType == LiquidID.Lava || t.LiquidType == LiquidID.Shimmer))
                        return false;

                    if (t.HasTile)
                    {
                        int tt = t.TileType;
                        if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t))
                            return false;
                        if (IsProtectedCraftingStation(tt, includeWorkBenches: inTightPad))
                            return false;
                        if (inTightPad && (tt == TileID.Tables || tt == TileID.Tables2 || tt == TileID.Chairs ||
                            tt == TileID.ClosedDoor || tt == TileID.OpenDoor ||
                            tt == TileID.BlueDungeonBrick || tt == TileID.GreenDungeonBrick ||
                            tt == TileID.PinkDungeonBrick || tt == TileID.LihzahrdBrick))
                        {
                            return false;
                        }
                        if (TileID.Sets.Corrupt[tt] || TileID.Sets.Crimson[tt] || WorldBiomeLocator.IsSulphurousTile(tt))
                            return false;
                        if (x >= x0 && x <= x1 && y >= y0 && y <= y1 && WorldGen.CheckTileBreakability(x, y) != 0)
                            return false;
                    }
                }
            }
            return true;
        }

        // =========================================================================
        // 2. PROJECT A — UPGRADED 220-TILE 4-TIER BUFFED SPAWN BOSS ARENA
        // =========================================================================

        public bool QueueUpgradedSpawnArena(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("spawn_arena_220"))
                return false;

            WorldBiomeLocator.EnsureScanned();

            int spawnX = Main.spawnTileX;
            int x0 = Math.Clamp(spawnX - SpawnArenaWidth / 2, 70, Main.maxTilesX - SpawnArenaWidth - 70);
            int x1 = x0 + SpawnArenaWidth - 1;

            int minSurfaceY = WorldBiomeLocator.FindSurfaceY(spawnX);
            int highestProtectedY = minSurfaceY;

            // Scan across arena width so Tier 1 always floats cleanly ABOVE Kirito's base roofs, chests & Magic Storage!
            for (int x = x0; x <= x1; x += 2)
            {
                int sy = WorldBiomeLocator.FindSurfaceY(x);
                if (sy < minSurfaceY)
                    minSurfaceY = sy;

                int scanTop = Math.Max(65, sy - 42);
                for (int y = scanTop; y <= sy; y++)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    if ((t.WallType > 0 && Main.wallHouse[t.WallType]) ||
                        (t.HasTile && (TileID.Sets.BasicChest[t.TileType] || Main.tileContainer[t.TileType] || IsProtectedCraftingStation(t.TileType, true))) ||
                        TileEntity.ByPosition.ContainsKey(new Point16(x, y)))
                    {
                        if (y < highestProtectedY)
                            highestProtectedY = y;
                        break;
                    }
                }
            }

            int tier0Y = Math.Max(115, Math.Min(minSurfaceY - 14, highestProtectedY - 6));
            int[] tiers = new int[]
            {
                tier0Y,
                tier0Y - SpawnArenaTierSpacing,
                tier0Y - SpawnArenaTierSpacing * 2,
                tier0Y - SpawnArenaTierSpacing * 3
            };

            if (tiers[3] < 62)
                return false;

            // Withdraw real Platforms / Wood / Torches + Arena Buff Stations + optional Honey Buckets / Bubbles
            var reservedBuffs = new Dictionary<int, int>();
            bool hasBubbleBlocks = false;
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    int platNeed = SpawnArenaWidth * 4;
                    int platTaken = 0;
                    if (counts.TryGetValue(ItemID.WoodPlatform, out int pv) && pv > 0)
                    {
                        Item wp = MagicStorageBridge.WithdrawExact(heart, ItemID.WoodPlatform, Math.Min(pv, platNeed), preferUnprefixed: true);
                        if (wp != null && !wp.IsAir) platTaken += wp.stack;
                    }
                    if (platTaken < platNeed && counts.TryGetValue(ItemID.Wood, out int wv) && wv > 0)
                    {
                        int woodNeed = (platNeed - platTaken + 1) / 2;
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Wood, Math.Min(wv, woodNeed), preferUnprefixed: true);
                    }
                    if (counts.TryGetValue(ItemID.Torch, out int tv) && tv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, Math.Min(tv, 40), preferUnprefixed: true);

                    WithdrawBuff(heart, counts, ItemID.Campfire, 4, reservedBuffs);
                    WithdrawBuff(heart, counts, ItemID.HeartLantern, 4, reservedBuffs);
                    WithdrawBuff(heart, counts, ItemID.StarinaBottle, 4, reservedBuffs);
                    WithdrawBuff(heart, counts, ItemID.CatBast, 3, reservedBuffs);
                    WithdrawBuff(heart, counts, ItemID.Sunflower, 4, reservedBuffs);
                    WithdrawBuff(heart, counts, ItemID.HoneyBucket, 2, reservedBuffs);

                    if (counts.TryGetValue(ItemID.Bubble, out int bv) && bv >= 14)
                    {
                        Item wb = MagicStorageBridge.WithdrawExact(heart, ItemID.Bubble, 14, preferUnprefixed: true);
                        if (wb != null && !wb.IsAir && wb.stack >= 10)
                            hasBubbleBlocks = true;
                    }
                }
            }
            catch { }

            var actions = new List<GuildArchitectSystem.BuildAction>(1500);

            // Phase 1: Clear stray floating dirt/stone/tree branches on platform lanes & headroom strictly outside shields!
            for (int ti = 0; ti < tiers.Length; ti++)
            {
                int ty = tiers[ti];
                string phase = "Tier " + (ti + 1);
                for (int dx = 0; dx < SpawnArenaWidth; dx++)
                {
                    int tx = x0 + dx;
                    if (IsMagicStorageProtected(tx, ty, MagicStorageShieldRadius) ||
                        IsNearChestOrCraftingStation(tx, ty, StationAndChestShieldRadius, includeWorkBenches: true) ||
                        IsInsideProtectedGuildStructure(tx, ty, 3))
                    {
                        continue;
                    }

                    // Clear 4 tiles of stray natural terrain/foliage directly above each tier (NEVER house walls/tiles!)
                    for (int dy = -4; dy <= 0; dy++)
                    {
                        int cy = ty + dy;
                        Tile t = Framing.GetTileSafely(tx, cy);
                        if (!t.HasTile)
                            continue;
                        if (t.WallType > 0 && (Main.wallHouse[t.WallType] || Main.wallDungeon[t.WallType]))
                            continue;
                        if (dy == 0 && t.TileType == TileID.Platforms)
                            continue;
                        if (IsMagicStorageProtected(tx, cy, MagicStorageShieldRadius) ||
                            IsNearChestOrCraftingStation(tx, cy, StationAndChestShieldRadius, includeWorkBenches: true))
                        {
                            continue;
                        }
                        if (IsClearableNaturalArenaObstacle(t.TileType))
                            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Clearing", tx, cy, 0, 0, 0));
                    }

                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, phase, tx, ty, TileID.Platforms, 0, 0));

                    // Spaced lighting torches every 22 tiles on tiers 1..3
                    if (ti < 3 && dx >= 11 && dx <= SpawnArenaWidth - 11 && dx % 22 == 11)
                    {
                        if (!IsMagicStorageProtected(tx, ty - 1, MagicStorageShieldRadius) &&
                            !IsNearChestOrCraftingStation(tx, ty - 1, StationAndChestShieldRadius, includeWorkBenches: true))
                        {
                            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Lighting", tx, ty - 1, WallID.Wood, 0, 0));
                            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", tx, ty - 1, TileID.Torches, 0, 0));
                        }
                    }
                }
            }

            // Phase 2: Buff stations spaced evenly across the 220-tile arena!
            int[] buffOffsets = new int[] { 110, 55, 165, 25 };

            // Campfires on Tier 1 solid pads
            int camps = reservedBuffs.TryGetValue(ItemID.Campfire, out int cc) ? cc : 0;
            for (int i = 0; i < camps && i < buffOffsets.Length; i++)
            {
                int sx = x0 + buffOffsets[i] - 1;
                if (IsMagicStorageProtected(sx, tier0Y, MagicStorageShieldRadius)) continue;
                for (int b = 0; b < 3; b++)
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buffs", sx + b, tier0Y, TileID.GrayBrick, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Buffs", sx, tier0Y - 2, TileID.Campfire, 0, ItemID.Campfire));
            }

            // Heart Lanterns hanging under Tier 2
            int hearts = reservedBuffs.TryGetValue(ItemID.HeartLantern, out int hc) ? hc : 0;
            for (int i = 0; i < hearts && i < buffOffsets.Length; i++)
            {
                int sx = x0 + buffOffsets[i] - 5;
                if (IsMagicStorageProtected(sx, tiers[1], MagicStorageShieldRadius)) continue;
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buffs", sx, tiers[1], TileID.GrayBrick, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Buffs", sx, tiers[1] + 1, TileID.HangingLanterns, 9, ItemID.HeartLantern));
            }

            // Star in a Bottle hanging under Tier 2
            int stars = reservedBuffs.TryGetValue(ItemID.StarinaBottle, out int sc) ? sc : 0;
            for (int i = 0; i < stars && i < buffOffsets.Length; i++)
            {
                int sx = x0 + buffOffsets[i] + 5;
                if (IsMagicStorageProtected(sx, tiers[1], MagicStorageShieldRadius)) continue;
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buffs", sx, tiers[1], TileID.GrayBrick, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Buffs", sx, tiers[1] + 1, TileID.HangingLanterns, 7, ItemID.StarinaBottle));
            }

            // Bast Statues on Tier 2 solid pads
            int basts = reservedBuffs.TryGetValue(ItemID.CatBast, out int bc) ? bc : 0;
            int[] bastOffsets = new int[] { 82, 138, 110 };
            for (int i = 0; i < basts && i < bastOffsets.Length; i++)
            {
                int sx = x0 + bastOffsets[i];
                if (IsMagicStorageProtected(sx, tiers[1], MagicStorageShieldRadius)) continue;
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buffs", sx, tiers[1], TileID.GrayBrick, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buffs", sx + 1, tiers[1], TileID.GrayBrick, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Buffs", sx, tiers[1] - 3, TileID.CatBast, 0, ItemID.CatBast));
            }

            // Sunflowers on natural grass below the arena
            int flowers = reservedBuffs.TryGetValue(ItemID.Sunflower, out int fc) ? fc : 0;
            for (int i = 0; i < flowers && i < buffOffsets.Length; i++)
            {
                if (TryFindSafeGrassSpot(x0 + buffOffsets[i], 14, out int gx, out int gy))
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Buffs", gx, gy - 4, TileID.Sunflower, 0, ItemID.Sunflower));
            }

            // 2 Shallow 3x2 Honey Dip Pools on Tier 1 (Bubble-cup or Stone-rimmed shallow cup!)
            int honeyBuckets = reservedBuffs.TryGetValue(ItemID.HoneyBucket, out int hbc) ? hbc : 0;
            int[] honeyOffsets = new int[] { 68, 150 };
            int cupTile = hasBubbleBlocks ? TileID.Bubble : TileID.GrayBrick;
            for (int i = 0; i < honeyOffsets.Length; i++)
            {
                int hx = x0 + honeyOffsets[i];
                if (IsMagicStorageProtected(hx, tier0Y, MagicStorageShieldRadius) ||
                    IsNearChestOrCraftingStation(hx, tier0Y, StationAndChestShieldRadius, includeWorkBenches: true))
                {
                    continue;
                }

                // Bottom floor of 3-wide cup (dy = +1 below platform line) + left/right 1-tile side rims at dy = 0!
                for (int dx = 0; dx <= 4; dx++)
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Honey Pools", hx + dx, tier0Y + 1, cupTile, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Honey Pools", hx, tier0Y, cupTile, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Honey Pools", hx + 4, tier0Y, cupTile, 0, 0));

                if (i < honeyBuckets)
                {
                    // Clear interior 3 tiles at tier0Y so player dips smoothly, and pour Honey from reserved bucket!
                    for (int dx = 1; dx <= 3; dx++)
                        actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Honey Pools", hx + dx, tier0Y, 0, 0, 0));
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceHoneyLiquid, "Honey Pools", hx + 1, tier0Y, 0, 0, ItemID.HoneyBucket));
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceHoneyLiquid, "Honey Pools", hx + 2, tier0Y, 0, 0, 0));
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceHoneyLiquid, "Honey Pools", hx + 3, tier0Y, 0, 0, 0));
                }
            }

            if (actions.Count == 0)
                return false;

            return arch.QueueExternalProject(
                owner,
                "spawn_arena_220",
                "spawn_arena",
                "220-Tile 4-Tier Spawn Boss Arena",
                assigneeName,
                x0 + SpawnArenaWidth / 2,
                tier0Y,
                actions,
                reservedBuffs,
                (pOwner, builderName) =>
                {
                    SpawnArenaUpgraded = true;
                    if (GuildWorldData.Instance != null)
                    {
                        GuildWorldData.Instance.ArenaBuilt = true;
                        GuildWorldData.Instance.ArenaX = x0 + SpawnArenaWidth / 2;
                        GuildWorldData.Instance.ArenaY = tier0Y;
                    }
                    if (ShowChatUpdates())
                        Main.NewText("[Base Renovator] " + builderName + " completed the 220-tile 4-tier Buffed Spawn Boss Arena!", RenovatorChatColor);
                });
        }

        private static bool IsClearableNaturalArenaObstacle(int tt)
        {
            return tt == TileID.Dirt ||
                   tt == TileID.Grass ||
                   tt == TileID.Stone ||
                   tt == TileID.ClayBlock ||
                   tt == TileID.Sand ||
                   tt == TileID.Mud ||
                   tt == TileID.SnowBlock ||
                   tt == TileID.Trees ||
                   tt == TileID.Plants ||
                   tt == TileID.Plants2 ||
                   tt == TileID.Vines ||
                   tt == TileID.WoodBlock;
        }

        // =========================================================================
        // 3. PROJECT B — GRAND 4-ROOM TWO-STORY SAO GUILD HALL (39x20)
        // =========================================================================

        public bool QueueBuildSaoGuildHall(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("sao_guild_hall"))
                return false;

            WorldBiomeLocator.EnsureScanned();

            if (!TryFindSaoGuildHallSite(out int ox, out int oy))
                return false;

            // Consume real Stone/Wood/Torches from Magic Storage if stocked
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    if (counts.TryGetValue(ItemID.Wood, out int wv) && wv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Wood, Math.Min(wv, 200), preferUnprefixed: true);
                    if (counts.TryGetValue(ItemID.StoneBlock, out int sv) && sv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.StoneBlock, Math.Min(sv, 120), preferUnprefixed: true);
                    if (counts.TryGetValue(ItemID.Torch, out int tv) && tv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, Math.Min(tv, 16), preferUnprefixed: true);
                }
            }
            catch { }

            var actions = GenerateSaoGuildHallBlueprint(ox, oy);
            if (actions.Count == 0)
                return false;

            // Reserve footprint immediately so concurrent builders never collide
            guildHallMinX = ox - 1;
            guildHallMaxX = ox + SaoGuildHallWidth;
            guildHallMinY = oy - SaoGuildHallHeight;
            guildHallMaxY = oy + 2;
            guildHallRoomCentersX.Clear();
            guildHallRoomCentersY.Clear();
            guildHallRoomCentersX.Add(ox + 11); guildHallRoomCentersY.Add(oy - 4);
            guildHallRoomCentersX.Add(ox + 26); guildHallRoomCentersY.Add(oy - 4);
            guildHallRoomCentersX.Add(ox + 11); guildHallRoomCentersY.Add(oy - 11);
            guildHallRoomCentersX.Add(ox + 26); guildHallRoomCentersY.Add(oy - 11);

            return arch.QueueExternalProject(
                owner,
                "sao_guild_hall",
                "base_renovation",
                "Grand 4-Room SAO Guild Hall",
                assigneeName,
                ox + SaoGuildHallWidth / 2,
                oy,
                actions,
                null,
                (pOwner, builderName) =>
                {
                    GuildHallBuilt = true;
                    SaveBaseJsonMirror();
                    int moved = RelocateBaseNpcsIntoGuildHall(pOwner);
                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Base Renovator] " + builderName + " finished the Grand 4-Room Two-Story SAO Guild Hall!" +
                            (moved > 0 ? (" Relocated " + moved + " base NPC(s) into the new Guild Hall!") : ""),
                            RenovatorChatColor);
                    }
                });
        }

        private bool TryFindSaoGuildHallSite(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;
            int spawnX = Main.spawnTileX;
            int[] deltaPasses = new int[] { 12, 22, -1 };

            for (int p = 0; p < deltaPasses.Length; p++)
            {
                int maxDelta = deltaPasses[p];
                // Search 32..240 tiles left or right of Spawn (deep stone foundation piers handle forest hills cleanly!)
                for (int dist = 32; dist <= 240; dist += 6)
                {
                    for (int dir = -1; dir <= 1; dir += 2)
                    {
                        int center = spawnX + dir * dist;
                        int ox = center - SaoGuildHallWidth / 2;
                        if (ox < 80 || ox + SaoGuildHallWidth >= Main.maxTilesX - 80)
                            continue;

                        int oy = ComputeSurfaceFloorY(ox, SaoGuildHallWidth);
                        int boxY0 = oy - SaoGuildHallHeight;
                        if (!IsBoxSafeForNearBaseStructure(ox, boxY0, SaoGuildHallWidth, SaoGuildHallHeight + 1, maxDelta))
                            continue;

                        originX = ox;
                        originY = oy;
                        return true;
                    }
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateSaoGuildHallBlueprint(int ox, int oy)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(1350);
            int stone = TileID.GrayBrick;
            int timber = TileID.WoodBlock;
            int shingle = TileID.RedDynastyShingles;

            // Phase 1: Clear build box & doorway approaches
            for (int dy = -20; dy <= 0; dy++)
            {
                for (int dx = 0; dx < SaoGuildHallWidth; dx++)
                {
                    Tile t = Framing.GetTileSafely(ox + dx, oy + dy);
                    if (t.HasTile)
                        list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Clearing", ox + dx, oy + dy, 0, 0, 0));
                }
            }

            // Phase 2: Deep Stone Brick & Timber foundation stilts
            for (int dx = 0; dx < SaoGuildHallWidth; dx++)
            {
                bool load = (dx == 0 || dx == 4 || dx == 19 || dx == 34 || dx == 38);
                bool beam = !load && (dx % 4 == 0);
                if (!load && !beam) continue;
                int fTile = load ? stone : TileID.WoodenBeam;
                for (int d = 1; d <= 12; d++)
                {
                    int fy = oy + d;
                    if (fy >= Main.maxTilesY - 50) break;
                    Tile ft = Framing.GetTileSafely(ox + dx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Foundation", ox + dx, fy, fTile, 0, 0));
                }
            }

            // Phase 3: Grand Two-Story Frame (Ground floor + 2nd floor + Side Balconies!)
            // Ground floor slab (dy = 0, full width 0..38)
            for (int dx = 0; dx < SaoGuildHallWidth; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + dx, oy, stone, 0, 0));

            // Porch wooden beam pillars (dx = 0 & dx = 38, dy = -1..-6)
            for (int dy = -1; dy >= -6; dy--)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + 0, oy + dy, TileID.WoodenBeam, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + 38, oy + dy, TileID.WoodenBeam, 0, 0));
            }

            // Ground vertical walls at dx = 4, 19, 34 (doorways at dy = -3..-1, masonry+timber above at dy = -4..-6)
            int[] wallCols = new int[] { 4, 19, 34 };
            for (int w = 0; w < wallCols.Length; w++)
            {
                int wx = wallCols[w];
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + wx, oy - 4, stone, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + wx, oy - 5, timber, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + wx, oy - 6, timber, 0, 0));
            }

            // Second floor deck (dy = -7, full width 0..38, with 2 platform staircase hatches at dx=15..17 and dx=21..23!)
            for (int dx = 0; dx < SaoGuildHallWidth; dx++)
            {
                bool isHatch = (dx >= 15 && dx <= 17) || (dx >= 21 && dx <= 23);
                if (isHatch)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + dx, oy - 7, TileID.Platforms, 0, 0));
                else
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + dx, oy - 7, timber, 0, 0));
            }

            // Cozy 2nd-story Balcony Railings (left dx = 1..3, right dx = 35..37 at dy = -8) + outer balcony posts
            for (int dx = 1; dx <= 3; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Balcony", ox + dx, oy - 8, TileID.Platforms, 0, 0));
            for (int dx = 35; dx <= 37; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Balcony", ox + dx, oy - 8, TileID.Platforms, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Balcony", ox + 0, oy - 8, stone, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Balcony", ox + 38, oy - 8, stone, 0, 0));

            // 2nd Story vertical walls at dx = 4, 19, 34 (doorways at dy = -10..-8 leading to balconies & between rooms!)
            for (int w = 0; w < wallCols.Length; w++)
            {
                int wx = wallCols[w];
                for (int dy = -11; dy >= -13; dy--)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + wx, oy + dy, timber, 0, 0));
            }

            // Upper Ceiling / Eave cornice (dy = -14, dx = 2..36 overhanging balconies!)
            for (int dx = 2; dx <= 36; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy - 14, (dx <= 3 || dx >= 35) ? shingle : timber, 0, 0));

            // Peaked Sloped Shingled Medieval Roof (dy = -15..-19)
            for (int step = 0; step < 5; step++)
            {
                int dy = -15 - step;
                int xL = 3 + step * 2;
                int xR = 35 - step * 2;
                for (int dx = xL; dx <= xR; dx++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, shingle, 0, 0));
            }

            // Stone Brick Chimney base perched cleanly above Room 1's fireplace (dx = 7..9, dy = -16)
            for (int dx = 7; dx <= 9; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy - 16, stone, 0, 0));

            // Phase 4: Walls — Stone/Planked Wainscoting + Timber Masonry + Arched Glass Windows + Chimney Flue!
            AddGuildHallRoomWalls(list, ox, oy, 5, 18, -6, -1, 11, 14, -4, -3, chimneyCol: 8);
            AddGuildHallRoomWalls(list, ox, oy, 20, 33, -6, -1, 24, 27, -4, -3, chimneyCol: -1);
            AddGuildHallRoomWalls(list, ox, oy, 5, 18, -13, -8, 11, 14, -11, -10, chimneyCol: 8);
            AddGuildHallRoomWalls(list, ox, oy, 20, 33, -13, -8, 24, 27, -11, -10, chimneyCol: -1);

            // Divider doorway wall backing at dx = 19 (both stories!)
            for (int dy = -3; dy <= -1; dy++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + 19, oy + dy, dy >= -2 ? WallID.Planked : WallID.Wood, 0, 0));
            for (int dy = -10; dy <= -8; dy++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + 19, oy + dy, dy >= -9 ? WallID.Planked : WallID.Wood, 0, 0));

            // Phase 5: Doors, Furniture, Fireplace, Chimney, Banners & Lanterns!
            // 6 Doors (3 ground, 3 upper)
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 4, oy - 3, TileID.ClosedDoor, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 19, oy - 3, TileID.ClosedDoor, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 34, oy - 3, TileID.ClosedDoor, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 4, oy - 10, TileID.ClosedDoor, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 19, oy - 10, TileID.ClosedDoor, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 34, oy - 10, TileID.ClosedDoor, 0, 1));

            // Ground Room 1 (West Hearth Lounge): Fireplace + Table + 2 Chairs + Lantern + Banners + Torches
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 7, oy - 2, TileID.Fireplace, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 11, oy - 2, TileID.Tables, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 10, oy - 2, TileID.Chairs, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 14, oy - 2, TileID.Chairs, 0, -1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 12, oy - 6, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Decor", ox + 6, oy - 6, TileID.Banners, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 6, oy - 5, TileID.Torches, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 17, oy - 5, TileID.Torches, 0, 0));

            // Ground Room 2 (East Banquet Hall): WorkBench + Table + 2 Chairs + Lantern + Banner + Torches
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 21, oy - 1, TileID.WorkBenches, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 25, oy - 2, TileID.Tables, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 24, oy - 2, TileID.Chairs, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 28, oy - 2, TileID.Chairs, 0, -1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 26, oy - 6, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Decor", ox + 32, oy - 6, TileID.Banners, 1, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 21, oy - 5, TileID.Torches, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 31, oy - 5, TileID.Torches, 0, 0));

            // Upper Room 3 (West Quarters): Table + Chair + Lantern + Banner + Torches (resting on solid floor dx = 5..14!)
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 9, oy - 9, TileID.Tables, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 12, oy - 9, TileID.Chairs, 0, -1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 11, oy - 13, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Decor", ox + 6, oy - 13, TileID.Banners, 2, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 7, oy - 12, TileID.Torches, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 17, oy - 12, TileID.Torches, 0, 0));

            // Upper Room 4 (East Quarters): Table + Chair + Lantern + Banner + Torches (resting on solid floor dx = 24..33!)
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 26, oy - 9, TileID.Tables, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 25, oy - 9, TileID.Chairs, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 27, oy - 13, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Decor", ox + 32, oy - 13, TileID.Banners, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 21, oy - 12, TileID.Torches, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 31, oy - 12, TileID.Torches, 0, 0));

            // Porch & Balcony Hanging Lanterns + Rooftop Stone Chimney!
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 2, oy - 6, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 36, oy - 6, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 2, oy - 13, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 36, oy - 13, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Roof Trim", ox + 7, oy - 19, TileID.Chimney, 0, 1));

            // Phase 6: Hammered Sloped Roof Trim
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 2, oy - 14, 0, 0, 2));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 36, oy - 14, 0, 0, 1));
            for (int step = 0; step < 5; step++)
            {
                int dy = -15 - step;
                int xL = 3 + step * 2;
                int xR = 35 - step * 2;
                if (xL < 7 || xL > 9)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + xL, oy + dy, 0, 0, 2));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + xR, oy + dy, 0, 0, 1));
            }

            return list;
        }

        private static void AddGuildHallRoomWalls(
            List<GuildArchitectSystem.BuildAction> list,
            int ox, int oy,
            int minDx, int maxDx, int minDy, int maxDy,
            int winX0, int winX1, int winY0, int winY1,
            int chimneyCol)
        {
            for (int dy = maxDy; dy >= minDy; dy--)
            {
                for (int dx = minDx; dx <= maxDx; dx++)
                {
                    bool isArchWin = (dx >= winX0 && dx <= winX1 && dy >= winY0 && dy <= winY1) ||
                                     (dy == winY0 - 1 && dx >= winX0 + 1 && dx <= winX1 - 1);
                    bool isFlue = (chimneyCol >= 0 && dx == chimneyCol);
                    int wType = isArchWin ? WallID.Glass : (isFlue ? WallID.GrayBrick : (dy >= maxDy - 1 ? WallID.Planked : WallID.Wood));
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }
        }

        private int RelocateBaseNpcsIntoGuildHall(Player owner)
        {
            if (owner == null || !owner.active || guildHallRoomCentersX.Count == 0)
                return 0;

            int moved = 0;
            int spawnX = Main.spawnTileX;
            int surfY = WorldBiomeLocator.FindSurfaceY(spawnX);
            var usedRooms = new HashSet<int>();

            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC npc = Main.npc[i];
                if (npc == null || !npc.active || !npc.isLikeATownNPC || NPCID.Sets.IsTownPet[npc.type])
                    continue;

                // Relocate homeless NPCs OR NPCs still living in starter wood boxes near spawn (outside our new Guild Hall & BuiltTowns)
                bool inStarterBoxZone = !npc.homeless &&
                                        Math.Abs(npc.homeTileX - spawnX) <= 85 &&
                                        npc.homeTileY >= surfY - 45 && npc.homeTileY <= surfY + 10 &&
                                        !IsInsideProtectedGuildStructure(npc.homeTileX, npc.homeTileY, 1);

                if (!npc.homeless && !inStarterBoxZone)
                    continue;

                for (int r = 0; r < guildHallRoomCentersX.Count; r++)
                {
                    if (usedRooms.Contains(r))
                        continue;
                    int rx = guildHallRoomCentersX[r];
                    int ry = guildHallRoomCentersY[r];
                    if (TryMoveNpcToRoom(npc, rx, ry))
                    {
                        usedRooms.Add(r);
                        moved++;
                        break;
                    }
                }
            }

            if (moved > 0)
                TownShopBridge.ClearCache();
            return moved;
        }

        private static bool TryMoveNpcToRoom(NPC npc, int rx, int ry)
        {
            if (npc == null || !npc.active || !WorldGen.InWorld(rx, ry, 30))
                return false;
            try
            {
                if (!WorldGen.StartRoomCheck(rx, ry))
                    return false;
                if (!WorldGen.RoomNeeds(npc.type))
                    return false;
                WorldGen.ScoreRoom(-1, npc.type);
                if (WorldGen.hiScore <= 0)
                    return false;

                WorldGen.moveRoom(rx, ry, npc.whoAmI);
                int hx = (npc.homeTileX > 20 && npc.homeTileX < Main.maxTilesX - 20) ? npc.homeTileX : rx;
                int hy = (npc.homeTileY > 20 && npc.homeTileY < Main.maxTilesY - 20) ? npc.homeTileY : (ry + 3);
                npc.position = new Vector2(hx * 16f, (hy - 3) * 16f);
                npc.velocity = Vector2.Zero;
                npc.homeless = false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        // =========================================================================
        // 4. PROJECT C — IRONCLAD-PROTECTED STARTER WOOD-BOX DEMOLITION
        // =========================================================================

        public bool QueueDemolishStarterBoxes(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("demolish_starter_boxes"))
                return false;

            int spawnX = Main.spawnTileX;
            int surfY = WorldBiomeLocator.FindSurfaceY(spawnX);

            // Step 1: Relocate any housed Town NPC out of starter wood boxes into completed Biome Towns or our SAO Guild Hall FIRST!
            if (GuildWorldData.Instance != null)
            {
                var towns = GuildWorldData.Instance.BuiltTowns;
                for (int i = 0; i < towns.Count; i++)
                {
                    BuiltTownRecord tr = towns[i];
                    if (tr != null && tr.Completed)
                        arch.RelocateHappyNpcsToTown(owner, tr.BiomeKey, null);
                }
            }
            RelocateBaseNpcsIntoGuildHall(owner);

            // Step 2: Scan [spawnX - 95 .. spawnX + 115, surfY - 88 .. surfY + 10] (covers tall 8-story wooden NPC hotels!)
            int minX = Math.Max(45, spawnX - 95);
            int maxX = Math.Min(Main.maxTilesX - 45, spawnX + 115);
            int minY = Math.Max(55, surfY - 88);
            int maxY = Math.Min(Main.maxTilesY - 55, surfY + 10);

            var furnitureClears = new List<Point>(256);
            var wallClears = new List<Point>(1024);
            var upperWoodClears = new List<Point>(512);
            var groundWalkwayUpgrades = new List<Point>(128);

            // Scan top-down (y ascending!) so tall wooden prison hotels dismantle cleanly top-to-bottom!
            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    // FILTER 1: Surgical 2-tile Magic Storage Shield + support-shelf shield underneath Magic Storage!
                    if (IsMagicStorageProtected(x, y, 2) || IsSupportingMagicStorageFloor(x, y))
                        continue;

                    // FILTER 2: Exact 1-tile Chest / Container / Crafting Station Shield (keeps Magic Storage & chests 100% safe!)
                    if (IsNearChestOrCraftingStation(x, y, 1, includeWorkBenches: false))
                        continue;

                    // FILTER 3: NEVER touch our new SAO Guild Hall, Trophy Hall, Guest Inns, Greenhouse, or ANY BuiltTown!
                    if (IsInsideProtectedGuildStructure(x, y, 3))
                        continue;

                    // FILTER 4: NEVER touch TileEntities or Containers directly or beneath them!
                    try
                    {
                        if (GuildTileSafety.IsOccupiedOrSupportingTileEntity(x, y) || GuildTileSafety.IsChestOrContainer(x, y))
                            continue;
                    }
                    catch { }

                    Tile t = Framing.GetTileSafely(x, y);
                    bool isWoodWallHere = t.WallType == WallID.Wood;
                    bool nearStarterWoodBoxWall = isWoodWallHere || HasAdjacentWoodWall(x, y);

                    if (!nearStarterWoodBoxWall)
                        continue;

                    if (isWoodWallHere)
                        wallClears.Add(new Point(x, y));

                    if (!t.HasTile)
                        continue;

                    int tt = t.TileType;
                    if (tt == TileID.Tables || tt == TileID.Chairs || tt == TileID.ClosedDoor ||
                        tt == TileID.OpenDoor || tt == TileID.Torches || tt == TileID.WorkBenches ||
                        tt == TileID.Platforms)
                    {
                        furnitureClears.Add(new Point(x, y));
                    }
                    else if (tt == TileID.WoodBlock)
                    {
                        // Preserve flat ground floor slab intact as clean foundation and upgrade bare wood to tidy GrayBrick walkway!
                        Tile below = Framing.GetTileSafely(x, y + 1);
                        bool restsOnNaturalGround = below.HasTile &&
                            (below.TileType == TileID.Dirt || below.TileType == TileID.Grass ||
                             below.TileType == TileID.Stone || below.TileType == TileID.ClayBlock ||
                             below.TileType == TileID.Sand || below.TileType == TileID.Mud ||
                             below.TileType == TileID.SnowBlock);

                        if (restsOnNaturalGround && y >= surfY - 4)
                            groundWalkwayUpgrades.Add(new Point(x, y));
                        else
                            upperWoodClears.Add(new Point(x, y));
                    }
                }
            }

            int totalWork = furnitureClears.Count + wallClears.Count + upperWoodClears.Count + groundWalkwayUpgrades.Count;
            if (totalWork < 6)
            {
                // No starter wood boxes left outside protected zones -> mark cleanly done!
                StarterBoxesDemolished = true;
                return false;
            }

            var actions = new List<GuildArchitectSystem.BuildAction>(totalWork);
            // Order: 1. Furniture/Doors/Torches/Platforms (top-down) -> 2. Wood Walls -> 3. Upper Wood Framing -> 4. Tidy GrayBrick Walkway!
            for (int i = 0; i < furnitureClears.Count; i++)
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Removing Furniture", furnitureClears[i].X, furnitureClears[i].Y, 0, 0, 0));
            for (int i = 0; i < wallClears.Count; i++)
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearWall, "Clearing Wood Walls", wallClears[i].X, wallClears[i].Y, 0, 0, 0));
            for (int i = 0; i < upperWoodClears.Count; i++)
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Dismantling Boxes", upperWoodClears[i].X, upperWoodClears[i].Y, 0, 0, 0));
            for (int i = 0; i < groundWalkwayUpgrades.Count; i++)
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Stone Walkway", groundWalkwayUpgrades[i].X, groundWalkwayUpgrades[i].Y, TileID.GrayBrick, 0, 0));

            return arch.QueueExternalProject(
                owner,
                "demolish_starter_boxes",
                "base_demolish",
                "Safe Starter Wood-Box Cleanup",
                assigneeName,
                spawnX,
                surfY,
                actions,
                null,
                (pOwner, builderName) =>
                {
                    StarterBoxesDemolished = true;
                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Base Renovator] " + builderName + " safely cleared the old starter wood boxes (Magic Storage & stations untouched) and laid a Gray Brick walkway!",
                            RenovatorChatColor);
                    }
                });
        }

        private static bool IsSupportingMagicStorageFloor(int x, int y)
        {
            try
            {
                foreach (KeyValuePair<Point16, TileEntity> kv in TileEntity.ByPosition)
                {
                    Point16 pos = kv.Key;
                    TileEntity te = kv.Value;
                    if (te == null) continue;
                    string fn = te.GetType().FullName ?? "";
                    if (fn.IndexOf("MagicStorage", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (Math.Abs(pos.X - x) <= 3 && y >= pos.Y - 1 && y <= pos.Y + 4)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool HasAdjacentWoodWall(int x, int y)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0) continue;
                    Tile n = Framing.GetTileSafely(x + dx, y + dy);
                    if (n.WallType == WallID.Wood)
                        return true;
                }
            }
            return false;
        }

        // =========================================================================
        // 5. PROJECT D — BASE-TO-UNDERWORLD 2-TILE STONE-LINED HELLEVATOR
        // =========================================================================

        public bool QueueBuildBaseHellevator(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("base_hellevator"))
                return false;

            if (!TryFindSafeHellevatorX(out int shaftX, out int startY, out int endY))
                return false;

            // Withdraw real Stone/Brick, Rope & Torches from Magic Storage if stocked
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    if (counts.TryGetValue(ItemID.StoneBlock, out int sv) && sv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.StoneBlock, Math.Min(sv, 300), preferUnprefixed: true);
                    if (counts.TryGetValue(ItemID.Rope, out int rv) && rv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Rope, Math.Min(rv, endY - startY), preferUnprefixed: true);
                    if (counts.TryGetValue(ItemID.Torch, out int tv) && tv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, Math.Min(tv, 80), preferUnprefixed: true);
                }
            }
            catch { }

            var actions = new List<GuildArchitectSystem.BuildAction>((endY - startY) * 4);

            // Surface safety entrance posts + platforms across the 2-tile opening
            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Shaft Top", shaftX - 1, startY - 1, TileID.GrayBrick, 0, 0));
            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Shaft Top", shaftX + 2, startY - 1, TileID.GrayBrick, 0, 0));
            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Shaft Top", shaftX, startY, TileID.Platforms, 0, 0));
            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Shaft Top", shaftX + 1, startY, TileID.Platforms, 0, 0));

            for (int y = startY + 1; y <= endY; y++)
            {
                string phase = (y < (int)Main.rockLayer) ? "Surface Shaft" : ((y < Main.maxTilesY - 350) ? "Cavern Shaft" : "Hell Approach");

                // Auto-cap left & right shaft liner walls (shaftX - 1 and shaftX + 2) whenever open air or adjacent water/lava exists!
                Tile leftWall = Framing.GetTileSafely(shaftX - 1, y);
                Tile leftOuter = Framing.GetTileSafely(shaftX - 2, y);
                if (!leftWall.HasTile || !Main.tileSolid[leftWall.TileType] || Main.tileSolidTop[leftWall.TileType] ||
                    leftWall.LiquidAmount > 0 || leftOuter.LiquidAmount > 0)
                {
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, phase, shaftX - 1, y, TileID.GrayBrick, 0, 0));
                }

                Tile rightWall = Framing.GetTileSafely(shaftX + 2, y);
                Tile rightOuter = Framing.GetTileSafely(shaftX + 3, y);
                if (!rightWall.HasTile || !Main.tileSolid[rightWall.TileType] || Main.tileSolidTop[rightWall.TileType] ||
                    rightWall.LiquidAmount > 0 || rightOuter.LiquidAmount > 0)
                {
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, phase, shaftX + 2, y, TileID.GrayBrick, 0, 0));
                }

                // Clear the 2-tile vertical shaft interior (shaftX and shaftX + 1)
                Tile c0 = Framing.GetTileSafely(shaftX, y);
                if (c0.HasTile && c0.TileType != TileID.Rope)
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, phase, shaftX, y, 0, 0, 0));

                Tile c1 = Framing.GetTileSafely(shaftX + 1, y);
                if (c1.HasTile && c1.TileType != TileID.Torches)
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, phase, shaftX + 1, y, 0, 0, 0));

                // Rope spine down shaftX
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, phase, shaftX, y, TileID.Rope, 0, 0));

                // Spaced torches every 18 tiles along shaftX + 1 with GrayBrick wall backing
                if ((y - startY) % 18 == 8)
                {
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Lighting", shaftX + 1, y, WallID.GrayBrick, 0, 0));
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", shaftX + 1, y, TileID.Torches, 0, 0));
                }
            }

            if (actions.Count == 0)
                return false;

            hellevatorShaftX = shaftX;

            return arch.QueueExternalProject(
                owner,
                "base_hellevator",
                "hellevator",
                "Base-to-Hell 2-Tile Hellevator",
                assigneeName,
                shaftX,
                startY,
                actions,
                null,
                (pOwner, builderName) =>
                {
                    HellevatorBuilt = true;
                    if (ShowChatUpdates())
                        Main.NewText("[Base Renovator] " + builderName + " finished the Stone-Lined Hellevator at X=" + shaftX + " straight to the Underworld!", RenovatorChatColor);
                });
        }

        private bool TryFindSafeHellevatorX(out int bestX, out int startY, out int endY)
        {
            bestX = 0;
            startY = 0;
            endY = Main.maxTilesY - 210;

            int spawnX = Main.spawnTileX;
            int[] offsets = new int[] { 65, -65, 74, -74, 56, -56, 84, -84, 96, -96 };

            for (int i = 0; i < offsets.Length; i++)
            {
                int cx = Math.Clamp(spawnX + offsets[i], 90, Main.maxTilesX - 95);
                int sy = WorldBiomeLocator.FindSurfaceY(cx);
                int targetEndY = Main.maxTilesY - 210;
                if (targetEndY - sy < 200)
                    continue;

                if (GuildArchitectSystem.Instance != null &&
                    GuildArchitectSystem.Instance.OverlapsAnyActiveProject(cx - 2, cx + 3, sy - 2, targetEndY, 4))
                {
                    continue;
                }

                bool safe = true;
                for (int y = sy - 4; y <= targetEndY && safe; y++)
                {
                    for (int x = cx - 2; x <= cx + 3; x++)
                    {
                        if (IsMagicStorageProtected(x, y, MagicStorageShieldRadius)) { safe = false; break; }
                        if (IsInsideProtectedGuildStructure(x, y, 3)) { safe = false; break; }
                        if (TileEntity.ByPosition.ContainsKey(new Point16(x, y))) { safe = false; break; }

                        Tile t = Framing.GetTileSafely(x, y);
                        if (t.WallType > 0 && (Main.wallHouse[t.WallType] || Main.wallDungeon[t.WallType]))
                        {
                            safe = false;
                            break;
                        }
                        if (x >= cx && x <= cx + 1 && t.LiquidAmount > 128 && t.LiquidType == LiquidID.Lava && y < targetEndY - 30)
                        {
                            safe = false;
                            break;
                        }
                        if (t.HasTile)
                        {
                            int tt = t.TileType;
                            if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t) ||
                                IsProtectedCraftingStation(tt, includeWorkBenches: false) ||
                                tt == TileID.BlueDungeonBrick || tt == TileID.GreenDungeonBrick || tt == TileID.PinkDungeonBrick ||
                                tt == TileID.LihzahrdBrick || tt == TileID.LihzahrdAltar || tt == TileID.Larva || tt == TileID.PlanteraBulb ||
                                WorldGen.CheckTileBreakability(x, y) != 0)
                            {
                                safe = false;
                                break;
                            }
                        }
                    }
                }

                if (safe)
                {
                    bestX = cx;
                    startY = sy;
                    endY = targetEndY;
                    return true;
                }
            }
            return false;
        }

        // =========================================================================
        // 6. PROJECT E — GLASS-DOMED HERB & POTION GREENHOUSE (28x12)
        // =========================================================================

        public bool QueueBuildHerbGreenhouse(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("herb_greenhouse"))
                return false;

            if (!TryFindGreenhouseSite(out int ox, out int oy))
                return false;

            // Withdraw Glass / Planter Boxes / Clay Pots if available in Magic Storage
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    if (counts.TryGetValue(ItemID.Glass, out int gv) && gv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Glass, Math.Min(gv, 80), preferUnprefixed: true);
                    if (counts.TryGetValue(ItemID.ClayPot, out int cp) && cp > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.ClayPot, Math.Min(cp, 12), preferUnprefixed: true);
                }
            }
            catch { }

            var actions = GenerateGreenhouseBlueprint(ox, oy);
            if (actions.Count == 0)
                return false;

            greenhouseMinX = ox - 1;
            greenhouseMaxX = ox + GreenhouseWidth;
            greenhouseMinY = oy - GreenhouseHeight;
            greenhouseMaxY = oy + 2;

            return arch.QueueExternalProject(
                owner,
                "herb_greenhouse",
                "greenhouse",
                "Glass-Domed Herb & Potion Greenhouse",
                assigneeName,
                ox + GreenhouseWidth / 2,
                oy,
                actions,
                null,
                (pOwner, builderName) =>
                {
                    GreenhouseBuilt = true;
                    if (ShowChatUpdates())
                        Main.NewText("[Base Renovator] " + builderName + " finished the Glass-Domed Herb & Potion Greenhouse!", RenovatorChatColor);
                });
        }

        private bool TryFindGreenhouseSite(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;
            int spawnX = Main.spawnTileX;
            int[] deltaPasses = new int[] { 7, 13 };

            for (int p = 0; p < deltaPasses.Length; p++)
            {
                int maxDelta = deltaPasses[p];
                for (int dist = 40; dist <= 130; dist += 6)
                {
                    for (int dir = 1; dir >= -1; dir -= 2)
                    {
                        int ox = spawnX + dir * dist - GreenhouseWidth / 2;
                        if (ox < 80 || ox + GreenhouseWidth >= Main.maxTilesX - 80)
                            continue;
                        int oy = ComputeSurfaceFloorY(ox, GreenhouseWidth);
                        if (!IsBoxSafeForNearBaseStructure(ox, oy - GreenhouseHeight, GreenhouseWidth, GreenhouseHeight + 1, maxDelta))
                            continue;
                        originX = ox;
                        originY = oy;
                        return true;
                    }
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateGreenhouseBlueprint(int ox, int oy)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(520);

            // Phase 1: Clear dome area
            for (int dy = -11; dy <= 0; dy++)
            {
                for (int dx = 0; dx < GreenhouseWidth; dx++)
                {
                    Tile t = Framing.GetTileSafely(ox + dx, oy + dy);
                    if (t.HasTile)
                        list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Clearing", ox + dx, oy + dy, 0, 0, 0));
                }
            }

            // Phase 2: Stone Brick Foundation stilts
            for (int dx = 0; dx < GreenhouseWidth; dx += 4)
            {
                int col = Math.Min(dx, GreenhouseWidth - 1);
                for (int d = 1; d <= 10; d++)
                {
                    int fy = oy + d;
                    if (fy >= Main.maxTilesY - 50) break;
                    Tile ft = Framing.GetTileSafely(ox + col, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType]) break;
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Foundation", ox + col, fy, TileID.GrayBrick, 0, 0));
                }
            }

            // Phase 3: Stone floor slab + Glass Side Walls + Curved Arched Glass Dome Roof!
            for (int dx = 0; dx < GreenhouseWidth; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + dx, oy, TileID.GrayBrick, 0, 0));

            // Side glass walls above 3-tile doorways (dx = 0 & dx = 27, dy = -4..-6)
            for (int dy = -4; dy >= -6; dy--)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + 0, oy + dy, TileID.Glass, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + 27, oy + dy, TileID.Glass, 0, 0));
            }

            // Arched Glass Dome Roof (dy = -7..-11)
            int[] domeL = new int[] { 0, 1, 3, 5, 8 };
            int[] domeR = new int[] { 27, 26, 24, 22, 19 };
            for (int s = 0; s < domeL.Length; s++)
            {
                int dy = -7 - s;
                if (s < domeL.Length - 1)
                {
                    // Place arch rib endpoints (shell) so interior of dome stays spacious and bright!
                    int nextL = domeL[s + 1];
                    int nextR = domeR[s + 1];
                    for (int dx = domeL[s]; dx <= nextL; dx++)
                        list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Glass Dome", ox + dx, oy + dy, TileID.Glass, 0, 0));
                    for (int dx = nextR; dx <= domeR[s]; dx++)
                        list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Glass Dome", ox + dx, oy + dy, TileID.Glass, 0, 0));
                }
                else
                {
                    for (int dx = domeL[s]; dx <= domeR[s]; dx++)
                        list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Glass Dome", ox + dx, oy + dy, TileID.Glass, 0, 0));
                }
            }

            // Phase 4: Full Translucent Glass Walls across the entire arched interior!
            for (int dy = -1; dy >= -6; dy--)
            {
                for (int dx = 1; dx <= 26; dx++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Glass Walls", ox + dx, oy + dy, WallID.Glass, 0, 0));
            }
            for (int s = 0; s < domeL.Length - 1; s++)
            {
                int dy = -7 - s;
                for (int dx = domeL[s] + 1; dx <= domeR[s] - 1; dx++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Glass Walls", ox + dx, oy + dy, WallID.Glass, 0, 0));
            }

            // Phase 5: Glass Doors, 2 Tiers of Planter Boxes, Clay Pots & Hanging Lanterns!
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 0, oy - 3, TileID.ClosedDoor, 21, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 27, oy - 3, TileID.ClosedDoor, 21, 1));

            // Two lush shelves of cycling Herb Planter Boxes (dy = -4 and dy = -7)
            for (int dx = 3; dx <= 24; dx++)
            {
                int style = ((dx - 3) / 3) % 7;
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Planters", ox + dx, oy - 4, TileID.PlanterBox, style, 0));
            }
            for (int dx = 6; dx <= 21; dx++)
            {
                int style = ((dx - 6) / 3) % 7;
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Planters", ox + dx, oy - 7, TileID.PlanterBox, style, 0));
            }

            // Ground row of Clay Pots along stone floor!
            int[] potCols = new int[] { 4, 6, 8, 10, 12, 15, 17, 19, 21, 23 };
            for (int i = 0; i < potCols.Length; i++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Planters", ox + potCols[i], oy - 1, TileID.ClayPot, 0, 1));

            // Hanging Lanterns under the dome crown + Torches!
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 10, oy - 10, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 17, oy - 10, TileID.HangingLanterns, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 3, oy - 5, TileID.Torches, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", ox + 24, oy - 5, TileID.Torches, 0, 0));

            // Phase 6: Hammer smooth Glass Dome curves!
            for (int s = 0; s < domeL.Length; s++)
            {
                int dy = -7 - s;
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Dome Trim", ox + domeL[s], oy + dy, 0, 0, 2));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Dome Trim", ox + domeR[s], oy + dy, 0, 0, 1));
            }

            return list;
        }

        // =========================================================================
        // 7. PROJECT F — FLOATING CLOUD & SUNPLATE SKY SANCTUARY (32x16)
        // =========================================================================

        public bool QueueBuildSkyHouse(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("sky_sanctuary"))
                return false;

            if (!TryFindSkySanctuaryOrigin(out int ox, out int oy))
                return false;

            var reservedBuffs = new Dictionary<int, int>();
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    if (counts.TryGetValue(ItemID.Cloud, out int cv) && cv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Cloud, Math.Min(cv, 100), preferUnprefixed: true);
                    if (counts.TryGetValue(ItemID.SunplateBlock, out int sv) && sv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.SunplateBlock, Math.Min(sv, 120), preferUnprefixed: true);
                    WithdrawBuff(heart, counts, ItemID.StarinaBottle, 2, reservedBuffs);
                }
            }
            catch { }

            var actions = GenerateSkySanctuaryBlueprint(ox, oy, reservedBuffs);
            if (actions.Count == 0)
                return false;

            skyHouseOriginX = ox;
            skyHouseOriginY = oy;

            return arch.QueueExternalProject(
                owner,
                "sky_sanctuary",
                "sky_house",
                "Cloud & Sunplate Sky Sanctuary",
                assigneeName,
                ox + SkyHouseWidth / 2,
                oy,
                actions,
                reservedBuffs,
                (pOwner, builderName) =>
                {
                    SkyHouseBuilt = true;
                    if (ShowChatUpdates())
                        Main.NewText("[Base Renovator] " + builderName + " completed the Floating Cloud & Sunplate Sky Sanctuary at (" + (ox + 16) + ", " + oy + ")!", RenovatorChatColor);
                });
        }

        private bool TryFindSkySanctuaryOrigin(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;

            int skyY = Math.Clamp((int)(Main.worldSurface * 0.42f), 78, Math.Max(85, (int)(Main.worldSurface * 0.55f)));
            int spawnX = Main.spawnTileX;

            for (int dist = 160; dist <= Main.maxTilesX / 2 - 460; dist += 60)
            {
                for (int dir = -1; dir <= 1; dir += 2)
                {
                    int ox = spawnX + dir * dist - SkyHouseWidth / 2;
                    if (ox < 420 || ox + SkyHouseWidth > Main.maxTilesX - 420)
                        continue;

                    if (GuildArchitectSystem.Instance != null &&
                        GuildArchitectSystem.Instance.OverlapsAnyActiveProject(ox - 8, ox + SkyHouseWidth + 8, skyY - SkyHouseHeight - 6, skyY + 8, 8))
                    {
                        continue;
                    }

                    // Ensure generous open sky envelope with ZERO tiles (avoids Sky Islands, Sky Lakes & Calamity Planetoids!)
                    bool completelyClearSky = true;
                    for (int x = ox - 10; x <= ox + SkyHouseWidth + 10 && completelyClearSky; x += 2)
                    {
                        for (int y = skyY - SkyHouseHeight - 8; y <= skyY + 10; y += 2)
                        {
                            if (!WorldGen.InWorld(x, y, 42)) { completelyClearSky = false; break; }
                            if (TileEntity.ByPosition.ContainsKey(new Point16(x, y))) { completelyClearSky = false; break; }
                            Tile t = Framing.GetTileSafely(x, y);
                            if (t.HasTile || t.WallType > 0 || t.LiquidAmount > 0)
                            {
                                completelyClearSky = false;
                                break;
                            }
                        }
                    }

                    if (completelyClearSky)
                    {
                        originX = ox;
                        originY = skyY;
                        return true;
                    }
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateSkySanctuaryBlueprint(int ox, int oy, Dictionary<int, int> reservedBuffs)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(760);

            // Phase 1: Sculpted Fluffy Cloud Island Foundation (dy = 0 .. +3)
            for (int dx = 0; dx <= 31; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Cloud Base", ox + dx, oy + 1, TileID.Cloud, 0, 0));
            for (int dx = 3; dx <= 28; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Cloud Base", ox + dx, oy + 2, TileID.Cloud, 0, 0));
            for (int dx = 7; dx <= 24; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Cloud Base", ox + dx, oy + 3, TileID.Cloud, 0, 0));
            for (int dx = 12; dx <= 19; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Cloud Base", ox + dx, oy + 4, TileID.Cloud, 0, 0));

            // Phase 2: Sunplate Arched Hall Floor & Frame (dy = 0 .. -7)
            for (int dx = 2; dx <= 29; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Hall", ox + dx, oy, TileID.Sunplate, 0, 0));
            // Cloud steps flanking the Sunplate veranda
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Cloud Base", ox + 0, oy, TileID.Cloud, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Cloud Base", ox + 1, oy, TileID.Cloud, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Cloud Base", ox + 30, oy, TileID.Cloud, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Cloud Base", ox + 31, oy, TileID.Cloud, 0, 0));

            // Hall vertical walls at dx = 4, 15, 27 (3-tile Skyware doors at dy = -3..-1)
            int[] cols = new int[] { 4, 15, 27 };
            for (int c = 0; c < cols.Length; c++)
            {
                for (int dy = -4; dy >= -6; dy--)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Hall", ox + cols[c], oy + dy, TileID.Sunplate, 0, 0));
            }
            // Outer sky porch pillars (dx = 2 & dx = 29, dy = -1..-6)
            for (int dy = -1; dy >= -6; dy--)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Hall", ox + 2, oy + dy, TileID.WoodenBeam, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Hall", ox + 29, oy + dy, TileID.WoodenBeam, 0, 0));
            }

            // Hall ceiling slab (dy = -7, dx = 1..30)
            for (int dx = 1; dx <= 30; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Hall", ox + dx, oy - 7, TileID.Sunplate, 0, 0));

            // Phase 3: Sloped Sunplate Sanctuary Roof + Celestial Spire Crown (dy = -8..-15)
            for (int step = 0; step < 5; step++)
            {
                int dy = -8 - step;
                int xL = 2 + step * 2;
                int xR = 29 - step * 2;
                for (int dx = xL; dx <= xR; dx++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Roof", ox + dx, oy + dy, TileID.Sunplate, 0, 0));
            }
            // Central Sky Spire Crown (dy = -13..-15)
            for (int dx = 12; dx <= 19; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Roof", ox + dx, oy - 13, TileID.Sunplate, 0, 0));
            for (int dx = 14; dx <= 17; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Roof", ox + dx, oy - 14, TileID.Sunplate, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Roof", ox + 15, oy - 15, TileID.Sunplate, 0, 0));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Sunplate Roof", ox + 16, oy - 15, TileID.Sunplate, 0, 0));

            // Phase 4: DiscWall (Sunplate) + Cloud Trim + Wide Arched Glass Sky-Windows!
            for (int dy = -1; dy >= -6; dy--)
            {
                for (int dx = 5; dx <= 14; dx++)
                {
                    bool isSkyWin = (dx >= 7 && dx <= 12 && dy >= -4 && dy <= -3) || (dx >= 8 && dx <= 11 && dy == -5);
                    int wType = isSkyWin ? WallID.Glass : (dy == -1 ? WallID.Cloud : WallID.DiscWall);
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
                for (int dx = 16; dx <= 26; dx++)
                {
                    bool isSkyWin = (dx >= 18 && dx <= 24 && dy >= -4 && dy <= -3) || (dx >= 19 && dx <= 23 && dy == -5);
                    int wType = isSkyWin ? WallID.Glass : (dy == -1 ? WallID.Cloud : WallID.DiscWall);
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }
            for (int dy = -3; dy <= -1; dy++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + 15, oy + dy, WallID.DiscWall, 0, 0));

            // Phase 5: Skyware Doors, Furniture, Hanging Lanterns & Star in a Bottle!
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 4, oy - 3, TileID.ClosedDoor, 9, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 15, oy - 3, TileID.ClosedDoor, 9, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 27, oy - 3, TileID.ClosedDoor, 9, 1));

            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 8, oy - 2, TileID.Tables, 7, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 7, oy - 2, TileID.Chairs, 10, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 19, oy - 2, TileID.Tables, 7, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + 22, oy - 2, TileID.Chairs, 10, -1));

            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 10, oy - 6, TileID.HangingLanterns, 13, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 21, oy - 6, TileID.HangingLanterns, 13, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 3, oy - 6, TileID.HangingLanterns, 13, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + 28, oy - 6, TileID.HangingLanterns, 13, 1));

            int stars = reservedBuffs != null && reservedBuffs.TryGetValue(ItemID.StarinaBottle, out int sc) ? sc : 0;
            if (stars >= 1)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Lighting", ox + 12, oy - 6, TileID.HangingLanterns, 7, ItemID.StarinaBottle));
            if (stars >= 2)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Lighting", ox + 19, oy - 6, TileID.HangingLanterns, 7, ItemID.StarinaBottle));

            // Phase 6: Hammered Sunplate Roof & Fluffy Cloud Bottom Curves!
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 1, oy - 7, 0, 0, 2));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 30, oy - 7, 0, 0, 1));
            for (int step = 0; step < 5; step++)
            {
                int dy = -8 - step;
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 2 + step * 2, oy + dy, 0, 0, 2));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 29 - step * 2, oy + dy, 0, 0, 1));
            }
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 12, oy - 13, 0, 0, 2));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 19, oy - 13, 0, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 14, oy - 14, 0, 0, 2));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 17, oy - 14, 0, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 15, oy - 15, 0, 0, 2));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 16, oy - 15, 0, 0, 1));

            // Cloud underside bevels
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Cloud Base", ox + 0, oy + 1, 0, 0, 4));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Cloud Base", ox + 31, oy + 1, 0, 0, 3));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Cloud Base", ox + 3, oy + 2, 0, 0, 4));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Cloud Base", ox + 28, oy + 2, 0, 0, 3));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Cloud Base", ox + 7, oy + 3, 0, 0, 4));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Cloud Base", ox + 24, oy + 3, 0, 0, 3));

            return list;
        }

        // =========================================================================
        // 8. PROJECT G — UNDERGROUND JUNGLE BOSS ARENA (90x48, QUEEN BEE & PLANTERA!)
        // =========================================================================

        public bool QueueBuildJungleArena(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("jungle_boss_arena"))
                return false;

            WorldBiomeLocator.EnsureScanned();

            if (!TryFindSafeUndergroundJungleChamber(out int x0, out int y0))
                return false;

            var reservedBuffs = new Dictionary<int, int>();
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    if (counts.TryGetValue(ItemID.RichMahogany, out int mv) && mv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.RichMahogany, Math.Min(mv, 150), preferUnprefixed: true);
                    else if (counts.TryGetValue(ItemID.Wood, out int wv) && wv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Wood, Math.Min(wv, 150), preferUnprefixed: true);

                    if (counts.TryGetValue(ItemID.Torch, out int tv) && tv > 0)
                        MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, Math.Min(tv, 24), preferUnprefixed: true);

                    WithdrawBuff(heart, counts, ItemID.Campfire, 2, reservedBuffs);
                    WithdrawBuff(heart, counts, ItemID.HeartLantern, 2, reservedBuffs);
                }
            }
            catch { }

            var actions = new List<GuildArchitectSystem.BuildAction>(3800);

            // Phase 1: Carve the 90x48 Underground Jungle mud chamber top-down with STRICT Larva (7x7) & PlanteraBulb (5x5) safety!
            for (int dy = 0; dy < JungleArenaHeight; dy++)
            {
                int cy = y0 + dy;
                for (int dx = 0; dx < JungleArenaWidth; dx++)
                {
                    int cx = x0 + dx;
                    Tile t = Framing.GetTileSafely(cx, cy);
                    if (!t.HasTile)
                        continue;
                    if (!IsSafeFromBossTriggers(cx, cy))
                        continue;
                    if (IsMagicStorageProtected(cx, cy, MagicStorageShieldRadius))
                        continue;
                    if (TileID.Sets.BasicChest[t.TileType] || Main.tileContainer[t.TileType] ||
                        t.TileType == TileID.LihzahrdBrick || t.TileType == TileID.LihzahrdAltar ||
                        WorldGen.CheckTileBreakability(cx, cy) != 0)
                    {
                        continue;
                    }
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Carving Chamber", cx, cy, 0, 0, 0));
                }
            }

            // Phase 2: 3 Rich Mahogany Platform Tiers (style 2) + Jungle Torches (style 21)!
            int[] tierYs = new int[] { y0 + 36, y0 + 24, y0 + 12 };
            for (int ti = 0; ti < tierYs.Length; ti++)
            {
                int ty = tierYs[ti];
                string phase = "Mahogany Tier " + (ti + 1);
                for (int dx = 2; dx < JungleArenaWidth - 2; dx++)
                {
                    int tx = x0 + dx;
                    if (!IsSafeFromBossTriggers(tx, ty))
                        continue;
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, phase, tx, ty, TileID.Platforms, 2, 0));

                    if (dx >= 10 && dx <= JungleArenaWidth - 10 && dx % 18 == 10)
                    {
                        actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Lighting", tx, ty - 1, WallID.RichMaogany, 0, 0));
                        actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", tx, ty - 1, TileID.Torches, 21, 0));
                    }
                }
            }

            // Phase 3: Campfires & Heart Lanterns for Queen Bee & Plantera!
            int[] buffCols = new int[] { 30, 60 };
            int camps = reservedBuffs.TryGetValue(ItemID.Campfire, out int cc) ? cc : 0;
            for (int i = 0; i < camps && i < buffCols.Length; i++)
            {
                int sx = x0 + buffCols[i] - 1;
                for (int b = 0; b < 3; b++)
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buffs", sx + b, tierYs[0], TileID.RichMahogany, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Buffs", sx, tierYs[0] - 2, TileID.Campfire, 0, ItemID.Campfire));
            }

            int hearts = reservedBuffs.TryGetValue(ItemID.HeartLantern, out int hc) ? hc : 0;
            for (int i = 0; i < hearts && i < buffCols.Length; i++)
            {
                int sx = x0 + buffCols[i];
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buffs", sx, tierYs[1], TileID.RichMahogany, 0, 0));
                actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceBuffItem, "Buffs", sx, tierYs[1] + 1, TileID.HangingLanterns, 9, ItemID.HeartLantern));
            }

            if (actions.Count == 0)
                return false;

            jungleArenaOriginX = x0;
            jungleArenaOriginY = y0;

            return arch.QueueExternalProject(
                owner,
                "jungle_boss_arena",
                "jungle_arena",
                "Underground Jungle Boss Arena (90x48)",
                assigneeName,
                x0 + JungleArenaWidth / 2,
                y0 + JungleArenaHeight / 2,
                actions,
                reservedBuffs,
                (pOwner, builderName) =>
                {
                    JungleArenaBuilt = true;
                    if (ShowChatUpdates())
                        Main.NewText("[Base Renovator] " + builderName + " finished the 90x48 Underground Jungle Boss Arena (Queen Bee & Plantera ready) at (" + (x0 + 45) + ", " + (y0 + 24) + ")!", RenovatorChatColor);
                });
        }

        private bool TryFindSafeUndergroundJungleChamber(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;

            var seeds = WorldBiomeLocator.GetTownCandidates("Jungle");
            var candidateXs = new List<int>(24);
            if (seeds != null && seeds.Count > 0)
            {
                int step = Math.Max(1, seeds.Count / 14);
                for (int i = 0; i < seeds.Count; i += step)
                    candidateXs.Add(seeds[i].X);
            }
            else
            {
                // Fallback horizontal scan if Jungle town anchors are sparse
                for (int x = 500; x < Main.maxTilesX - 500; x += 180)
                    candidateXs.Add(x);
            }

            int rockTop = (int)Main.rockLayer + 35;
            int hellCeiling = Main.maxTilesY - 300;
            if (hellCeiling <= rockTop + JungleArenaHeight)
                return false;

            for (int i = 0; i < candidateXs.Count; i++)
            {
                int cx = Math.Clamp(candidateXs[i], 140, Main.maxTilesX - 140 - JungleArenaWidth);
                for (int y0 = rockTop; y0 <= hellCeiling - JungleArenaHeight; y0 += 55)
                {
                    int x0 = cx - JungleArenaWidth / 2;
                    if (x0 < 120 || x0 + JungleArenaWidth > Main.maxTilesX - 120)
                        continue;

                    if (GuildArchitectSystem.Instance != null &&
                        GuildArchitectSystem.Instance.OverlapsAnyActiveProject(x0, x0 + JungleArenaWidth, y0, y0 + JungleArenaHeight, 8))
                    {
                        continue;
                    }

                    // Strict scan across 90x48 chamber + 8-tile safety padding for Larva (7x7), PlanteraBulb (5x5), Temple, Chests, Lava & Jungle density!
                    int jungleTiles = 0;
                    bool safe = true;
                    for (int x = x0 - 8; x <= x0 + JungleArenaWidth + 8 && safe; x++)
                    {
                        for (int y = y0 - 8; y <= y0 + JungleArenaHeight + 8; y++)
                        {
                            if (!WorldGen.InWorld(x, y, 42)) { safe = false; break; }
                            if (TileEntity.ByPosition.ContainsKey(new Point16(x, y))) { safe = false; break; }

                            Tile t = Framing.GetTileSafely(x, y);
                            if (t.WallType > 0 && (Main.wallHouse[t.WallType] || Main.wallDungeon[t.WallType]))
                            {
                                safe = false;
                                break;
                            }
                            if (t.LiquidAmount > 60 && t.LiquidType == LiquidID.Lava)
                            {
                                safe = false;
                                break;
                            }
                            if (t.HasTile)
                            {
                                int tt = t.TileType;
                                if (tt == TileID.Larva || tt == TileID.PlanteraBulb ||
                                    tt == TileID.LihzahrdBrick || tt == TileID.LihzahrdAltar || tt == TileID.DemonAltar ||
                                    tt == TileID.BlueDungeonBrick || tt == TileID.GreenDungeonBrick || tt == TileID.PinkDungeonBrick ||
                                    TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t) ||
                                    WorldGen.CheckTileBreakability(x, y) != 0)
                                {
                                    safe = false;
                                    break;
                                }
                                if (tt == TileID.JungleGrass || tt == TileID.Mud || tt == TileID.JunglePlants || tt == TileID.JungleVines)
                                    jungleTiles++;
                            }
                        }
                    }

                    // Double-check boundary & center points against GuildTileSafety.IsNearBossTriggerOrAltar
                    if (safe && jungleTiles >= 1400)
                    {
                        bool bossTriggerClear = true;
                        for (int bx = x0; bx <= x0 + JungleArenaWidth && bossTriggerClear; bx += 6)
                        {
                            for (int by = y0; by <= y0 + JungleArenaHeight; by += 6)
                            {
                                if (!IsSafeFromBossTriggers(bx, by))
                                {
                                    bossTriggerClear = false;
                                    break;
                                }
                            }
                        }
                        if (bossTriggerClear)
                        {
                            originX = x0;
                            originY = y0;
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        // =========================================================================
        // 9. CONTINUOUS AUTONOMOUS WORLD BUILD QUEUE (UP TO 3 CONCURRENT BUILDERS!)
        // =========================================================================

        public bool TryQueueNextIdleWorldBuild(Player owner, bool bypassCooldown = false)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            if (GuildAIConfig.Instance != null && !GuildAIConfig.Instance.EnableLivingWorldBuilder)
                return false;

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch == null || !arch.CanAcceptMoreProjects)
                return false;

            // Respect cooldown between auto-queued projects unless All-Hands burst mode is filling crews!
            if (!bypassCooldown && Main.GameUpdateCount < nextAutoQueueAllowedTick)
                return false;

            if (!worldSyncDone)
            {
                worldSyncDone = true;
                SyncFlagsWithWorldTiles();
            }

            GuildWorldData data = GuildWorldData.Instance;

            // Priority 0 (MONUMENTAL HOME BASE MEGABUILDS!): Grand Aincrad Imperial Castle (144x62),
            // Imperial Roman Colosseum Arena (184x54 — replaces plain Spawn platforms!), Celestial Observatory (92x66),
            // and Grand Crystal Botanical Conservatory (104x36)!
            if (GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.TryQueueNextMegaBuild(owner))
            {
                nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                return true;
            }

            // Priority 0B (PRISTINE WORLD v2!): Deep Surface Landscaping & Cleanup (clears ALL stray ropes/platforms & fills wide 22-tile craters across +/-380t!)
            if (!SurfaceCleanedUpV2 && !arch.HasActiveProjectWithId("surface_landscaping") && !IsProjectOnCooldown("surface_landscaping"))
            {
                if (QueueSurfaceCleanupAndLandscaping(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("surface_landscaping");
            }

            // Priority 0C (UNIFIED AINCRAD BUILDING NIGHT!): 6 Cohesive Biome Capitals (Shimmer Crystal Sanctuary,
            // Ocean Harbor & Lighthouse, Jungle Canopy Palace, Snow Frostspire Citadel, Desert Oasis Palace,
            // Underground Mushroom Sanctuary) + The Imperial Paved Royal Highway connecting EVERY surface base!
            if (GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.TryQueueNextBiomeCapital(owner))
            {
                nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                return true;
            }

            // Unified Architecture Guard: When MegaBuilder + BiomeCapitals are active, skip mismatched small legacy Home Base boxes
            // (AincradCitadel, SaoGuildHall, GuestInns, small Greenhouse, tiny SkyHouse) so Home Base stays 100% cohesive!
            bool megaHandlesBase = GuildMegaBuilder.Instance != null;
            if (!megaHandlesBase && !AincradCitadelBuilt && !arch.HasActiveProjectWithId("aincrad_citadel") && !IsProjectOnCooldown("aincrad_citadel"))
            {
                if (QueueBuildAincradCitadel(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("aincrad_citadel");
            }

            // Priority 1 (IMMEDIATE!): Safely demolish the laggy starter wooden NPC hotel right away (Magic Storage & chests 100% shielded!)
            if (!StarterBoxesDemolished && !arch.HasActiveProjectWithId("demolish_starter_boxes") && !IsProjectOnCooldown("demolish_boxes"))
            {
                if (QueueDemolishStarterBoxes(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("demolish_boxes");
            }

            // Priority 2: Any remaining missing Pylon Biome Town (e.g. Hardmode Hallow — skips existing Pylon biomes & Mushroom/Shimmer handled by Capitals!)
            if (Main.hardMode && arch.TryQueueNextAutoBuild(owner))
            {
                nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                return true;
            }

            // Priority 3: Upgraded 220-Tile 4-Tier Spawn Boss Arena (skipped once Imperial Roman Colosseum Boss Arena replaces it!)
            bool colosseumHandlesSpawnArena = GuildMegaBuilder.Instance != null &&
                (GuildMegaBuilder.Instance.RomanColosseumBuilt || arch.HasActiveProjectWithId("mega_roman_colosseum"));
            if (!colosseumHandlesSpawnArena && !SpawnArenaUpgraded && !arch.HasActiveProjectWithId("spawn_arena_220") && !IsProjectOnCooldown("spawn_arena"))
            {
                if (QueueUpgradedSpawnArena(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("spawn_arena");
            }

            // Priority 4: Legacy Small SAO Guild Hall (skipped when Grand Imperial Castle & Treehouse Hotel handle Home Base!)
            if (!megaHandlesBase && !GuildHallBuilt && !arch.HasActiveProjectWithId("sao_guild_hall") && !IsProjectOnCooldown("guild_hall"))
            {
                if (QueueBuildSaoGuildHall(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("guild_hall");
            }

            // Priority 5: Grand Marble Boss Relic & Trophy Hall (auto-mounts real Relics & Trophies from Magic Storage!)
            if (!TrophyHallBuilt && !arch.HasActiveProjectWithId("grand_trophy_hall") && !IsProjectOnCooldown("trophy_hall"))
            {
                if (QueueBuildTrophyHall(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("trophy_hall");
            }

            // Priority 6: Legacy Small Guest Inn Wings (skipped when Mega Castle + 14-Suite Treehouse Hotel + 6 Biome Capitals house everyone!)
            if (!megaHandlesBase)
            {
                for (int w = 1; w <= MaxGuestInnWings; w++)
                {
                    if (GuestInnsBuilt >= w)
                        continue;
                    string innId = "aincrad_guest_inn_" + w;
                    if (arch.HasActiveProjectWithId(innId) || IsProjectOnCooldown(innId))
                        continue;
                    if (QueueBuildNpcGuestInn(owner, w, ""))
                    {
                        nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                        return true;
                    }
                    SetProjectCooldown(innId);
                    break;
                }
            }

            // Priority 7: Full 1400-Tile Expert WoF Hellbridge
            if (!Main.hardMode && data != null && !data.HellbridgeDone && !arch.HasActiveProjectWithId("hellbridge") && !IsProjectOnCooldown("hellbridge"))
            {
                if (arch.QueueBuildHellbridge(owner, "", 1400))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("hellbridge");
            }

            // Priority 8: Base-to-Hell 2-Tile Stone-Lined Hellevator
            if (!HellevatorBuilt && !arch.HasActiveProjectWithId("base_hellevator") && !IsProjectOnCooldown("hellevator"))
            {
                if (QueueBuildBaseHellevator(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("hellevator");
            }

            // Priority 9: Legacy Small Glass Greenhouse (replaced by 104x36 Crystal Botanical Conservatory!)
            if (!megaHandlesBase && !GreenhouseBuilt && !arch.HasActiveProjectWithId("herb_greenhouse") && !IsProjectOnCooldown("greenhouse"))
            {
                if (QueueBuildHerbGreenhouse(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("greenhouse");
            }

            // Priority 10: Legacy Tiny SkyHouse (replaced by 92x66 Celestial Observatory & 45-Deg Sky-Rail Express!)
            if (!megaHandlesBase && !SkyHouseBuilt && !arch.HasActiveProjectWithId("sky_sanctuary") && !IsProjectOnCooldown("sky_house"))
            {
                if (QueueBuildSkyHouse(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("sky_house");
            }

            // Priority 11: Underground Jungle Boss Arena (Queen Bee & Plantera!)
            if (!JungleArenaBuilt && !arch.HasActiveProjectWithId("jungle_boss_arena") && !IsProjectOnCooldown("jungle_arena"))
            {
                if (QueueBuildJungleArena(owner, ""))
                {
                    nextAutoQueueAllowedTick = Main.GameUpdateCount + AutoQueueCooldownTicks;
                    return true;
                }
                SetProjectCooldown("jungle_arena");
            }

            return false;
        }

        // =========================================================================
        // 9A. GRAND 6-ROOM LOW-RISE AINCRAD GUEST INN WINGS (REHOUSES ALL BASE + TOUHOU + RESCUED NPCS!)
        // =========================================================================

        public bool QueueBuildNpcGuestInn(Player owner, int wingIndex, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            string projId = "aincrad_guest_inn_" + wingIndex;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId(projId))
                return false;

            WorldBiomeLocator.EnsureScanned();
            if (!TryFindGuestInnSite(wingIndex, out int ox, out int oy))
                return false;

            var actions = GenerateGuestInnBlueprint(ox, oy);
            if (actions.Count == 0)
                return false;

            var bounds = new Rectangle(ox - 1, oy - GuestInnHeight, GuestInnWidth + 2, GuestInnHeight + 2);
            guestInnBounds.Add(bounds);

            var roomCenters = new List<Point>
            {
                new Point(ox + 6, oy - 4),
                new Point(ox + 17, oy - 4),
                new Point(ox + 28, oy - 4),
                new Point(ox + 6, oy - 11),
                new Point(ox + 17, oy - 11),
                new Point(ox + 28, oy - 11)
            };

            return arch.QueueExternalProject(
                owner,
                projId,
                "base_renovation",
                "Aincrad 6-Room Guest Inn (Wing " + wingIndex + ")",
                assigneeName,
                ox + GuestInnWidth / 2,
                oy,
                actions,
                null,
                (pOwner, builderName) =>
                {
                    if (GuestInnsBuilt < wingIndex)
                        GuestInnsBuilt = wingIndex;
                    SaveBaseJsonMirror();
                    int moved = RelocateHomelessNpcsIntoRooms(roomCenters);
                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Base Renovator] " + builderName + " completed Aincrad 6-Room Guest Inn (Wing " + wingIndex + ")!" +
                            (moved > 0 ? (" Moved " + moved + " NPC(s) into spacious new quarters!") : ""),
                            RenovatorChatColor);
                    }
                    GuildPhotographerSystem.Instance?.OnBuildCompleted("Aincrad Guest Inn Wing " + wingIndex, ox, oy);
                });
        }

        private bool TryFindGuestInnSite(int wingIndex, out int originX, out int originY)
        {
            originX = 0;
            originY = 0;
            int spawnX = Main.spawnTileX;
            int[] deltaPasses = new int[] { 12, 22, -1 };
            int preferDir = (wingIndex % 2 == 1) ? -1 : 1;

            for (int p = 0; p < deltaPasses.Length; p++)
            {
                for (int dist = 36; dist <= 280; dist += 6)
                {
                    for (int dStep = 0; dStep < 2; dStep++)
                    {
                        int dir = dStep == 0 ? preferDir : -preferDir;
                        int ox = spawnX + dir * dist - GuestInnWidth / 2;
                        if (ox < 90 || ox + GuestInnWidth >= Main.maxTilesX - 90)
                            continue;

                        int oy = ComputeSurfaceFloorY(ox, GuestInnWidth);
                        int boxY0 = oy - GuestInnHeight;
                        if (!IsBoxSafeForNearBaseStructure(ox, boxY0, GuestInnWidth, GuestInnHeight + 1, deltaPasses[p]))
                            continue;

                        originX = ox;
                        originY = oy;
                        return true;
                    }
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateGuestInnBlueprint(int ox, int oy)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(1100);
            int stone = TileID.GrayBrick;
            int wood = TileID.WoodBlock;
            int roof = TileID.BlueDynastyShingles;

            // Phase 1: Clear footprint
            for (int dy = -GuestInnHeight; dy <= 0; dy++)
            {
                for (int dx = 0; dx < GuestInnWidth; dx++)
                {
                    if (Framing.GetTileSafely(ox + dx, oy + dy).HasTile)
                        list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Clearing", ox + dx, oy + dy, 0, 0, 0));
                }
            }

            // Phase 2: Stone foundation piers
            for (int dx = 0; dx < GuestInnWidth; dx++)
            {
                if (dx != 0 && dx != 11 && dx != 23 && dx != GuestInnWidth - 1 && dx % 6 != 0)
                    continue;
                int fTile = (dx == 0 || dx == 11 || dx == 23 || dx == GuestInnWidth - 1) ? stone : TileID.WoodenBeam;
                for (int d = 1; d <= 12; d++)
                {
                    int fy = oy + d;
                    if (fy >= Main.maxTilesY - 50) break;
                    Tile ft = Framing.GetTileSafely(ox + dx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Foundation", ox + dx, fy, fTile, 0, 0));
                }
            }

            // Phase 3: Wide, walkable 2-story 3x2 frame (NO cramped vertical traps — easy walk-through doorways!)
            for (int dx = 0; dx < GuestInnWidth; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + dx, oy, stone, 0, 0));

            int[] cols = new int[] { 0, 11, 23, GuestInnWidth - 1 };
            for (int c = 0; c < cols.Length; c++)
            {
                int wx = cols[c];
                for (int dy = -6; dy <= -4; dy++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + wx, oy + dy, wood, 0, 0));
                for (int dy = -13; dy <= -11; dy++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + wx, oy + dy, wood, 0, 0));
            }

            // 2nd Floor slab (dy = -7, wide 4-tile platform staircases at dx=15..18 so nobody EVER snags!)
            for (int dx = 0; dx < GuestInnWidth; dx++)
            {
                bool isStair = dx >= 15 && dx <= 18;
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + dx, oy - 7, isStair ? TileID.Platforms : wood, 0, 0));
            }

            // Roof (dy = -14..-18 sloped blue dynasty shingles!)
            for (int dx = -1; dx <= GuestInnWidth; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy - 14, wood, 0, 0));
            for (int step = 0; step < 4; step++)
            {
                int dy = -15 - step;
                for (int dx = step * 2; dx <= GuestInnWidth - 1 - step * 2; dx++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, roof, 0, 0));
            }

            // Phase 4: Walls + Glass Windows
            int[] rStart = new int[] { 1, 12, 24 };
            int[] rEnd = new int[] { 10, 22, 33 };
            for (int floor = 0; floor < 2; floor++)
            {
                int yBot = floor == 0 ? -1 : -8;
                int yTop = floor == 0 ? -6 : -13;
                for (int r = 0; r < 3; r++)
                {
                    int wMid = (rStart[r] + rEnd[r]) / 2;
                    for (int dy = yBot; dy >= yTop; dy--)
                    {
                        for (int dx = rStart[r]; dx <= rEnd[r]; dx++)
                        {
                            bool isWin = (dx >= wMid - 1 && dx <= wMid + 1) && (dy == yBot - 3 || dy == yBot - 2);
                            int wt = isWin ? WallID.Glass : (dy == yBot ? WallID.Planked : WallID.Wood);
                            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wt, 0, 0));
                        }
                    }
                }
                // Divider doorway backing
                for (int dy = yBot; dy >= yBot - 2; dy--)
                {
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + 11, oy + dy, WallID.Planked, 0, 0));
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + 23, oy + dy, WallID.Planked, 0, 0));
                }
            }

            // Phase 5: Doors, Tables, Chairs & Lanterns for all 6 valid NPC rooms!
            for (int c = 0; c < cols.Length; c++)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + cols[c], oy - 3, TileID.ClosedDoor, 0, 1));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", ox + cols[c], oy - 10, TileID.ClosedDoor, 0, 1));
            }
            for (int floor = 0; floor < 2; floor++)
            {
                int fY = floor == 0 ? oy : (oy - 7);
                int[] tableXs = new int[] { ox + 4, ox + 19, ox + 27 };
                int[] chairXs = new int[] { ox + 7, ox + 14, ox + 30 };
                int[] lampXs = new int[] { ox + 5, ox + 17, ox + 28 };
                for (int r = 0; r < 3; r++)
                {
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", tableXs[r], fY - 2, TileID.Tables, 0, 1));
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Furniture", chairXs[r], fY - 2, TileID.Chairs, 0, -1));
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", lampXs[r], fY - 6, TileID.HangingLanterns, 0, 1));
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTorch, "Lighting", rStart[r] + ox + 1, fY - 5, TileID.Torches, 0, 0));
                }
            }

            // Sloped roof eaves
            for (int step = 0; step < 4; step++)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + step * 2, oy - 15 - step, 0, 0, 2));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + GuestInnWidth - 1 - step * 2, oy - 15 - step, 0, 0, 1));
            }

            return list;
        }

        private static int RelocateHomelessNpcsIntoRooms(List<Point> roomCenters)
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
                    if (TryMoveNpcToRoom(npc, roomCenters[r].X, roomCenters[r].Y))
                    {
                        used.Add(r);
                        moved++;
                        break;
                    }
                }
            }
            if (moved > 0)
                TownShopBridge.ClearCache();
            return moved;
        }

        // =========================================================================
        // 9C. GRAND AINCRAD CITADEL (WITH DEDICATED 28x9 MAGIC STORAGE & CRAFTING VAULT!)
        // =========================================================================

        public bool QueueBuildAincradCitadel(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("aincrad_citadel"))
                return false;

            WorldBiomeLocator.EnsureScanned();
            if (!TryFindAincradCitadelSite(out int ox, out int oy))
                return false;

            List<GuildArchitectSystem.BuildAction> actions = GenerateAincradCitadelBlueprint(ox, oy);
            if (actions.Count == 0)
                return false;

            citadelBounds = new Rectangle(ox - 1, oy - CitadelHeight, CitadelWidth + 2, CitadelHeight + 2);
            string preferred = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Asuna";

            return arch.QueueExternalProject(
                owner,
                "aincrad_citadel",
                "base_renovation",
                "Grand Aincrad Citadel & Storage Vault",
                preferred,
                ox + CitadelWidth / 2,
                oy,
                actions,
                null,
                (pOwner, builderName) =>
                {
                    AincradCitadelBuilt = true;
                    SaveBaseJsonMirror();
                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Aincrad Citadel] " + builderName + " completed the Grand Aincrad Citadel! The 28x9 Ground-Floor Marble Vault is ready whenever you want to move Magic Storage & Crafting Stations inside!",
                            RenovatorChatColor);
                    }
                    GuildPhotographerSystem.Instance?.OnBuildCompleted("Grand Aincrad Citadel & Storage Vault", ox + 10, oy);
                });
        }

        private bool TryFindAincradCitadelSite(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;
            int spawnX = Main.spawnTileX;
            int[] deltaPasses = new int[] { 12, 22, -1 };

            for (int p = 0; p < deltaPasses.Length; p++)
            {
                for (int dist = 32; dist <= 240; dist += 6)
                {
                    for (int dir = 1; dir >= -1; dir -= 2)
                    {
                        int ox = spawnX + dir * dist - CitadelWidth / 2;
                        if (ox < 90 || ox + CitadelWidth >= Main.maxTilesX - 90)
                            continue;
                        int oy = ComputeSurfaceFloorY(ox, CitadelWidth);
                        int boxY0 = oy - CitadelHeight;
                        if (!IsBoxSafeForNearBaseStructure(ox, boxY0, CitadelWidth, CitadelHeight + 1, deltaPasses[p]))
                            continue;
                        originX = ox;
                        originY = oy;
                        return true;
                    }
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateAincradCitadelBlueprint(int ox, int oy)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(2200);
            int stone = TileID.GrayBrick;
            int slab = TileID.StoneSlab;
            int marble = TileID.MarbleBlock;
            int roof = TileID.RedDynastyShingles;

            // Phase 1: Clear footprint
            for (int dy = -CitadelHeight; dy <= 0; dy++)
            {
                for (int dx = 0; dx < CitadelWidth; dx++)
                {
                    if (Framing.GetTileSafely(ox + dx, oy + dy).HasTile)
                        list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Clearing", ox + dx, oy + dy, 0, 0, 0));
                }
            }

            // Phase 2: Deep stone citadel foundation pillars
            for (int dx = 0; dx < CitadelWidth; dx++)
            {
                if (dx != 0 && dx != 12 && dx != 26 && dx != 41 && dx != CitadelWidth - 1 && dx % 7 != 0)
                    continue;
                int fTile = (dx == 0 || dx == 12 || dx == 41 || dx == CitadelWidth - 1) ? slab : stone;
                for (int d = 1; d <= 14; d++)
                {
                    int fy = oy + d;
                    if (fy >= Main.maxTilesY - 50) break;
                    Tile ft = Framing.GetTileSafely(ox + dx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Foundation", ox + dx, fy, fTile, 0, 0));
                }
            }

            // Phase 3: Ground Floor — Grand Open 28x9 Marble Magic Storage & Crafting Vault (dx = 13..40) + Guard Wings!
            for (int dx = 0; dx < CitadelWidth; dx++)
            {
                int floorTile = (dx >= 12 && dx <= 41) ? ((dx % 4 == 0) ? slab : marble) : stone;
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Vault Floor", ox + dx, oy, floorTile, 0, 0));
            }

            // Outer castle walls (Tall Gate 5-tile open entrances at dy=-5..-1 on West dx=1 & East dx=52!)
            for (int dy = -6; dy >= -17; dy--)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Castle Walls", ox + 1, oy + dy, stone, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Castle Walls", ox + CitadelWidth - 2, oy + dy, stone, 0, 0));
            }
            // Twin outer stone buttress columns
            for (int dy = -1; dy >= -16; dy--)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buttresses", ox + 0, oy + dy, TileID.MarbleColumn, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Buttresses", ox + CitadelWidth - 1, oy + dy, TileID.MarbleColumn, 0, 0));
            }
            // Interior vault archway columns framing the dedicated Magic Storage Vault (dx = 12 & dx = 41, completely open beneath!)
            for (int dy = -9; dy <= -6; dy++)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Vault Arch", ox + 12, oy + dy, slab, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Vault Arch", ox + 41, oy + dy, slab, 0, 0));
            }

            // 2nd Floor Royal Mezzanine Deck (dy = -10, wide 5-tile staircases at dx=5..9 & dx=44..48 so ZERO AI ever snags!)
            for (int dx = 2; dx <= CitadelWidth - 3; dx++)
            {
                bool isStair = (dx >= 5 && dx <= 9) || (dx >= 44 && dx <= 48);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Mezzanine", ox + dx, oy - 10, isStair ? TileID.Platforms : slab, 0, 0));
            }

            // Central Citadel Roof (dy = -18..-22) + Twin Flanking Castle Watchtowers (dx = 0..12 & dx = 41..53 up to dy = -23!)
            for (int dx = 0; dx < CitadelWidth; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy - 18, slab, 0, 0));

            // Twin Watchtower spires on West (dx=1..11) and East (dx=42..52)
            for (int step = 0; step < 5; step++)
            {
                int dy = -19 - step;
                for (int dx = 1 + step; dx <= 11 - step; dx++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Watchtowers", ox + dx, oy + dy, roof, 0, 0));
                for (int dx = 42 + step; dx <= 52 - step; dx++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Watchtowers", ox + dx, oy + dy, roof, 0, 0));
            }
            // Central vaulted crest roof + stone battlements (dx = 13..40)
            for (int step = 0; step < 4; step++)
            {
                int dy = -19 - step;
                for (int dx = 13 + step * 2; dx <= 40 - step * 2; dx++)
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, (step == 0) ? stone : roof, 0, 0));
            }
            // Battlement merlons
            for (int dx = 13; dx <= 40; dx += 3)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Battlements", ox + dx, oy - 19, slab, 0, 0));

            // Phase 4: Grand Marble Vault Walls + Arched Glass Skylights + Medieval Timber Mezzanine Walls
            for (int dy = -9; dy <= -1; dy++)
            {
                for (int dx = 2; dx <= CitadelWidth - 3; dx++)
                {
                    bool inVault = dx >= 13 && dx <= 40;
                    bool isSkylight = inVault && (dy >= -8 && dy <= -5) && ((dx >= 17 && dx <= 21) || (dx >= 25 && dx <= 28) || (dx >= 32 && dx <= 36));
                    bool isSideWin = !inVault && (dy >= -6 && dy <= -4) && ((dx >= 5 && dx <= 8) || (dx >= 45 && dx <= 48));
                    int wt = (isSkylight || isSideWin) ? WallID.Glass : (inVault ? (dy == -1 ? WallID.StoneSlab : WallID.MarbleBlock) : (dy >= -2 ? WallID.StoneSlab : WallID.GrayBrick));
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wt, 0, 0));
                }
            }
            for (int dy = -17; dy <= -11; dy++)
            {
                for (int dx = 2; dx <= CitadelWidth - 3; dx++)
                {
                    bool isWin = (dy >= -15 && dy <= -13) && ((dx >= 6 && dx <= 9) || (dx >= 18 && dx <= 22) || (dx >= 31 && dx <= 35) || (dx >= 44 && dx <= 47));
                    int wt = isWin ? WallID.Glass : (dy == -11 ? WallID.Planked : WallID.GrayBrick);
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wt, 0, 0));
                }
            }

            // Phase 5: Tall Gates (walk right through!), Vault Lighting (Vault center left 100% OPEN for Magic Storage!), Council Hall Furniture!
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Gates", ox + 1, oy - 5, TileID.TallGateClosed, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Gates", ox + CitadelWidth - 2, oy - 5, TileID.TallGateClosed, 0, 1));

            // Hanging lanterns across the Storage Vault ceiling (high at dy=-9 so full 28x7 vault stays completely clear for Magic Storage!)
            int[] vaultLamps = new int[] { 7, 16, 23, 30, 37, 46 };
            for (int i = 0; i < vaultLamps.Length; i++)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + vaultLamps[i], oy - 9, TileID.HangingLanterns, 0, 1));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + vaultLamps[i], oy - 17, TileID.HangingLanterns, 0, 1));
            }

            // 2nd Floor SAO Council Hall: Stone Fireplace, Royal Banquet Tables, Chairs & Banners!
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Council Hall", ox + 25, oy - 12, TileID.Fireplace, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Council Hall", ox + 16, oy - 12, TileID.Tables, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Council Hall", ox + 15, oy - 12, TileID.Chairs, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Council Hall", ox + 19, oy - 12, TileID.Chairs, 0, -1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Council Hall", ox + 34, oy - 12, TileID.Tables, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Council Hall", ox + 33, oy - 12, TileID.Chairs, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Council Hall", ox + 37, oy - 12, TileID.Chairs, 0, -1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Decor", ox + 14, oy - 17, TileID.Banners, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Decor", ox + 39, oy - 17, TileID.Banners, 1, 1));

            // Sloped spire & roof trim
            for (int step = 0; step < 5; step++)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 1 + step, oy - 19 - step, 0, 0, 2));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 11 - step, oy - 19 - step, 0, 0, 1));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 42 + step, oy - 19 - step, 0, 0, 2));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 52 - step, oy - 19 - step, 0, 0, 1));
            }
            for (int step = 1; step < 4; step++)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 13 + step * 2, oy - 19 - step, 0, 0, 2));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 40 - step * 2, oy - 19 - step, 0, 0, 1));
            }

            return list;
        }

        // =========================================================================
        // 9D. SURFACE LANDSCAPING & CLUTTER CLEANUP CREW (STRAY ROPES, PLATFORMS & CRATERS!)
        // =========================================================================

        public bool QueueSurfaceCleanupAndLandscaping(Player owner, string assigneeName = "")
        {
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0 || arch == null)
                return false;
            if (!arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("surface_landscaping"))
                return false;

            int spawnX = Main.spawnTileX;
            int minX = Math.Max(80, spawnX - 380);
            int maxX = Math.Min(Main.maxTilesX - 80, spawnX + 380);

            var actions = new List<GuildArchitectSystem.BuildAction>(1400);

            // 1. Remove ALL stray surface ropes, orphaned short platforms (<=12t), and stray floating wood/dirt scraps!
            for (int x = minX; x <= maxX; x++)
            {
                if (hellevatorShaftX > 0 && Math.Abs(x - hellevatorShaftX) <= 5)
                    continue;
                int sy = WorldBiomeLocator.FindSurfaceY(x);
                int yTop = Math.Max(60, sy - 34);
                int yBot = Math.Min((int)Main.worldSurface + 18, sy + 16);

                for (int y = yTop; y <= yBot; y++)
                {
                    if (IsMagicStorageProtected(x, y, 8) || IsNearChestOrCraftingStation(x, y, 4, includeWorkBenches: true) || IsInsideProtectedGuildStructure(x, y, 3))
                        continue;

                    Tile t = Framing.GetTileSafely(x, y);
                    if (!t.HasTile)
                        continue;
                    if (t.WallType > 0 && Main.wallHouse[t.WallType])
                        continue;

                    int tt = t.TileType;
                    if (tt == TileID.Rope || tt == TileID.SilkRope || tt == TileID.VineRope || tt == TileID.WebRope)
                    {
                        // Skip ONLY the true Hellevator rope (20+ continuous vertical rope tiles descending underground)
                        int vertRun = 0;
                        for (int dy = 1; dy <= 22; dy++)
                        {
                            Tile b = Framing.GetTileSafely(x, y + dy);
                            if (b.HasTile && b.TileType == tt) vertRun++;
                        }
                        if (vertRun < 18)
                            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Clearing Stray Ropes", x, y, 0, 0, 0));
                    }
                    else if (tt == TileID.Platforms && y >= sy - 11)
                    {
                        // Clear orphaned 1..12 tile surface platform scraps (leaves wide Spawn Colosseum / Arena decks intact!)
                        int runLen = 1;
                        for (int dx = 1; dx <= 14 && Framing.GetTileSafely(x - dx, y).HasTile && Framing.GetTileSafely(x - dx, y).TileType == TileID.Platforms; dx++) runLen++;
                        for (int dx = 1; dx <= 14 && Framing.GetTileSafely(x + dx, y).HasTile && Framing.GetTileSafely(x + dx, y).TileType == TileID.Platforms; dx++) runLen++;
                        if (runLen <= 12)
                            actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Clearing Stray Platforms", x, y, 0, 0, 0));
                    }
                }
            }

            // 2. Smoothly fill WIDE random surface craters/holes (up to 22 tiles wide & 14 tiles deep!) using a 28-tile rolling rim!
            int[] surfProfile = new int[maxX - minX + 1];
            for (int x = minX; x <= maxX; x++)
                surfProfile[x - minX] = WorldBiomeLocator.FindSurfaceY(x) + 3;

            for (int x = minX + 14; x <= maxX - 14; x++)
            {
                if (hellevatorShaftX > 0 && Math.Abs(x - hellevatorShaftX) <= 6)
                    continue;
                int curGround = surfProfile[x - minX];
                // Find highest solid natural rim within 4..14 tiles to the LEFT and 4..14 tiles to the RIGHT
                int leftRim = curGround;
                for (int d = 4; d <= 14; d++)
                    if (surfProfile[x - d - minX] < leftRim) leftRim = surfProfile[x - d - minX];
                int rightRim = curGround;
                for (int d = 4; d <= 14; d++)
                    if (surfProfile[x + d - minX] < rightRim) rightRim = surfProfile[x + d - minX];

                int targetGround = Math.Max(leftRim, rightRim);
                int depth = curGround - targetGround;
                if (depth < 2 || depth > 14)
                    continue;

                // Ensure this column has a solid bottom within 16 tiles (so we NEVER plug a real Hellevator or deep natural cave shaft!)
                bool hasBottom = false;
                for (int y = targetGround + 1; y <= targetGround + 16; y++)
                {
                    Tile bt = Framing.GetTileSafely(x, y);
                    if (bt.HasTile && Main.tileSolid[bt.TileType] && !Main.tileSolidTop[bt.TileType])
                    {
                        hasBottom = true;
                        break;
                    }
                }
                if (!hasBottom)
                    continue;

                for (int y = curGround - 1; y >= targetGround; y--)
                {
                    if (IsMagicStorageProtected(x, y, 8) || IsNearChestOrCraftingStation(x, y, 4, includeWorkBenches: true) || IsInsideProtectedGuildStructure(x, y, 3))
                        continue;
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.HasTile || (t.WallType > 0 && Main.wallHouse[t.WallType]))
                        continue;
                    // Leave genuine wide lakes alone (>140 water across wide basin), but fill tiny 2..12 tile crater puddles!
                    if (t.LiquidAmount > 100 && t.LiquidType == LiquidID.Water && WorldBiomeLocator.CountLiquidPondTiles(x, y, LiquidID.Water, 150) >= 140)
                        continue;
                    int fillTile = (y == targetGround) ? TileID.Grass : TileID.Dirt;
                    actions.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Filling Craters & Flattening", x, y, fillTile, 0, 0));
                }
            }

            if (actions.Count < 4)
            {
                SurfaceCleanedUp = true;
                SurfaceCleanedUpV2 = true;
                SaveBaseJsonMirror();
                return false;
            }

            return arch.QueueExternalProject(
                owner,
                "surface_landscaping",
                "surface_landscaping",
                "Deep Surface Landscaping & Crater Cleanup",
                assigneeName,
                spawnX,
                WorldBiomeLocator.FindSurfaceY(spawnX),
                actions,
                null,
                (pOwner, builderName) =>
                {
                    SurfaceCleanedUp = true;
                    SurfaceCleanedUpV2 = true;
                    SaveBaseJsonMirror();
                    if (ShowChatUpdates())
                        Main.NewText("[Landscaper] " + builderName + " cleared stray ropes/platforms and smoothly filled surface craters around Home Base!", RenovatorChatColor);
                });
        }

        // =========================================================================
        // 9B. GRAND MARBLE BOSS RELIC & TROPHY HALL + LIVE MAGIC STORAGE AUTO-CURATOR
        // =========================================================================

        public bool QueueBuildTrophyHall(Player owner, string assigneeName = "")
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch == null || !arch.CanAcceptMoreProjects || arch.HasActiveProjectWithId("grand_trophy_hall"))
                return false;

            if (!TryFindTrophyHallSite(out int ox, out int oy))
                return false;

            List<GuildArchitectSystem.BuildAction> actions = GenerateTrophyHallBlueprint(ox, oy);
            if (actions.Count == 0)
                return false;

            string preferredBuilder = !string.IsNullOrWhiteSpace(assigneeName) ? assigneeName : "Lisbeth";
            bool queued = arch.QueueExternalProject(
                owner,
                "grand_trophy_hall",
                "base_renovation",
                "Grand Boss Relic & Trophy Hall",
                preferredBuilder,
                ox,
                oy,
                actions,
                null,
                (o, who) =>
                {
                    TrophyHallBuilt = true;
                    SaveBaseJsonMirror();
                    trophyHallMinX = ox;
                    trophyHallMaxX = ox + TrophyHallWidth - 1;
                    trophyHallMinY = oy - TrophyHallHeight;
                    trophyHallMaxY = oy;
                    int mounted = CurateTrophyHallFromStorage(o);
                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Museum] " + who + " completed the Grand Boss Relic & Trophy Hall" +
                            (mounted > 0 ? (" and mounted " + mounted + " Boss Relics/Trophies from Magic Storage!") : "!"),
                            RenovatorChatColor);
                    }
                    GuildPhotographerSystem.Instance?.OnBuildCompleted("Grand Boss Relic & Trophy Hall", ox, oy);
                });

            if (queued)
            {
                trophyHallMinX = ox;
                trophyHallMaxX = ox + TrophyHallWidth - 1;
                trophyHallMinY = oy - TrophyHallHeight;
                trophyHallMaxY = oy;
            }
            return queued;
        }

        private bool TryFindTrophyHallSite(out int originX, out int originY)
        {
            originX = 0;
            originY = 0;
            int spawnX = Main.spawnTileX;
            int[] deltaPasses = new int[] { 12, 22, -1 };

            for (int p = 0; p < deltaPasses.Length; p++)
            {
                for (int dist = 32; dist <= 240; dist += 6)
                {
                    for (int dir = -1; dir <= 1; dir += 2)
                    {
                        int ox = spawnX + dir * dist - TrophyHallWidth / 2;
                        if (ox < 80 || ox + TrophyHallWidth >= Main.maxTilesX - 80)
                            continue;
                        int oy = ComputeSurfaceFloorY(ox, TrophyHallWidth);
                        int boxY0 = oy - TrophyHallHeight;
                        if (!IsBoxSafeForNearBaseStructure(ox, boxY0, TrophyHallWidth, TrophyHallHeight + 1, deltaPasses[p]))
                            continue;
                        originX = ox;
                        originY = oy;
                        return true;
                    }
                }
            }
            return false;
        }

        private static List<GuildArchitectSystem.BuildAction> GenerateTrophyHallBlueprint(int ox, int oy)
        {
            var list = new List<GuildArchitectSystem.BuildAction>(1200);
            int marble = TileID.MarbleBlock;
            int brick = TileID.GrayBrick;

            // Phase 1: Clear build area
            for (int dy = -TrophyHallHeight; dy <= 0; dy++)
            {
                for (int dx = 0; dx < TrophyHallWidth; dx++)
                {
                    if (Framing.GetTileSafely(ox + dx, oy + dy).HasTile)
                        list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.ClearTile, "Clearing", ox + dx, oy + dy, 0, 0, 0));
                }
            }

            // Phase 2: Marble & Stone Brick foundation piers
            for (int dx = 0; dx < TrophyHallWidth; dx++)
            {
                if (dx != 0 && dx != 14 && dx != 29 && dx != TrophyHallWidth - 1 && dx % 6 != 0)
                    continue;
                int fTile = (dx == 0 || dx == TrophyHallWidth - 1 || dx == 14 || dx == 29) ? brick : TileID.MarbleColumn;
                for (int d = 1; d <= 10; d++)
                {
                    int fy = oy + d;
                    if (fy >= Main.maxTilesY - 50) break;
                    Tile ft = Framing.GetTileSafely(ox + dx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Foundation", ox + dx, fy, fTile, 0, 0));
                }
            }

            // Phase 3: Grand 2-Gallery Marble Frame (Ground Relic Promenade + 2nd-Floor Trophy Gallery!)
            for (int dx = 0; dx < TrophyHallWidth; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + dx, oy, (dx % 4 == 0) ? brick : marble, 0, 0));

            // Side walls (TallGate 5-tile open entrances on West & East at dy = -5..-1; solid at dy = -6..-13)
            for (int dy = -6; dy >= -13; dy--)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + 1, oy + dy, marble, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + TrophyHallWidth - 2, oy + dy, marble, 0, 0));
            }
            // Decorative outer colonnade pillars
            for (int dy = -1; dy >= -12; dy--)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Colonnade", ox + 0, oy + dy, TileID.MarbleColumn, 0, 0));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Colonnade", ox + TrophyHallWidth - 1, oy + dy, TileID.MarbleColumn, 0, 0));
            }

            // 2nd Floor Relic Promenade Deck (dy = -7, platform stairs at dx = 3..5 & 38..40, solid Marble display deck across center!)
            for (int dx = 2; dx <= TrophyHallWidth - 3; dx++)
            {
                bool isStair = (dx >= 3 && dx <= 5) || (dx >= TrophyHallWidth - 6 && dx <= TrophyHallWidth - 4);
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Frame", ox + dx, oy - 7, isStair ? TileID.Platforms : marble, 0, 0));
            }

            // Grand Vaulted Roof & Pediment (dy = -14..-16)
            for (int dx = 0; dx < TrophyHallWidth; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy - 14, brick, 0, 0));
            for (int dx = 2; dx <= TrophyHallWidth - 3; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy - 15, marble, 0, 0));
            for (int dx = 6; dx <= TrophyHallWidth - 7; dx++)
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceTile, "Roof", ox + dx, oy - 16, brick, 0, 0));

            // Phase 4: Marble Walls + Arched Glass Skylights
            for (int dy = -13; dy <= -1; dy++)
            {
                for (int dx = 2; dx <= TrophyHallWidth - 3; dx++)
                {
                    bool isSkylight = (dy >= -12 && dy <= -10) && ((dx >= 8 && dx <= 12) || (dx >= 19 && dx <= 24) || (dx >= 31 && dx <= 35));
                    bool isBaseTrim = (dy == -1 || dy == -8);
                    int wType = isSkylight ? WallID.Glass : (isBaseTrim ? WallID.StoneSlab : WallID.MarbleBlock);
                    list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }

            // Phase 5: Tall Gates, Hanging Chandeliers/Lanterns & Royal Banners
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Gates", ox + 1, oy - 5, TileID.TallGateClosed, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Gates", ox + TrophyHallWidth - 2, oy - 5, TileID.TallGateClosed, 0, 1));

            int[] lampCols = new int[] { 7, 15, 22, 29, 36 };
            for (int i = 0; i < lampCols.Length; i++)
            {
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + lampCols[i], oy - 6, TileID.HangingLanterns, 0, 1));
                list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Lighting", ox + lampCols[i], oy - 13, TileID.HangingLanterns, 0, 1));
            }
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Decor", ox + 4, oy - 13, TileID.Banners, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.PlaceObject, "Decor", ox + TrophyHallWidth - 5, oy - 13, TileID.Banners, 1, 1));

            // Sloped pediment corners
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 0, oy - 14, 0, 0, 2));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + TrophyHallWidth - 1, oy - 14, 0, 0, 1));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + 2, oy - 15, 0, 0, 2));
            list.Add(GuildArchitectSystem.MakeAction(GuildArchitectSystem.BuildOp.SlopeTile, "Roof Trim", ox + TrophyHallWidth - 3, oy - 15, 0, 0, 1));

            return list;
        }

        public int CurateTrophyHallFromStorage(Player owner)
        {
            if (owner == null || !owner.active || !TrophyHallBuilt || trophyHallMaxX <= trophyHallMinX)
                return 0;

            int mounted = 0;
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                    return 0;

                var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                if (counts == null || counts.Count == 0)
                    return 0;

                int ox = trophyHallMinX;
                int oy = trophyHallMaxY;

                // Scan already-mounted (TileType, FrameKey) signatures inside the Trophy Hall so we never mount duplicates!
                var existingRelics = new HashSet<long>();
                for (int x = ox + 2; x <= trophyHallMaxX - 2; x++)
                {
                    for (int y = oy - TrophyHallHeight + 1; y <= oy - 1; y++)
                    {
                        Tile t = Framing.GetTileSafely(x, y);
                        if (!t.HasTile) continue;
                        if (t.TileType == TileID.MasterTrophyBase || t.TileType == TileID.Painting3X3 ||
                            (Main.tileFrameImportant[t.TileType] && t.TileType >= TileID.Count))
                        {
                            long sig = ((long)t.TileType << 32) | (uint)(t.TileFrameX / 54);
                            existingRelics.Add(sig);
                        }
                    }
                }

                // Collect candidate Boss Relics (floor pedestals) & Boss Trophies (wall mounts) in Magic Storage
                var relics = new List<Item>();
                var trophies = new List<Item>();
                foreach (var kv in counts)
                {
                    if (kv.Value <= 0 || !ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || sample.IsAir)
                        continue;
                    if (sample.createTile < 0 || sample.accessory || sample.damage > 0 || sample.defense > 0)
                        continue;
                    string nm = sample.Name ?? "";
                    bool isRelic = sample.createTile == TileID.MasterTrophyBase ||
                                   (nm.IndexOf("Relic", StringComparison.OrdinalIgnoreCase) >= 0 && sample.createTile != TileID.Painting3X3);
                    bool isTrophy = !isRelic && (sample.createTile == TileID.Painting3X3 || nm.IndexOf("Trophy", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (isRelic) relics.Add(sample);
                    else if (isTrophy) trophies.Add(sample);
                }

                // 1. Place Master / Infernum Boss Relics along Ground Promenade (oy - 1) & 2nd Floor (oy - 8), spaced every 4 tiles!
                int[] relicFloors = new int[] { oy - 1, oy - 8 };
                for (int ri = 0; ri < relics.Count && mounted < 6; ri++)
                {
                    Item sample = relics[ri];
                    long sig = ((long)sample.createTile << 32) | (uint)Math.Max(0, sample.placeStyle);
                    if (existingRelics.Contains(sig))
                        continue;

                    bool placedOne = false;
                    for (int fi = 0; fi < relicFloors.Length && !placedOne; fi++)
                    {
                        int fy = relicFloors[fi];
                        for (int dx = 7; dx <= TrophyHallWidth - 9; dx += 4)
                        {
                            int rx = ox + dx;
                            if (!IsAreaFreeForMuseumPiece(rx - 1, fy - 3, 3, 4))
                                continue;

                            Item taken = MagicStorageBridge.WithdrawExact(heart, sample.type, 1, preferUnprefixed: true);
                            if (taken == null || taken.IsAir)
                                break;

                            bool ok = WorldGen.PlaceObject(rx, fy, taken.createTile, true, taken.placeStyle);
                            if (ok)
                            {
                                existingRelics.Add(sig);
                                mounted++;
                                placedOne = true;
                                break;
                            }
                            else
                            {
                                MagicStorageBridge.DepositOrDrop(heart, taken, owner);
                            }
                        }
                    }
                }

                // 2. Mount Boss Trophies (3x3 wall plaques) along back Marble wall at oy - 4 & oy - 11!
                int[] trophyRows = new int[] { oy - 4, oy - 11 };
                for (int ti = 0; ti < trophies.Count && mounted < 10; ti++)
                {
                    Item sample = trophies[ti];
                    long sig = ((long)sample.createTile << 32) | (uint)Math.Max(0, sample.placeStyle);
                    if (existingRelics.Contains(sig))
                        continue;

                    bool placedOne = false;
                    for (int fi = 0; fi < trophyRows.Length && !placedOne; fi++)
                    {
                        int ty = trophyRows[fi];
                        for (int dx = 7; dx <= TrophyHallWidth - 9; dx += 4)
                        {
                            int tx = ox + dx;
                            if (!IsAreaFreeForMuseumPiece(tx - 1, ty - 1, 3, 3))
                                continue;

                            Item taken = MagicStorageBridge.WithdrawExact(heart, sample.type, 1, preferUnprefixed: true);
                            if (taken == null || taken.IsAir)
                                break;

                            bool ok = WorldGen.PlaceObject(tx, ty, taken.createTile, true, taken.placeStyle);
                            if (ok)
                            {
                                existingRelics.Add(sig);
                                mounted++;
                                placedOne = true;
                                break;
                            }
                            else
                            {
                                MagicStorageBridge.DepositOrDrop(heart, taken, owner);
                            }
                        }
                    }
                }

                if (mounted > 0)
                {
                    if (ShowChatUpdates())
                        Main.NewText("[Museum] Mounted " + mounted + " new Boss Relics/Trophies in the Grand Trophy Hall!", RenovatorChatColor);
                    GuildPhotographerSystem.Instance?.RequestPhotoAt(ox + TrophyHallWidth / 2, oy - 7, "TrophyHall", "Mounted " + mounted + " New Relics", manual: false);
                }
            }
            catch { }

            return mounted;
        }

        private static bool IsAreaFreeForMuseumPiece(int x0, int y0, int w, int h)
        {
            for (int x = x0; x < x0 + w; x++)
            {
                for (int y = y0; y < y0 + h; y++)
                {
                    if (!WorldGen.InWorld(x, y, 40))
                        return false;
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.HasTile)
                        return false;
                }
            }
            return true;
        }
        // =========================================================================

        private bool IsProjectOnCooldown(string key)
        {
            return projectFailCooldownUntil.TryGetValue(key, out uint until) && Main.GameUpdateCount < until;
        }

        private void SetProjectCooldown(string key)
        {
            projectFailCooldownUntil[key] = Main.GameUpdateCount + FailedBuildCooldownTicks;
        }

        private static int ComputeSurfaceFloorY(int ox, int width)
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

        private static void WithdrawBuff(TileEntity heart, Dictionary<int, int> counts, int itemId, int maxQty, Dictionary<int, int> reserved)
        {
            if (counts.TryGetValue(itemId, out int avail) && avail > 0)
            {
                Item w = MagicStorageBridge.WithdrawExact(heart, itemId, Math.Min(avail, maxQty), preferUnprefixed: true);
                if (w != null && !w.IsAir && w.stack > 0)
                    reserved[itemId] = w.stack;
            }
        }

        private bool TryFindSafeGrassSpot(int centerX, int radius, out int grassX, out int grassY)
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
                        if (IsMagicStorageProtected(tx, gy, MagicStorageShieldRadius) ||
                            IsNearChestOrCraftingStation(tx, gy, StationAndChestShieldRadius, includeWorkBenches: true))
                        {
                            continue;
                        }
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

        private static bool ShowChatUpdates()
        {
            var cfg = GuildAIConfig.Instance;
            return cfg == null || cfg.ShowGuildChatUpdates;
        }
    }
}
