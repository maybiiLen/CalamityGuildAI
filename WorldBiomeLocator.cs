using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    public static class WorldBiomeLocator
    {
        private static readonly Dictionary<string, List<Point>> BiomeAnchors = new Dictionary<string, List<Point>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<Point>> TownAnchors = new Dictionary<string, List<Point>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Point> CachedPondDocks = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Point> CachedPondWaters = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        private static bool scanned;
        private static bool scannedHardmode;
        private static int hardmodeRescanCountdown;
        public static bool SulphurousSideIsEast { get; private set; }
        public static bool SulphurousSideDetected { get; private set; }

        private static int tileNavystone = -1;
        private static int tileEutrophicSand = -1;
        private static int tileSeaPrism = -1;
        private static int tileAerialite = -1;
        private static int tileCryonic = -1;
        private static int tileAstralDirt = -1;
        private static int tileAstralStone = -1;
        private static int tileAstralGrass = -1;
        private static int tileAbyssGravel = -1;
        private static int tileVoidstone = -1;
        private static int tileSulphurousSand = -1;
        private static int tileBrimstoneSlag = -1;

        public static void Reset()
        {
            scanned = false;
            scannedHardmode = false;
            hardmodeRescanCountdown = 0;
            SulphurousSideDetected = false;
            BiomeAnchors.Clear();
            TownAnchors.Clear();
            CachedPondDocks.Clear();
            CachedPondWaters.Clear();
        }

        public static bool IsSulphurousTile(int tileType)
        {
            return (tileSulphurousSand >= 0 && tileType == tileSulphurousSand) ||
                   (tileAbyssGravel >= 0 && tileType == tileAbyssGravel) ||
                   (tileVoidstone >= 0 && tileType == tileVoidstone);
        }

        public static bool IsSulphurousOceanCoord(int tx)
        {
            EnsureScanned();
            if (!SulphurousSideDetected)
                return false;
            return SulphurousSideIsEast ? (tx > Main.maxTilesX - 500) : (tx < 500);
        }

        public static void ForceRescan()
        {
            Reset();
            EnsureScanned();
        }

        public static void TickHardmodeWatch()
        {
            if (scanned && !scannedHardmode && Main.hardMode)
            {
                // Delay 120 ticks (~2s) after WoF kill so Calamity's Hallow + Astral Infection finish generating!
                if (hardmodeRescanCountdown == 0)
                    hardmodeRescanCountdown = 120;
                else if (--hardmodeRescanCountdown == 0)
                    ForceRescan();
            }
        }

        // Uniform reservoir sampling prevents West-edge bias on Large (8400x2400) worlds!
        private static void AddReservoir(List<Point> list, ref int seen, int cap, Point pt)
        {
            seen++;
            if (list.Count < cap)
                list.Add(pt);
            else
            {
                int slot = Main.rand.Next(seen);
                if (slot < cap)
                    list[slot] = pt;
            }
        }

        public static void EnsureScanned()
        {
            if (scanned)
                return;

            scanned = true;
            scannedHardmode = Main.hardMode;
            BiomeAnchors.Clear();
            ResolveModTiles();

            int maxX = Main.maxTilesX;
            int maxY = Main.maxTilesY;
            int surfY = (int)Main.worldSurface;
            int rockY = (int)Main.rockLayer;
            int hellTop = maxY - 210;

            var sky = new List<Point>(); int sSky = 0;
            var jungle = new List<Point>(); int sJungle = 0;
            var hmJungle = new List<Point>(); int sHmJungle = 0;
            var sunken = new List<Point>(); int sSunken = 0;
            var evil = new List<Point>(); int sEvil = 0;
            var dungeon = new List<Point>(); int sDungeon = 0;
            var snow = new List<Point>(); int sSnow = 0;
            var hallow = new List<Point>(); int sHallow = 0;
            var abyss = new List<Point>(); int sAbyss = 0;
            var astral = new List<Point>(); int sAstral = 0;
            var hell = new List<Point>(); int sHell = 0;
            var caverns = new List<Point>(); int sCaverns = 0;
            var endgame = new List<Point>(); int sEndgame = 0;
            var spiders = new List<Point>(); int sSpiders = 0;
            var ugDesert = new List<Point>(); int sUgDesert = 0;
            var surfJungle = new List<Point>(); int sSurfJungle = 0;

            for (int x = 100; x < maxX - 100; x += 18)
            {
                int skyLimit = Math.Max(120, (int)(surfY * 0.48f));
                for (int y = 60; y < skyLimit; y += 10)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    if (!t.HasTile) continue;
                    int tt = t.TileType;
                    if (tt == TileID.Cloud || tt == TileID.RainCloud || tt == TileID.Sunplate ||
                        (tileAerialite >= 0 && tt == tileAerialite))
                    {
                        if (TryFindNearbyAir(x, y - 6, 14, out Point spot))
                            AddReservoir(sky, ref sSky, 80, spot);
                        break;
                    }
                }

                for (int y = Math.Max(120, (int)(surfY * 0.45f)); y < maxY - 60; y += 14)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.WallType == WallID.SpiderUnsafe)
                    {
                        if (TryFindNearbyAir(x, y, 8, out Point spSpot))
                            AddReservoir(spiders, ref sSpiders, 120, spSpot);
                    }

                    if (!t.HasTile) continue;
                    int tt = t.TileType;

                    if (y > surfY + 10 && y < hellTop - 60 && (tt == TileID.Sandstone || tt == TileID.HardenedSand))
                    {
                        if (TryFindNearbyAir(x, y, 10, out Point dSpot))
                            AddReservoir(ugDesert, ref sUgDesert, 140, dSpot);
                    }
                    else if (y <= surfY + 12 && tt == TileID.JungleGrass)
                    {
                        int syJ = FindSurfaceY(x);
                        AddReservoir(surfJungle, ref sSurfJungle, 100, new Point(x, syJ));
                    }

                    if (y >= hellTop)
                    {
                        if (tt == TileID.Ash || tt == TileID.Hellstone || tt == TileID.ObsidianBrick ||
                            (tileBrimstoneSlag >= 0 && tt == tileBrimstoneSlag))
                        {
                            if (TryFindSafeHellAir(x, y - 4, out Point hspot))
                            {
                                AddReservoir(hell, ref sHell, 160, hspot);
                                if (tileBrimstoneSlag >= 0 && tt == tileBrimstoneSlag)
                                    AddReservoir(endgame, ref sEndgame, 100, hspot);
                            }
                            break;
                        }
                        continue;
                    }

                    if ((tileNavystone >= 0 && tt == tileNavystone) ||
                        (tileEutrophicSand >= 0 && tt == tileEutrophicSand) ||
                        (tileSeaPrism >= 0 && tt == tileSeaPrism))
                    {
                        AddReservoir(sunken, ref sSunken, 160, new Point(x, y));
                    }
                    else if ((tileAbyssGravel >= 0 && tt == tileAbyssGravel) ||
                             (tileVoidstone >= 0 && tt == tileVoidstone) ||
                             (tileSulphurousSand >= 0 && tt == tileSulphurousSand))
                    {
                        AddReservoir(abyss, ref sAbyss, 140, new Point(x, y));
                    }
                    else if ((tileAstralDirt >= 0 && tt == tileAstralDirt) ||
                             (tileAstralStone >= 0 && tt == tileAstralStone) ||
                             (tileAstralGrass >= 0 && tt == tileAstralGrass))
                    {
                        AddReservoir(astral, ref sAstral, 140, new Point(x, y));
                    }
                    else if (tt == TileID.JungleGrass || tt == TileID.Hive || tt == TileID.Chlorophyte)
                    {
                        if (y > surfY) AddReservoir(jungle, ref sJungle, 180, new Point(x, y));
                        if (y > rockY) AddReservoir(hmJungle, ref sHmJungle, 160, new Point(x, y));
                    }
                    else if (tt == TileID.CorruptGrass || tt == TileID.Ebonstone || tt == TileID.CrimsonGrass || tt == TileID.Crimstone)
                    {
                        AddReservoir(evil, ref sEvil, 180, new Point(x, y));
                    }
                    else if (tt == TileID.BlueDungeonBrick || tt == TileID.GreenDungeonBrick || tt == TileID.PinkDungeonBrick)
                    {
                        AddReservoir(dungeon, ref sDungeon, 140, new Point(x, y));
                    }
                    else if (tt == TileID.HallowedGrass || tt == TileID.Pearlstone || tt == TileID.Pearlsand)
                    {
                        AddReservoir(hallow, ref sHallow, 180, new Point(x, y));
                    }
                    else if (tt == TileID.SnowBlock || tt == TileID.IceBlock || (tileCryonic >= 0 && tt == tileCryonic))
                    {
                        if (y > surfY - 20) AddReservoir(snow, ref sSnow, 160, new Point(x, y));
                    }
                    else if (y > rockY + 60 && y < hellTop - 80 && (x % 72 < 18))
                    {
                        AddReservoir(caverns, ref sCaverns, 180, new Point(x, y));
                    }
                }
            }

            if (dungeon.Count == 0 && Main.dungeonX > 60 && Main.dungeonX < maxX - 60)
                dungeon.Add(new Point(Main.dungeonX, Math.Clamp(Main.dungeonY, 100, maxY - 200)));

            if (endgame.Count < 20)
            {
                endgame.AddRange(hell);
                endgame.AddRange(hmJungle);
                endgame.AddRange(abyss);
            }

            BiomeAnchors["sky_aerialite"] = sky;
            BiomeAnchors["jungle_hunt"] = jungle;
            BiomeAnchors["hardmode_jungle"] = hmJungle.Count > 0 ? hmJungle : jungle;
            BiomeAnchors["sunken_sea"] = sunken;
            BiomeAnchors["evil_cavern"] = evil;
            BiomeAnchors["dungeon_raid"] = dungeon;
            BiomeAnchors["cryonic_snow"] = snow;
            BiomeAnchors["hallow_farm"] = hallow.Count > 0 ? hallow : caverns;
            BiomeAnchors["abyss_dive"] = abyss;
            BiomeAnchors["astral_infection"] = astral.Count > 0 ? astral : snow;
            BiomeAnchors["underworld_hellstone"] = hell;
            BiomeAnchors["hardmode_ores"] = caverns;
            BiomeAnchors["post_ml_farm"] = endgame;
            BiomeAnchors["spider_caves"] = spiders;
            BiomeAnchors["underground_desert"] = ugDesert;
            BiomeAnchors["surface_jungle"] = surfJungle;

            ScanTownAnchors(maxX, maxY, surfY, rockY, hellTop);
            if (TownAnchors.TryGetValue("Ocean", out List<Point> ocPts) && ocPts != null)
                BiomeAnchors["vanilla_ocean"] = new List<Point>(ocPts);
        }

        public static bool TryGetBiomeAnchors(string key, out List<Point> anchors)
        {
            EnsureScanned();
            if (!string.IsNullOrEmpty(key) && BiomeAnchors.TryGetValue(key, out anchors) && anchors != null && anchors.Count > 0)
                return true;
            anchors = null;
            return false;
        }

        private static void ScanTownAnchors(int maxX, int maxY, int surfY, int rockY, int hellTop)
        {
            TownAnchors.Clear();
            int sulphWest = 0, sulphEast = 0;
            for (int x = 60; x < 420; x += 10)
            {
                int sy = FindSurfaceY(x);
                for (int dy = 0; dy < 40; dy += 4)
                {
                    Tile t = Framing.GetTileSafely(x, Math.Min(maxY - 50, sy + dy));
                    if (t.HasTile && IsSulphurousTile(t.TileType)) sulphWest++;
                }
            }
            for (int x = maxX - 420; x < maxX - 60; x += 10)
            {
                int sy = FindSurfaceY(x);
                for (int dy = 0; dy < 40; dy += 4)
                {
                    Tile t = Framing.GetTileSafely(x, Math.Min(maxY - 50, sy + dy));
                    if (t.HasTile && IsSulphurousTile(t.TileType)) sulphEast++;
                }
            }
            SulphurousSideDetected = (sulphWest + sulphEast) > 0;
            SulphurousSideIsEast = sulphEast > sulphWest;

            var tForest = new List<Point>();
            var tSnow = new List<Point>();
            var tJungle = new List<Point>();
            var tDesert = new List<Point>();
            var tOcean = new List<Point>();
            var tCavern = new List<Point>();
            var tHallow = new List<Point>();
            var tMushroom = new List<Point>();

            // Surface biome town candidates (step 24 tiles across world)
            for (int x = 140; x < maxX - 140; x += 24)
            {
                int sy = FindSurfaceY(x);
                if (sy < 65 || sy > surfY + 40) continue;

                // Pure Vanilla Ocean (strictly opposite Sulphurous Sea!)
                bool inOceanBand = x < 370 || x > maxX - 370;
                if (inOceanBand)
                {
                    if (!IsSulphurousOceanCoord(x))
                        tOcean.Add(new Point(x, sy));
                    continue;
                }

                int grass = 0, snowC = 0, jungleC = 0, desertC = 0, hallowC = 0, evilC = 0, shroomC = 0;
                for (int dx = -16; dx <= 16; dx += 4)
                {
                    for (int dy = -6; dy <= 16; dy += 3)
                    {
                        Tile t = Framing.GetTileSafely(x + dx, Math.Clamp(sy + dy, 45, maxY - 50));
                        if (!t.HasTile) continue;
                        int tt = t.TileType;
                        if (TileID.Sets.Corrupt[tt] || TileID.Sets.Crimson[tt] || IsSulphurousTile(tt)) evilC++;
                        else if (tt == TileID.SnowBlock || tt == TileID.IceBlock) snowC++;
                        else if (tt == TileID.JungleGrass) jungleC++;
                        else if (tt == TileID.HallowedGrass || tt == TileID.Pearlsand || tt == TileID.Pearlstone) hallowC++;
                        else if (tt == TileID.MushroomGrass) shroomC++;
                        else if (tt == TileID.Sand || tt == TileID.HardenedSand || tt == TileID.Sandstone) desertC++;
                        else if (tt == TileID.Grass || tt == TileID.Dirt) grass++;
                    }
                }

                if (evilC > 0) continue;
                if (shroomC >= 6) tMushroom.Add(new Point(x, sy));
                else if (hallowC >= 6) tHallow.Add(new Point(x, sy));
                else if (jungleC >= 6) tJungle.Add(new Point(x, sy));
                else if (snowC >= 10) tSnow.Add(new Point(x, sy));
                else if (desertC >= 14) tDesert.Add(new Point(x, sy));
                else if (grass >= 10 && Math.Abs(x - Main.spawnTileX) >= 140) tForest.Add(new Point(x, sy));
            }

            // Cavern & Underground Mushroom town candidates
            int cavMinY = Math.Max(rockY + 25, surfY + 120);
            int cavMaxY = Math.Min(hellTop - 90, rockY + 550);
            for (int x = 350; x < maxX - 350; x += 24)
            {
                for (int y = cavMinY; y < cavMaxY; y += 24)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.HasTile && t.TileType == TileID.MushroomGrass)
                    {
                        if (TryFindNearbyAir(x, y - 4, 14, out Point mAir) && tMushroom.Count < 80)
                            tMushroom.Add(mAir);
                        continue;
                    }
                    if (x % 48 != 0 || y % 36 != 0)
                        continue;
                    if (!t.HasTile && t.LiquidAmount == 0 && (t.WallType == 0 || !Main.wallDungeon[t.WallType]))
                    {
                        // Confirm pure stone/dirt cavern (no snow/jungle/evil/sunken/desert nearby)
                        bool pure = true;
                        int stoneCount = 0;
                        for (int dx = -18; dx <= 18 && pure; dx += 6)
                        {
                            for (int dy = -12; dy <= 12 && pure; dy += 6)
                            {
                                Tile s = Framing.GetTileSafely(x + dx, y + dy);
                                if (s.WallType > 0 && Main.wallDungeon[s.WallType]) { pure = false; break; }
                                if (!s.HasTile) continue;
                                int tt = s.TileType;
                                if (TileID.Sets.Corrupt[tt] || TileID.Sets.Crimson[tt] || tt == TileID.SnowBlock || tt == TileID.IceBlock ||
                                    tt == TileID.JungleGrass || tt == TileID.Sandstone || tt == TileID.HardenedSand || tt == TileID.MushroomGrass ||
                                    (tileNavystone >= 0 && tt == tileNavystone) || IsSulphurousTile(tt))
                                {
                                    pure = false;
                                    break;
                                }
                                if (tt == TileID.Stone || tt == TileID.Dirt) stoneCount++;
                            }
                        }
                        if (pure && stoneCount >= 8 && tCavern.Count < 80)
                            tCavern.Add(new Point(x, y));
                    }
                }
            }

            TownAnchors["Forest"] = tForest;
            TownAnchors["Snow"] = tSnow;
            TownAnchors["Jungle"] = tJungle;
            TownAnchors["Desert"] = tDesert;
            TownAnchors["Ocean"] = tOcean;
            TownAnchors["Cavern"] = tCavern;
            TownAnchors["Hallow"] = tHallow;
            TownAnchors["Mushroom"] = tMushroom;
        }

        public static List<Point> GetTownCandidates(string biomeKey)
        {
            EnsureScanned();
            if (!string.IsNullOrEmpty(biomeKey) && TownAnchors.TryGetValue(biomeKey, out List<Point> list))
                return list;
            return new List<Point>();
        }

        // Fast authentic Terraria-style liquid pond flood-count (counts contiguous liquid tiles reachable beneath surface columns up to cap)
        public static int CountLiquidPondTiles(int startX, int startY, int liquidType, int maxCount = 350)
        {
            if (startX < 40 || startX >= Main.maxTilesX - 40 || startY < 40 || startY >= Main.maxTilesY - 40)
                return 0;
            Tile st = Framing.GetTileSafely(startX, startY);
            if (st.HasTile || st.LiquidAmount < 64 || st.LiquidType != liquidType)
                return 0;

            var visited = new HashSet<int>();
            var queue = new Queue<Point>();
            queue.Enqueue(new Point(startX, startY));
            visited.Add((startX << 14) | startY);
            int count = 0;

            while (queue.Count > 0 && count < maxCount)
            {
                Point p = queue.Dequeue();
                count++;
                int[] dxs = new int[] { -1, 1, 0, 0 };
                int[] dys = new int[] { 0, 0, 1, -1 };
                for (int k = 0; k < 4; k++)
                {
                    int nx = p.X + dxs[k];
                    int ny = p.Y + dys[k];
                    if (nx < 40 || nx >= Main.maxTilesX - 40 || ny < startY - 2 || ny >= Main.maxTilesY - 40)
                        continue;
                    if (Math.Abs(nx - startX) > 45 || Math.Abs(ny - startY) > 40)
                        continue;
                    int key = (nx << 14) | ny;
                    if (visited.Contains(key))
                        continue;
                    Tile nt = Framing.GetTileSafely(nx, ny);
                    if (!nt.HasTile && nt.LiquidAmount >= 64 && nt.LiquidType == liquidType)
                    {
                        visited.Add(key);
                        queue.Enqueue(new Point(nx, ny));
                    }
                }
            }
            return count;
        }

        public static bool TryFindFishingPond(string biomeKey, int liquidType, out Point dockTile, out Point waterTile, out int waterCount)
        {
            EnsureScanned();
            dockTile = Point.Zero;
            waterTile = Point.Zero;
            waterCount = 0;

            string cacheKey = (biomeKey ?? "Forest") + ":" + liquidType;
            if (CachedPondDocks.TryGetValue(cacheKey, out Point cDock) && CachedPondWaters.TryGetValue(cacheKey, out Point cWat))
            {
                int numW = CountLiquidPondTiles(cWat.X, cWat.Y, liquidType, 350);
                int minReq = liquidType == LiquidID.Honey ? 50 : 75;
                if (numW >= minReq)
                {
                    dockTile = cDock;
                    waterTile = cWat;
                    waterCount = numW;
                    return true;
                }
            }

            // Pick search regions matching biomeKey
            var seeds = new List<Point>();
            string bk = (biomeKey ?? "Forest").Trim().ToLowerInvariant();
            if (bk == "ocean") seeds.AddRange(GetTownCandidates("Ocean"));
            else if (bk == "snow") { seeds.AddRange(GetTownCandidates("Snow")); if (BiomeAnchors.TryGetValue("cryonic_snow", out var s)) seeds.AddRange(s); }
            else if (bk == "jungle") { seeds.AddRange(GetTownCandidates("Jungle")); if (BiomeAnchors.TryGetValue("jungle_hunt", out var s)) seeds.AddRange(s); }
            else if (bk == "desert" || bk == "oasis") seeds.AddRange(GetTownCandidates("Desert"));
            else if (bk == "sunken" || bk == "sunken_sea") { if (BiomeAnchors.TryGetValue("sunken_sea", out var s)) seeds.AddRange(s); }
            else if (bk == "crimson" || bk == "corrupt" || bk == "evil") { if (BiomeAnchors.TryGetValue("evil_cavern", out var s)) seeds.AddRange(s); }
            else if (bk == "hallow") { seeds.AddRange(GetTownCandidates("Hallow")); if (BiomeAnchors.TryGetValue("hallow_farm", out var s)) seeds.AddRange(s); }
            else if (bk == "cavern" || bk == "underground") { seeds.AddRange(GetTownCandidates("Cavern")); if (BiomeAnchors.TryGetValue("hardmode_ores", out var s)) seeds.AddRange(s); }
            else if (bk == "hell" || bk == "underworld" || bk == "lava") { if (BiomeAnchors.TryGetValue("underworld_hellstone", out var s)) seeds.AddRange(s); }
            else if (bk == "sky") { if (BiomeAnchors.TryGetValue("sky_aerialite", out var s)) seeds.AddRange(s); }
            else if (bk == "sulphurous" || bk == "abyss") { if (BiomeAnchors.TryGetValue("abyss_dive", out var s)) seeds.AddRange(s); }
            else seeds.AddRange(GetTownCandidates("Forest"));

            if (seeds.Count == 0)
            {
                for (int x = 300; x < Main.maxTilesX - 300; x += 250)
                    seeds.Add(new Point(x, FindSurfaceY(x)));
            }

            int bestScore = -1;
            int sampleLimit = Math.Min(seeds.Count, 24);
            for (int i = 0; i < sampleLimit; i++)
            {
                Point seed = seeds[(i * 7) % seeds.Count];
                for (int dx = -45; dx <= 45; dx += 5)
                {
                    int tx = Math.Clamp(seed.X + dx, 60, Main.maxTilesX - 60);
                    for (int dy = -20; dy <= 35; dy += 2)
                    {
                        int ty = Math.Clamp(seed.Y + dy, 50, Main.maxTilesY - 50);
                        Tile t = Framing.GetTileSafely(tx, ty);
                        if (t.HasTile || t.LiquidAmount < 128 || t.LiquidType != liquidType)
                            continue;
                        // Ensure this is the surface tile of the liquid (open air above)
                        Tile above = Framing.GetTileSafely(tx, ty - 1);
                        Tile above2 = Framing.GetTileSafely(tx, ty - 2);
                        if (above.HasTile || above.LiquidAmount > 40 || above2.HasTile)
                            continue;

                        int numW = CountLiquidPondTiles(tx, ty, liquidType, 350);
                        int minReq = liquidType == LiquidID.Honey ? 50 : 75;
                        if (numW < minReq) continue;

                        // Find a standable lip 3..6 tiles left or right of the water surface
                        Point candidateDock = Point.Zero;
                        for (int side = -1; side <= 1 && candidateDock == Point.Zero; side += 2)
                        {
                            for (int dist = 2; dist <= 8; dist++)
                            {
                                int dkx = tx + side * dist;
                                int dky = ty - 1;
                                if (IsOpenSpace(dkx, dky))
                                {
                                    candidateDock = new Point(dkx, dky);
                                    break;
                                }
                            }
                        }

                        if (candidateDock != Point.Zero && numW > bestScore)
                        {
                            bestScore = numW;
                            dockTile = candidateDock;
                            waterTile = new Point(tx, ty);
                            waterCount = numW;
                            if (numW >= 300)
                                break;
                        }
                    }
                    if (bestScore >= 300) break;
                }
                if (bestScore >= 300) break;
            }

            if (bestScore >= 50)
            {
                CachedPondDocks[cacheKey] = dockTile;
                CachedPondWaters[cacheKey] = waterTile;
                return true;
            }
            return false;
        }

        private static void ResolveModTiles()
        {
            tileNavystone = FindModTile("CalamityMod", "Navystone");
            tileEutrophicSand = FindModTile("CalamityMod", "EutrophicSand");
            tileSeaPrism = FindModTile("CalamityMod", "SeaPrism");
            tileAerialite = FindModTile("CalamityMod", "AerialiteOre");
            tileCryonic = FindModTile("CalamityMod", "CryonicOre");
            tileAstralDirt = FindModTile("CalamityMod", "AstralDirt");
            tileAstralStone = FindModTile("CalamityMod", "AstralStone");
            tileAstralGrass = FindModTile("CalamityMod", "AstralGrass");
            tileAbyssGravel = FindModTile("CalamityMod", "AbyssGravel");
            tileVoidstone = FindModTile("CalamityMod", "Voidstone");
            tileSulphurousSand = FindModTile("CalamityMod", "SulphurousSand");
            tileBrimstoneSlag = FindModTile("CalamityMod", "BrimstoneSlag");
        }

        private static int FindModTile(string modName, string tileName)
        {
            if (ModLoader.TryGetMod(modName, out Mod mod) && mod.TryFind<ModTile>(tileName, out ModTile mt))
                return mt.Type;
            return -1;
        }

        public static Vector2 PickWaypointForGoal(string goalId, Vector2 currentPos, int seedSlot)
        {
            EnsureScanned();

            if (string.IsNullOrEmpty(goalId) || goalId.Equals("forest_forage", StringComparison.OrdinalIgnoreCase))
                return PickSurfaceExplorePoint(currentPos, seedSlot);

            if (BiomeAnchors.TryGetValue(goalId, out List<Point> anchors) && anchors.Count > 0)
            {
                Point best = anchors[Main.rand.Next(anchors.Count)];
                float bestScore = float.MinValue;
                int curTx = (int)(currentPos.X / 16f);
                int curTy = (int)(currentPos.Y / 16f);

                int samples = Math.Min(anchors.Count, 28);
                for (int i = 0; i < samples; i++)
                {
                    Point p = anchors[Main.rand.Next(anchors.Count)];
                    float dist = Vector2.Distance(new Vector2(curTx, curTy), new Vector2(p.X, p.Y));
                    if (dist < 40f)
                        continue;

                    bool unrevealed = Main.Map != null && !Main.Map.IsRevealed(p.X, p.Y);
                    float score = (unrevealed ? 360f : 0f) - Math.Abs(dist - 240f) * 0.35f + Main.rand.NextFloat(0f, 90f);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = p;
                    }
                }

                if (TryFindNearbyAir(best.X, best.Y, 24, out Point open))
                    best = open;

                return new Vector2(best.X * 16f + 8f, best.Y * 16f);
            }

            return PickSurfaceExplorePoint(currentPos, seedSlot);
        }

        private static bool IsNaturalGroundTile(int tt)
        {
            return tt == TileID.Dirt ||
                   tt == TileID.Grass ||
                   tt == TileID.Stone ||
                   tt == TileID.Sand ||
                   tt == TileID.HardenedSand ||
                   tt == TileID.Sandstone ||
                   tt == TileID.SnowBlock ||
                   tt == TileID.IceBlock ||
                   tt == TileID.Mud ||
                   tt == TileID.JungleGrass ||
                   tt == TileID.MushroomGrass ||
                   tt == TileID.ClayBlock ||
                   tt == TileID.Silt ||
                   tt == TileID.Slush ||
                   tt == TileID.CorruptGrass ||
                   tt == TileID.CrimsonGrass ||
                   tt == TileID.HallowedGrass ||
                   tt == TileID.Ebonstone ||
                   tt == TileID.Crimstone ||
                   tt == TileID.Pearlstone ||
                   tt == TileID.Pearlsand ||
                   tt == TileID.Ebonsand ||
                   tt == TileID.Crimsand ||
                   tt == TileID.Ash ||
                   IsSulphurousTile(tt);
        }

        public static int FindSurfaceY(int tx)
        {
            tx = Math.Clamp(tx, 60, Main.maxTilesX - 60);
            int startY = Math.Max(50, (int)(Main.worldSurface * 0.35f));
            int endY = Math.Min(Main.maxTilesY - 200, (int)(Main.worldSurface + 140));
            for (int y = startY; y < endY; y++)
            {
                Tile t = Framing.GetTileSafely(tx, y);
                if (t.HasTile && IsNaturalGroundTile(t.TileType))
                {
                    if (t.WallType > 0 && Main.wallHouse[t.WallType])
                        continue;
                    return Math.Max(55, y - 3);
                }
            }
            return (int)(Main.worldSurface * 0.72f);
        }

        private static Vector2 PickSurfaceExplorePoint(Vector2 currentPos, int seedSlot)
        {
            int curTx = Math.Clamp((int)(currentPos.X / 16f), 120, Main.maxTilesX - 120);
            int preferDir = (seedSlot % 2 == 0) ? 1 : -1;

            int bestX = -1;
            float bestDist = float.MaxValue;

            for (int tx = 140; tx < Main.maxTilesX - 140; tx += 90)
            {
                int sy = FindSurfaceY(tx);
                if (Main.Map != null && !Main.Map.IsRevealed(tx, sy))
                {
                    float d = Math.Abs(tx - curTx);
                    if (d < 80f) continue;
                    float dirBonus = Math.Sign(tx - curTx) == preferDir ? 0.75f : 1.0f;
                    float metric = d * dirBonus;
                    if (metric < bestDist)
                    {
                        bestDist = metric;
                        bestX = tx;
                    }
                }
            }

            if (bestX < 0)
            {
                bestX = Math.Clamp(curTx + preferDir * Main.rand.Next(260, 620), 160, Main.maxTilesX - 160);
                if (bestX <= 180 || bestX >= Main.maxTilesX - 180)
                    bestX = Main.rand.Next(220, Main.maxTilesX - 220);
            }

            int finalY = FindSurfaceY(bestX);
            return new Vector2(bestX * 16f + 8f, finalY * 16f);
        }

        private static bool TryFindNearbyAir(int tx, int ty, int radius, out Point result)
        {
            result = new Point(tx, ty);
            for (int r = 0; r <= radius; r += 2)
            {
                for (int dy = -r; dy <= r; dy += 2)
                {
                    int y = Math.Clamp(ty + dy, 55, Main.maxTilesY - 55);
                    if (IsOpenSpace(tx, y))
                    {
                        result = new Point(tx, y);
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool TryFindSafeHellAir(int tx, int startY, out Point result)
        {
            result = new Point(tx, startY);
            for (int dy = 0; dy < 55; dy += 2)
            {
                int y = Math.Clamp(startY - dy, Main.maxTilesY - 220, Main.maxTilesY - 55);
                if (IsOpenSpace(tx, y))
                {
                    Tile below = Framing.GetTileSafely(tx, Math.Min(Main.maxTilesY - 45, y + 3));
                    if (below.LiquidAmount < 40 || below.LiquidType != LiquidID.Lava)
                    {
                        result = new Point(tx, y);
                        return true;
                    }
                }
            }
            return false;
        }

        public static Vector2 FindSafeTeleportPos(Player target)
        {
            if (target == null)
                return Main.LocalPlayer.position;

            int tx = Math.Clamp((int)(target.Center.X / 16f), 50, Main.maxTilesX - 50);
            int ty = Math.Clamp((int)(target.Bottom.Y / 16f), 50, Main.maxTilesY - 50);

            if (IsOpenSpace(tx, ty))
                return new Vector2(tx * 16f, (ty - 3) * 16f);

            for (int r = 1; r <= 30; r++)
            {
                for (int dx = -r; dx <= r; dx += 2)
                {
                    if (IsOpenSpace(tx + dx, ty - r)) return new Vector2((tx + dx) * 16f, (ty - r - 3) * 16f);
                    if (IsOpenSpace(tx + dx, ty + r)) return new Vector2((tx + dx) * 16f, (ty + r - 3) * 16f);
                }
                for (int dy = -r; dy <= r; dy += 2)
                {
                    if (IsOpenSpace(tx - r, ty + dy)) return new Vector2((tx - r) * 16f, (ty + dy - 3) * 16f);
                    if (IsOpenSpace(tx + r, ty + dy)) return new Vector2((tx + r) * 16f, (ty + dy - 3) * 16f);
                }
            }

            int sy = FindSurfaceY(tx);
            return new Vector2(tx * 16f, sy * 16f);
        }

        public static bool IsOpenSpace(int tx, int ty)
        {
            if (tx < 45 || tx >= Main.maxTilesX - 45 || ty < 45 || ty >= Main.maxTilesY - 45)
                return false;
            for (int dx = 0; dx <= 1; dx++)
            {
                for (int dy = 0; dy <= 2; dy++)
                {
                    Tile t = Framing.GetTileSafely(tx + dx, ty - dy);
                    if (t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                        return false;
                    if (t.LiquidAmount > 60 && t.LiquidType == LiquidID.Lava)
                        return false;
                }
            }
            return true;
        }
    }
}
