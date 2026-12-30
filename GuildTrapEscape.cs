using System;
using System.Threading;
using System.Threading.Tasks;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    /// <summary>
    /// Asynchronous coarse-state trap escape A* solver (adapted from TerraBlind's TrapEscape).
    /// Captures a compact 96x96 local tile snapshot on the main thread (&lt; 0.08ms), then runs a
    /// zero-main-thread-lag background A* search (6000 expansion budget) focused solely on breaking
    /// out of U-shaped pits, enclosed houses, overhangs, and cave pockets.
    /// </summary>
    public sealed class GuildTrapEscape
    {
        public const int GridW = 96;
        public const int GridH = 96;
        public const int GridSize = GridW * GridH; // 9,216 local cells
        public const int MaxExpansions = 6000;
        public const int MinEscapeImprovement = 14;
        public const int OpenSkyRiseTiles = 10;
        public const int MaxWingClimbTiles = 16;

        private const int MaxHeapCap = GridSize;
        private const int MaxResultSteps = 256;
        private const ushort NoState = 0xFFFF;
        private const ushort NotInHeap = 0xFFFF;
        private const ushort NoAux = 0xFFFF;
        private const float HeuristicWeight = 1.15f;
        private const byte FlagHoldDownDrop = 1 << 1;

        // Compact snapshot cell encoding (byte[96 * 96]):
        // 0=Air, 1=Platform, 2=Rope, 3=Door, 4=Water, 5=SolidDiggable, 6=Blocked (standable solid), 7=Hazard (non-standable)
        private const byte CellAir = 0;
        private const byte CellPlatform = 1;
        private const byte CellRope = 2;
        private const byte CellDoor = 3;
        private const byte CellWater = 4;
        private const byte CellSolidDiggable = 5;
        private const byte CellBlocked = 6;
        private const byte CellHazard = 7;

        private struct SearchParams
        {
            public int OriginX;
            public int OriginY;
            public int StartLx;
            public int StartLy;
            public int StartTx;
            public int StartTy;
            public int GoalTx;
            public int GoalTy;
            public int DigMinWorldY;
            public int MaxTilesX;
            public int MaxTilesY;
            public AgentMobilityProfile Profile;
        }

        // Double-buffered pre-allocated 96x96 local tile snapshot grids (zero GC, zero main-thread/worker races)
        private readonly byte[] snapshotA = new byte[GridSize];
        private readonly byte[] snapshotB = new byte[GridSize];
        private bool snapshotAInUse;
        private bool snapshotBInUse;

        // Pre-allocated flat coarse-state A* arrays owned exclusively by workerSync
        private readonly float[] gScore = new float[GridSize];
        private readonly ushort[] parent = new ushort[GridSize];
        private readonly byte[] actionAndFlags = new byte[GridSize]; // bits 0..4 = MicroAction, bits 5..7 = Flags
        private readonly ushort[] auxPacked = new ushort[GridSize];
        private readonly byte[] wingSpent = new byte[GridSize];      // half-tile flight units spent (2 per climb tile)
        private readonly ushort[] stamp = new ushort[GridSize];
        private readonly ushort[] heapPos = new ushort[GridSize];
        private readonly ushort[] heapNodes = new ushort[MaxHeapCap];
        private readonly float[] heapKeys = new float[MaxHeapCap];
        private readonly ushort[] revBuf = new ushort[MaxResultSteps];
        private readonly MicroStep[] workerSteps = new MicroStep[MaxResultSteps];
        private readonly MicroStep[] completedSteps = new MicroStep[MaxResultSteps];

        private readonly object stateLock = new object();
        private readonly object workerSync = new object();

        private ushort currentGen;
        private int heapSize;

        // Lifecycle state protected by stateLock
        private int searchGeneration;
        private CancellationTokenSource activeCts;
        private Task activeTask;
        private bool isSearching;
        private bool hasCompletedResult;
        private bool resultFound;
        private int resultLen;

        public bool IsSearching
        {
            get
            {
                lock (stateLock)
                {
                    return isSearching;
                }
            }
        }

        public bool HasCompletedResult
        {
            get
            {
                lock (stateLock)
                {
                    return hasCompletedResult;
                }
            }
        }

        /// <summary>
        /// Captures a 96x96 tile snapshot on the main thread (&lt; 0.08ms) and launches a background
        /// coarse-state A* escape search on the thread pool. Worker never touches Main.tile.
        /// </summary>
        public bool BeginEscapeAsync(int startTx, int startTy, int goalTx, int goalTy, AgentMobilityProfile prof)
        {
            Cancel();

            int maxTilesX = Main.maxTilesX;
            int maxTilesY = Main.maxTilesY;
            if (maxTilesX < GridW + 8 || maxTilesY < GridH + 8)
                return false;

            int originX = startTx - (GridW >> 1);
            int originY = startTy - (GridH >> 1);
            int maxOriginX = maxTilesX - GridW - 2;
            int maxOriginY = maxTilesY - GridH - 2;
            if (originX < 2) originX = 2;
            else if (originX > maxOriginX) originX = maxOriginX;
            if (originY < 2) originY = 2;
            else if (originY > maxOriginY) originY = maxOriginY;

            int startLx = startTx - originX;
            int startLy = startTy - originY;
            if (startLx < 1 || startLx > GridW - 3 || startLy < 3 || startLy > GridH - 2)
                return false;

            byte[] grid = null;
            int slotIndex = -1;
            lock (stateLock)
            {
                if (!snapshotAInUse)
                {
                    snapshotAInUse = true;
                    grid = snapshotA;
                    slotIndex = 0;
                }
                else if (!snapshotBInUse)
                {
                    snapshotBInUse = true;
                    grid = snapshotB;
                    slotIndex = 1;
                }
                else
                {
                    return false;
                }
            }

            int surfaceY = (int)Main.worldSurface;
            int digMinWorldY = surfaceY + 18;

            try
            {
                CaptureSnapshot(grid, originX, originY, digMinWorldY, maxTilesX, maxTilesY, ref prof);
            }
            catch
            {
                ReleaseSnapshotSlot(slotIndex);
                return false;
            }

            SearchParams job;
            job.OriginX = originX;
            job.OriginY = originY;
            job.StartLx = startLx;
            job.StartLy = startLy;
            job.StartTx = startTx;
            job.StartTy = startTy;
            job.GoalTx = goalTx;
            job.GoalTy = goalTy;
            job.DigMinWorldY = digMinWorldY;
            job.MaxTilesX = maxTilesX;
            job.MaxTilesY = maxTilesY;
            job.Profile = prof;

            CancellationTokenSource cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;

            lock (stateLock)
            {
                searchGeneration++;
                int myGen = searchGeneration;
                activeCts = cts;
                isSearching = true;
                hasCompletedResult = false;
                resultFound = false;
                resultLen = 0;
                activeTask = Task.Run(() => RunWorker(job, grid, slotIndex, myGen, token));
            }

            return true;
        }

        /// <summary>
        /// Non-blocking main-thread consumption of the completed escape path.
        /// Clears HasCompletedResult upon consumption whether an escape path was found or exhausted.
        /// </summary>
        public bool TryConsumeEscapePath(MicroStep[] outSteps, int maxLen, out int outLen)
        {
            outLen = 0;
            lock (stateLock)
            {
                if (!hasCompletedResult)
                    return false;

                hasCompletedResult = false;
                bool found = resultFound;
                int len = resultLen;
                resultFound = false;
                resultLen = 0;

                if (!found || len <= 0 || outSteps == null || maxLen <= 0)
                    return false;

                int cap = maxLen < outSteps.Length ? maxLen : outSteps.Length;
                int count = len < cap ? len : cap;
                for (int i = 0; i < count; i++)
                    outSteps[i] = completedSteps[i];
                outLen = count;
                return count > 0;
            }
        }

        /// <summary>
        /// Cancels any active background escape search safely with zero CancellationTokenSource leaks.
        /// </summary>
        public void Cancel()
        {
            CancellationTokenSource oldCts;
            Task oldTask;

            lock (stateLock)
            {
                searchGeneration++;
                oldCts = activeCts;
                oldTask = activeTask;
                activeCts = null;
                activeTask = null;
                isSearching = false;
                hasCompletedResult = false;
                resultFound = false;
                resultLen = 0;
            }

            if (oldCts != null)
            {
                try { oldCts.Cancel(); }
                catch { }

                if (oldTask != null)
                {
                    oldTask.ContinueWith(t =>
                    {
                        Exception ignored = t.Exception;
                        try { oldCts.Dispose(); }
                        catch { }
                    }, TaskScheduler.Default);
                }
                else
                {
                    try { oldCts.Dispose(); }
                    catch { }
                }
            }
        }

        private void ReleaseSnapshotSlot(int slotIndex)
        {
            lock (stateLock)
            {
                if (slotIndex == 0)
                    snapshotAInUse = false;
                else if (slotIndex == 1)
                    snapshotBInUse = false;
            }
        }

        // =========================================================================
        // MAIN-THREAD FAST TILE SNAPSHOT (< 0.08ms for 9,216 tiles)
        // =========================================================================

        private static void CaptureSnapshot(
            byte[] grid,
            int originX,
            int originY,
            int digMinWorldY,
            int maxTilesX,
            int maxTilesY,
            ref AgentMobilityProfile prof)
        {
            bool[] tileSolid = Main.tileSolid;
            bool[] tileSolidTop = Main.tileSolidTop;
            bool[] tileRope = Main.tileRope;
            bool[] tileFrameImp = Main.tileFrameImportant;
            bool[] tileHammer = Main.tileHammer;
            bool[] tileAxe = Main.tileAxe;
            bool[] tileDungeon = Main.tileDungeon;
            bool[] platforms = TileID.Sets.Platforms;
            bool[] falling = TileID.Sets.Falling;
            bool[] boulders = TileID.Sets.Boulders;
            int[] openDoorIds = TileID.Sets.OpenDoorID;
            int[] closeDoorIds = TileID.Sets.CloseDoorID;

            int solidLen = tileSolid.Length;
            int solidTopLen = tileSolidTop.Length;
            int ropeLen = tileRope.Length;
            int frameImpLen = tileFrameImp.Length;
            int hammerLen = tileHammer.Length;
            int axeLen = tileAxe.Length;
            int dungeonLen = tileDungeon.Length;
            int platLen = platforms.Length;
            int fallLen = falling.Length;
            int boulderLen = boulders.Length;
            int openDoorLen = openDoorIds.Length;
            int closeDoorLen = closeDoorIds.Length;

            bool allowDig = prof.AllowTerrainEdit && prof.PickPower > 0;
            int pickPower = prof.PickPower;
            bool lavaImmune = prof.LavaImmune;
            bool shimmerImmune = prof.ShimmerImmune;
            bool downedSkeletron = NPC.downedBoss3;
            bool downedPlantera = NPC.downedPlantBoss;
            int spawnX = Main.spawnTileX;
            int spawnY = Main.spawnTileY;
            int maxSafeX = maxTilesX - 4;
            int maxSafeY = maxTilesY - 4;
            int hellstoneCutoffY = maxTilesY - 200;

            for (int ly = 0; ly < GridH; ly++)
            {
                int wy = originY + ly;
                int rowBase = ly * GridW;
                bool rowInBounds = wy >= 4 && wy < maxSafeY;
                bool rowAllowDig = allowDig && wy > digMinWorldY;

                for (int lx = 0; lx < GridW; lx++)
                {
                    int wx = originX + lx;
                    int idx = rowBase + lx;

                    if (!rowInBounds || wx < 4 || wx >= maxSafeX)
                    {
                        grid[idx] = CellHazard;
                        continue;
                    }

                    Tile t = Main.tile[wx, wy];

                    if (t.HasUnactuatedTile)
                    {
                        int tt = t.TileType;

                        // 1. Closed doors & tall gates
                        if (tt == TileID.ClosedDoor ||
                            tt == TileID.TallGateClosed ||
                            (tt < openDoorLen && openDoorIds[tt] >= 0))
                        {
                            if (WorldGen.IsLockedDoor(t) ||
                                (tt == TileID.ClosedDoor && t.TileFrameY >= 594 && t.TileFrameY < 648 && !downedPlantera))
                            {
                                grid[idx] = CellBlocked;
                            }
                            else
                            {
                                grid[idx] = CellDoor;
                            }
                            continue;
                        }

                        // 2. Open doors & gates
                        if (tt == TileID.OpenDoor ||
                            tt == TileID.TallGateOpen ||
                            tt == TileID.TrapdoorOpen ||
                            (tt < closeDoorLen && closeDoorIds[tt] >= 0))
                        {
                            grid[idx] = CellAir;
                            continue;
                        }

                        // 3. Ropes
                        if (tt < ropeLen && tileRope[tt])
                        {
                            grid[idx] = CellRope;
                            continue;
                        }

                        // 4. Platforms & solid-top tiles
                        if ((tt < platLen && platforms[tt]) ||
                            (tt < solidTopLen && tileSolidTop[tt]))
                        {
                            grid[idx] = CellPlatform;
                            continue;
                        }

                        // 5. Dangerous traps / spikes / thorns / boulders / boss triggers
                        if ((tt < boulderLen && boulders[tt]) ||
                            tt == TileID.Spikes ||
                            tt == TileID.WoodenSpikes ||
                            tt == TileID.CorruptThorns ||
                            tt == TileID.CrimsonThorns ||
                            tt == TileID.JungleThorns ||
                            tt == TileID.PlanteraThorns ||
                            tt == TileID.Explosives ||
                            tt == TileID.LandMine ||
                            tt == TileID.GeyserTrap ||
                            tt == TileID.Traps ||
                            tt == TileID.RollingCactus ||
                            tt == TileID.Larva ||
                            tt == TileID.PlanteraBulb)
                        {
                            grid[idx] = CellHazard;
                            continue;
                        }

                        // 6. Solid blocking tiles (diggable ONLY underground when wy > worldSurface + 18)
                        if (tt < solidLen && tileSolid[tt] && !(tt < solidTopLen && tileSolidTop[tt]))
                        {
                            byte solidCell = CellBlocked;
                            if (rowAllowDig &&
                                !(tt < frameImpLen && tileFrameImp[tt]) &&
                                !(tt < hammerLen && tileHammer[tt]) &&
                                !(tt < axeLen && tileAxe[tt]) &&
                                !(tt < fallLen && falling[tt]) &&
                                !(tt == TileID.Hellstone && wy >= hellstoneCutoffY) &&
                                !(tt < dungeonLen && tileDungeon[tt] && (!downedSkeletron || pickPower < 100)) &&
                                !(tt == TileID.LihzahrdBrick && (!downedPlantera || pickPower < 210)) &&
                                !(Math.Abs(wx - spawnX) <= 62 && Math.Abs(wy - spawnY) <= 62) &&
                                FastCanPickTile(tt, pickPower))
                            {
                                // Protect chests/furniture/falling sand directly above and avoid lava/shimmer breach
                                Tile above = Main.tile[wx, wy - 1];
                                bool unsafeNeighbor = false;
                                if (above.HasTile)
                                {
                                    int at = above.TileType;
                                    if ((at < frameImpLen && tileFrameImp[at]) || (at < fallLen && falling[at]))
                                        unsafeNeighbor = true;
                                }
                                if (!unsafeNeighbor && above.LiquidAmount >= 16 &&
                                    (above.LiquidType == LiquidID.Lava || above.LiquidType == LiquidID.Shimmer))
                                {
                                    unsafeNeighbor = true;
                                }
                                if (!unsafeNeighbor)
                                {
                                    Tile left = Main.tile[wx - 1, wy];
                                    Tile right = Main.tile[wx + 1, wy];
                                    if ((left.LiquidAmount >= 16 && (left.LiquidType == LiquidID.Lava || left.LiquidType == LiquidID.Shimmer)) ||
                                        (right.LiquidAmount >= 16 && (right.LiquidType == LiquidID.Lava || right.LiquidType == LiquidID.Shimmer)))
                                    {
                                        unsafeNeighbor = true;
                                    }
                                }

                                if (!unsafeNeighbor)
                                    solidCell = CellSolidDiggable;
                            }

                            grid[idx] = solidCell;
                            continue;
                        }
                    }

                    // 7. Liquids in non-solid space
                    if (t.LiquidAmount >= 16)
                    {
                        int lt = t.LiquidType;
                        if (lt == LiquidID.Lava)
                        {
                            grid[idx] = lavaImmune ? CellWater : CellHazard;
                            continue;
                        }
                        if (lt == LiquidID.Shimmer)
                        {
                            grid[idx] = shimmerImmune ? CellWater : CellHazard;
                            continue;
                        }
                        if (t.LiquidAmount >= 32 && (lt == LiquidID.Water || lt == LiquidID.Honey))
                        {
                            grid[idx] = CellWater;
                            continue;
                        }
                    }

                    grid[idx] = CellAir;
                }
            }
        }

        private static bool FastCanPickTile(int tt, int pickPower)
        {
            switch (tt)
            {
                case TileID.Meteorite:
                    return pickPower >= 50;
                case TileID.Demonite:
                case TileID.Crimtane:
                case TileID.Obsidian:
                    return pickPower >= 55;
                case TileID.Ebonstone:
                case TileID.Crimstone:
                case TileID.Pearlstone:
                case TileID.Hellstone:
                case TileID.DesertFossil:
                    return pickPower >= 65;
                case TileID.Cobalt:
                case TileID.Palladium:
                    return pickPower >= 100;
                case TileID.Mythril:
                case TileID.Orichalcum:
                    return pickPower >= 110;
                case TileID.Adamantite:
                case TileID.Titanium:
                    return pickPower >= 150;
                case TileID.Chlorophyte:
                    return pickPower >= 200;
                case TileID.LihzahrdBrick:
                    return pickPower >= 210;
                case TileID.LihzahrdAltar:
                case TileID.DemonAltar:
                    return false;
                default:
                    if (tt >= TileID.Count)
                    {
                        ModTile mt = TileLoader.GetTile(tt);
                        if (mt != null && pickPower < mt.MinPick)
                            return false;
                    }
                    return true;
            }
        }

        // =========================================================================
        // BACKGROUND THREAD-POOL COARSE-STATE A* SOLVER
        // =========================================================================

        private void RunWorker(SearchParams job, byte[] grid, int slotIndex, int myGen, CancellationToken token)
        {
            CancellationTokenSource doneCts = null;

            try
            {
                lock (workerSync)
                {
                    bool found = false;
                    int stepCount = 0;

                    if (!token.IsCancellationRequested)
                    {
                        try
                        {
                            found = SolveCoarseAStar(ref job, grid, token, out stepCount);
                        }
                        catch
                        {
                            found = false;
                            stepCount = 0;
                        }
                    }

                    lock (stateLock)
                    {
                        if (slotIndex == 0)
                            snapshotAInUse = false;
                        else if (slotIndex == 1)
                            snapshotBInUse = false;

                        if (myGen == searchGeneration)
                        {
                            if (found && stepCount > 0)
                            {
                                for (int i = 0; i < stepCount; i++)
                                    completedSteps[i] = workerSteps[i];
                                resultFound = true;
                                resultLen = stepCount;
                            }
                            else
                            {
                                resultFound = false;
                                resultLen = 0;
                            }

                            isSearching = false;
                            hasCompletedResult = true;
                            doneCts = activeCts;
                            activeCts = null;
                            activeTask = null;
                        }
                    }
                }
            }
            catch
            {
                lock (stateLock)
                {
                    if (slotIndex == 0)
                        snapshotAInUse = false;
                    else if (slotIndex == 1)
                        snapshotBInUse = false;

                    if (myGen == searchGeneration)
                    {
                        resultFound = false;
                        resultLen = 0;
                        isSearching = false;
                        hasCompletedResult = true;
                        doneCts = activeCts;
                        activeCts = null;
                        activeTask = null;
                    }
                }
            }
            finally
            {
                if (doneCts != null)
                {
                    try { doneCts.Dispose(); }
                    catch { }
                }
            }
        }

        private bool SolveCoarseAStar(ref SearchParams job, byte[] grid, CancellationToken token, out int outStepCount)
        {
            outStepCount = 0;

            currentGen += 2;
            if (currentGen >= ushort.MaxValue - 4)
            {
                Array.Clear(stamp, 0, stamp.Length);
                currentGen = 2;
            }
            ushort openGen = currentGen;
            ushort closedGen = (ushort)(currentGen + 1);
            heapSize = 0;

            AgentMobilityProfile prof = job.Profile;
            int startLx = job.StartLx;
            int startLy = job.StartLy;
            int originX = job.OriginX;
            int originY = job.OriginY;
            int startTx = job.StartTx;
            int startTy = job.StartTy;
            int goalTx = job.GoalTx;
            int goalTy = job.GoalTy;
            int digMinWorldY = job.DigMinWorldY;

            int hStart = Math.Abs(startTx - goalTx) + Math.Abs(startTy - goalTy);
            int targetGoalH = hStart >= MinEscapeImprovement ? (hStart - MinEscapeImprovement) : 2;
            int openSkyTargetY = startTy - OpenSkyRiseTiles;

            int singleJumpH = Math.Clamp(prof.MaxJumpTilesY, 4, 16);
            int totalJumpH = Math.Clamp(singleJumpH + prof.ExtraJumpCount * Math.Max(4, singleJumpH - 2), singleJumpH, 22);
            int maxGapX = Math.Clamp(prof.MaxJumpHorizTiles + prof.ExtraJumpCount * 3, 4, 12);
            bool hasWings = prof.HasWings || prof.HasInfiniteFlight;
            int maxWingUnits = 0;
            if (hasWings)
            {
                int climbTiles = prof.HasInfiniteFlight
                    ? MaxWingClimbTiles
                    : (prof.WingTimeMax > 0 ? Math.Clamp(prof.WingTimeMax / 5, 6, MaxWingClimbTiles) : MaxWingClimbTiles);
                maxWingUnits = climbTiles * 2; // 2 units per vertical climb tile => up to 16 tiles climb
            }
            bool allowDig = prof.AllowTerrainEdit && prof.PickPower > 0;
            int safeFall = (prof.NoFallDamage || hasWings) ? 48 : Math.Clamp(prof.SafeFallTiles, 12, 48);

            ushort startState = (ushort)(startLy * GridW + startLx);
            gScore[startState] = 0f;
            parent[startState] = NoState;
            actionAndFlags[startState] = (byte)MicroAction.Walk;
            auxPacked[startState] = NoAux;
            wingSpent[startState] = 0;
            stamp[startState] = openGen;
            heapPos[startState] = NotInHeap;

            float startHeuristic = ComputeEscapeHeuristic(startTx, startTy, goalTx, goalTy, targetGoalH, openSkyTargetY);
            HeapPushOrDecrease(startState, HeuristicWeight * startHeuristic);

            ushort foundGoal = NoState;
            int expansions = 0;

            while (heapSize > 0 && expansions < MaxExpansions)
            {
                if ((expansions & 31) == 0 && token.IsCancellationRequested)
                    return false;

                ushort u = HeapPopMin();
                if (stamp[u] == closedGen)
                    continue;
                stamp[u] = closedGen;
                expansions++;

                int ly = u / GridW;
                int lx = u - ly * GridW;
                int wx = originX + lx;
                int wy = originY + ly;

                // Goal condition: improved Manhattan distance by >= 14 tiles OR escaped into open sky/shaft (y <= startTy - 10)
                if (u != startState)
                {
                    int hNow = Math.Abs(wx - goalTx) + Math.Abs(wy - goalTy);
                    bool supported = HasFloor(grid, lx, ly, ref prof) || HasRopeInBox(grid, lx, ly) || IsInWater(grid, lx, ly);
                    bool improvedGoal = (hStart >= MinEscapeImprovement)
                        ? (hNow <= hStart - MinEscapeImprovement)
                        : (hNow <= 2);

                    if (improvedGoal && (supported || hasWings))
                    {
                        foundGoal = u;
                        break;
                    }

                    if (wy <= openSkyTargetY && (supported || hasWings) && HasOpenHeadroomAbove(grid, lx, ly))
                    {
                        foundGoal = u;
                        break;
                    }
                }

                float gU = gScore[u];
                byte curWing = wingSpent[u];

                bool platOnly;
                bool hasFloorHere = HasFloorDetail(grid, lx, ly, ref prof, out platOnly);
                bool hasRopeHere = HasRopeInBox(grid, lx, ly);
                bool inWaterHere = IsInWater(grid, lx, ly);
                bool groundedOrSupported = hasFloorHere || hasRopeHere || inWaterHere;
                if (groundedOrSupported)
                    curWing = 0;

                // 1. Walk, StepUp, OpenDoor, Drop-off-ledge (+/-1)
                if (groundedOrSupported || u == startState)
                {
                    for (int dx = -1; dx <= 1; dx += 2)
                    {
                        int nlx = lx + dx;
                        if (nlx < 1 || nlx > GridW - 3)
                            continue;

                        // 1a. Horizontal Walk / Drop-off-ledge
                        if (IsBoxPassable(grid, nlx, ly))
                        {
                            bool dstFloor = HasFloor(grid, nlx, ly, ref prof);
                            bool dstRope = HasRopeInBox(grid, nlx, ly);
                            bool dstWater = IsInWater(grid, nlx, ly);
                            if (dstFloor || dstRope || dstWater)
                            {
                                MicroAction act = dstWater ? MicroAction.Swim : MicroAction.Walk;
                                float stepCost = dstWater ? 1.4f : 1.0f;
                                Relax(u, nlx, ly, gU + stepCost, act, NoAux, 0, 0,
                                    openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                            }
                            else
                            {
                                TryDropScan(u, nlx, ly, gU, false, safeFall, ref prof, grid,
                                    openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                            }
                        }
                        else
                        {
                            // 1b. OpenDoor
                            TryOpenDoor(u, nlx, ly, gU, ref prof, grid,
                                openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                        }

                        // 1c. StepUp (+/-1, -1)
                        if (ly > 3 && IsRowPassable(grid, lx, ly - 3) && IsBoxPassable(grid, nlx, ly - 1))
                        {
                            if (HasFloor(grid, nlx, ly - 1, ref prof) || HasRopeInBox(grid, nlx, ly - 1))
                            {
                                Relax(u, nlx, ly - 1, gU + 1.35f, MicroAction.StepUp, NoAux, 0, 0,
                                    openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                            }
                        }
                    }
                }

                // 2. Drop straight down through platform (or mid-air start recovery)
                if ((hasFloorHere && platOnly) || (!hasFloorHere && !hasRopeHere && !inWaterHere && u == startState))
                {
                    TryDropScan(u, lx, ly, gU, hasFloorHere && platOnly, safeFall, ref prof, grid,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }

                // 3. Swim moves when submerged in water
                if (inWaterHere)
                {
                    ExpandSwim(u, lx, ly, gU, ref prof, grid,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }

                // 4. Jump / DoubleJump (up to prof.MaxJumpTilesY + extra jumps)
                if (hasFloorHere || hasRopeHere || (inWaterHere && IsSurfaceWater(grid, lx, ly)))
                {
                    ExpandJump(u, lx, ly, gU, singleJumpH, totalJumpH, maxGapX, ref prof, grid,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }

                // 5. WingFly (up to 16 tiles climb when prof.HasWings)
                if (hasWings && curWing <= maxWingUnits)
                {
                    ExpandWingFly(u, lx, ly, gU, curWing, maxWingUnits, prof.HasInfiniteFlight, ref prof, grid,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }

                // 6. ClimbRope (up/down existing rope)
                if (hasRopeHere || (ly > 3 && HasRopeInBox(grid, lx, ly - 1)))
                {
                    ExpandClimbRope(u, lx, ly, gU, hasRopeHere, ref prof, grid,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }

                // 7. Underground DigWalk & DigDiagUp (STRICTLY ONLY when wy > Main.worldSurface + 18!)
                if (allowDig && wy > digMinWorldY && (groundedOrSupported || u == startState))
                {
                    ExpandUndergroundDig(u, lx, ly, wy, digMinWorldY, gU, ref prof, grid,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }
            }

            if (foundGoal == NoState)
                return false;

            // Reconstruct step sequence
            int revLen = 0;
            ushort cur = foundGoal;
            while (cur != NoState && cur != startState && revLen < MaxResultSteps)
            {
                revBuf[revLen++] = cur;
                cur = parent[cur];
            }

            if (revLen == 0)
                return false;

            int prevTx = startTx;
            int prevTy = startTy;
            for (int i = 0; i < revLen; i++)
            {
                ushort s = revBuf[revLen - 1 - i];
                int sly = s / GridW;
                int slx = s - sly * GridW;
                int tx = originX + slx;
                int ty = originY + sly;

                ushort ax = 0;
                ushort ay = 0;
                ushort packedAux = auxPacked[s];
                if (packedAux != NoAux)
                {
                    int auxLx = packedAux & 0xFF;
                    int auxLy = (packedAux >> 8) & 0xFF;
                    ax = (ushort)Math.Clamp(originX + auxLx, 0, job.MaxTilesX - 1);
                    ay = (ushort)Math.Clamp(originY + auxLy, 0, job.MaxTilesY - 1);
                }

                byte af = actionAndFlags[s];
                MicroAction act = (MicroAction)(af & 0x1F);
                byte fl = (byte)((af >> 5) & 0x07);

                MicroStep step;
                step.TargetX = (ushort)tx;
                step.TargetY = (ushort)ty;
                step.AuxX = ax;
                step.AuxY = ay;
                step.Action = act;
                step.ExpectedTicks = EstimateStepTicks(act, prevTx, prevTy, tx, ty);
                step.Flags = fl;
                step.ExtraData = 0;
                workerSteps[i] = step;

                prevTx = tx;
                prevTy = ty;
            }

            outStepCount = revLen;
            return true;
        }

        // =========================================================================
        // TRANSITION EXPANDERS
        // =========================================================================

        private void TryOpenDoor(
            ushort u, int nlx, int ly, float gU, ref AgentMobilityProfile prof, byte[] grid,
            ushort openGen, ushort closedGen, int originX, int originY, int goalTx, int goalTy, int targetGoalH, int openSkyTargetY)
        {
            bool foundDoor = false;
            int doorLx = 0;
            int doorLy = 0;

            for (int ty = ly - 2; ty <= ly; ty++)
            {
                int row = ty * GridW;
                for (int tx = nlx; tx <= nlx + 1; tx++)
                {
                    byte c = grid[row + tx];
                    if (c == CellDoor)
                    {
                        foundDoor = true;
                        doorLx = tx;
                        doorLy = ty;
                    }
                    else if (!IsCellPassable(c))
                    {
                        return;
                    }
                }
            }

            if (!foundDoor)
                return;

            if (!HasFloor(grid, nlx, ly, ref prof) && !HasRopeInBox(grid, nlx, ly) && !IsInWater(grid, nlx, ly))
                return;

            ushort aux = (ushort)((doorLy << 8) | doorLx);
            Relax(u, nlx, ly, gU + 1.5f, MicroAction.OpenDoor, aux, 0, 0,
                openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
        }

        private void TryDropScan(
            ushort u, int nlx, int startLy, float gU, bool startHoldDown, int safeFall, ref AgentMobilityProfile prof, byte[] grid,
            ushort openGen, ushort closedGen, int originX, int originY, int goalTx, int goalTy, int targetGoalH, int openSkyTargetY)
        {
            int maxDrop = Math.Min(GridH - 2 - startLy, safeFall);
            if (maxDrop <= 0)
                return;

            bool holdDown = startHoldDown;

            for (int drop = 1; drop <= maxDrop; drop++)
            {
                int nly = startLy + drop;
                int row = nly * GridW;
                byte b0 = grid[row + nlx];
                byte b1 = grid[row + nlx + 1];

                if (!IsCellPassable(b0) || !IsCellPassable(b1))
                    return;

                byte fl = holdDown ? FlagHoldDownDrop : (byte)0;

                // Safe water landing breaks fall damage
                if (b0 == CellWater || b1 == CellWater)
                {
                    Relax(u, nlx, nly, gU + 0.9f * drop + 0.6f, MicroAction.Drop, NoAux, fl, 0,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                    return;
                }

                // Grab rope mid-drop
                if (b0 == CellRope || b1 == CellRope)
                {
                    Relax(u, nlx, nly, gU + 0.9f * drop + 0.8f, MicroAction.Drop, NoAux, fl, 0,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }

                // Check floor directly beneath
                int floorRow = (nly + 1) * GridW;
                byte f0 = grid[floorRow + nlx];
                byte f1 = grid[floorRow + nlx + 1];
                if (f0 == CellHazard || f1 == CellHazard)
                    return;

                bool platOnly;
                if (HasFloorDetail(grid, nlx, nly, ref prof, out platOnly))
                {
                    Relax(u, nlx, nly, gU + 0.9f * drop + 0.5f, MicroAction.Drop, NoAux, fl, 0,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);

                    if (!platOnly)
                        return;

                    holdDown = true;
                }
            }
        }

        private void ExpandSwim(
            ushort u, int lx, int ly, float gU, ref AgentMobilityProfile prof, byte[] grid,
            ushort openGen, ushort closedGen, int originX, int originY, int goalTx, int goalTy, int targetGoalH, int openSkyTargetY)
        {
            float upCost = prof.CanSwim ? 1.15f : 1.7f;
            float downCost = prof.CanSwim ? 1.05f : 1.4f;

            // Swim up
            if (ly > 3 && IsBoxPassable(grid, lx, ly - 1) && (IsInWater(grid, lx, ly - 1) || HasRopeInBox(grid, lx, ly - 1)))
            {
                Relax(u, lx, ly - 1, gU + upCost, MicroAction.Swim, NoAux, 0, 0,
                    openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
            }

            // Swim down
            if (ly < GridH - 2 && IsBoxPassable(grid, lx, ly + 1) && IsInWater(grid, lx, ly + 1))
            {
                Relax(u, lx, ly + 1, gU + downCost, MicroAction.Swim, NoAux, 0, 0,
                    openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
            }

            // Swim diagonals
            for (int dx = -1; dx <= 1; dx += 2)
            {
                int nlx = lx + dx;
                if (nlx < 1 || nlx > GridW - 3)
                    continue;
                if (ly > 3 && IsBoxPassable(grid, nlx, ly - 1) && (IsInWater(grid, nlx, ly - 1) || HasFloor(grid, nlx, ly - 1, ref prof)))
                {
                    Relax(u, nlx, ly - 1, gU + upCost + 0.35f, MicroAction.Swim, NoAux, 0, 0,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }
                if (ly < GridH - 2 && IsBoxPassable(grid, nlx, ly + 1) && IsInWater(grid, nlx, ly + 1))
                {
                    Relax(u, nlx, ly + 1, gU + downCost + 0.35f, MicroAction.Swim, NoAux, 0, 0,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }
            }
        }

        private void ExpandJump(
            ushort u, int lx, int ly, float gU, int singleJumpH, int totalJumpH, int maxGapX,
            ref AgentMobilityProfile prof, byte[] grid,
            ushort openGen, ushort closedGen, int originX, int originY, int goalTx, int goalTy, int targetGoalH, int openSkyTargetY)
        {
            int maxHead = 0;
            int maxRise = Math.Min(totalJumpH, ly - 3);
            for (int r = 1; r <= maxRise; r++)
            {
                if (!IsRowPassable(grid, lx, ly - 2 - r))
                    break;
                maxHead = r;
            }

            if (maxHead <= 0)
                return;

            // Straight-up jump onto overhead platform or rope (key for multi-story houses and shafts!)
            for (int rise = 2; rise <= maxHead; rise++)
            {
                int tly = ly - rise;
                if (HasFloor(grid, lx, tly, ref prof) || HasRopeInBox(grid, lx, tly))
                {
                    MicroAction act = (rise <= singleJumpH) ? MicroAction.Jump : MicroAction.DoubleJump;
                    float cost = 1.2f * rise + (act == MicroAction.DoubleJump ? 1.4f : 0.8f);
                    Relax(u, lx, tly, gU + cost, act, NoAux, 0, 0,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }
            }

            for (int dir = -1; dir <= 1; dir += 2)
            {
                // Climb onto elevated ledges / overhangs
                for (int rise = 2; rise <= maxHead; rise++)
                {
                    int tly = ly - rise;
                    for (int stepX = 1; stepX <= 3; stepX++)
                    {
                        int tlx = lx + dir * stepX;
                        if (tlx < 1 || tlx > GridW - 3)
                            break;
                        if (!IsBoxPassable(grid, tlx, tly))
                            break;

                        if (HasFloor(grid, tlx, tly, ref prof) || HasRopeInBox(grid, tlx, tly))
                        {
                            MicroAction act = (rise <= singleJumpH) ? MicroAction.Jump : MicroAction.DoubleJump;
                            float cost = 1.2f * rise + 1.05f * stepX + (act == MicroAction.DoubleJump ? 1.4f : 0.7f);
                            Relax(u, tlx, tly, gU + cost, act, NoAux, 0, 0,
                                openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                        }
                    }
                }

                // Gap leap across pits / hazards / water
                int aheadLx = lx + dir;
                if (aheadLx < 1 || aheadLx > GridW - 3)
                    continue;
                if (!IsBoxPassable(grid, aheadLx, ly))
                    continue;
                if (HasFloor(grid, aheadLx, ly, ref prof) && !IsInWater(grid, aheadLx, ly))
                    continue;

                int cappedGap = Math.Min(maxGapX, 8);
                int minDy = -Math.Min(maxHead, Math.Max(2, singleJumpH - 1));
                int maxDy = Math.Min(3, GridH - 2 - ly);

                for (int dist = 2; dist <= cappedGap; dist++)
                {
                    int tlx = lx + dir * dist;
                    if (tlx < 1 || tlx > GridW - 3)
                        break;

                    for (int dy = minDy; dy <= maxDy; dy++)
                    {
                        int tly = ly + dy;
                        if (tly < 3 || tly > GridH - 2)
                            continue;
                        if (!IsBoxPassable(grid, tlx, tly))
                            continue;
                        if (!HasFloor(grid, tlx, tly, ref prof) && !HasRopeInBox(grid, tlx, tly))
                            continue;

                        bool needsDouble = dist > prof.MaxJumpHorizTiles || -dy > singleJumpH - 2;
                        if (needsDouble && prof.ExtraJumpCount <= 0)
                            continue;

                        int arcLift = Math.Min(maxHead, Math.Max(1, Math.Min(singleJumpH - 1, 1 + (dist >> 2))));
                        int peakLy = Math.Max(3, Math.Min(ly, tly) - arcLift);
                        if (!IsJumpArcPassable(grid, lx, ly, tlx, tly, peakLy))
                            continue;

                        MicroAction act = needsDouble ? MicroAction.DoubleJump : MicroAction.Jump;
                        float cost = 1.1f * (dist + Math.Abs(dy)) + (needsDouble ? 1.8f : 1.0f);
                        Relax(u, tlx, tly, gU + cost, act, NoAux, 0, 0,
                            openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                    }
                }
            }
        }

        private void ExpandWingFly(
            ushort u, int lx, int ly, float gU, byte curWing, int maxWingUnits, bool infiniteFlight,
            ref AgentMobilityProfile prof, byte[] grid,
            ushort openGen, ushort closedGen, int originX, int originY, int goalTx, int goalTy, int targetGoalH, int openSkyTargetY)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                int nly = ly + dy;
                if (nly < 3 || nly > GridH - 2)
                    continue;

                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0)
                        continue;

                    int nlx = lx + dx;
                    if (nlx < 1 || nlx > GridW - 3)
                        continue;

                    int unitCost = (dy < 0) ? 2 : (dy == 0 ? 1 : 0);
                    int nextWingInt = infiniteFlight ? 0 : (curWing + unitCost);
                    if (nextWingInt > maxWingUnits)
                        continue;

                    if (!IsBoxPassable(grid, nlx, nly))
                        continue;

                    // Prevent diagonal corner clipping through solid walls
                    if (dx != 0 && dy != 0)
                    {
                        if (!IsBoxPassable(grid, nlx, ly) && !IsBoxPassable(grid, lx, nly))
                            continue;
                    }

                    bool resetsFlight = HasFloor(grid, nlx, nly, ref prof) || HasRopeInBox(grid, nlx, nly) || IsInWater(grid, nlx, nly);
                    byte nextWing = resetsFlight ? (byte)0 : (byte)nextWingInt;

                    int md = Math.Abs(dx) + Math.Abs(dy);
                    float cost = 1.15f * md + (dy < 0 ? 0.35f : 0.1f) + nextWing * 0.01f;
                    Relax(u, nlx, nly, gU + cost, MicroAction.WingFly, NoAux, 0, nextWing,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }
            }
        }

        private void ExpandClimbRope(
            ushort u, int lx, int ly, float gU, bool onRope, ref AgentMobilityProfile prof, byte[] grid,
            ushort openGen, ushort closedGen, int originX, int originY, int goalTx, int goalTy, int targetGoalH, int openSkyTargetY)
        {
            // Climb Up (0, -1)
            if (ly > 3 && IsBoxPassable(grid, lx, ly - 1))
            {
                bool ropeAbove = HasRopeInBox(grid, lx, ly - 1);
                if (ropeAbove || (onRope && HasFloor(grid, lx, ly - 1, ref prof)))
                {
                    Relax(u, lx, ly - 1, gU + 1.15f, MicroAction.ClimbRope, NoAux, 0, 0,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }
            }

            // Climb Down (0, +1)
            if (onRope && ly < GridH - 2 && IsBoxPassable(grid, lx, ly + 1))
            {
                if (HasRopeInBox(grid, lx, ly + 1) || HasFloor(grid, lx, ly + 1, ref prof))
                {
                    Relax(u, lx, ly + 1, gU + 1.05f, MicroAction.ClimbRope, NoAux, 0, 0,
                        openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                }
            }
        }

        private void ExpandUndergroundDig(
            ushort u, int lx, int ly, int wy, int digMinWorldY, float gU, ref AgentMobilityProfile prof, byte[] grid,
            ushort openGen, ushort closedGen, int originX, int originY, int goalTx, int goalTy, int targetGoalH, int openSkyTargetY)
        {
            for (int dx = -1; dx <= 1; dx += 2)
            {
                int nlx = lx + dx;
                if (nlx < 1 || nlx > GridW - 3)
                    continue;

                // 1. DigWalk (+/-1, 0)
                if (HasFloor(grid, nlx, ly, ref prof) || HasRopeInBox(grid, nlx, ly) || IsInWater(grid, nlx, ly))
                {
                    int digCount, digLx, digLy;
                    if (EvaluateDigBox(grid, nlx, ly, out digCount, out digLx, out digLy))
                    {
                        ushort aux = (ushort)((digLy << 8) | digLx);
                        float cost = 4.5f + digCount * 3.0f;
                        Relax(u, nlx, ly, gU + cost, MicroAction.DigWalk, aux, 0, 0,
                            openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                    }
                }

                // 2. DigDiagUp (+/-1, -1) — strictly underground (wy - 1 > worldSurface + 18)
                if (ly > 3 && (wy - 1) > digMinWorldY && HasFloor(grid, nlx, ly - 1, ref prof))
                {
                    int headCount, headLx, headLy;
                    int boxCount, boxLx, boxLy;
                    if (EvaluateDigRow(grid, lx, ly - 3, out headCount, out headLx, out headLy) &&
                        EvaluateDigBoxAllowZero(grid, nlx, ly - 1, out boxCount, out boxLx, out boxLy))
                    {
                        int totalDig = headCount + boxCount;
                        if (totalDig > 0)
                        {
                            int digLx = boxCount > 0 ? boxLx : headLx;
                            int digLy = boxCount > 0 ? boxLy : headLy;
                            ushort aux = (ushort)((digLy << 8) | digLx);
                            float cost = 6.0f + totalDig * 3.0f;
                            Relax(u, nlx, ly - 1, gU + cost, MicroAction.DigDiagUp, aux, 0, 0,
                                openGen, closedGen, originX, originY, goalTx, goalTy, targetGoalH, openSkyTargetY);
                        }
                    }
                }
            }
        }

        // =========================================================================
        // SNAPSHOT GEOMETRY HELPERS (PURE LOCAL ARRAY READS — 100% THREAD-SAFE)
        // =========================================================================

        private static bool IsCellPassable(byte c)
        {
            return c == CellAir || c == CellPlatform || c == CellRope || c == CellWater;
        }

        private static bool IsRowPassable(byte[] grid, int lx, int ly)
        {
            if (ly < 0 || ly >= GridH || lx < 0 || lx + 1 >= GridW)
                return false;
            int row = ly * GridW;
            return IsCellPassable(grid[row + lx]) && IsCellPassable(grid[row + lx + 1]);
        }

        private static bool IsBoxPassable(byte[] grid, int lx, int ly)
        {
            if (lx < 0 || lx + 1 >= GridW || ly < 2 || ly >= GridH)
                return false;
            int r0 = (ly - 2) * GridW;
            int r1 = (ly - 1) * GridW;
            int r2 = ly * GridW;
            return IsCellPassable(grid[r0 + lx]) && IsCellPassable(grid[r0 + lx + 1]) &&
                   IsCellPassable(grid[r1 + lx]) && IsCellPassable(grid[r1 + lx + 1]) &&
                   IsCellPassable(grid[r2 + lx]) && IsCellPassable(grid[r2 + lx + 1]);
        }

        private static bool IsInWater(byte[] grid, int lx, int ly)
        {
            int row = ly * GridW;
            return grid[row + lx] == CellWater || grid[row + lx + 1] == CellWater;
        }

        private static bool IsSurfaceWater(byte[] grid, int lx, int ly)
        {
            int headRow = (ly - 2) * GridW;
            return grid[headRow + lx] != CellWater && grid[headRow + lx + 1] != CellWater;
        }

        private static bool HasRopeInBox(byte[] grid, int lx, int ly)
        {
            int r0 = (ly - 2) * GridW;
            int r1 = (ly - 1) * GridW;
            int r2 = ly * GridW;
            return grid[r0 + lx] == CellRope || grid[r0 + lx + 1] == CellRope ||
                   grid[r1 + lx] == CellRope || grid[r1 + lx + 1] == CellRope ||
                   grid[r2 + lx] == CellRope || grid[r2 + lx + 1] == CellRope;
        }

        private static bool HasFloor(byte[] grid, int lx, int ly, ref AgentMobilityProfile prof)
        {
            bool platOnly;
            return HasFloorDetail(grid, lx, ly, ref prof, out platOnly);
        }

        private static bool HasFloorDetail(byte[] grid, int lx, int ly, ref AgentMobilityProfile prof, out bool platOnly)
        {
            platOnly = false;
            if (ly + 1 >= GridH)
                return false;

            bool submerged = IsInWater(grid, lx, ly);
            bool waterWalk = !submerged && (prof.WaterWalkLava || prof.WaterWalkOnly);

            int floorRow = (ly + 1) * GridW;
            byte c0 = grid[floorRow + lx];
            byte c1 = grid[floorRow + lx + 1];

            bool s0 = c0 == CellSolidDiggable || c0 == CellBlocked || c0 == CellPlatform || (waterWalk && c0 == CellWater);
            bool s1 = c1 == CellSolidDiggable || c1 == CellBlocked || c1 == CellPlatform || (waterWalk && c1 == CellWater);
            if (!s0 && !s1)
                return false;

            bool p0 = c0 == CellPlatform;
            bool p1 = c1 == CellPlatform;
            platOnly = (!s0 || p0) && (!s1 || p1) && (p0 || p1);
            return true;
        }

        private static bool HasOpenHeadroomAbove(byte[] grid, int lx, int ly)
        {
            int top = ly - 8;
            if (top < 0)
                top = 0;
            int clearRows = 0;
            for (int y = ly - 3; y >= top; y--)
            {
                if (!IsRowPassable(grid, lx, y))
                    return false;
                clearRows++;
            }
            return clearRows >= 4 || top == 0;
        }

        private static bool IsJumpArcPassable(byte[] grid, int x0, int y0, int x1, int y1, int peakY)
        {
            int dx = x1 - x0;
            int steps = Math.Abs(dx);
            if (steps <= 1)
                return true;

            int dir = dx > 0 ? 1 : -1;
            int mid = steps >> 1;
            for (int i = 1; i < steps; i++)
            {
                int ix = x0 + dir * i;
                int iy;
                if (i <= mid)
                {
                    float t = mid > 0 ? (float)i / mid : 1f;
                    iy = y0 + (int)Math.Round((peakY - y0) * t);
                }
                else
                {
                    int rem = steps - mid;
                    float t = rem > 0 ? (float)(i - mid) / rem : 1f;
                    iy = peakY + (int)Math.Round((y1 - peakY) * t);
                }
                if (!IsBoxPassable(grid, ix, iy))
                    return false;
            }
            return true;
        }

        private static bool EvaluateDigBox(byte[] grid, int bx, int by, out int digCount, out int firstDigLx, out int firstDigLy)
        {
            if (!EvaluateDigBoxAllowZero(grid, bx, by, out digCount, out firstDigLx, out firstDigLy))
                return false;
            return digCount > 0;
        }

        private static bool EvaluateDigBoxAllowZero(byte[] grid, int bx, int by, out int digCount, out int firstDigLx, out int firstDigLy)
        {
            digCount = 0;
            firstDigLx = 0;
            firstDigLy = 0;

            for (int ty = by - 2; ty <= by; ty++)
            {
                int row = ty * GridW;
                for (int tx = bx; tx <= bx + 1; tx++)
                {
                    byte c = grid[row + tx];
                    if (c == CellSolidDiggable)
                    {
                        if (digCount == 0)
                        {
                            firstDigLx = tx;
                            firstDigLy = ty;
                        }
                        digCount++;
                    }
                    else if (!IsCellPassable(c))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool EvaluateDigRow(byte[] grid, int bx, int ty, out int digCount, out int firstDigLx, out int firstDigLy)
        {
            digCount = 0;
            firstDigLx = 0;
            firstDigLy = 0;
            if (ty < 0 || ty >= GridH)
                return false;

            int row = ty * GridW;
            for (int tx = bx; tx <= bx + 1; tx++)
            {
                byte c = grid[row + tx];
                if (c == CellSolidDiggable)
                {
                    if (digCount == 0)
                    {
                        firstDigLx = tx;
                        firstDigLy = ty;
                    }
                    digCount++;
                }
                else if (!IsCellPassable(c))
                {
                    return false;
                }
            }
            return true;
        }

        // =========================================================================
        // A* RELAXATION, HEURISTIC & BINARY MIN-HEAP
        // =========================================================================

        private static float ComputeEscapeHeuristic(int wx, int wy, int goalTx, int goalTy, int targetGoalH, int openSkyTargetY)
        {
            int hNow = Math.Abs(wx - goalTx) + Math.Abs(wy - goalTy);
            float dGoal = hNow > targetGoalH ? (float)(hNow - targetGoalH) : 0f;
            float dSky = wy > openSkyTargetY ? (float)(wy - openSkyTargetY) * 1.15f : 0f;
            return dGoal < dSky ? dGoal : dSky;
        }

        private void Relax(
            ushort fromState,
            int nlx,
            int nly,
            float tentativeG,
            MicroAction act,
            ushort aux,
            byte flags,
            byte nextWing,
            ushort openGen,
            ushort closedGen,
            int originX,
            int originY,
            int goalTx,
            int goalTy,
            int targetGoalH,
            int openSkyTargetY)
        {
            if (nlx < 1 || nlx > GridW - 3 || nly < 3 || nly > GridH - 2)
                return;

            ushort next = (ushort)(nly * GridW + nlx);
            ushort st = stamp[next];
            if (st == closedGen)
                return;

            if (st < openGen)
            {
                gScore[next] = tentativeG;
                parent[next] = fromState;
                actionAndFlags[next] = (byte)(((int)act & 0x1F) | ((flags & 0x07) << 5));
                auxPacked[next] = aux;
                wingSpent[next] = nextWing;
                stamp[next] = openGen;
                heapPos[next] = NotInHeap;

                float h = ComputeEscapeHeuristic(originX + nlx, originY + nly, goalTx, goalTy, targetGoalH, openSkyTargetY);
                HeapPushOrDecrease(next, tentativeG + HeuristicWeight * h);
            }
            else if (tentativeG < gScore[next])
            {
                gScore[next] = tentativeG;
                parent[next] = fromState;
                actionAndFlags[next] = (byte)(((int)act & 0x1F) | ((flags & 0x07) << 5));
                auxPacked[next] = aux;
                wingSpent[next] = nextWing;

                float h = ComputeEscapeHeuristic(originX + nlx, originY + nly, goalTx, goalTy, targetGoalH, openSkyTargetY);
                HeapPushOrDecrease(next, tentativeG + HeuristicWeight * h);
            }
        }

        private static byte EstimateStepTicks(MicroAction act, int prevX, int prevY, int tx, int ty)
        {
            int dist = Math.Abs(tx - prevX) + Math.Abs(ty - prevY);
            switch (act)
            {
                case MicroAction.DigWalk:
                case MicroAction.DigDiagUp:
                    return 90;
                case MicroAction.OpenDoor:
                    return 30;
                case MicroAction.Jump:
                case MicroAction.DoubleJump:
                case MicroAction.Drop:
                    return (byte)Math.Clamp(24 + dist * 3, 28, 140);
                case MicroAction.WingFly:
                    return (byte)Math.Clamp(20 + dist * 4, 24, 90);
                default:
                    return (byte)Math.Clamp(22 + dist * 4, 22, 80);
            }
        }

        private void HeapPushOrDecrease(ushort node, float key)
        {
            ushort pos = heapPos[node];
            if (pos != NotInHeap)
            {
                if (key < heapKeys[pos])
                {
                    heapKeys[pos] = key;
                    HeapSiftUp(pos);
                }
                return;
            }

            if (heapSize >= MaxHeapCap)
                return;

            int idx = heapSize;
            heapSize++;
            heapNodes[idx] = node;
            heapKeys[idx] = key;
            heapPos[node] = (ushort)idx;
            HeapSiftUp(idx);
        }

        private ushort HeapPopMin()
        {
            ushort minNode = heapNodes[0];
            heapPos[minNode] = NotInHeap;
            heapSize--;
            if (heapSize > 0)
            {
                ushort lastNode = heapNodes[heapSize];
                float lastKey = heapKeys[heapSize];
                heapNodes[0] = lastNode;
                heapKeys[0] = lastKey;
                heapPos[lastNode] = 0;
                HeapSiftDown(0);
            }
            return minNode;
        }

        private void HeapSiftUp(int idx)
        {
            ushort node = heapNodes[idx];
            float key = heapKeys[idx];
            while (idx > 0)
            {
                int p = (idx - 1) >> 1;
                if (heapKeys[p] <= key)
                    break;
                ushort pNode = heapNodes[p];
                heapNodes[idx] = pNode;
                heapKeys[idx] = heapKeys[p];
                heapPos[pNode] = (ushort)idx;
                idx = p;
            }
            heapNodes[idx] = node;
            heapKeys[idx] = key;
            heapPos[node] = (ushort)idx;
        }

        private void HeapSiftDown(int idx)
        {
            ushort node = heapNodes[idx];
            float key = heapKeys[idx];
            int half = heapSize >> 1;
            while (idx < half)
            {
                int left = (idx << 1) + 1;
                int right = left + 1;
                int best = left;
                float bestKey = heapKeys[left];
                if (right < heapSize && heapKeys[right] < bestKey)
                {
                    best = right;
                    bestKey = heapKeys[right];
                }
                if (key <= bestKey)
                    break;
                ushort bNode = heapNodes[best];
                heapNodes[idx] = bNode;
                heapKeys[idx] = bestKey;
                heapPos[bNode] = (ushort)idx;
                idx = best;
            }
            heapNodes[idx] = node;
            heapKeys[idx] = key;
            heapPos[node] = (ushort)idx;
        }
    }
}
