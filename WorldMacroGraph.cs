using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI19
{
    public class GuildMacroDirtyTile : GlobalTile
    {
        public override void KillTile(int i, int j, int type, ref bool fail, ref bool effectOnly, ref bool noItem)
        {
            if (fail || effectOnly)
                return;
            WorldMacroGraph graph = WorldMacroGraph.Instance;
            if (graph != null)
                graph.MarkTileDirty(i, j);
        }

        public override void PlaceInWorld(int i, int j, int type, Item item)
        {
            WorldMacroGraph graph = WorldMacroGraph.Instance;
            if (graph != null)
                graph.MarkTileDirty(i, j);
        }

        public override void ReplaceTile(int i, int j, int type, int targetType, int targetStyle)
        {
            WorldMacroGraph graph = WorldMacroGraph.Instance;
            if (graph != null)
                graph.MarkTileDirty(i, j);
        }
    }

    public class WorldMacroGraph : ModSystem
    {
        public const int ChunkSize = 32;

        public const int DirN = 0;
        public const int DirS = 1;
        public const int DirE = 2;
        public const int DirW = 3;

        // 6-bit component flags packed into bits 10..15 of compAnchorAndFlags
        public const byte CompFlagWater = 1 << 0;
        public const byte CompFlagLavaFloor = 1 << 1;
        public const byte CompFlagVerticalShaft = 1 << 2;
        public const byte CompFlagSkyVoid = 1 << 3;
        public const byte CompFlagHasSurface = 1 << 4;
        public const byte CompFlagHazard = 1 << 5;

        // 8-bit chunk-level flags for Slot 3 Rock-Proxy & chunk gates
        public const byte ChunkFlagProtected = 1 << 0;
        public const byte ChunkFlagLavaFlooded = 1 << 1;
        public const byte ChunkFlagHasWater = 1 << 2;
        public const byte ChunkFlagHasShimmer = 1 << 3;
        public const byte ChunkFlagAbyss = 1 << 4;
        public const byte ChunkFlagSurface = 1 << 5;
        public const byte ChunkFlagUnderworld = 1 << 6;
        public const byte ChunkFlagUnmineable = 1 << 7;

        private const byte StateBuilt = 1 << 0;
        private const byte StateUnscanned = 1 << 1;

        private const byte TileBitBlocking = 1 << 0;
        private const byte TileBitWater = 1 << 1;
        private const byte TileBitLava = 1 << 2;
        private const byte TileBitStandable = 1 << 3;
        private const byte TileBitShimmer = 1 << 4;

        private const int MaxActivePylons = 64;
        private const int MaxRawComps = 512;
        private const uint PylonRefusalMemoryTicks = 36000u; // 10 minutes at 60 TPS
        private const uint PylonBiomeCacheTicks = 36000u;    // 10 minutes biome scan cache

        private struct PylonBiomeCacheEntry
        {
            public uint ScannedTick;
            public int PylonTypeInt;
            public bool MeetsBiome;
        }

        private static bool pylonReflectionInit;
        private static bool pylonReflectionAvailable;
        private static FieldInfo pylonSceneMetricsField;
        private static MethodInfo pylonAcceptsTeleportMethod;

        public static WorldMacroGraph Instance { get; private set; }

        public int ChunkWidth { get; private set; }
        public int ChunkHeight { get; private set; }
        public int NumChunks { get; private set; }
        public int PylonHubNodeId => NumChunks * 4;
        public ActivePylonNode[] ActivePylons { get; private set; }
        public int ActivePylonCount { get; private set; }
        public bool IsInitialized { get; private set; }

        // Flat chunk graph arrays (allocated once per world size; ~1.30 MB on Large 8400x2400)
        private uint[] compBorderMasks;       // [NumChunks * 3 * 4], stride 4: 0=N, 1=S, 2=E, 3=W
        private ushort[] compAnchorAndFlags;  // [NumChunks * 3], bits 0..9 = (ly<<5)|lx, bits 10..15 = flags
        private byte[] chunkCompCount;        // [NumChunks], 0..3
        private ushort[] chunkMinPick;        // [NumChunks]
        private ushort[] chunkDigCost;        // [NumChunks]
        private byte[] chunkFlags;            // [NumChunks]
        private ushort[] chunkRockAnchor;     // [NumChunks], bits 0..9 = (ly<<5)|lx
        private ushort[] chunkRev;            // [NumChunks]
        private byte[] chunkState;            // [NumChunks], bit 0=built, bit 1=unscanned

        // Deduplicated dirty queue
        private uint[] dirtyBitset;
        private int[] dirtyRing;
        private int dirtyHead;
        private int dirtyTail;
        private int dirtyCount;
        private int warmupCursor;

        // World progression watchers (Hardmode V, Skeletron, Plantera)
        private int lastMaxTilesX;
        private int lastMaxTilesY;
        private bool wasHardmode;
        private int hardmodeRescanDelay;
        private bool wasDownedSkeletron;
        private bool wasDownedPlantera;
        private int pylonRefreshTimer;
        private uint lastProcessedTick;

        // Pre-allocated zero-GC scratch buffers for 32x32 chunk building & local queries
        private readonly byte[] scratchTileBits = new byte[33 * 34]; // wx in [x0..x0+32], wy in [y0-2..y0+31]
        private readonly byte[] scratchPass = new byte[1024];
        private readonly short[] scratchCompId = new short[1024];
        private readonly ushort[] scratchBfsQueue = new ushort[1024];
        private readonly int[] scratchCompScore = new int[MaxRawComps];
        private readonly int[] scratchCompArea = new int[MaxRawComps];
        private readonly int[] scratchCompWaterCount = new int[MaxRawComps];
        private readonly int[] scratchCompStandCount = new int[MaxRawComps];
        private readonly int[] scratchCompSumX = new int[MaxRawComps];
        private readonly int[] scratchCompSumY = new int[MaxRawComps];
        private readonly uint[] scratchCompMaskN = new uint[MaxRawComps];
        private readonly uint[] scratchCompMaskS = new uint[MaxRawComps];
        private readonly uint[] scratchCompMaskE = new uint[MaxRawComps];
        private readonly uint[] scratchCompMaskW = new uint[MaxRawComps];
        private readonly byte[] scratchCompFlags = new byte[MaxRawComps];
        private readonly ushort[] scratchCompAnchor = new ushort[MaxRawComps];
        private readonly int[] scratchTopRaw = new int[3];
        private int scratchTopCount;

        // Pick-power tier histogram for 75th-percentile rock estimation (zero-alloc)
        private static readonly int[] PickTiers = new int[] { 0, 35, 55, 65, 100, 110, 150, 180, 200, 210, 225, 250, 9999 };
        private readonly int[] scratchPickHist = new int[13];

        // Pylon refusal memory (10-minute cooldown) & cached biome validation (adapted from AutoTerraMod PylonTravel)
        private readonly Dictionary<long, uint> refusedPylons = new Dictionary<long, uint>();
        private readonly Dictionary<long, PylonBiomeCacheEntry> pylonBiomeCache = new Dictionary<long, PylonBiomeCacheEntry>();

        public override void Load()
        {
            Instance = this;
            ActivePylons = new ActivePylonNode[MaxActivePylons];
            ActivePylonCount = 0;
        }

        public override void Unload()
        {
            Instance = null;
            ResetArrays();
        }

        public override void OnWorldLoad()
        {
            ResetRuntimeState();
            if (Main.maxTilesX > 0 && Main.maxTilesY > 0)
                InitializeForWorld();
        }

        public override void PostWorldLoad()
        {
            EnsureInitialized();
            RefreshPylonCache();
        }

        public override void OnWorldUnload()
        {
            ResetRuntimeState();
        }

        private void ResetRuntimeState()
        {
            IsInitialized = false;
            ActivePylonCount = 0;
            dirtyHead = 0;
            dirtyTail = 0;
            dirtyCount = 0;
            warmupCursor = 0;
            hardmodeRescanDelay = 0;
            pylonRefreshTimer = 0;
            lastProcessedTick = 0u;
            refusedPylons.Clear();
            pylonBiomeCache.Clear();
        }

        private void ResetArrays()
        {
            ResetRuntimeState();
            compBorderMasks = null;
            compAnchorAndFlags = null;
            chunkCompCount = null;
            chunkMinPick = null;
            chunkDigCost = null;
            chunkFlags = null;
            chunkRockAnchor = null;
            chunkRev = null;
            chunkState = null;
            dirtyBitset = null;
            dirtyRing = null;
            ActivePylons = null;
            ChunkWidth = 0;
            ChunkHeight = 0;
            NumChunks = 0;
            lastMaxTilesX = 0;
            lastMaxTilesY = 0;
        }

        public void EnsureInitialized()
        {
            if (Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
                return;
            if (!IsInitialized || lastMaxTilesX != Main.maxTilesX || lastMaxTilesY != Main.maxTilesY)
                InitializeForWorld();
        }

        private void InitializeForWorld()
        {
            int cw = (Main.maxTilesX + ChunkSize - 1) >> 5;
            int ch = (Main.maxTilesY + ChunkSize - 1) >> 5;
            int total = cw * ch;

            ChunkWidth = cw;
            ChunkHeight = ch;
            NumChunks = total;
            lastMaxTilesX = Main.maxTilesX;
            lastMaxTilesY = Main.maxTilesY;

            if (ActivePylons == null)
                ActivePylons = new ActivePylonNode[MaxActivePylons];
            ActivePylonCount = 0;

            if (compBorderMasks == null || compBorderMasks.Length != total * 12)
            {
                compBorderMasks = new uint[total * 12];
                compAnchorAndFlags = new ushort[total * 3];
                chunkCompCount = new byte[total];
                chunkMinPick = new ushort[total];
                chunkDigCost = new ushort[total];
                chunkFlags = new byte[total];
                chunkRockAnchor = new ushort[total];
                chunkRev = new ushort[total];
                chunkState = new byte[total];
                dirtyBitset = new uint[(total + 31) >> 5];
                dirtyRing = new int[total];
            }
            else
            {
                Array.Clear(compBorderMasks, 0, compBorderMasks.Length);
                Array.Clear(compAnchorAndFlags, 0, compAnchorAndFlags.Length);
                Array.Clear(chunkCompCount, 0, chunkCompCount.Length);
                Array.Clear(chunkMinPick, 0, chunkMinPick.Length);
                Array.Clear(chunkDigCost, 0, chunkDigCost.Length);
                Array.Clear(chunkFlags, 0, chunkFlags.Length);
                Array.Clear(chunkRockAnchor, 0, chunkRockAnchor.Length);
                Array.Clear(chunkRev, 0, chunkRev.Length);
                Array.Clear(dirtyBitset, 0, dirtyBitset.Length);
            }

            for (int i = 0; i < total; i++)
                chunkState[i] = StateUnscanned;

            dirtyHead = 0;
            dirtyTail = 0;
            dirtyCount = 0;
            warmupCursor = 0;

            wasHardmode = Main.hardMode;
            hardmodeRescanDelay = 0;
            wasDownedSkeletron = NPC.downedBoss3;
            wasDownedPlantera = NPC.downedPlantBoss;
            pylonRefreshTimer = 60;
            IsInitialized = true;
        }

        public override void PostUpdateWorld()
        {
            if (Main.gameMenu || Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
                return;

            EnsureInitialized();
            if (!IsInitialized)
                return;

            // Watch Hardmode V / Astral Infection generation
            if (!wasHardmode && Main.hardMode)
            {
                wasHardmode = true;
                hardmodeRescanDelay = 120;
            }
            if (hardmodeRescanDelay > 0)
            {
                hardmodeRescanDelay--;
                if (hardmodeRescanDelay == 0)
                    MarkAllUnscanned();
            }

            // Watch Skeletron / Plantera defeat so Dungeon / Temple unblock promptly
            if (!wasDownedSkeletron && NPC.downedBoss3)
            {
                wasDownedSkeletron = true;
                MarkAllUnscanned();
            }
            if (!wasDownedPlantera && NPC.downedPlantBoss)
            {
                wasDownedPlantera = true;
                MarkAllUnscanned();
            }

            // Fallback pylon refresh & dirty processing only if no external scheduler drove us recently
            pylonRefreshTimer++;
            if (pylonRefreshTimer >= 180)
            {
                pylonRefreshTimer = 0;
                RefreshPylonCache();
            }

            if (Main.GameUpdateCount > lastProcessedTick + 5u)
                ProcessDirtyQueue(2, 2);
        }

        public void MarkTileDirty(int tx, int ty)
        {
            if (!IsInitialized)
                return;
            if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
                return;

            int cx = tx >> 5;
            int cy = ty >> 5;
            int lx = tx & 31;
            int ly = ty & 31;

            EnqueueDirtyChunk(cx, cy);

            bool leftSeam = lx == 0 && cx > 0;
            bool topSeam = ly <= 1 && cy > 0;
            bool botSeam = ly >= 30 && cy + 1 < ChunkHeight;

            if (leftSeam)
                EnqueueDirtyChunk(cx - 1, cy);
            if (topSeam)
                EnqueueDirtyChunk(cx, cy - 1);
            if (botSeam)
                EnqueueDirtyChunk(cx, cy + 1);
            if (leftSeam && topSeam)
                EnqueueDirtyChunk(cx - 1, cy - 1);
            if (leftSeam && botSeam)
                EnqueueDirtyChunk(cx - 1, cy + 1);
        }

        private void EnqueueDirtyChunk(int cx, int cy)
        {
            if (cx < 0 || cx >= ChunkWidth || cy < 0 || cy >= ChunkHeight)
                return;

            int idx = cy * ChunkWidth + cx;
            int word = idx >> 5;
            uint bit = 1u << (idx & 31);
            if ((dirtyBitset[word] & bit) != 0u)
                return;

            dirtyBitset[word] |= bit;
            if (dirtyCount < dirtyRing.Length)
            {
                dirtyRing[dirtyTail] = idx;
                dirtyTail++;
                if (dirtyTail >= dirtyRing.Length)
                    dirtyTail = 0;
                dirtyCount++;
            }
        }

        public void MarkAllUnscanned()
        {
            if (!IsInitialized)
                return;

            int n = NumChunks;
            for (int i = 0; i < n; i++)
                chunkState[i] |= StateUnscanned;
            warmupCursor = 0;
            pylonBiomeCache.Clear();
        }

        public void ProcessDirtyQueue(int maxDirtyChunks, int maxWarmupChunks)
        {
            EnsureInitialized();
            if (!IsInitialized)
                return;

            lastProcessedTick = Main.GameUpdateCount;

            int processedDirty = 0;
            while (processedDirty < maxDirtyChunks && dirtyCount > 0)
            {
                int idx = dirtyRing[dirtyHead];
                dirtyHead++;
                if (dirtyHead >= dirtyRing.Length)
                    dirtyHead = 0;
                dirtyCount--;

                int word = idx >> 5;
                uint bit = 1u << (idx & 31);
                dirtyBitset[word] &= ~bit;

                int cy = idx / ChunkWidth;
                int cx = idx - cy * ChunkWidth;
                BuildChunk(cx, cy, idx);
                processedDirty++;
            }

            if (maxWarmupChunks <= 0 || NumChunks <= 0)
                return;

            int warmed = 0;
            int scannedSteps = 0;
            int maxScanSteps = Math.Min(NumChunks, maxWarmupChunks * 16 + 32);
            while (warmed < maxWarmupChunks && scannedSteps < maxScanSteps)
            {
                int idx = warmupCursor;
                warmupCursor++;
                if (warmupCursor >= NumChunks)
                    warmupCursor = 0;
                scannedSteps++;

                if ((chunkState[idx] & StateUnscanned) != 0)
                {
                    int cy = idx / ChunkWidth;
                    int cx = idx - cy * ChunkWidth;
                    BuildChunk(cx, cy, idx);
                    warmed++;
                }
            }
        }

        public bool IsChunkBuilt(int cx, int cy)
        {
            if (!IsInitialized || cx < 0 || cx >= ChunkWidth || cy < 0 || cy >= ChunkHeight)
                return true;
            int idx = cy * ChunkWidth + cx;
            int word = idx >> 5;
            uint bit = 1u << (idx & 31);
            bool isDirty = (dirtyBitset[word] & bit) != 0u;
            return (chunkState[idx] & StateBuilt) != 0 && (chunkState[idx] & StateUnscanned) == 0 && !isDirty;
        }

        public void EnsureChunkBuilt(int cx, int cy)
        {
            if (!IsInitialized)
                EnsureInitialized();
            if (!IsInitialized || cx < 0 || cx >= ChunkWidth || cy < 0 || cy >= ChunkHeight)
                return;

            int idx = cy * ChunkWidth + cx;
            int word = idx >> 5;
            uint bit = 1u << (idx & 31);
            bool isDirty = (dirtyBitset[word] & bit) != 0u;
            bool needsBuild = (chunkState[idx] & StateBuilt) == 0 || (chunkState[idx] & StateUnscanned) != 0 || isDirty;

            if (needsBuild)
            {
                if (isDirty)
                    dirtyBitset[word] &= ~bit;
                BuildChunk(cx, cy, idx);
            }
        }

        private static long PackPylonTileKey(int tileX, int tileY)
        {
            return ((long)tileX << 32) | (uint)tileY;
        }

        private static void EnsurePylonBiomeReflection()
        {
            if (pylonReflectionInit)
                return;

            pylonReflectionInit = true;
            pylonReflectionAvailable = false;

            try
            {
                Type sysType = typeof(TeleportPylonsSystem);
                pylonSceneMetricsField = sysType.GetField("_sceneMetrics", BindingFlags.NonPublic | BindingFlags.Instance);
                pylonAcceptsTeleportMethod = sysType.GetMethod(
                    "DoesPylonAcceptTeleportation",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance,
                    null,
                    new Type[] { typeof(TeleportPylonInfo), typeof(Player) },
                    null);

                if (pylonSceneMetricsField != null &&
                    pylonAcceptsTeleportMethod != null &&
                    pylonAcceptsTeleportMethod.ReturnType == typeof(bool))
                {
                    pylonReflectionAvailable = true;
                }
            }
            catch
            {
                pylonSceneMetricsField = null;
                pylonAcceptsTeleportMethod = null;
                pylonReflectionAvailable = false;
            }
        }

        /// <summary>
        /// Marks a Pylon (by origin or standing tile) unusable for 36,000 ticks (10 minutes)
        /// and immediately refreshes the active pylon cache.
        /// </summary>
        public void RecordPylonRefusal(int tileX, int tileY)
        {
            uint now = Main.GameUpdateCount;
            long key = PackPylonTileKey(tileX, tileY);
            refusedPylons[key] = now;
            pylonBiomeCache.Remove(key);

            // Also record matching pylon origin tile if caller passed standing coordinates
            TeleportPylonsSystem sys = Main.PylonSystem;
            if (sys != null && sys.Pylons != null)
            {
                IReadOnlyList<TeleportPylonInfo> pylons = sys.Pylons;
                for (int i = 0; i < pylons.Count; i++)
                {
                    Point16 pos = pylons[i].PositionInTiles;
                    if (Math.Abs(tileX - pos.X) <= 6 && Math.Abs(tileY - pos.Y) <= 6)
                    {
                        long originKey = PackPylonTileKey(pos.X, pos.Y);
                        refusedPylons[originKey] = now;
                        pylonBiomeCache.Remove(originKey);
                    }
                }
            }

            RefreshPylonCache();
        }

        /// <summary>
        /// Returns true if the pylon at (tileX, tileY) refused teleportation within the last 36,000 ticks (10 minutes).
        /// </summary>
        public bool IsPylonRecentlyRefused(int tileX, int tileY)
        {
            uint refusedTick;
            long key = PackPylonTileKey(tileX, tileY);
            if (!refusedPylons.TryGetValue(key, out refusedTick))
                return false;

            uint now = Main.GameUpdateCount;
            if (now >= refusedTick && now - refusedTick < PylonRefusalMemoryTicks)
                return true;

            refusedPylons.Remove(key);
            return false;
        }

        private bool ValidatePylonBiomeCached(TeleportPylonsSystem sys, TeleportPylonInfo info)
        {
            if (info.TypeOfPylon == TeleportPylonType.Victory)
                return true;

            EnsurePylonBiomeReflection();
            if (!pylonReflectionAvailable || sys == null)
                return true;

            Point16 pos = info.PositionInTiles;
            long key = PackPylonTileKey(pos.X, pos.Y);
            int typeInt = (int)info.TypeOfPylon;
            uint now = Main.GameUpdateCount;

            PylonBiomeCacheEntry cached;
            if (pylonBiomeCache.TryGetValue(key, out cached) &&
                cached.PylonTypeInt == typeInt &&
                now >= cached.ScannedTick &&
                now - cached.ScannedTick < PylonBiomeCacheTicks)
            {
                return cached.MeetsBiome;
            }

            bool meets = true;
            try
            {
                if (Main.player == null || Main.myPlayer < 0 || Main.myPlayer >= Main.player.Length)
                    return true;
                Player checkPlayer = Main.player[Main.myPlayer];
                if (checkPlayer == null)
                    return true;

                SceneMetrics metrics = pylonSceneMetricsField.GetValue(sys) as SceneMetrics;
                if (metrics == null)
                    return true;

                SceneMetricsScanSettings settings = new SceneMetricsScanSettings
                {
                    VisualScanArea = null,
                    BiomeScanCenterPositionInWorld = new Microsoft.Xna.Framework.Vector2(pos.X * 16f + 8f, pos.Y * 16f + 8f),
                    ScanOreFinderData = false
                };
                metrics.ScanAndExportToMain(settings);

                object res = pylonAcceptsTeleportMethod.Invoke(sys, new object[] { info, checkPlayer });
                if (res is bool)
                    meets = (bool)res;
            }
            catch (ArgumentException)
            {
                pylonReflectionAvailable = false;
                return true;
            }
            catch (TargetParameterCountException)
            {
                pylonReflectionAvailable = false;
                return true;
            }
            catch
            {
                return true;
            }

            PylonBiomeCacheEntry entry;
            entry.ScannedTick = now;
            entry.PylonTypeInt = typeInt;
            entry.MeetsBiome = meets;
            pylonBiomeCache[key] = entry;
            return meets;
        }

        public void RefreshPylonCache()
        {
            EnsureInitialized();
            if (!IsInitialized || ActivePylons == null)
                return;

            pylonRefreshTimer = 0;
            ActivePylonCount = 0;
            TeleportPylonsSystem sys = Main.PylonSystem;
            if (sys == null)
                return;

            IReadOnlyList<TeleportPylonInfo> pylons = sys.Pylons;
            if (pylons == null)
                return;

            int count = pylons.Count;
            for (int i = 0; i < count && ActivePylonCount < ActivePylons.Length; i++)
            {
                TeleportPylonInfo info = pylons[i];
                Point16 pos = info.PositionInTiles;
                int px = pos.X;
                int py = pos.Y;
                if (px < 4 || px >= Main.maxTilesX - 5 || py < 4 || py >= Main.maxTilesY - 5)
                    continue;

                // Skip pylons that recently refused teleportation (10-minute refusal memory)
                if (IsPylonRecentlyRefused(px, py))
                    continue;

                // Read-only NPC validation (Victory pylon is exempt, matching AutoTerraMod PylonTravel); NEVER calls HandleTeleportRequest!
                if (info.TypeOfPylon != TeleportPylonType.Victory &&
                    !TeleportPylonsSystem.DoesPositionHaveEnoughNPCs(2, pos))
                    continue;

                // Cached biome compatibility check (safe reflection fallback when unavailable)
                if (!ValidatePylonBiomeCached(sys, info))
                    continue;

                // Standing foot tile right in front of the 3x4 pylon (widened scan handles platform/rooftop pylons!)
                int standX = px + 1;
                int standY = py + 3;
                if (standY >= Main.maxTilesY - 3)
                    standY = py;

                int nodeId = FindStartOrGoalMacroNode(standX, standY, 0);
                if (nodeId < 0 || (nodeId & 3) == 3)
                {
                    int found = -1;
                    for (int dy = 4; dy >= -4 && found < 0; dy--)
                    {
                        for (int dx = -4; dx <= 6 && found < 0; dx++)
                        {
                            int cand = FindStartOrGoalMacroNode(px + dx, py + dy, 0);
                            if (cand >= 0 && (cand & 3) < 3)
                            {
                                found = cand;
                                standX = px + dx;
                                standY = py + dy;
                            }
                        }
                    }
                    nodeId = found;
                }

                if (nodeId < 0 || (nodeId & 3) == 3)
                    continue;

                if (IsPylonRecentlyRefused(standX, standY))
                    continue;

                ActivePylonNode entry;
                entry.TileX = standX;
                entry.TileY = standY;
                entry.MacroNodeId = nodeId;
                entry.PylonTypeInt = (int)info.TypeOfPylon;
                entry.Valid = true;
                ActivePylons[ActivePylonCount] = entry;
                ActivePylonCount++;
            }
        }

        public int FindStartOrGoalMacroNode(int tx, int ty, int pickPower)
        {
            EnsureInitialized();
            if (!IsInitialized || NumChunks <= 0)
                return -1;

            int maxX = Main.maxTilesX - 3;
            int maxY = Main.maxTilesY - 3;
            if (tx < 2) tx = 2;
            else if (tx > maxX) tx = maxX;
            if (ty < 4) ty = 4;
            else if (ty > maxY) ty = maxY;

            int cx = tx >> 5;
            int cy = ty >> 5;
            if (cx >= ChunkWidth) cx = ChunkWidth - 1;
            if (cy >= ChunkHeight) cy = ChunkHeight - 1;

            int chunkIdx = cy * ChunkWidth + cx;
            EnsureChunkBuilt(cx, cy);

            int compCount = chunkCompCount[chunkIdx];
            if (compCount <= 0)
                return (chunkIdx << 2) | 3;

            // Flood-fill this single 32x32 chunk with identical top-3 ranking to get exact component slot
            FloodAndRankChunkOpenComponents(cx, cy);

            int lx = tx - (cx << 5);
            int ly = ty - (cy << 5);
            if (lx < 0) lx = 0; else if (lx > 31) lx = 31;
            if (ly < 0) ly = 0; else if (ly > 31) ly = 31;

            int exactSlot = MapRawCompToTopSlot(scratchCompId[(ly << 5) | lx]);
            if (exactSlot >= 0)
                return (chunkIdx << 2) | exactSlot;

            // Small spiral search (radius 1..4) in case tile is a wall ore, slope lip, or pylon tile
            int bestSlot = -1;
            int bestDistSq = int.MaxValue;
            int minLx = lx - 4; if (minLx < 0) minLx = 0;
            int maxLx = lx + 4; if (maxLx > 31) maxLx = 31;
            int minLy = ly - 4; if (minLy < 0) minLy = 0;
            int maxLy = ly + 4; if (maxLy > 31) maxLy = 31;

            for (int sy = minLy; sy <= maxLy; sy++)
            {
                int dy = sy - ly;
                int row = sy << 5;
                for (int sx = minLx; sx <= maxLx; sx++)
                {
                    int slot = MapRawCompToTopSlot(scratchCompId[row | sx]);
                    if (slot < 0)
                        continue;
                    int dx = sx - lx;
                    int d2 = dx * dx + dy * dy;
                    if (d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        bestSlot = slot;
                    }
                }
            }

            if (bestSlot >= 0)
                return (chunkIdx << 2) | bestSlot;

            // If inside rock and pickaxe can mine it, return Rock-Proxy node;
            // if pickaxe cannot mine it and an open component exists in this chunk, snap to closest open anchor
            if (pickPower >= chunkMinPick[chunkIdx] && (chunkFlags[chunkIdx] & ChunkFlagUnmineable) == 0)
                return (chunkIdx << 2) | 3;

            // Fallback: pick closest open component anchor in this chunk if reachable without digging
            int nearSlot = -1;
            int nearDist = int.MaxValue;
            int baseComp = chunkIdx * 3;
            for (int s = 0; s < compCount; s++)
            {
                ushort packed = compAnchorAndFlags[baseComp + s];
                int ax = packed & 31;
                int ay = (packed >> 5) & 31;
                int d = Math.Abs(ax - lx) + Math.Abs(ay - ly);
                if (d < nearDist)
                {
                    nearDist = d;
                    nearSlot = s;
                }
            }

            if (nearSlot >= 0 && nearDist <= 10)
                return (chunkIdx << 2) | nearSlot;

            return (chunkIdx << 2) | 3;
        }

        public void GetNodeWorldTile(int macroNodeId, out int tx, out int ty)
        {
            if (!IsInitialized || macroNodeId < 0 || macroNodeId >= NumChunks * 4)
            {
                tx = Main.spawnTileX;
                ty = Main.spawnTileY;
                return;
            }

            int chunkIdx = macroNodeId >> 2;
            int slot = macroNodeId & 3;
            int cy = chunkIdx / ChunkWidth;
            int cx = chunkIdx - cy * ChunkWidth;

            EnsureChunkBuilt(cx, cy);

            int baseX = cx << 5;
            int baseY = cy << 5;

            if (slot < 3 && slot < chunkCompCount[chunkIdx])
            {
                ushort packed = compAnchorAndFlags[chunkIdx * 3 + slot];
                tx = baseX + (packed & 31);
                ty = baseY + ((packed >> 5) & 31);
            }
            else
            {
                ushort packed = chunkRockAnchor[chunkIdx];
                tx = baseX + (packed & 31);
                ty = baseY + ((packed >> 5) & 31);
            }

            if (tx < 2) tx = 2;
            else if (tx >= Main.maxTilesX - 2) tx = Main.maxTilesX - 3;
            if (ty < 4) ty = 4;
            else if (ty >= Main.maxTilesY - 2) ty = Main.maxTilesY - 3;
        }

        public ushort GetChunkRevision(int cx, int cy)
        {
            if (!IsInitialized || cx < 0 || cx >= ChunkWidth || cy < 0 || cy >= ChunkHeight)
                return 0;
            return chunkRev[cy * ChunkWidth + cx];
        }

        public bool TryGetPortalTile(int nodeA, int nodeB, out int px, out int py)
        {
            px = 0;
            py = 0;

            if (!IsInitialized)
                return false;

            int maxRegular = NumChunks * 4;
            if (nodeA < 0 || nodeA >= maxRegular || nodeB < 0 || nodeB >= maxRegular)
                return false;

            int chunkA = nodeA >> 2;
            int slotA = nodeA & 3;
            int chunkB = nodeB >> 2;
            int slotB = nodeB & 3;

            int cyA = chunkA / ChunkWidth;
            int cxA = chunkA - cyA * ChunkWidth;
            int cyB = chunkB / ChunkWidth;
            int cxB = chunkB - cyB * ChunkWidth;

            EnsureChunkBuilt(cxA, cyA);
            if (chunkB != chunkA)
                EnsureChunkBuilt(cxB, cyB);

            // Same-chunk Open <-> Rock transition
            if (chunkA == chunkB)
            {
                int ax, ay, bx, by;
                GetNodeWorldTile(nodeA, out ax, out ay);
                GetNodeWorldTile(nodeB, out bx, out by);
                px = (ax + bx) >> 1;
                py = (ay + by) >> 1;
                return true;
            }

            int dcx = cxB - cxA;
            int dcy = cyB - cyA;
            if (Math.Abs(dcx) + Math.Abs(dcy) != 1)
                return false;

            int dir;
            if (dcy == -1) dir = DirN;
            else if (dcy == 1) dir = DirS;
            else if (dcx == 1) dir = DirE;
            else dir = DirW;

            int oppDir = dir ^ 1;

            // Open <-> Open exact border mask intersection
            if (slotA < 3 && slotB < 3)
            {
                if (slotA >= chunkCompCount[chunkA] || slotB >= chunkCompCount[chunkB])
                    return false;

                uint maskA = compBorderMasks[(chunkA * 3 + slotA) * 4 + dir];
                uint maskB = compBorderMasks[(chunkB * 3 + slotB) * 4 + oppDir];
                uint overlap = maskA & maskB;
                if (overlap == 0u)
                    return false;

                int bit;
                if (dir == DirE || dir == DirW)
                {
                    // Pick the lowest (largest ly) clear seam tile so walking agents stay near floor
                    bit = 31 - BitOperations.LeadingZeroCount(overlap);
                }
                else
                {
                    // Pick center of first contiguous horizontal opening along N/S seam
                    int lo = BitOperations.TrailingZeroCount(overlap);
                    int hi = lo;
                    while (hi + 1 < 32 && ((overlap >> (hi + 1)) & 1u) != 0u)
                        hi++;
                    bit = (lo + hi) >> 1;
                }

                if (dir == DirN)
                {
                    px = (cxA << 5) + bit;
                    py = (cyB << 5) + 31;
                }
                else if (dir == DirS)
                {
                    px = (cxA << 5) + bit;
                    py = (cyB << 5);
                }
                else if (dir == DirE)
                {
                    px = (cxB << 5);
                    py = (cyA << 5) + bit;
                }
                else
                {
                    px = (cxB << 5) + 31;
                    py = (cyA << 5) + bit;
                }

                ClampWorldTile(ref px, ref py);
                return true;
            }

            // Rock <-> Neighbor Rock/Open transition: cross midpoint on shared border
            int ax2, ay2, bx2, by2;
            GetNodeWorldTile(nodeA, out ax2, out ay2);
            GetNodeWorldTile(nodeB, out bx2, out by2);

            if (dir == DirN)
            {
                px = Math.Clamp((ax2 + bx2) >> 1, cxB << 5, (cxB << 5) + 31);
                py = (cyB << 5) + 31;
            }
            else if (dir == DirS)
            {
                px = Math.Clamp((ax2 + bx2) >> 1, cxB << 5, (cxB << 5) + 31);
                py = (cyB << 5);
            }
            else if (dir == DirE)
            {
                px = (cxB << 5);
                py = Math.Clamp((ay2 + by2) >> 1, cyB << 5, (cyB << 5) + 31);
            }
            else
            {
                px = (cxB << 5) + 31;
                py = Math.Clamp((ay2 + by2) >> 1, cyB << 5, (cyB << 5) + 31);
            }

            ClampWorldTile(ref px, ref py);
            return true;
        }

        public int GetCompCount(int chunkIdx)
        {
            if (!IsInitialized || chunkIdx < 0 || chunkIdx >= NumChunks)
                return 0;
            return chunkCompCount[chunkIdx];
        }

        public uint GetCompMask(int compSlotIdx, int dir)
        {
            if (!IsInitialized || compSlotIdx < 0 || compSlotIdx >= NumChunks * 3 || dir < 0 || dir > 3)
                return 0u;
            return compBorderMasks[(compSlotIdx << 2) + dir];
        }

        public byte GetCompFlags(int compSlotIdx)
        {
            if (!IsInitialized || compSlotIdx < 0 || compSlotIdx >= NumChunks * 3)
                return 0;
            return (byte)((compAnchorAndFlags[compSlotIdx] >> 10) & 0x3F);
        }

        public byte GetChunkFlags(int chunkIdx)
        {
            if (!IsInitialized || chunkIdx < 0 || chunkIdx >= NumChunks)
                return 0;
            return chunkFlags[chunkIdx];
        }

        public ushort GetChunkMinPick(int chunkIdx)
        {
            if (!IsInitialized || chunkIdx < 0 || chunkIdx >= NumChunks)
                return 9999;
            return chunkMinPick[chunkIdx];
        }

        public ushort GetChunkDigCost(int chunkIdx)
        {
            if (!IsInitialized || chunkIdx < 0 || chunkIdx >= NumChunks)
                return 2500;
            return chunkDigCost[chunkIdx];
        }

        private static void ClampWorldTile(ref int x, ref int y)
        {
            int maxX = Main.maxTilesX - 3;
            int maxY = Main.maxTilesY - 3;
            if (x < 2) x = 2;
            else if (x > maxX) x = maxX;
            if (y < 4) y = 4;
            else if (y > maxY) y = maxY;
        }

        private int MapRawCompToTopSlot(short rawId)
        {
            if (rawId < 0)
                return -1;
            for (int i = 0; i < scratchTopCount; i++)
            {
                if (scratchTopRaw[i] == rawId)
                    return i;
            }
            return -1;
        }

        private void BuildChunk(int cx, int cy, int chunkIdx)
        {
            FloodAndRankChunkOpenComponents(cx, cy);

            int baseComp = chunkIdx * 3;
            int kept = scratchTopCount;
            chunkCompCount[chunkIdx] = (byte)kept;

            int x0 = cx << 5;
            int y0 = cy << 5;
            int surfY = (int)Main.worldSurface;

            for (int s = 0; s < 3; s++)
            {
                int slotIdx = baseComp + s;
                int maskBase = slotIdx << 2;
                if (s < kept)
                {
                    int raw = scratchTopRaw[s];
                    compBorderMasks[maskBase + DirN] = scratchCompMaskN[raw];
                    compBorderMasks[maskBase + DirS] = scratchCompMaskS[raw];
                    compBorderMasks[maskBase + DirE] = scratchCompMaskE[raw];
                    compBorderMasks[maskBase + DirW] = scratchCompMaskW[raw];

                    byte cFlags = scratchCompFlags[raw];
                    ushort anchorXY = scratchCompAnchor[raw];

                    int ax = x0 + (anchorXY & 31);
                    int ay = y0 + ((anchorXY >> 5) & 31);
                    ClampWorldTile(ref ax, ref ay);

                    if (WorldHazardOracle.IsAbyssWallOrTile(ax, ay) ||
                        WorldHazardOracle.IsPreSkeletronDungeonBlocked(ax, ay) ||
                        WorldHazardOracle.IsPrePlanteraTempleBlocked(ax, ay) ||
                        WorldHazardOracle.IsSulphurousWaterHazard(ax, ay, false))
                    {
                        cFlags |= CompFlagHazard;
                    }

                    if (ay < surfY && scratchCompStandCount[raw] == 0)
                        cFlags |= CompFlagSkyVoid;
                    else if (ay <= surfY + 24 && scratchCompStandCount[raw] > 0)
                        cFlags |= CompFlagHasSurface;

                    compAnchorAndFlags[slotIdx] = (ushort)((anchorXY & 0x3FF) | ((cFlags & 0x3F) << 10));
                }
                else
                {
                    compBorderMasks[maskBase + DirN] = 0u;
                    compBorderMasks[maskBase + DirS] = 0u;
                    compBorderMasks[maskBase + DirE] = 0u;
                    compBorderMasks[maskBase + DirW] = 0u;
                    compAnchorAndFlags[slotIdx] = 0;
                }
            }

            // Compute Slot 3 Rock-Proxy statistics (stride-2 pick histogram + stride-4 protection scan)
            Array.Clear(scratchPickHist, 0, scratchPickHist.Length);
            int solidCount = 0;
            int sampledSolid = 0;
            int lavaCount = 0;
            int waterCount = 0;
            int shimmerCount = 0;
            int unmineableSolid = 0;
            bool isProtected = false;
            bool isAbyss = false;
            int bestRockDistSq = int.MaxValue;
            ushort rockAnchorXY = (16 << 5) | 16;

            int maxX = Main.maxTilesX - 2;
            int maxY = Main.maxTilesY - 2;

            for (int ly = 0; ly < 32; ly++)
            {
                int wy = y0 + ly;
                if (wy < 2 || wy >= maxY)
                    continue;

                bool rowEven = (ly & 1) == 0;
                bool rowStride4 = (ly & 3) == 0;

                for (int lx = 0; lx < 32; lx++)
                {
                    int wx = x0 + lx;
                    if (wx < 2 || wx >= maxX)
                        continue;

                    Tile t = Main.tile[wx, wy];
                    byte liqAmt = t.LiquidAmount;
                    if (liqAmt >= 16)
                    {
                        int lType = t.LiquidType;
                        if (lType == LiquidID.Lava)
                            lavaCount++;
                        else if (lType == LiquidID.Water)
                            waterCount++;
                        else if (lType == LiquidID.Shimmer)
                            shimmerCount++;
                    }

                    bool solid = GuildTileSafety.IsSolidBlockingTile(t) && !GuildTileSafety.IsClosedDoorOrGate(t);
                    if (solid)
                    {
                        solidCount++;
                        int dx = lx - 16;
                        int dy = ly - 16;
                        int d2 = dx * dx + dy * dy;
                        if (d2 < bestRockDistSq)
                        {
                            bestRockDistSq = d2;
                            rockAnchorXY = (ushort)((ly << 5) | lx);
                        }

                        if (rowEven && (lx & 1) == 0)
                        {
                            sampledSolid++;
                            int tt = t.TileType;
                            int reqPick = GuildTileSafety.GetRequiredPickPower(wx, wy, tt);
                            if (reqPick >= 9999)
                                unmineableSolid++;
                            AddPickHistogram(reqPick);
                        }
                    }

                    if (!isProtected && rowStride4 && (lx & 3) == 0)
                    {
                        int directTt = t.HasTile ? t.TileType : -1;
                        if (directTt == TileID.Larva || directTt == TileID.PlanteraBulb || directTt == TileID.DemonAltar ||
                            GuildTileSafety.IsInsideProtectedBaseOrHouse(wx, wy) ||
                            WorldHazardOracle.IsProtectedModStructure(wx, wy) ||
                            WorldHazardOracle.IsPreSkeletronDungeonBlocked(wx, wy) ||
                            WorldHazardOracle.IsPrePlanteraTempleBlocked(wx, wy))
                        {
                            isProtected = true;
                        }
                        if (!isAbyss && (wx < 560 || wx > Main.maxTilesX - 560) && WorldHazardOracle.IsAbyssWallOrTile(wx, wy))
                        {
                            isAbyss = true;
                            isProtected = true;
                        }
                    }
                }
            }

            byte cFl = 0;
            if (isProtected) cFl |= ChunkFlagProtected;
            if (lavaCount >= 64) cFl |= ChunkFlagLavaFlooded;
            if (waterCount >= 32) cFl |= ChunkFlagHasWater;
            if (shimmerCount >= 16) cFl |= ChunkFlagHasShimmer;
            if (isAbyss) cFl |= ChunkFlagAbyss;
            if (y0 <= surfY + 16 && y0 + 32 >= surfY - 48) cFl |= ChunkFlagSurface;
            if (y0 + 16 >= Main.UnderworldLayer) cFl |= ChunkFlagUnderworld;

            int minPick = 0;
            if (sampledSolid > 0)
            {
                // 75th-percentile solid tile pick power ignores rare ore veins while respecting Temple/Dungeon walls
                int targetRank = (sampledSolid * 3) >> 2;
                int accum = 0;
                for (int k = 0; k < PickTiers.Length; k++)
                {
                    accum += scratchPickHist[k];
                    if (accum >= targetRank)
                    {
                        minPick = PickTiers[k];
                        break;
                    }
                }
                if (minPick >= 9999 || (unmineableSolid * 2 >= sampledSolid))
                {
                    minPick = 9999;
                    cFl |= ChunkFlagUnmineable;
                }
            }

            // Compute base rock dig cost (~800..2500 so open caves at 21..36 ALWAYS win unless truly sealed)
            float solidFrac = solidCount / 1024f;
            float baseCost = 700f + solidFrac * 950f + Math.Min(minPick, 250) * 2.5f;
            if (lavaCount > 0)
                baseCost += Math.Min(600f, lavaCount * 10f);
            if (waterCount >= 64)
                baseCost += 120f;
            if (shimmerCount > 0)
                baseCost += 450f;
            int clampedCost = (int)Math.Clamp(baseCost, 800f, 2500f);

            chunkMinPick[chunkIdx] = (ushort)Math.Clamp(minPick, 0, 9999);
            chunkDigCost[chunkIdx] = (ushort)clampedCost;
            chunkFlags[chunkIdx] = cFl;
            chunkRockAnchor[chunkIdx] = rockAnchorXY;
            chunkRev[chunkIdx]++;
            chunkState[chunkIdx] = StateBuilt;
        }

        private void AddPickHistogram(int reqPick)
        {
            for (int i = 0; i < PickTiers.Length; i++)
            {
                if (reqPick <= PickTiers[i])
                {
                    scratchPickHist[i]++;
                    return;
                }
            }
            scratchPickHist[PickTiers.Length - 1]++;
        }

        /// <summary>
        /// Pre-classifies the 33x34 tile neighborhood, detects exact 2x3 passable positions,
        /// flood-fills 4-connected components, and selects the top 3 components deterministically.
        /// Zero heap allocations.
        /// </summary>
        private void FloodAndRankChunkOpenComponents(int cx, int cy)
        {
            int x0 = cx << 5;
            int y0 = cy << 5;
            int maxX = Main.maxTilesX - 2;
            int maxY = Main.maxTilesY - 2;

            // Step 1: Classify 33 x 34 tile neighborhood: gx in [0..32], gy in [0..33] where wy = y0 - 2 + gy
            for (int gy = 0; gy < 34; gy++)
            {
                int wy = y0 - 2 + gy;
                int row = gy * 33;
                bool yValid = wy >= 2 && wy < maxY;

                for (int gx = 0; gx < 33; gx++)
                {
                    int wx = x0 + gx;
                    if (!yValid || wx < 2 || wx >= maxX)
                    {
                        scratchTileBits[row + gx] = TileBitBlocking;
                        continue;
                    }

                    Tile t = Main.tile[wx, wy];
                    byte bits = 0;

                    bool solidBlock = GuildTileSafety.IsSolidBlockingTile(t);
                    bool closedDoor = solidBlock && GuildTileSafety.IsClosedDoorOrGate(t);
                    if (solidBlock && !closedDoor)
                    {
                        bits |= TileBitBlocking | TileBitStandable;
                    }
                    else if (t.HasUnactuatedTile)
                    {
                        int tt = t.TileType;
                        if (TileID.Sets.Platforms[tt] || Main.tileSolidTop[tt] || Main.tileRope[tt])
                            bits |= TileBitStandable;
                    }

                    byte liqAmt = t.LiquidAmount;
                    if (liqAmt >= 16)
                    {
                        int lType = t.LiquidType;
                        if (lType == LiquidID.Water || lType == LiquidID.Honey)
                        {
                            if (liqAmt >= 32)
                                bits |= TileBitWater;
                        }
                        else if (lType == LiquidID.Lava)
                        {
                            bits |= TileBitLava;
                            if (liqAmt >= 32)
                                bits |= TileBitBlocking;
                        }
                        else if (lType == LiquidID.Shimmer)
                        {
                            bits |= TileBitShimmer;
                            if (liqAmt >= 32)
                                bits |= TileBitBlocking;
                        }
                    }

                    scratchTileBits[row + gx] = bits;
                }
            }

            // Step 2: Evaluate exact 2x3 Passable2x3 for all 32x32 local foot positions (lx, ly)
            // Foot box is [wx..wx+1] x [wy-2..wy] -> [gx..gx+1] x [gy-2..gy] where gx=lx, gy=ly+2
            for (int ly = 0; ly < 32; ly++)
            {
                int gy = ly + 2;
                int r0 = (gy - 2) * 33;
                int r1 = (gy - 1) * 33;
                int r2 = gy * 33;
                int wyBelow = y0 + ly + 1;
                bool belowInBounds = wyBelow >= 2 && wyBelow < maxY;
                int outRow = ly << 5;

                for (int lx = 0; lx < 32; lx++)
                {
                    int idx = outRow | lx;
                    scratchCompId[idx] = -1;

                    byte b00 = scratchTileBits[r0 + lx];
                    byte b01 = scratchTileBits[r0 + lx + 1];
                    byte b10 = scratchTileBits[r1 + lx];
                    byte b11 = scratchTileBits[r1 + lx + 1];
                    byte b20 = scratchTileBits[r2 + lx];
                    byte b21 = scratchTileBits[r2 + lx + 1];

                    if (((b00 | b01 | b10 | b11 | b20 | b21) & TileBitBlocking) != 0)
                    {
                        scratchPass[idx] = 0;
                        continue;
                    }

                    byte pFlags = 1; // bit 0: passable2x3
                    if (((b10 | b11 | b20 | b21) & TileBitWater) != 0)
                        pFlags |= 2; // bit 1: water

                    // Check standable floor & lava below feet
                    bool standable = false;
                    bool lavaBelow = false;
                    if (ly < 31)
                    {
                        int rBelow = (gy + 1) * 33;
                        byte f0 = scratchTileBits[rBelow + lx];
                        byte f1 = scratchTileBits[rBelow + lx + 1];
                        if (((f0 | f1) & TileBitStandable) != 0)
                            standable = true;
                        if (((f0 | f1) & TileBitLava) != 0)
                            lavaBelow = true;
                    }
                    else if (belowInBounds)
                    {
                        int wx = x0 + lx;
                        if (wx >= 2 && wx + 1 < maxX)
                        {
                            if (GuildTileSafety.IsStandableTile(wx, wyBelow) || GuildTileSafety.IsStandableTile(wx + 1, wyBelow))
                                standable = true;
                            Tile tf0 = Main.tile[wx, wyBelow];
                            Tile tf1 = Main.tile[wx + 1, wyBelow];
                            if ((tf0.LiquidAmount >= 16 && tf0.LiquidType == LiquidID.Lava) ||
                                (tf1.LiquidAmount >= 16 && tf1.LiquidType == LiquidID.Lava))
                            {
                                lavaBelow = true;
                            }
                        }
                    }

                    if (standable)
                        pFlags |= 4; // bit 2: standable floor below
                    if (lavaBelow)
                        pFlags |= 8; // bit 3: lava right beneath

                    scratchPass[idx] = pFlags;
                }
            }

            // Step 3: 4-connected BFS flood fill over 32x32 open cells
            int rawCompCount = 0;
            for (int startIdx = 0; startIdx < 1024; startIdx++)
            {
                if (scratchPass[startIdx] == 0 || scratchCompId[startIdx] >= 0)
                    continue;
                if (rawCompCount >= MaxRawComps)
                    break;

                short cid = (short)rawCompCount;
                rawCompCount++;

                int area = 0;
                int waterCells = 0;
                int standCells = 0;
                int sumX = 0;
                int sumY = 0;
                uint mN = 0u, mS = 0u, mE = 0u, mW = 0u;
                bool hasLavaFloor = false;

                int qHead = 0;
                int qTail = 0;
                scratchCompId[startIdx] = cid;
                scratchBfsQueue[qTail++] = (ushort)startIdx;

                while (qHead < qTail)
                {
                    int cur = scratchBfsQueue[qHead++];
                    int lx = cur & 31;
                    int ly = cur >> 5;
                    byte pf = scratchPass[cur];

                    area++;
                    sumX += lx;
                    sumY += ly;
                    if ((pf & 2) != 0) waterCells++;
                    if ((pf & 4) != 0) standCells++;
                    if ((pf & 8) != 0) hasLavaFloor = true;

                    if (ly == 0) mN |= 1u << lx;
                    if (ly == 31) mS |= 1u << lx;
                    if (lx == 31) mE |= 1u << ly;
                    if (lx == 0) mW |= 1u << ly;

                    // 4-neighbors
                    if (lx > 0)
                    {
                        int n = cur - 1;
                        if (scratchPass[n] != 0 && scratchCompId[n] < 0)
                        {
                            scratchCompId[n] = cid;
                            scratchBfsQueue[qTail++] = (ushort)n;
                        }
                    }
                    if (lx < 31)
                    {
                        int n = cur + 1;
                        if (scratchPass[n] != 0 && scratchCompId[n] < 0)
                        {
                            scratchCompId[n] = cid;
                            scratchBfsQueue[qTail++] = (ushort)n;
                        }
                    }
                    if (ly > 0)
                    {
                        int n = cur - 32;
                        if (scratchPass[n] != 0 && scratchCompId[n] < 0)
                        {
                            scratchCompId[n] = cid;
                            scratchBfsQueue[qTail++] = (ushort)n;
                        }
                    }
                    if (ly < 31)
                    {
                        int n = cur + 32;
                        if (scratchPass[n] != 0 && scratchCompId[n] < 0)
                        {
                            scratchCompId[n] = cid;
                            scratchBfsQueue[qTail++] = (ushort)n;
                        }
                    }
                }

                // Choose best anchor inside component (prefer standable cell nearest centroid)
                int meanX = sumX / area;
                int meanY = sumY / area;
                ushort bestAnchor = scratchBfsQueue[0];
                int bestAnchorScore = int.MaxValue;
                for (int k = 0; k < qTail; k++)
                {
                    int cell = scratchBfsQueue[k];
                    int clx = cell & 31;
                    int cly = cell >> 5;
                    int dist = Math.Abs(clx - meanX) + Math.Abs(cly - meanY);
                    if ((scratchPass[cell] & 4) == 0 && standCells > 0)
                        dist += 100; // strongly prefer standable cell when available
                    if (dist < bestAnchorScore)
                    {
                        bestAnchorScore = dist;
                        bestAnchor = (ushort)cell;
                    }
                }

                int bordersTouched = (mN != 0u ? 1 : 0) + (mS != 0u ? 1 : 0) + (mE != 0u ? 1 : 0) + (mW != 0u ? 1 : 0);
                int borderBits = BitOperations.PopCount(mN) + BitOperations.PopCount(mS) +
                                 BitOperations.PopCount(mE) + BitOperations.PopCount(mW);
                int score = (bordersTouched >= 2 ? 2048 : 0) + bordersTouched * 384 + borderBits * 16 + area;

                byte cFlags = 0;
                if (waterCells * 4 >= area)
                    cFlags |= CompFlagWater;
                if (hasLavaFloor)
                    cFlags |= CompFlagLavaFloor;
                if (mN != 0u && mS != 0u)
                    cFlags |= CompFlagVerticalShaft;

                scratchCompScore[cid] = score;
                scratchCompArea[cid] = area;
                scratchCompWaterCount[cid] = waterCells;
                scratchCompStandCount[cid] = standCells;
                scratchCompSumX[cid] = sumX;
                scratchCompSumY[cid] = sumY;
                scratchCompMaskN[cid] = mN;
                scratchCompMaskS[cid] = mS;
                scratchCompMaskE[cid] = mE;
                scratchCompMaskW[cid] = mW;
                scratchCompFlags[cid] = cFlags;
                scratchCompAnchor[cid] = bestAnchor;
            }

            // Step 4: Deterministically select top 3 components (tie-break by lower rawId)
            scratchTopCount = 0;
            scratchTopRaw[0] = -1;
            scratchTopRaw[1] = -1;
            scratchTopRaw[2] = -1;

            for (int c = 0; c < rawCompCount; c++)
            {
                int sc = scratchCompScore[c];
                if (scratchTopCount < 3 || sc > scratchCompScore[scratchTopRaw[2]])
                {
                    int pos = scratchTopCount < 3 ? scratchTopCount : 2;
                    if (scratchTopCount < 3)
                        scratchTopCount++;
                    scratchTopRaw[pos] = c;
                    while (pos > 0 && scratchCompScore[scratchTopRaw[pos]] > scratchCompScore[scratchTopRaw[pos - 1]])
                    {
                        int tmp = scratchTopRaw[pos - 1];
                        scratchTopRaw[pos - 1] = scratchTopRaw[pos];
                        scratchTopRaw[pos] = tmp;
                        pos--;
                    }
                }
            }
        }
    }
}
