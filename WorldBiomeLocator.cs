using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI7
{
    public static class WorldBiomeLocator
    {
        private static readonly Dictionary<string, List<Point>> BiomeAnchors = new Dictionary<string, List<Point>>(StringComparer.OrdinalIgnoreCase);
        private static bool scanned;
        private static bool scannedHardmode;
        private static int hardmodeRescanCountdown;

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
            BiomeAnchors.Clear();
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
                    if (!t.HasTile) continue;
                    int tt = t.TileType;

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

        public static int FindSurfaceY(int tx)
        {
            tx = Math.Clamp(tx, 60, Main.maxTilesX - 60);
            int startY = Math.Max(50, (int)(Main.worldSurface * 0.35f));
            int endY = Math.Min(Main.maxTilesY - 200, (int)(Main.worldSurface + 120));
            for (int y = startY; y < endY; y++)
            {
                Tile t = Framing.GetTileSafely(tx, y);
                if (t.HasTile && (Main.tileSolid[t.TileType] || Main.tileSolidTop[t.TileType]))
                {
                    if (t.TileType == TileID.Cloud || t.TileType == TileID.RainCloud || t.TileType == TileID.Sunplate)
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
