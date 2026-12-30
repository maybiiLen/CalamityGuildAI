using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace CalamityGuildAI18
{
    public sealed class MacroPathfinder
    {
        private const ushort NotInHeap = 0xFFFF;
        private const float HeuristicWeight = 1.15f;
        private const int MaxPenalizedNodes = 64;
        private const int MaxCachedPylons = 64;
        private const int MaxExtractBuffer = 4096;

        public bool IsBusy { get; private set; }
        public int ActiveOwnerSlot { get; private set; } = -1;

        // Optional inspection helpers for the caller when edge 0->1 uses a teleport item
        public bool UsedStartTeleportItem { get; private set; }
        public byte StartTeleportItemKind { get; private set; } // 0=Mirror, 1=Recall, 2=MagicConch, 3=DemonConch
        public ushort StartTeleportDestX { get; private set; }
        public ushort StartTeleportDestY { get; private set; }

        // Pre-allocated flat A* arrays (sized once to NumChunks * 4 + 16; ~1.07 MB on Large world)
        private float[] gScore;
        private int[] parent;
        private ushort[] stamp;
        private ushort[] heapPos;
        private int[] heapNodes;
        private float[] heapKeys;
        private int nodeCapacity;
        private int heapCapacity;
        private int heapSize;
        private ushort currentGen;

        // Active search state
        private WorldMacroGraph graph;
        private AgentMobilityProfile prof;
        private int chunkW;
        private int chunkH;
        private int numChunks;
        private int pylonHubId;
        private int startTx;
        private int startTy;
        private int goalTx;
        private int goalTy;
        private int goalCx;
        private int goalCy;
        private int startNode;
        private int goalNode;
        private bool goalInAbyss;
        private bool goalInSulphur;
        private bool allowPylons;
        private bool searchFound;
        private float digSpeedScale;
        private int totalExpansions;
        private const int MaxTotalMacroExpansions = 3500;

        // Pre-allocated penalized node table
        private readonly int[] penalizedNodes = new int[MaxPenalizedNodes];
        private int penalizedCount;

        // Pre-allocated pylon cache snapshot for the current search
        private readonly int[] pylonNodeIds = new int[MaxCachedPylons];
        private readonly int[] pylonCx = new int[MaxCachedPylons];
        private readonly int[] pylonCy = new int[MaxCachedPylons];
        private readonly ushort[] pylonTileX = new ushort[MaxCachedPylons];
        private readonly ushort[] pylonTileY = new ushort[MaxCachedPylons];
        private int cachedPylonCount;
        private float dGoalPylon;

        // Pre-allocated N_start-only teleport item candidates (Mirror/Recall/MagicConch/DemonConch)
        private readonly int[] tpDestNode = new int[4];
        private readonly ushort[] tpDestX = new ushort[4];
        private readonly ushort[] tpDestY = new ushort[4];
        private readonly float[] tpEdgeCost = new float[4];
        private readonly byte[] tpKind = new byte[4];
        private readonly bool[] tpSlotWon = new bool[4];
        private int tpCount;

        // Scratch reversal buffer for ExtractPath
        private readonly int[] revPath = new int[MaxExtractBuffer];

        private static readonly int[] DirDx = new int[] { 0, 0, 1, -1 };
        private static readonly int[] DirDy = new int[] { -1, 1, 0, 0 };

        public void BeginSearch(
            int ownerSlot,
            int startTx,
            int startTy,
            int goalTx,
            int goalTy,
            ref AgentMobilityProfile prof,
            bool allowPylons,
            int[] penalizedMacroNodes,
            int penalizedCount)
        {
            WorldMacroGraph g = WorldMacroGraph.Instance;
            if (g == null)
            {
                Cancel();
                return;
            }
            g.EnsureInitialized();
            if (!g.IsInitialized || g.NumChunks <= 0)
            {
                Cancel();
                return;
            }

            this.graph = g;
            this.prof = prof;
            this.ActiveOwnerSlot = ownerSlot;
            this.chunkW = g.ChunkWidth;
            this.chunkH = g.ChunkHeight;
            this.numChunks = g.NumChunks;
            this.pylonHubId = g.PylonHubNodeId;

            int neededNodes = this.numChunks * 4 + 16;
            EnsureAllocated(neededNodes);

            // Advance generation stamp by 2 (even = Open, even+1 = Closed); zero per-search Array.Clear
            if (currentGen >= 65530)
            {
                Array.Clear(stamp, 0, nodeCapacity);
                currentGen = 2;
            }
            else
            {
                currentGen += 2;
            }

            heapSize = 0;
            totalExpansions = 0;
            searchFound = false;
            UsedStartTeleportItem = false;
            StartTeleportItemKind = 0;
            StartTeleportDestX = 0;
            StartTeleportDestY = 0;

            int maxX = Main.maxTilesX - 3;
            int maxY = Main.maxTilesY - 3;
            this.startTx = Math.Clamp(startTx, 2, maxX);
            this.startTy = Math.Clamp(startTy, 4, maxY);
            this.goalTx = Math.Clamp(goalTx, 2, maxX);
            this.goalTy = Math.Clamp(goalTy, 4, maxY);

            this.startNode = g.FindStartOrGoalMacroNode(this.startTx, this.startTy, prof.PickPower);
            this.goalNode = g.FindStartOrGoalMacroNode(this.goalTx, this.goalTy, prof.PickPower);

            if (this.startNode < 0 || this.goalNode < 0 || this.startNode >= neededNodes || this.goalNode >= neededNodes)
            {
                IsBusy = false;
                return;
            }

            int gChunk = this.goalNode >> 2;
            this.goalCy = gChunk / this.chunkW;
            this.goalCx = gChunk - this.goalCy * this.chunkW;

            this.goalInAbyss = WorldHazardOracle.IsAbyssWallOrTile(this.goalTx, this.goalTy);
            this.goalInSulphur = WorldBiomeLocator.IsSulphurousOceanCoord(this.goalTx);
            this.digSpeedScale = MathHelper.Clamp(Math.Max(1, prof.PickUseTime) / 12f, 0.55f, 2.4f);

            // Copy penalized macro nodes into fixed buffer
            this.penalizedCount = 0;
            if (penalizedMacroNodes != null && penalizedCount > 0)
            {
                int copyLen = Math.Min(Math.Min(penalizedCount, penalizedMacroNodes.Length), MaxPenalizedNodes);
                for (int i = 0; i < copyLen; i++)
                    this.penalizedNodes[i] = penalizedMacroNodes[i];
                this.penalizedCount = copyLen;
            }

            // Snapshot active pylons for admissible heuristic & hub transitions
            this.allowPylons = allowPylons;
            this.cachedPylonCount = 0;
            this.dGoalPylon = 1e9f;

            if (allowPylons && g.ActivePylons != null && g.ActivePylonCount >= 2)
            {
                int srcCount = Math.Min(g.ActivePylonCount, MaxCachedPylons);
                for (int i = 0; i < srcCount; i++)
                {
                    ActivePylonNode ap = g.ActivePylons[i];
                    if (!ap.Valid || ap.MacroNodeId < 0 || ap.MacroNodeId >= this.pylonHubId)
                        continue;

                    int pChunk = ap.MacroNodeId >> 2;
                    int pCy = pChunk / this.chunkW;
                    int pCx = pChunk - pCy * this.chunkW;

                    pylonNodeIds[cachedPylonCount] = ap.MacroNodeId;
                    pylonCx[cachedPylonCount] = pCx;
                    pylonCy[cachedPylonCount] = pCy;
                    pylonTileX[cachedPylonCount] = (ushort)Math.Clamp(ap.TileX, 2, maxX);
                    pylonTileY[cachedPylonCount] = (ushort)Math.Clamp(ap.TileY, 4, maxY);

                    float dg = Math.Abs(pCx - goalCx) * 24f + Math.Abs(pCy - goalCy) * 21f;
                    if (dg < dGoalPylon)
                        dGoalPylon = dg;

                    cachedPylonCount++;
                }

                if (cachedPylonCount < 2)
                    cachedPylonCount = 0;
            }

            // Prepare N_start-only teleport item edges
            PrepareStartTeleportEdges(ref prof);

            // Push start node
            gScore[startNode] = 0f;
            parent[startNode] = -1;
            stamp[startNode] = currentGen;
            heapPos[startNode] = NotInHeap;
            HeapPushOrDecrease(startNode, HeuristicWeight * ComputeHeuristic(startNode));

            IsBusy = true;
        }

        public MacroSearchStatus Step(int maxExpansions)
        {
            if (!IsBusy)
                return searchFound ? MacroSearchStatus.Found : MacroSearchStatus.Unreachable;

            if (graph == null || !graph.IsInitialized)
            {
                IsBusy = false;
                return MacroSearchStatus.Unreachable;
            }

            int expansions = 0;
            int chunksBuiltThisStep = 0;
            const int MaxChunksBuiltPerStep = 14;
            ushort closedGen = (ushort)(currentGen + 1);

            while (heapSize > 0 && expansions < maxExpansions)
            {
                int u = HeapPopMin();
                if (stamp[u] == closedGen)
                    continue;

                // v5.0.1 Hard per-tick chunk build cap: NEVER build 200+ unscanned chunks synchronously in 1 frame!
                if (u != pylonHubId && u < graph.NumChunks * 4)
                {
                    int cChk = u >> 2;
                    int cCy = cChk / chunkW;
                    int cCx = cChk - cCy * chunkW;
                    if (!graph.IsChunkBuilt(cCx, cCy))
                    {
                        if (chunksBuiltThisStep >= MaxChunksBuiltPerStep)
                        {
                            HeapPushOrDecrease(u, gScore[u] + HeuristicWeight * ComputeHeuristic(u));
                            return MacroSearchStatus.InProgress;
                        }
                        graph.EnsureChunkBuilt(cCx, cCy);
                        chunksBuiltThisStep++;
                    }
                    for (int d0 = 0; d0 < 4; d0++)
                    {
                        int ncx0 = cCx + DirDx[d0];
                        int ncy0 = cCy + DirDy[d0];
                        if (ncx0 < 0 || ncx0 >= chunkW || ncy0 < 0 || ncy0 >= chunkH)
                            continue;
                        if (!graph.IsChunkBuilt(ncx0, ncy0))
                        {
                            if (chunksBuiltThisStep >= MaxChunksBuiltPerStep)
                            {
                                HeapPushOrDecrease(u, gScore[u] + HeuristicWeight * ComputeHeuristic(u));
                                return MacroSearchStatus.InProgress;
                            }
                            graph.EnsureChunkBuilt(ncx0, ncy0);
                            chunksBuiltThisStep++;
                        }
                    }
                }

                stamp[u] = closedGen;
                expansions++;
                totalExpansions++;
                if (totalExpansions >= MaxTotalMacroExpansions)
                {
                    IsBusy = false;
                    return MacroSearchStatus.Unreachable;
                }

                if (u == goalNode)
                {
                    searchFound = true;
                    IsBusy = false;
                    return MacroSearchStatus.Found;
                }

                float gU = gScore[u];

                // Case 1: Pylon Hub expansion (HUB -> every active pylon, cost 2f)
                if (u == pylonHubId)
                {
                    for (int i = 0; i < cachedPylonCount; i++)
                    {
                        int pNode = pylonNodeIds[i];
                        if (stamp[pNode] == closedGen)
                            continue;
                        RelaxEdge(u, pNode, gU + 2f, -1);
                    }
                    continue;
                }

                // Case 2: Start-node teleport item edges
                if (u == startNode && tpCount > 0)
                {
                    for (int i = 0; i < tpCount; i++)
                    {
                        int dest = tpDestNode[i];
                        if (dest < 0 || dest == startNode || stamp[dest] == closedGen)
                            continue;
                        RelaxEdge(u, dest, gU + tpEdgeCost[i], i);
                    }
                }

                // Case 3: Active Pylon -> Pylon Hub edge (cost 6f -> total 8f hop beats walking across biomes!)
                if (cachedPylonCount >= 2)
                {
                    for (int i = 0; i < cachedPylonCount; i++)
                    {
                        if (pylonNodeIds[i] == u)
                        {
                            if (stamp[pylonHubId] != closedGen)
                                RelaxEdge(u, pylonHubId, gU + 6f, -1);
                            break;
                        }
                    }
                }

                int chunkU = u >> 2;
                int slotU = u & 3;
                int cyU = chunkU / chunkW;
                int cxU = chunkU - cyU * chunkW;
                graph.EnsureChunkBuilt(cxU, cyU);

                bool canEdit = prof.AllowTerrainEdit && prof.PickPower > 0 && prof.PickSlot >= 0;

                if (slotU < 3)
                {
                    // Open Component node
                    int compSlotU = chunkU * 3 + slotU;
                    int compCountU = graph.GetCompCount(chunkU);
                    if (slotU < compCountU)
                    {
                        // 3a. Open <-> Open zero-dig neighbor edges across all 4 borders
                        for (int dir = 0; dir < 4; dir++)
                        {
                            int ncx = cxU + DirDx[dir];
                            int ncy = cyU + DirDy[dir];
                            if (ncx < 0 || ncx >= chunkW || ncy < 0 || ncy >= chunkH)
                                continue;

                            int nChunk = ncy * chunkW + ncx;
                            graph.EnsureChunkBuilt(ncx, ncy);

                            uint maskU = graph.GetCompMask(compSlotU, dir);
                            bool connectedOpen = false;
                            if (maskU != 0u)
                            {
                                int oppDir = dir ^ 1;
                                int nCompCount = graph.GetCompCount(nChunk);
                                int nBaseComp = nChunk * 3;
                                for (int sV = 0; sV < nCompCount; sV++)
                                {
                                    uint maskV = graph.GetCompMask(nBaseComp + sV, oppDir);
                                    if ((maskU & maskV) == 0u)
                                        continue;

                                    connectedOpen = true;
                                    int v = (nChunk << 2) | sV;
                                    if (stamp[v] == closedGen)
                                        continue;

                                    float edgeCost = ComputeOpenEdgeCost(v, nChunk, nBaseComp + sV, dir);
                                    if (edgeCost < 1e8f)
                                        RelaxEdge(u, v, gU + edgeCost, -1);
                                }
                            }

                            // 3b. Open -> Neighbor Rock directly when seam is sealed & digging allowed
                            if (!connectedOpen && canEdit && CanDigChunk(nChunk, ncx, ncy))
                            {
                                int vRock = (nChunk << 2) | 3;
                                if (stamp[vRock] != closedGen)
                                {
                                    float digCost = ComputeRockEdgeCost(nChunk, dir, 1.0f);
                                    digCost = ApplyPenaltyIfNeeded(vRock, digCost);
                                    RelaxEdge(u, vRock, gU + digCost, -1);
                                }
                            }
                        }

                        // 3c. Open -> Same-Chunk Rock node
                        if (canEdit && CanDigChunk(chunkU, cxU, cyU))
                        {
                            int uRock = (chunkU << 2) | 3;
                            if (stamp[uRock] != closedGen)
                            {
                                float enterCost = ComputeRockEdgeCost(chunkU, -1, 0.5f);
                                enterCost = ApplyPenaltyIfNeeded(uRock, enterCost);
                                RelaxEdge(u, uRock, gU + enterCost, -1);
                            }
                        }
                    }
                }
                else
                {
                    // Slot 3: Rock-Proxy node
                    if (!canEdit)
                        continue;

                    // 4a. Same-Chunk Rock -> Open Components in this chunk
                    int compCountU = graph.GetCompCount(chunkU);
                    for (int sV = 0; sV < compCountU; sV++)
                    {
                        int vOpen = (chunkU << 2) | sV;
                        if (stamp[vOpen] == closedGen)
                            continue;
                        if (!IsOpenNodeAllowed(vOpen, chunkU * 3 + sV))
                            continue;
                        float exitCost = ComputeRockEdgeCost(chunkU, -1, 0.5f);
                        exitCost = ApplyPenaltyIfNeeded(vOpen, exitCost);
                        RelaxEdge(u, vOpen, gU + exitCost, -1);
                    }

                    // 4b. Rock -> Neighbor Rock & Rock -> Neighbor Open
                    bool selfDiggable = CanDigChunk(chunkU, cxU, cyU);
                    for (int dir = 0; dir < 4; dir++)
                    {
                        int ncx = cxU + DirDx[dir];
                        int ncy = cyU + DirDy[dir];
                        if (ncx < 0 || ncx >= chunkW || ncy < 0 || ncy >= chunkH)
                            continue;

                        int nChunk = ncy * chunkW + ncx;
                        graph.EnsureChunkBuilt(ncx, ncy);

                        if (CanDigChunk(nChunk, ncx, ncy))
                        {
                            int vRock = (nChunk << 2) | 3;
                            if (stamp[vRock] != closedGen)
                            {
                                float cost = ComputeRockEdgeCost(nChunk, dir, 1.0f);
                                cost = ApplyPenaltyIfNeeded(vRock, cost);
                                RelaxEdge(u, vRock, gU + cost, -1);
                            }
                        }

                        if (selfDiggable)
                        {
                            int nCompCount = graph.GetCompCount(nChunk);
                            int nBaseComp = nChunk * 3;
                            for (int sV = 0; sV < nCompCount; sV++)
                            {
                                int vOpen = (nChunk << 2) | sV;
                                if (stamp[vOpen] == closedGen)
                                    continue;
                                if (!IsOpenNodeAllowed(vOpen, nBaseComp + sV))
                                    continue;
                                float breakCost = ComputeRockEdgeCost(chunkU, dir, 0.75f);
                                breakCost = ApplyPenaltyIfNeeded(vOpen, breakCost);
                                RelaxEdge(u, vOpen, gU + breakCost, -1);
                            }
                        }
                    }
                }
            }

            if (heapSize == 0)
            {
                IsBusy = false;
                return MacroSearchStatus.Unreachable;
            }

            return MacroSearchStatus.InProgress;
        }

        public int ExtractPath(int[] outNodes, ushort[] outPortalX, ushort[] outPortalY, int maxLen)
        {
            if (!searchFound || graph == null || outNodes == null || outPortalX == null || outPortalY == null || maxLen <= 0)
                return 0;

            int cap = Math.Min(maxLen, Math.Min(outNodes.Length, Math.Min(outPortalX.Length, outPortalY.Length)));
            if (cap <= 0)
                return 0;

            int revLen = 0;
            int cur = goalNode;
            int guard = 0;
            while (cur >= 0 && revLen < MaxExtractBuffer && guard < MaxExtractBuffer)
            {
                revPath[revLen++] = cur;
                if (cur == startNode)
                    break;
                cur = parent[cur];
                guard++;
            }

            if (revLen == 0 || revPath[revLen - 1] != startNode)
                return 0;

            int outLen = Math.Min(revLen, cap);
            for (int i = 0; i < outLen; i++)
                outNodes[i] = revPath[revLen - 1 - i];

            UsedStartTeleportItem = false;
            StartTeleportItemKind = 0;
            StartTeleportDestX = 0;
            StartTeleportDestY = 0;

            if (outLen == 1)
            {
                outPortalX[0] = (ushort)goalTx;
                outPortalY[0] = (ushort)goalTy;
                return 1;
            }

            outPortalX[0] = (ushort)startTx;
            outPortalY[0] = (ushort)startTy;

            for (int i = 1; i < outLen; i++)
            {
                int prev = outNodes[i - 1];
                int curr = outNodes[i];

                // Check N_start-only teleport item edge at i == 1
                if (i == 1 && prev == startNode)
                {
                    bool matchedTp = false;
                    for (int k = 0; k < tpCount; k++)
                    {
                        if (tpSlotWon[k] && curr == tpDestNode[k])
                        {
                            outPortalX[1] = tpDestX[k];
                            outPortalY[1] = tpDestY[k];
                            UsedStartTeleportItem = true;
                            StartTeleportItemKind = tpKind[k];
                            StartTeleportDestX = tpDestX[k];
                            StartTeleportDestY = tpDestY[k];
                            matchedTp = true;
                            break;
                        }
                    }
                    if (matchedTp)
                        continue;
                }

                // Pylon Hub entry: walk to source pylon tile
                if (curr == pylonHubId)
                {
                    ushort px, py;
                    FindCachedPylonTile(prev, out px, out py);
                    outPortalX[i] = px;
                    outPortalY[i] = py;
                    continue;
                }

                // Pylon Hub exit: destination pylon tile
                if (prev == pylonHubId)
                {
                    ushort px, py;
                    FindCachedPylonTile(curr, out px, out py);
                    outPortalX[i] = px;
                    outPortalY[i] = py;
                    continue;
                }

                // Normal chunk border portal crossing
                int portalX, portalY;
                if (graph.TryGetPortalTile(prev, curr, out portalX, out portalY))
                {
                    outPortalX[i] = (ushort)portalX;
                    outPortalY[i] = (ushort)portalY;
                }
                else
                {
                    graph.GetNodeWorldTile(curr, out portalX, out portalY);
                    outPortalX[i] = (ushort)portalX;
                    outPortalY[i] = (ushort)portalY;
                }
            }

            return outLen;
        }

        public void Cancel()
        {
            IsBusy = false;
            ActiveOwnerSlot = -1;
            heapSize = 0;
            totalExpansions = 0;
            searchFound = false;
            UsedStartTeleportItem = false;
        }

        private void EnsureAllocated(int neededNodes)
        {
            if (gScore == null || nodeCapacity < neededNodes)
            {
                nodeCapacity = neededNodes;
                gScore = new float[nodeCapacity];
                parent = new int[nodeCapacity];
                stamp = new ushort[nodeCapacity];
                heapPos = new ushort[nodeCapacity];
                currentGen = 0;
            }

            int targetHeap = Math.Min(nodeCapacity, 8192);
            if (heapNodes == null || heapCapacity < targetHeap)
            {
                heapCapacity = targetHeap;
                heapNodes = new int[heapCapacity];
                heapKeys = new float[heapCapacity];
            }
        }

        private void PrepareStartTeleportEdges(ref AgentMobilityProfile p)
        {
            tpCount = 0;
            for (int i = 0; i < 4; i++)
                tpSlotWon[i] = false;

            int maxX = Main.maxTilesX - 4;
            int maxY = Main.maxTilesY - 4;

            // 1. Magic/Ice Mirror/CellPhone/Shellphone -> Spawn (28f) OR Recall Potion (65f)
            // v5.0.2 FIX: NEVER suggest Mirror -> Spawn when already within 180 tiles of Spawn! (kills Spawn recall loops!)
            int distToSpawnManhattan = Math.Abs(startTx - Main.spawnTileX) + Math.Abs(startTy - Main.spawnTileY);
            if ((p.HasMirror || p.HasRecallPotion) && distToSpawnManhattan > 180)
            {
                int sx = Math.Clamp(Main.spawnTileX, 4, maxX);
                int sy = Math.Clamp(Main.spawnTileY, 4, maxY);
                int spawnNode = graph.FindStartOrGoalMacroNode(sx, sy, p.PickPower);
                if (spawnNode >= 0 && spawnNode != startNode)
                {
                    tpDestNode[tpCount] = spawnNode;
                    tpDestX[tpCount] = (ushort)sx;
                    tpDestY[tpCount] = (ushort)sy;
                    tpEdgeCost[tpCount] = p.HasMirror ? 28f : 65f;
                    tpKind[tpCount] = p.HasMirror ? (byte)0 : (byte)1;
                    tpCount++;
                }
            }

            // 2. Magic Conch -> Farther Ocean (30f, avoiding Sulphurous Sea unless goal is there)
            if (p.HasMagicConch)
            {
                int oceanX = (startTx < (Main.maxTilesX >> 1)) ? (Main.maxTilesX - 200) : 200;
                oceanX = Math.Clamp(oceanX, 60, maxX - 60);
                bool oceanIsSulphur = WorldBiomeLocator.IsSulphurousOceanCoord(oceanX);
                if (!oceanIsSulphur || goalInSulphur || p.HasSulphurProtect)
                {
                    int oceanY = FindSurfaceStandingY(oceanX);
                    int oceanNode = graph.FindStartOrGoalMacroNode(oceanX, oceanY, p.PickPower);
                    if (oceanNode >= 0 && oceanNode != startNode)
                    {
                        tpDestNode[tpCount] = oceanNode;
                        tpDestX[tpCount] = (ushort)oceanX;
                        tpDestY[tpCount] = (ushort)oceanY;
                        tpEdgeCost[tpCount] = 30f;
                        tpKind[tpCount] = 2;
                        tpCount++;
                    }
                }
            }

            // 3. Demon Conch -> Underworld Center (32f)
            if (p.HasDemonConch)
            {
                int hellX = Main.maxTilesX >> 1;
                int hellY = FindUnderworldSafeY(hellX);
                if (hellY > 0)
                {
                    int hellNode = graph.FindStartOrGoalMacroNode(hellX, hellY, p.PickPower);
                    if (hellNode >= 0 && hellNode != startNode)
                    {
                        tpDestNode[tpCount] = hellNode;
                        tpDestX[tpCount] = (ushort)hellX;
                        tpDestY[tpCount] = (ushort)hellY;
                        tpEdgeCost[tpCount] = 32f;
                        tpKind[tpCount] = 3;
                        tpCount++;
                    }
                }
            }
        }

        private static int FindSurfaceStandingY(int tx)
        {
            int maxY = Math.Min(Main.maxTilesY - 10, (int)Main.worldSurface + 60);
            for (int y = 45; y < maxY; y++)
            {
                Tile t = Main.tile[tx, y];
                if (GuildTileSafety.IsSolidBlockingTile(t) || t.LiquidAmount >= 32)
                    return Math.Max(10, y - 1);
            }
            return Math.Clamp((int)Main.worldSurface - 10, 40, Main.maxTilesY - 20);
        }

        private static int FindUnderworldSafeY(int tx)
        {
            int minY = Math.Max(100, Main.UnderworldLayer - 10);
            int maxY = Main.maxTilesY - 20;
            for (int y = minY; y < maxY; y++)
            {
                Tile t = Main.tile[tx, y];
                if (t.LiquidAmount >= 32 && t.LiquidType == LiquidID.Lava)
                    return Math.Max(minY, y - 3);
                if (GuildTileSafety.IsSolidBlockingTile(t) && y > minY + 4)
                {
                    Tile above = Main.tile[tx, y - 1];
                    if (!GuildTileSafety.IsSolidBlockingTile(above) && above.LiquidAmount < 32)
                        return y - 1;
                }
            }
            return Math.Clamp(Main.maxTilesY - 140, minY, maxY);
        }

        private float ComputeHeuristic(int nodeId)
        {
            if (nodeId == pylonHubId)
                return dGoalPylon + 2f;

            int chunk = nodeId >> 2;
            int cy = chunk / chunkW;
            int cx = chunk - cy * chunkW;

            float direct = Math.Abs(cx - goalCx) * 24f + Math.Abs(cy - goalCy) * 21f;

            if (cachedPylonCount >= 2)
            {
                float bestToPylon = 1e9f;
                for (int i = 0; i < cachedPylonCount; i++)
                {
                    float dp = Math.Abs(cx - pylonCx[i]) * 24f + Math.Abs(cy - pylonCy[i]) * 21f;
                    if (dp < bestToPylon)
                        bestToPylon = dp;
                }

                float viaPylon = bestToPylon + 8f + dGoalPylon;
                if (viaPylon < direct)
                    return viaPylon;
            }

            return direct;
        }

        private bool IsOpenNodeAllowed(int vNode, int compSlotV)
        {
            if (vNode == goalNode)
                return true;

            byte cFlags = graph.GetCompFlags(compSlotV);
            if ((cFlags & WorldMacroGraph.CompFlagHazard) == 0)
                return true;

            int vx, vy;
            graph.GetNodeWorldTile(vNode, out vx, out vy);

            if (WorldHazardOracle.IsPreSkeletronDungeonBlocked(vx, vy))
                return false;
            if (WorldHazardOracle.IsPrePlanteraTempleBlocked(vx, vy))
                return false;
            if (!goalInAbyss && WorldHazardOracle.IsAbyssWallOrTile(vx, vy))
                return false;

            return true;
        }

        private float ComputeOpenEdgeCost(int vNode, int nChunk, int compSlotV, int dir)
        {
            if (!IsOpenNodeAllowed(vNode, compSlotV))
                return 1e9f;

            byte cFlags = graph.GetCompFlags(compSlotV);
            float cost;

            // Admissible base open costs: S >= 21f, E/W >= 26f, N >= 30f (caves/hellevators ALWAYS beat rock!)
            if (dir == WorldMacroGraph.DirS)
            {
                cost = 21f;
                if (!prof.NoFallDamage && prof.SafeFallTiles < 32 && (cFlags & WorldMacroGraph.CompFlagVerticalShaft) != 0)
                    cost += 4f;
            }
            else if (dir == WorldMacroGraph.DirN)
            {
                if (prof.HasWings || prof.HasInfiniteFlight)
                    cost = 30f;
                else if (prof.HookReachTiles >= 14f)
                    cost = 33f;
                else if (prof.AllowTerrainEdit && (prof.HasRope || prof.HasPlatforms))
                    cost = 36f;
                else
                    cost = 52f;
            }
            else
            {
                cost = prof.WalkTicksPerTile <= 3.5f ? 26f : 30f;
            }

            // Sky void handling without wings
            if ((cFlags & WorldMacroGraph.CompFlagSkyVoid) != 0 && !prof.HasWings && !prof.HasInfiniteFlight)
            {
                if (dir == WorldMacroGraph.DirS)
                {
                    if (!prof.NoFallDamage)
                        cost += 35f;
                }
                else if (prof.AllowTerrainEdit && (prof.HasPlatforms || prof.HasSolidBlocks))
                {
                    cost += 180f;
                }
                else
                {
                    return 1e9f;
                }
            }

            // Water / Sulphurous Sea penalty
            if ((cFlags & WorldMacroGraph.CompFlagWater) != 0)
            {
                if (!prof.CanSwim && !prof.UnlimitedBreath)
                    cost += 12f;
                else if (!prof.UnlimitedBreath)
                    cost += 5f;
            }

            // Lava floor penalty
            if ((cFlags & WorldMacroGraph.CompFlagLavaFloor) != 0)
            {
                if (!prof.LavaImmune && !prof.WaterWalkLava)
                {
                    if (prof.HasWings || (prof.AllowTerrainEdit && prof.HasSolidBlocks))
                        cost += 28f;
                    else
                        cost += 160f;
                }
            }

            // General hazard penalty
            if ((cFlags & WorldMacroGraph.CompFlagHazard) != 0)
            {
                int vx, vy;
                graph.GetNodeWorldTile(vNode, out vx, out vy);
                if (WorldHazardOracle.IsSulphurousWaterHazard(vx, vy, prof.HasSulphurProtect))
                {
                    if (!goalInSulphur)
                        cost += 320f;
                    else
                        cost += 40f;
                }
                float hCost = WorldHazardOracle.GetTileHazardCost(vx, vy, ref prof);
                if (hCost > 0f)
                    cost += Math.Min(250f, hCost * 3f);
            }

            return ApplyPenaltyIfNeeded(vNode, cost);
        }

        private bool CanDigChunk(int chunkIdx, int cx, int cy)
        {
            if (prof.PickPower < graph.GetChunkMinPick(chunkIdx))
                return false;

            byte cFlags = graph.GetChunkFlags(chunkIdx);
            if ((cFlags & (WorldMacroGraph.ChunkFlagProtected | WorldMacroGraph.ChunkFlagUnmineable | WorldMacroGraph.ChunkFlagAbyss)) != 0)
                return false;
            if ((cFlags & WorldMacroGraph.ChunkFlagLavaFlooded) != 0 && !prof.LavaImmune)
                return false;

            int mx = Math.Clamp((cx << 5) + 16, 2, Main.maxTilesX - 3);
            int my = Math.Clamp((cy << 5) + 16, 4, Main.maxTilesY - 3);
            if (WorldHazardOracle.IsPreSkeletronDungeonBlocked(mx, my))
                return false;
            if (WorldHazardOracle.IsPrePlanteraTempleBlocked(mx, my))
                return false;
            if (WorldHazardOracle.IsAbyssWallOrTile(mx, my))
                return false;

            return true;
        }

        private float ComputeRockEdgeCost(int chunkIdx, int dir, float scale)
        {
            float baseDig = graph.GetChunkDigCost(chunkIdx) * digSpeedScale * scale;
            if (dir == WorldMacroGraph.DirN && !prof.HasWings && !prof.HasInfiniteFlight && !prof.HasRope && !prof.HasPlatforms)
                baseDig += 320f;
            float minC = 800f * scale;
            float maxC = 2500f * scale;
            return MathHelper.Clamp(baseDig, minC, maxC);
        }

        private float ApplyPenaltyIfNeeded(int nodeId, float cost)
        {
            for (int i = 0; i < penalizedCount; i++)
            {
                if (penalizedNodes[i] == nodeId)
                    return cost * 4.5f + 350f;
            }
            return cost;
        }

        private void RelaxEdge(int fromNode, int toNode, float tentativeG, int tpSlotIdx)
        {
            ushort st = stamp[toNode];
            if (st < currentGen)
            {
                gScore[toNode] = tentativeG;
                parent[toNode] = fromNode;
                stamp[toNode] = currentGen;
                heapPos[toNode] = NotInHeap;
                UpdateTpWinnerFlag(toNode, tpSlotIdx);
                float f = tentativeG + HeuristicWeight * ComputeHeuristic(toNode);
                HeapPushOrDecrease(toNode, f);
            }
            else if (st == currentGen && tentativeG < gScore[toNode])
            {
                gScore[toNode] = tentativeG;
                parent[toNode] = fromNode;
                UpdateTpWinnerFlag(toNode, tpSlotIdx);
                float f = tentativeG + HeuristicWeight * ComputeHeuristic(toNode);
                HeapPushOrDecrease(toNode, f);
            }
        }

        private void UpdateTpWinnerFlag(int destNode, int winningTpSlot)
        {
            if (tpCount <= 0)
                return;
            for (int i = 0; i < tpCount; i++)
            {
                if (tpDestNode[i] == destNode)
                    tpSlotWon[i] = (i == winningTpSlot);
            }
        }

        private void FindCachedPylonTile(int nodeId, out ushort px, out ushort py)
        {
            for (int i = 0; i < cachedPylonCount; i++)
            {
                if (pylonNodeIds[i] == nodeId)
                {
                    px = pylonTileX[i];
                    py = pylonTileY[i];
                    return;
                }
            }
            int tx, ty;
            graph.GetNodeWorldTile(nodeId, out tx, out ty);
            px = (ushort)tx;
            py = (ushort)ty;
        }

        private void HeapPushOrDecrease(int node, float key)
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

            if (heapSize >= heapCapacity)
            {
                // Rare growth guard if an extreme world exceeds 16384 simultaneous frontier nodes
                if (heapCapacity >= 65534)
                    return;
                int newCap = Math.Min(65534, heapCapacity * 2);
                int[] newNodes = new int[newCap];
                float[] newKeys = new float[newCap];
                Array.Copy(heapNodes, newNodes, heapSize);
                Array.Copy(heapKeys, newKeys, heapSize);
                heapNodes = newNodes;
                heapKeys = newKeys;
                heapCapacity = newCap;
            }

            int idx = heapSize;
            heapSize++;
            heapNodes[idx] = node;
            heapKeys[idx] = key;
            heapPos[node] = (ushort)idx;
            HeapSiftUp(idx);
        }

        private int HeapPopMin()
        {
            int minNode = heapNodes[0];
            heapPos[minNode] = NotInHeap;
            heapSize--;
            if (heapSize > 0)
            {
                int lastNode = heapNodes[heapSize];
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
            int node = heapNodes[idx];
            float key = heapKeys[idx];
            while (idx > 0)
            {
                int p = (idx - 1) >> 1;
                if (heapKeys[p] <= key)
                    break;
                int pNode = heapNodes[p];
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
            int node = heapNodes[idx];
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
                int bNode = heapNodes[best];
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
