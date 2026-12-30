using System;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Terraria;

namespace CalamityGuildAI17
{
    public sealed class MicroPathfinder
    {
        public const int WinW = 128;
        public const int WinH = 96;
        public const int NumStances = 4;
        public const int MaxStates = WinW * WinH * NumStances; // 49,152 ushort state IDs
        public const int TileCacheSize = WinW * WinH;          // 12,288 cached tiles

        private const ushort NoState = 0xFFFF;
        private const ushort NotInHeap = 0xFFFF;
        private const ushort NoAux = 0xFFFF;
        private const float HeuristicWeight = 1.25f;
        private const float HeuristicScale = 0.85f;
        private const int MaxHeapCap = 4096;
        private const int MaxBlacklist = 64;
        private const int MaxTotalExpansions = 1400;
        private const int MaxExtractLen = 2048;

        private const byte FlagTightAlign = 1 << 0;
        private const byte FlagHoldDownDrop = 1 << 1;

        public bool IsBusy { get; private set; }
        public int ActiveOwnerSlot { get; private set; } = -1;

        // Pre-allocated flat A* state arrays (~0.71 MB per instance, ZERO GC per search)
        private readonly float[] gScore = new float[MaxStates];
        private readonly ushort[] parent = new ushort[MaxStates];
        private readonly byte[] actionAndFlags = new byte[MaxStates]; // bits 0..4 = MicroAction, bits 5..7 = MicroStep.Flags
        private readonly ushort[] auxPacked = new ushort[MaxStates];
        private readonly byte[] wingRem = new byte[MaxStates];
        private readonly ushort[] stamp = new ushort[MaxStates];
        private readonly ushort[] heapPos = new ushort[MaxStates];
        private readonly ushort[] heapNodes = new ushort[MaxHeapCap];
        private readonly float[] heapKeys = new float[MaxHeapCap];

        // Lazy generation-stamped 128x96 tile classification cache
        private readonly byte[] tileClass = new byte[TileCacheSize];
        private readonly ushort[] tileDigTicks = new ushort[TileCacheSize];
        private readonly ushort[] tileStamp = new ushort[TileCacheSize];

        // Pre-allocated edge blacklist & step reversal scratch buffer
        private readonly uint[] blacklist = new uint[MaxBlacklist];
        private int blacklistCount;
        private readonly ushort[] revStates = new ushort[MaxExtractLen];

        private ushort currentGen;
        private ushort tileGen;
        private int heapSize;

        // Active search metadata
        private AgentMobilityProfile prof;
        private int originX;
        private int originY;
        private int startTx;
        private int startTy;
        private int goalTx;
        private int goalTy;
        private int surfaceY;
        private int goalTolX;
        private int goalTolY;
        private bool hasFlight;
        private byte fullWingUnits;
        private int singleJumpH;
        private int totalJumpH;
        private int maxGapX;
        private float invWalkTicks;

        private ushort startState;
        private ushort foundGoalState;
        private ushort bestHNode;
        private float bestH;
        private float startH;
        private int totalExpansions;
        private MicroSearchStatus lastStatus;

        // Directed 8-ray grapple unit vectors: +/-30, +/-45, +/-60, +/-75 degrees above horizontal
        private static readonly float[] GrappleRayDx = new float[]
        {
            0.8660254f, -0.8660254f,
            0.7071068f, -0.7071068f,
            0.5000000f, -0.5000000f,
            0.2588190f, -0.2588190f
        };

        private static readonly float[] GrappleRayDy = new float[]
        {
            -0.5000000f, -0.5000000f,
            -0.7071068f, -0.7071068f,
            -0.8660254f, -0.8660254f,
            -0.9659258f, -0.9659258f
        };

        // 8 primary 2-tile wing flight steps + corresponding 1-tile refinement steps
        private static readonly sbyte[] FlyDx2 = new sbyte[] { 0, -2, 2, -2, 2, -2, 2, 0 };
        private static readonly sbyte[] FlyDy2 = new sbyte[] { -2, -2, -2, 0, 0, 2, 2, 2 };
        private static readonly sbyte[] FlyDx1 = new sbyte[] { 0, -1, 1, -1, 1, -1, 1, 0 };
        private static readonly sbyte[] FlyDy1 = new sbyte[] { -1, -1, -1, 0, 0, 1, 1, 1 };

        public static uint PackBlacklistEdge(int targetX, int targetY, MicroAction act)
        {
            return ((uint)(targetX & 0x3FFF)) |
                   (((uint)(targetY & 0xFFF)) << 14) |
                   (((uint)((int)act & 0x3F)) << 26);
        }

        public void BeginSearch(
            int ownerSlot,
            int startTx,
            int startTy,
            int goalTx,
            int goalTy,
            ref AgentMobilityProfile prof,
            uint[] edgeBlacklist,
            int blacklistCount,
            bool exactGoal = false)
        {
            ActiveOwnerSlot = ownerSlot;
            this.prof = prof;
            lastStatus = MicroSearchStatus.None;
            foundGoalState = NoState;
            totalExpansions = 0;
            heapSize = 0;

            if (Main.maxTilesX < WinW + 6 || Main.maxTilesY < WinH + 6)
            {
                IsBusy = false;
                lastStatus = MicroSearchStatus.Unreachable;
                return;
            }

            int maxWorldX = Main.maxTilesX - 4;
            int maxWorldY = Main.maxTilesY - 4;
            this.startTx = Math.Clamp(startTx, 2, maxWorldX);
            this.startTy = Math.Clamp(startTy, 4, maxWorldY);
            this.goalTx = Math.Clamp(goalTx, 2, maxWorldX);
            this.goalTy = Math.Clamp(goalTy, 4, maxWorldY);
            this.surfaceY = (int)Main.worldSurface;

            // Position rolling 128x96 window centered toward midpoint while keeping start comfortably inside
            int midX = (this.startTx + this.goalTx) >> 1;
            int midY = (this.startTy + this.goalTy) >> 1;
            int ox = midX - (WinW >> 1);
            int oy = midY - (WinH >> 1);

            if (this.startTx - ox < 20) ox = this.startTx - 20;
            else if (this.startTx - ox > WinW - 22) ox = this.startTx - (WinW - 22);
            if (this.startTy - oy < 18) oy = this.startTy - 18;
            else if (this.startTy - oy > WinH - 20) oy = this.startTy - (WinH - 20);

            this.originX = Math.Clamp(ox, 1, Main.maxTilesX - WinW - 2);
            this.originY = Math.Clamp(oy, 1, Main.maxTilesY - WinH - 2);

            int startLx = Math.Clamp(this.startTx - this.originX, 1, WinW - 3);
            int startLy = Math.Clamp(this.startTy - this.originY, 3, WinH - 2);
            this.startTx = this.originX + startLx;
            this.startTy = this.originY + startLy;

            // Advance generation stamps (zero per-search Array.Clear!)
            if (currentGen >= 65530)
            {
                Array.Clear(stamp, 0, MaxStates);
                currentGen = 2;
            }
            else
            {
                currentGen += 2;
            }

            if (tileGen >= 65534)
            {
                Array.Clear(tileStamp, 0, TileCacheSize);
                tileGen = 1;
            }
            else
            {
                tileGen++;
            }

            // Copy edge blacklist
            this.blacklistCount = 0;
            if (edgeBlacklist != null && blacklistCount > 0)
            {
                int n = Math.Min(Math.Min(blacklistCount, edgeBlacklist.Length), MaxBlacklist);
                for (int i = 0; i < n; i++)
                    this.blacklist[i] = edgeBlacklist[i];
                this.blacklistCount = n;
            }

            // Precompute mobility constants
            this.hasFlight = prof.HasInfiniteFlight || prof.HasWings || prof.WingTimeMax > 0;
            if (prof.HasInfiniteFlight)
                this.fullWingUnits = 255;
            else if (this.hasFlight)
                this.fullWingUnits = (byte)Math.Clamp(Math.Max(1, prof.WingTimeMax >> 2), 1, 254);
            else
                this.fullWingUnits = 0;

            this.singleJumpH = Math.Clamp(prof.MaxJumpTilesY, 4, 16);
            this.totalJumpH = Math.Min(26, this.singleJumpH + Math.Min(Math.Max(0, prof.ExtraJumpCount), 4) * Math.Max(4, this.singleJumpH - 1));
            this.maxGapX = Math.Clamp(prof.MaxJumpHorizTiles + Math.Min(Math.Max(0, prof.ExtraJumpCount), 3) * 3, 4, 18);
            this.invWalkTicks = 1.0f / Math.Max(2.5f, prof.WalkTicksPerTile > 0.1f ? prof.WalkTicksPerTile : 4.0f);

            // Goal tolerance: exactGoal = 0 if passable, 1 if goal sits on a solid/ore/chest; portal = 2
            if (exactGoal)
            {
                float dummyHaz;
                bool goalClear = IsBoxClear(this.goalTx, this.goalTy, out dummyHaz);
                goalTolX = goalClear ? 0 : 1;
                goalTolY = goalClear ? 0 : 1;
            }
            else
            {
                goalTolX = 2;
                goalTolY = 2;
            }

            // Determine initial stance at start
            MicroStance initStance = DetectStanceAt(this.startTx, this.startTy);
            startState = PackState(startLx, startLy, initStance);

            startH = ComputeHeuristic(this.startTx, this.startTy);
            bestH = startH;
            bestHNode = startState;

            gScore[startState] = 0f;
            parent[startState] = NoState;
            actionAndFlags[startState] = (byte)MicroAction.Walk;
            auxPacked[startState] = NoAux;
            wingRem[startState] = fullWingUnits;
            stamp[startState] = currentGen;
            heapPos[startState] = NotInHeap;
            HeapPushOrDecrease(startState, HeuristicWeight * startH);

            IsBusy = true;
            lastStatus = MicroSearchStatus.InProgress;
        }

        public MicroSearchStatus Step(int maxExpansions, long deadlineTimestamp = 0)
        {
            if (!IsBusy)
                return lastStatus;

            int expansionsThisStep = 0;
            ushort closedGen = (ushort)(currentGen + 1);

            while (heapSize > 0 && expansionsThisStep < maxExpansions && totalExpansions < MaxTotalExpansions)
            {
                if (deadlineTimestamp > 0 && (expansionsThisStep & 7) == 0 && Stopwatch.GetTimestamp() >= deadlineTimestamp)
                    break;

                ushort u = HeapPopMin();
                if (stamp[u] == closedGen)
                    continue;
                stamp[u] = closedGen;
                expansionsThisStep++;
                totalExpansions++;

                int lx = (u >> 2) & 127;
                int ly = u >> 9;
                MicroStance st = (MicroStance)(u & 3);
                int wx = originX + lx;
                int wy = originY + ly;

                int distX = Math.Abs(wx - goalTx);
                int distY = Math.Abs(wy - goalTy);
                if (distX <= goalTolX && distY <= goalTolY)
                {
                    foundGoalState = u;
                    IsBusy = false;
                    lastStatus = MicroSearchStatus.Found;
                    return lastStatus;
                }

                float hU = ComputeHeuristic(wx, wy);
                if (hU < bestH - 0.01f || (Math.Abs(hU - bestH) <= 0.01f && bestHNode != NoState && gScore[u] < gScore[bestHNode]))
                {
                    bestH = hU;
                    bestHNode = u;
                }

                float gU = gScore[u];
                byte curWing = wingRem[u];

                ExpandTransitions(u, lx, ly, wx, wy, st, gU, curWing);
            }

            if (heapSize == 0 || totalExpansions >= MaxTotalExpansions)
            {
                IsBusy = false;
                if (bestHNode != NoState && bestHNode != startState && bestH < startH - 1.25f)
                {
                    foundGoalState = bestHNode;
                    lastStatus = MicroSearchStatus.PartialBest;
                }
                else
                {
                    foundGoalState = NoState;
                    lastStatus = MicroSearchStatus.Unreachable;
                }
                return lastStatus;
            }

            lastStatus = MicroSearchStatus.InProgress;
            return lastStatus;
        }

        public int ExtractSteps(MicroStep[] outSteps, int maxLen)
        {
            if (foundGoalState == NoState || outSteps == null || maxLen <= 0)
                return 0;

            int cap = Math.Min(maxLen, outSteps.Length);
            if (cap <= 0)
                return 0;

            int revLen = 0;
            ushort cur = foundGoalState;
            int guard = 0;
            while (cur != NoState && cur != startState && revLen < MaxExtractLen && guard < MaxExtractLen)
            {
                revStates[revLen++] = cur;
                cur = parent[cur];
                guard++;
            }

            if (revLen == 0)
                return 0;

            int count = Math.Min(revLen, cap);
            int prevTx = startTx;
            int prevTy = startTy;
            for (int i = 0; i < count; i++)
            {
                ushort s = revStates[revLen - 1 - i];
                int lx = (s >> 2) & 127;
                int ly = s >> 9;
                int tx = originX + lx;
                int ty = originY + ly;

                ushort ax, ay;
                UnpackAux(auxPacked[s], out ax, out ay);

                byte packedAf = actionAndFlags[s];
                MicroAction act = (MicroAction)(packedAf & 0x1F);
                byte fl = (byte)((packedAf >> 5) & 0x07);

                MicroStep step;
                step.TargetX = (ushort)tx;
                step.TargetY = (ushort)ty;
                step.AuxX = ax;
                step.AuxY = ay;
                step.Action = act;
                step.ExpectedTicks = EstimateStepExpectedTicks(act, prevTx, prevTy, tx, ty, ax, ay);
                step.Flags = fl;
                step.ExtraData = 0;
                outSteps[i] = step;

                prevTx = tx;
                prevTy = ty;
            }

            return count;
        }

        private byte EstimateStepExpectedTicks(MicroAction act, int prevX, int prevY, int tx, int ty, int ax, int ay)
        {
            int dist = Math.Abs(tx - prevX) + Math.Abs(ty - prevY);
            switch (act)
            {
                case MicroAction.DigWalk:
                case MicroAction.DigDiagUp:
                case MicroAction.DigDiagDown:
                case MicroAction.DigShaftDown:
                case MicroAction.DigShaftUp:
                    ushort dt = 0;
                    if (ax > 0 && ay > 0)
                        GetTileClass(ax, ay, out dt);
                    return (byte)Math.Clamp(45 + dt * 3, 50, 250);
                case MicroAction.Grapple:
                    int gDist = Math.Abs(ax - prevX) + Math.Abs(ay - prevY);
                    return (byte)Math.Clamp(30 + gDist * 3, 35, 140);
                case MicroAction.PlaceRope:
                case MicroAction.PlacePlatform:
                case MicroAction.PlaceBlock:
                    return 42;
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

        public void Cancel()
        {
            IsBusy = false;
            ActiveOwnerSlot = -1;
            heapSize = 0;
            foundGoalState = NoState;
            lastStatus = MicroSearchStatus.None;
        }

        private static ushort PackState(int lx, int ly, MicroStance st)
        {
            return (ushort)((ly << 9) | (lx << 2) | (int)st);
        }

        private ushort PackAux(int wx, int wy)
        {
            if (wx <= 0 && wy <= 0)
                return NoAux;
            int dx = Math.Clamp(wx - originX + 64, 0, 254);
            int dy = Math.Clamp(wy - originY + 64, 0, 254);
            return (ushort)((dy << 8) | dx);
        }

        private void UnpackAux(ushort packed, out ushort wx, out ushort wy)
        {
            if (packed == NoAux)
            {
                wx = 0;
                wy = 0;
                return;
            }
            int dx = (packed & 0xFF) - 64;
            int dy = (packed >> 8) - 64;
            wx = (ushort)Math.Clamp(originX + dx, 0, Main.maxTilesX - 1);
            wy = (ushort)Math.Clamp(originY + dy, 0, Main.maxTilesY - 1);
        }

        private float ComputeHeuristic(int wx, int wy)
        {
            return HeuristicScale * (Math.Abs(wx - goalTx) + Math.Abs(wy - goalTy));
        }

        private TileNavClass GetTileClass(int wx, int wy, out ushort digTicks)
        {
            if (wx < 2 || wx >= Main.maxTilesX - 2 || wy < 2 || wy >= Main.maxTilesY - 2)
            {
                digTicks = 0;
                return TileNavClass.Unmineable;
            }

            int lx = wx - originX;
            int ly = wy - originY;
            if ((uint)lx < WinW && (uint)ly < WinH)
            {
                int idx = (ly << 7) | lx;
                if (tileStamp[idx] == tileGen)
                {
                    digTicks = tileDigTicks[idx];
                    return (TileNavClass)tileClass[idx];
                }

                TileNavClass cls = GuildTileSafety.ClassifyTile(wx, wy, ref prof, out digTicks);
                tileClass[idx] = (byte)cls;
                tileDigTicks[idx] = digTicks;
                tileStamp[idx] = tileGen;
                return cls;
            }

            return GuildTileSafety.ClassifyTile(wx, wy, ref prof, out digTicks);
        }

        private bool IsTilePassable(TileNavClass cls, int wx, int wy, out float penalty)
        {
            penalty = 0f;
            switch (cls)
            {
                case TileNavClass.Air:
                case TileNavClass.Platform:
                case TileNavClass.Rope:
                case TileNavClass.DoorOpen:
                    return true;
                case TileNavClass.ClearableHazard:
                    if (GuildTileSafety.IsSolidBlockingTile(Main.tile[wx, wy]))
                        return false;
                    penalty = 1.5f;
                    return true;
                case TileNavClass.Water:
                    if (WorldHazardOracle.IsSulphurousWaterHazard(wx, wy, prof.HasSulphurProtect))
                        penalty = 18f;
                    else
                        penalty = prof.CanSwim ? 0.1f : 0.4f;
                    return true;
                case TileNavClass.Honey:
                    penalty = 1.2f;
                    return true;
                case TileNavClass.Lava:
                    if (prof.LavaImmune)
                    {
                        penalty = 1.2f;
                        return true;
                    }
                    if (prof.LavaTimeRemaining > 60)
                    {
                        penalty = 14f;
                        return true;
                    }
                    return false;
                case TileNavClass.Shimmer:
                    if (prof.ShimmerImmune)
                    {
                        penalty = 1.5f;
                        return true;
                    }
                    return false;
                case TileNavClass.DangerousHazard:
                    if (GuildTileSafety.IsSolidBlockingTile(Main.tile[wx, wy]))
                        return false;
                    penalty = 35f;
                    return true;
                default:
                    // SolidDiggable, FallingSand, DoorClosed, Protected, Unmineable
                    return false;
            }
        }

        private bool IsTileSolidForHook(TileNavClass cls)
        {
            return cls == TileNavClass.SolidDiggable ||
                   cls == TileNavClass.FallingSand ||
                   cls == TileNavClass.Protected ||
                   cls == TileNavClass.Unmineable;
        }

        private bool IsTileStandableFloor(int wx, int wy, bool bodySubmerged, out bool isPlatformOnly, out float standPenalty)
        {
            ushort dt;
            TileNavClass c = GetTileClass(wx, wy, out dt);
            isPlatformOnly = false;
            standPenalty = 0f;

            switch (c)
            {
                case TileNavClass.SolidDiggable:
                case TileNavClass.FallingSand:
                case TileNavClass.Protected:
                case TileNavClass.Unmineable:
                    return true;
                case TileNavClass.Platform:
                    isPlatformOnly = true;
                    return true;
                case TileNavClass.DangerousHazard:
                    if (GuildTileSafety.IsSolidBlockingTile(Main.tile[wx, wy]))
                    {
                        Tile tFloor = Main.tile[wx, wy];
                        if (WorldHazardOracle.IsBurningFloorTile(tFloor.TileType))
                            standPenalty = prof.FireWalk ? 0.5f : 30f;
                        else
                            standPenalty = 0.5f;
                        return true;
                    }
                    return false;
                case TileNavClass.ClearableHazard:
                    if (GuildTileSafety.IsSolidBlockingTile(Main.tile[wx, wy]))
                    {
                        standPenalty = 1.5f;
                        return true;
                    }
                    return false;
                case TileNavClass.Water:
                case TileNavClass.Honey:
                    if (!bodySubmerged && (prof.WaterWalkLava || prof.WaterWalkOnly))
                        return true;
                    return false;
                case TileNavClass.Lava:
                    if (!bodySubmerged && prof.WaterWalkLava)
                    {
                        standPenalty = 1.0f;
                        return true;
                    }
                    return false;
                default:
                    return false;
            }
        }

        private bool HasStandableFloor(int wx, int wy, out bool platformOnly, out float floorPenalty)
        {
            bool submerged = IsSubmergedAt(wx, wy);
            bool p0, p1;
            float pen0, pen1;
            bool s0 = IsTileStandableFloor(wx, wy + 1, submerged, out p0, out pen0);
            bool s1 = IsTileStandableFloor(wx + 1, wy + 1, submerged, out p1, out pen1);
            if (!s0 && !s1)
            {
                platformOnly = false;
                floorPenalty = 0f;
                return false;
            }
            platformOnly = (!s0 || p0) && (!s1 || p1) && (p0 || p1);
            floorPenalty = Math.Max(s0 ? pen0 : 0f, s1 ? pen1 : 0f);
            return true;
        }

        private bool IsSubmergedAt(int wx, int wy)
        {
            ushort dt;
            TileNavClass c0 = GetTileClass(wx, wy, out dt);
            TileNavClass c1 = GetTileClass(wx + 1, wy, out dt);
            return IsLiquidNav(c0) || IsLiquidNav(c1);
        }

        private static bool IsLiquidNav(TileNavClass c)
        {
            return c == TileNavClass.Water || c == TileNavClass.Honey || c == TileNavClass.Lava;
        }

        private bool HasRopeInBox(int wx, int wy)
        {
            ushort dt;
            for (int ty = wy - 2; ty <= wy; ty++)
            {
                if (GetTileClass(wx, ty, out dt) == TileNavClass.Rope ||
                    GetTileClass(wx + 1, ty, out dt) == TileNavClass.Rope)
                    return true;
            }
            return false;
        }

        private bool IsBoxClear(int wx, int wy, out float boxHazard)
        {
            boxHazard = 0f;
            ushort dt;
            for (int ty = wy - 2; ty <= wy; ty++)
            {
                float p0;
                TileNavClass c0 = GetTileClass(wx, ty, out dt);
                if (!IsTilePassable(c0, wx, ty, out p0))
                    return false;
                if (p0 > boxHazard) boxHazard = p0;

                float p1;
                TileNavClass c1 = GetTileClass(wx + 1, ty, out dt);
                if (!IsTilePassable(c1, wx + 1, ty, out p1))
                    return false;
                if (p1 > boxHazard) boxHazard = p1;
            }

            // Fast path: skip expensive world-hazard lookup on pure dry Air outside Abyss/Sulphur/Underworld!
            if (boxHazard > 0f || wy >= Main.UnderworldLayer - 20 || wx < 600 || wx > Main.maxTilesX - 600)
            {
                float extra = WorldHazardOracle.GetTileHazardCost(wx, wy, ref prof);
                if (extra > 0f)
                    boxHazard += Math.Min(60f, extra);
            }
            return true;
        }

        private bool IsRowClear(int wx, int ty, out float rowHazard)
        {
            ushort dt;
            float p0, p1;
            TileNavClass c0 = GetTileClass(wx, ty, out dt);
            if (!IsTilePassable(c0, wx, ty, out p0))
            {
                rowHazard = 0f;
                return false;
            }
            TileNavClass c1 = GetTileClass(wx + 1, ty, out dt);
            if (!IsTilePassable(c1, wx + 1, ty, out p1))
            {
                rowHazard = 0f;
                return false;
            }
            rowHazard = p0 > p1 ? p0 : p1;
            return true;
        }

        private MicroStance DetectStanceAt(int wx, int wy)
        {
            if (HasRopeInBox(wx, wy))
                return MicroStance.Climbing;
            if (IsSubmergedAt(wx, wy))
                return MicroStance.Swimming;
            bool plat;
            float fp;
            if (HasStandableFloor(wx, wy, out plat, out fp))
                return MicroStance.Grounded;
            if (hasFlight)
                return MicroStance.Flying;
            return MicroStance.Grounded;
        }

        private void ExpandTransitions(ushort u, int lx, int ly, int wx, int wy, MicroStance st, float gU, byte curWing)
        {
            bool canEdit = prof.AllowTerrainEdit;
            bool canDig = canEdit && prof.PickPower > 0 && prof.PickSlot >= 0;

            // 1. Walk, Step-Up, Ledge Drop, Open Door (from Grounded / Swimming / Climbing)
            if (st == MicroStance.Grounded || st == MicroStance.Swimming || st == MicroStance.Climbing)
            {
                for (int dx = -1; dx <= 1; dx += 2)
                {
                    int nlx = lx + dx;
                    if (nlx < 1 || nlx > WinW - 3)
                        continue;
                    int nwx = wx + dx;

                    // Transition 9: Open Closed Door / Gate (cost 1.5, NEVER digs doors!)
                    TryOpenDoorTransition(u, nlx, ly, nwx, wy, gU);

                    float haz;
                    if (IsBoxClear(nwx, wy, out haz))
                    {
                        bool submerged = IsSubmergedAt(nwx, wy);
                        bool platOnly;
                        float floorPen;
                        bool hasFloor = HasStandableFloor(nwx, wy, out platOnly, out floorPen);
                        bool hasRope = HasRopeInBox(nwx, wy);

                        if (submerged)
                        {
                            // Swim horizontally
                            float swimCost = (prof.CanSwim ? 1.05f : 1.55f) + haz;
                            Relax(u, nlx, ly, MicroStance.Swimming, gU + swimCost, MicroAction.Swim, NoAux, 0, 28, fullWingUnits);
                        }
                        else if (hasFloor)
                        {
                            // Transition 1: Walk (+/-1, 0)
                            MicroAction act = (st == MicroStance.Climbing && hasRope) ? MicroAction.ClimbRope : MicroAction.Walk;
                            MicroStance dst = (st == MicroStance.Climbing && hasRope) ? MicroStance.Climbing : MicroStance.Grounded;
                            float cost = 1.0f + haz + floorPen;
                            Relax(u, nlx, ly, dst, gU + cost, act, NoAux, 0, 22, fullWingUnits);
                        }
                        else if (hasRope)
                        {
                            // Step horizontally onto existing rope
                            Relax(u, nlx, ly, MicroStance.Climbing, gU + 1.15f + haz, MicroAction.ClimbRope, NoAux, 0, 24, fullWingUnits);
                        }
                        else if (st == MicroStance.Grounded)
                        {
                            // Transition 3b: Walk off Ledge Drop
                            TryDropScan(u, nlx, ly, nwx, wy, gU, true, false);
                        }
                    }

                    // Transition 2: 1-Tile Step-Up (+/-1, -1)
                    if ((st == MicroStance.Grounded || st == MicroStance.Swimming) && ly > 3)
                    {
                        float headHaz, boxHaz;
                        if (IsRowClear(wx, wy - 3, out headHaz) && IsBoxClear(nwx, wy - 1, out boxHaz))
                        {
                            bool platOnly;
                            float floorPen;
                            if (HasStandableFloor(nwx, wy - 1, out platOnly, out floorPen))
                            {
                                bool sub = IsSubmergedAt(nwx, wy - 1);
                                MicroStance dst = sub ? MicroStance.Swimming : MicroStance.Grounded;
                                MicroAction act = sub ? MicroAction.Swim : MicroAction.StepUp;
                                Relax(u, nlx, ly - 1, dst, gU + 1.35f + boxHaz + floorPen, act, NoAux, 0, 26, fullWingUnits);
                            }
                        }
                    }
                }
            }

            // Additional Swim vertical/diagonal moves when in Swimming stance
            if (st == MicroStance.Swimming)
            {
                ExpandSwimMoves(u, lx, ly, wx, wy, gU);
            }

            // Transition 3a: Drop through Platform straight down (or mid-air start drop recovery)
            if (st == MicroStance.Grounded)
            {
                bool platOnly;
                float floorPen;
                bool hasFloor = HasStandableFloor(wx, wy, out platOnly, out floorPen);
                if (hasFloor && platOnly)
                    TryDropScan(u, lx, ly, wx, wy, gU, false, true);
                else if (!hasFloor && u == startState)
                    TryDropScan(u, lx, ly, wx, wy, gU, false, false);
            }

            // Transition 4: Geometry-Gated Jump / Double-Jump Climb & Gap Leap
            if (st == MicroStance.Grounded || st == MicroStance.Climbing || (st == MicroStance.Swimming && CanJumpOutOfWater(wx, wy)))
            {
                ExpandJumpTransitions(u, lx, ly, wx, wy, gU);
            }

            // Transition 5: Wing / Rocket Flight (v5.0.2: only branch from Grounded when climbing or blocked/gap ahead!)
            if (hasFlight)
            {
                byte availWing = (st == MicroStance.Flying) ? curWing : fullWingUnits;
                bool wantFlightFromGround = st == MicroStance.Flying || goalTy < wy - 2;
                if (!wantFlightFromGround)
                {
                    int stepDir = goalTx >= wx ? 1 : -1;
                    int ax = wx + stepDir;
                    float dummyH, dummyFp;
                    bool dummyP;
                    if (!IsBoxClear(ax, wy, out dummyH) || !HasStandableFloor(ax, wy, out dummyP, out dummyFp))
                        wantFlightFromGround = true;
                }
                if (wantFlightFromGround && (availWing > 0 || st == MicroStance.Flying))
                    ExpandFlightTransitions(u, lx, ly, wx, wy, gU, availWing);
            }

            // Transition 6: Climb Existing Rope
            ExpandExistingRopeTransitions(u, lx, ly, wx, wy, st, gU);

            // Transition 7: Place Rope Shaft (0, +/-1) — skip on open dry surface so we never spam surface ropes!
            if (canEdit && prof.HasRope && wy >= surfaceY - 4 && (st == MicroStance.Grounded || st == MicroStance.Climbing || st == MicroStance.Flying))
            {
                ExpandPlaceRopeTransitions(u, lx, ly, wx, wy, gU);
            }

            // Transition 8: Place Platform / Stone Bridge (+/-1, 0/-1/+1)
            if (canEdit && (prof.HasPlatforms || prof.HasSolidBlocks) && (st == MicroStance.Grounded || st == MicroStance.Climbing))
            {
                ExpandBridgeTransitions(u, lx, ly, wx, wy, gU);
            }

            // Transition 10: Directed Grapple Pull (v5.0.2: skip on flat open surface — 20x faster!)
            if (prof.HookReachTiles >= 5f && prof.HookProjType > 0)
            {
                bool needGrapple = wy >= surfaceY - 12 || goalTy < wy - 4 || st != MicroStance.Grounded;
                if (needGrapple)
                    ExpandGrappleTransitions(u, wx, wy, gU);
            }

            // Transitions 11-15: Pickaxe-Timed 2x3 Digging
            if (canDig && (st == MicroStance.Grounded || st == MicroStance.Climbing || st == MicroStance.Swimming || st == MicroStance.Flying))
            {
                ExpandDigTransitions(u, lx, ly, wx, wy, st, gU);
            }
        }

        private void TryOpenDoorTransition(ushort u, int nlx, int ly, int nwx, int wy, float gU)
        {
            bool foundClosedDoor = false;
            int doorX = 0;
            int doorY = 0;
            float haz = 0f;
            ushort dt;

            for (int ty = wy - 2; ty <= wy; ty++)
            {
                for (int tx = nwx; tx <= nwx + 1; tx++)
                {
                    TileNavClass c = GetTileClass(tx, ty, out dt);
                    if (c == TileNavClass.DoorClosed)
                    {
                        foundClosedDoor = true;
                        doorX = tx;
                        doorY = ty;
                    }
                    else
                    {
                        float p;
                        if (!IsTilePassable(c, tx, ty, out p))
                            return;
                        if (p > haz) haz = p;
                    }
                }
            }

            if (!foundClosedDoor)
                return;

            bool platOnly;
            float floorPen;
            bool hasFloor = HasStandableFloor(nwx, wy, out platOnly, out floorPen);
            bool sub = IsSubmergedAt(nwx, wy);
            if (!hasFloor && !sub && !HasRopeInBox(nwx, wy))
                return;

            MicroStance dst = sub ? MicroStance.Swimming : (hasFloor ? MicroStance.Grounded : MicroStance.Climbing);
            Relax(u, nlx, ly, dst, gU + 1.5f + haz + floorPen, MicroAction.OpenDoor, PackAux(doorX, doorY), 0, 30, fullWingUnits);
        }

        private void ExpandSwimMoves(ushort u, int lx, int ly, int wx, int wy, float gU)
        {
            // Swim Up (0, -1)
            if (ly > 3)
            {
                float haz;
                if (IsBoxClear(wx, wy - 1, out haz))
                {
                    bool stillSub = IsSubmergedAt(wx, wy - 1);
                    if (stillSub || prof.CanSwim)
                    {
                        float c = (prof.CanSwim ? 1.15f : 1.75f) + haz;
                        MicroStance dst = stillSub ? MicroStance.Swimming : (HasRopeInBox(wx, wy - 1) ? MicroStance.Climbing : MicroStance.Swimming);
                        if (stillSub || dst == MicroStance.Climbing)
                            Relax(u, lx, ly - 1, dst, gU + c, MicroAction.Swim, NoAux, 0, 28, fullWingUnits);
                    }
                }
            }

            // Swim Down (0, +1)
            if (ly < WinH - 2)
            {
                float haz;
                if (IsBoxClear(wx, wy + 1, out haz) && IsSubmergedAt(wx, wy + 1))
                {
                    float c = (prof.CanSwim ? 1.05f : 1.45f) + haz;
                    Relax(u, lx, ly + 1, MicroStance.Swimming, gU + c, MicroAction.Swim, NoAux, 0, 28, fullWingUnits);
                }
            }

            // Swim Diagonals (+/-1, +/-1)
            for (int dx = -1; dx <= 1; dx += 2)
            {
                int nlx = lx + dx;
                if (nlx < 1 || nlx > WinW - 3)
                    continue;
                int nwx = wx + dx;

                if (ly > 3 && prof.CanSwim)
                {
                    float haz;
                    if (IsBoxClear(nwx, wy - 1, out haz) && IsSubmergedAt(nwx, wy - 1))
                        Relax(u, nlx, ly - 1, MicroStance.Swimming, gU + 1.55f + haz, MicroAction.Swim, NoAux, 0, 30, fullWingUnits);
                }

                if (ly < WinH - 2)
                {
                    float haz;
                    if (IsBoxClear(nwx, wy + 1, out haz) && IsSubmergedAt(nwx, wy + 1))
                        Relax(u, nlx, ly + 1, MicroStance.Swimming, gU + 1.45f + haz, MicroAction.Swim, NoAux, 0, 30, fullWingUnits);
                }
            }
        }

        private bool CanJumpOutOfWater(int wx, int wy)
        {
            ushort dt;
            TileNavClass h0 = GetTileClass(wx, wy - 2, out dt);
            TileNavClass h1 = GetTileClass(wx + 1, wy - 2, out dt);
            return !IsLiquidNav(h0) && !IsLiquidNav(h1);
        }

        private void TryDropScan(ushort u, int nlx, int startLy, int nwx, int startWy, float gU, bool walkedOffLedge, bool startHoldDown)
        {
            int maxDrop = Math.Min(WinH - 2 - startLy, Math.Max(prof.SafeFallTiles, 48));
            if (maxDrop <= 0)
                return;

            bool holdDown = startHoldDown;
            ushort dt;

            for (int drop = 1; drop <= maxDrop; drop++)
            {
                int nly = startLy + drop;
                int nwy = startWy + drop;

                // New foot row (nwx..nwx+1, nwy) must be passable; abort on Lava/Shimmer!
                TileNavClass b0 = GetTileClass(nwx, nwy, out dt);
                TileNavClass b1 = GetTileClass(nwx + 1, nwy, out dt);

                if (b0 == TileNavClass.Lava || b1 == TileNavClass.Lava)
                {
                    if (prof.LavaImmune)
                    {
                        byte fl = holdDown ? FlagHoldDownDrop : (byte)0;
                        Relax(u, nlx, nly, MicroStance.Swimming, gU + 0.9f * drop + 3.0f, MicroAction.Drop, NoAux, fl, (byte)Math.Min(120, 20 + drop * 2), fullWingUnits);
                    }
                    return; // Abort on lava!
                }

                if (b0 == TileNavClass.Shimmer || b1 == TileNavClass.Shimmer)
                {
                    if (!prof.ShimmerImmune)
                        return; // Abort on shimmer!
                }

                float rHaz;
                if (!IsRowClear(nwx, nwy, out rHaz))
                    return;

                // Water / Honey landing breaks fall damage safely!
                if (b0 == TileNavClass.Water || b1 == TileNavClass.Water || b0 == TileNavClass.Honey || b1 == TileNavClass.Honey)
                {
                    byte fl = holdDown ? FlagHoldDownDrop : (byte)0;
                    float c = 0.9f * drop + (walkedOffLedge ? 0.8f : 0.5f) + rHaz;
                    Relax(u, nlx, nly, MicroStance.Swimming, gU + c, MicroAction.Drop, NoAux, fl, (byte)Math.Min(140, 22 + drop * 2), fullWingUnits);
                    return;
                }

                // Grab Rope mid-drop
                if (b0 == TileNavClass.Rope || b1 == TileNavClass.Rope)
                {
                    byte fl = holdDown ? FlagHoldDownDrop : (byte)0;
                    float c = 0.9f * drop + 0.8f + rHaz;
                    Relax(u, nlx, nly, MicroStance.Climbing, gU + c, MicroAction.Drop, NoAux, fl, (byte)Math.Min(140, 22 + drop * 2), fullWingUnits);
                }

                // Inspect floor directly below (nwx..nwx+1, nwy+1)
                TileNavClass f0 = GetTileClass(nwx, nwy + 1, out dt);
                TileNavClass f1 = GetTileClass(nwx + 1, nwy + 1, out dt);

                if (f0 == TileNavClass.Lava || f1 == TileNavClass.Lava)
                {
                    if (prof.WaterWalkLava && (drop <= prof.SafeFallTiles || prof.NoFallDamage))
                    {
                        byte fl = holdDown ? FlagHoldDownDrop : (byte)0;
                        Relax(u, nlx, nly, MicroStance.Grounded, gU + 0.9f * drop + 1.8f, MicroAction.Drop, NoAux, fl, (byte)Math.Min(140, 22 + drop * 2), fullWingUnits);
                    }
                    return; // Never drop into lava!
                }

                if ((f0 == TileNavClass.Shimmer || f1 == TileNavClass.Shimmer) && !prof.ShimmerImmune)
                    return;

                bool platOnly;
                float floorPen;
                if (HasStandableFloor(nwx, nwy, out platOnly, out floorPen))
                {
                    if (drop <= prof.SafeFallTiles || prof.NoFallDamage)
                    {
                        byte fl = holdDown ? FlagHoldDownDrop : (byte)0;
                        float fallCaution = (!prof.NoFallDamage && drop > 18) ? 1.5f : 0f;
                        float c = 0.9f * drop + (walkedOffLedge ? 0.75f : 0.45f) + floorPen + rHaz + fallCaution;
                        Relax(u, nlx, nly, MicroStance.Grounded, gU + c, MicroAction.Drop, NoAux, fl, (byte)Math.Min(140, 20 + drop * 2), fullWingUnits);
                    }

                    if (!platOnly)
                        return; // Solid ground stops drop scan

                    // Platform: allow continuing drop straight through it with HoldDownDrop
                    holdDown = true;
                }
            }
        }

        private void ExpandJumpTransitions(ushort u, int lx, int ly, int wx, int wy, float gU)
        {
            // Compute vertical headroom directly above (wx, wy)
            int maxHead = 0;
            int maxPossibleRise = Math.Min(totalJumpH, ly - 3);
            for (int r = 1; r <= maxPossibleRise; r++)
            {
                float rh;
                if (!IsRowClear(wx, wy - 2 - r, out rh))
                    break;
                maxHead = r;
            }

            if (maxHead <= 0)
                return;

            // 4a. Climb onto elevated ledges (v5.0.2: capped at rise <= 10, stepX <= 2 -> 10x faster!)
            int cappedRise = Math.Min(maxHead, 10);
            for (int dir = -1; dir <= 1; dir += 2)
            {
                for (int rise = 2; rise <= cappedRise; rise++)
                {
                    int ty = wy - rise;
                    int tly = ly - rise;

                    for (int stepX = 1; stepX <= 2; stepX++)
                    {
                        int tlx = lx + dir * stepX;
                        if (tlx < 1 || tlx > WinW - 3)
                            break;
                        int tx = wx + dir * stepX;

                        // Swept horizontal clearance at apex height ty
                        float stepHaz;
                        if (!IsBoxClear(tx, ty, out stepHaz))
                            break; // Blocked at this stepX -> further stepX along same row also blocked

                        bool platOnly;
                        float floorPen;
                        bool hasFloor = HasStandableFloor(tx, ty, out platOnly, out floorPen);
                        bool hasRope = HasRopeInBox(tx, ty);
                        if (!hasFloor && !hasRope)
                            continue;

                        MicroAction act = (rise <= singleJumpH) ? MicroAction.Jump : MicroAction.DoubleJump;
                        MicroStance dst = hasFloor ? MicroStance.Grounded : MicroStance.Climbing;
                        float cost = 1.2f * rise + 1.05f * stepX + (act == MicroAction.DoubleJump ? 1.4f : 0.7f) + stepHaz + floorPen;
                        byte expT = (byte)Math.Min(120, 26 + rise * 3 + stepX * 3);
                        Relax(u, tlx, tly, dst, gU + cost, act, NoAux, 0, expT, fullWingUnits);
                    }
                }

                // 4b. Geometry-pruned horizontal gap leap (v5.0.2: ONLY over real gap/water/hazard, dist <= 8, dy -3..2 -> 40x faster!)
                int aheadX = wx + dir;
                if (lx + dir < 1 || lx + dir > WinW - 3)
                    continue;

                bool aheadPlat;
                float aheadFp;
                bool aheadFloor = HasStandableFloor(aheadX, wy, out aheadPlat, out aheadFp);
                float aheadHaz;
                bool aheadClear = IsBoxClear(aheadX, wy, out aheadHaz);
                bool needGapLeap = !aheadFloor || aheadHaz >= 1.5f || aheadFp >= 1.0f || IsSubmergedAt(aheadX, wy);
                if (!needGapLeap || !aheadClear)
                    continue;

                int cappedGap = Math.Min(maxGapX, 8);
                for (int dist = 2; dist <= cappedGap; dist++)
                {
                    int tlx = lx + dir * dist;
                    if (tlx < 1 || tlx > WinW - 3)
                        break;
                    int tx = wx + dir * dist;

                    int minDy = -Math.Min(maxHead, 3);
                    int maxDy = Math.Min(2, WinH - 2 - ly);

                    for (int dy = minDy; dy <= maxDy; dy++)
                    {
                        int tly = ly + dy;
                        if (tly < 3 || tly > WinH - 2)
                            continue;
                        int ty = wy + dy;

                        float landHaz;
                        if (!IsBoxClear(tx, ty, out landHaz))
                            continue;

                        bool platOnly;
                        float floorPen;
                        bool hasFloor = HasStandableFloor(tx, ty, out platOnly, out floorPen);
                        bool hasRope = HasRopeInBox(tx, ty);
                        if (!hasFloor && !hasRope)
                            continue;

                        // Verify swept parabolic arc clearance
                        int arcPeakLift = Math.Min(maxHead, Math.Max(1, Math.Min(singleJumpH - 1, 1 + (dist >> 2))));
                        int peakY = Math.Min(wy, ty) - arcPeakLift;
                        if (peakY < originY + 3)
                            peakY = Math.Min(wy, ty) - 1;
                        if (!IsJumpArcClear(wx, wy, tx, ty, peakY))
                            continue;

                        bool needsDouble = dist > prof.MaxJumpHorizTiles || -dy > singleJumpH - 2;
                        if (needsDouble && prof.ExtraJumpCount <= 0)
                            continue;

                        MicroAction act = needsDouble ? MicroAction.DoubleJump : MicroAction.Jump;
                        MicroStance dst = hasFloor ? MicroStance.Grounded : MicroStance.Climbing;
                        float cost = 1.1f * (dist + Math.Abs(dy)) + (needsDouble ? 1.8f : 1.0f) + landHaz + floorPen;
                        byte expT = (byte)Math.Min(140, 28 + dist * 4 + Math.Abs(dy) * 3);
                        Relax(u, tlx, tly, dst, gU + cost, act, NoAux, 0, expT, fullWingUnits);
                    }
                }
            }
        }

        private bool IsJumpArcClear(int x0, int y0, int x1, int y1, int peakY)
        {
            int dx = x1 - x0;
            int steps = Math.Abs(dx);
            if (steps <= 1)
                return true;

            int dir = dx > 0 ? 1 : -1;
            int mid = steps >> 1;
            float dummy;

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

                if (!IsBoxClear(ix, iy, out dummy))
                    return false;
            }
            return true;
        }

        private void ExpandFlightTransitions(ushort u, int lx, int ly, int wx, int wy, float gU, byte availWing)
        {
            bool nearGoal = (Math.Abs(wx - goalTx) + Math.Abs(wy - goalTy)) <= 6;

            for (int i = 0; i < 8; i++)
            {
                int dx2 = FlyDx2[i];
                int dy2 = FlyDy2[i];
                bool tried2Ok = false;

                int nlx2 = lx + dx2;
                int nly2 = ly + dy2;
                if (nlx2 >= 1 && nlx2 <= WinW - 3 && nly2 >= 3 && nly2 <= WinH - 2)
                {
                    int wingCost = ComputeWingUnitsCost(dx2, dy2);
                    if (prof.HasInfiniteFlight || availWing >= wingCost)
                    {
                        float midHaz, endHaz;
                        int mx = wx + (dx2 >> 1);
                        int my = wy + (dy2 >> 1);
                        int ex = wx + dx2;
                        int ey = wy + dy2;
                        if (IsBoxClear(mx, my, out midHaz) && IsBoxClear(ex, ey, out endHaz))
                        {
                            tried2Ok = true;
                            byte nextW = prof.HasInfiniteFlight ? (byte)255 : (byte)(availWing - wingCost);
                            EmitFlightLanding(u, nlx2, nly2, ex, ey, dx2, dy2, gU, Math.Max(midHaz, endHaz), nextW);
                        }
                    }
                }

                // Try 1-tile precision step when near goal or 2-tile stride was blocked
                if (!tried2Ok || nearGoal)
                {
                    int dx1 = FlyDx1[i];
                    int dy1 = FlyDy1[i];
                    int nlx1 = lx + dx1;
                    int nly1 = ly + dy1;
                    if (nlx1 >= 1 && nlx1 <= WinW - 3 && nly1 >= 3 && nly1 <= WinH - 2)
                    {
                        int wingCost = ComputeWingUnitsCost(dx1, dy1);
                        if (prof.HasInfiniteFlight || availWing >= wingCost)
                        {
                            float endHaz;
                            int ex = wx + dx1;
                            int ey = wy + dy1;
                            if (IsBoxClear(ex, ey, out endHaz))
                            {
                                byte nextW = prof.HasInfiniteFlight ? (byte)255 : (byte)(availWing - wingCost);
                                EmitFlightLanding(u, nlx1, nly1, ex, ey, dx1, dy1, gU, endHaz, nextW);
                            }
                        }
                    }
                }
            }
        }

        private static int ComputeWingUnitsCost(int dx, int dy)
        {
            if (dy < 0)
                return Math.Abs(dy) * 2 + Math.Abs(dx);
            if (dy == 0)
                return Math.Max(1, Math.Abs(dx));
            return 0; // Gliding down with wings costs zero flight time
        }

        private void EmitFlightLanding(ushort u, int nlx, int nly, int ex, int ey, int dx, int dy, float gU, float haz, byte nextW)
        {
            float md = Math.Abs(dx) + Math.Abs(dy);
            float baseCost = 1.05f * md + (dy < 0 ? 0.25f : 0.05f) + haz;
            byte expT = (byte)(18 + (int)md * 4);

            bool platOnly;
            float floorPen;
            if (IsSubmergedAt(ex, ey))
            {
                Relax(u, nlx, nly, MicroStance.Swimming, gU + baseCost + 0.3f, MicroAction.WingFly, NoAux, 0, expT, fullWingUnits);
            }
            else if (HasStandableFloor(ex, ey, out platOnly, out floorPen))
            {
                // Landing resets wing flight timer!
                Relax(u, nlx, nly, MicroStance.Grounded, gU + baseCost + floorPen, MicroAction.WingFly, NoAux, 0, expT, fullWingUnits);
            }
            else if (HasRopeInBox(ex, ey))
            {
                Relax(u, nlx, nly, MicroStance.Climbing, gU + baseCost, MicroAction.WingFly, NoAux, 0, expT, fullWingUnits);
            }
            else
            {
                Relax(u, nlx, nly, MicroStance.Flying, gU + baseCost + (255 - nextW) * 0.002f, MicroAction.WingFly, NoAux, 0, expT, nextW);
            }
        }

        private void ExpandExistingRopeTransitions(ushort u, int lx, int ly, int wx, int wy, MicroStance st, float gU)
        {
            bool onRope = (st == MicroStance.Climbing) || HasRopeInBox(wx, wy);

            // Climb Up (0, -1) on existing rope
            if (ly > 3)
            {
                float haz;
                if (IsBoxClear(wx, wy - 1, out haz) && (onRope || HasRopeInBox(wx, wy - 1)))
                {
                    if (HasRopeInBox(wx, wy - 1))
                    {
                        Relax(u, lx, ly - 1, MicroStance.Climbing, gU + 1.15f + haz, MicroAction.ClimbRope, NoAux, 0, 24, fullWingUnits);
                    }
                    else if (onRope)
                    {
                        // Climb off top of rope onto standable platform/ledge
                        bool platOnly;
                        float fp;
                        if (HasStandableFloor(wx, wy - 1, out platOnly, out fp))
                            Relax(u, lx, ly - 1, MicroStance.Grounded, gU + 1.25f + haz + fp, MicroAction.ClimbRope, NoAux, 0, 24, fullWingUnits);
                    }
                }
            }

            // Climb Down (0, +1) on existing rope
            if (onRope && ly < WinH - 2)
            {
                float haz;
                if (IsBoxClear(wx, wy + 1, out haz))
                {
                    if (HasRopeInBox(wx, wy + 1))
                    {
                        Relax(u, lx, ly + 1, MicroStance.Climbing, gU + 1.05f + haz, MicroAction.ClimbRope, NoAux, 0, 22, fullWingUnits);
                    }
                    else
                    {
                        bool platOnly;
                        float fp;
                        if (HasStandableFloor(wx, wy + 1, out platOnly, out fp))
                            Relax(u, lx, ly + 1, MicroStance.Grounded, gU + 1.1f + haz + fp, MicroAction.ClimbRope, NoAux, 0, 22, fullWingUnits);
                    }
                }
            }
        }

        private void ExpandPlaceRopeTransitions(ushort u, int lx, int ly, int wx, int wy, float gU)
        {
            // v5.0.5 PRISTINE SURFACE RULE: NEVER litter random ropes across the surface or sky!
            // Companions use Wings, Boots, Jump & Hooks on the surface; ropes are strictly underground caving gear.
            if (wy <= surfaceY + 14)
                return;

            ushort dt;

            // Place Rope Up (0, -1)
            if (ly > 3)
            {
                int placeX = wx;
                int placeY = wy - 1;
                TileNavClass tc = GetTileClass(placeX, placeY, out dt);
                if (tc == TileNavClass.Air && !GuildTileSafety.IsInsideProtectedBaseOrHouse(placeX, placeY))
                {
                    float haz;
                    if (IsBoxClear(wx, wy - 1, out haz))
                    {
                        float cost = 4.5f + haz;
                        Relax(u, lx, ly - 1, MicroStance.Climbing, gU + cost, MicroAction.PlaceRope, PackAux(placeX, placeY), 0, 38, fullWingUnits);
                    }
                }
            }

            // Place Rope Down (0, +1)
            if (ly < WinH - 2)
            {
                int placeX = wx;
                int placeY = wy + 1;
                TileNavClass tc = GetTileClass(placeX, placeY, out dt);
                if (tc == TileNavClass.Air && !GuildTileSafety.IsInsideProtectedBaseOrHouse(placeX, placeY))
                {
                    TileNavClass below = GetTileClass(placeX, placeY + 1, out dt);
                    if ((below == TileNavClass.Lava && !prof.LavaImmune) || (below == TileNavClass.Shimmer && !prof.ShimmerImmune))
                        return;

                    float haz;
                    if (IsBoxClear(wx, wy + 1, out haz))
                    {
                        float cost = 4.0f + haz;
                        Relax(u, lx, ly + 1, MicroStance.Climbing, gU + cost, MicroAction.PlaceRope, PackAux(placeX, placeY), 0, 38, fullWingUnits);
                    }
                }
            }
        }

        private void ExpandBridgeTransitions(ushort u, int lx, int ly, int wx, int wy, float gU)
        {
            // v5.0.5 PRISTINE SURFACE RULE: NEVER litter random floating platforms across the surface!
            if (wy <= surfaceY + 14)
                return;

            ushort dt;

            for (int dx = -1; dx <= 1; dx += 2)
            {
                int nlx = lx + dx;
                if (nlx < 1 || nlx > WinW - 3)
                    continue;
                int nwx = wx + dx;

                for (int dy = -1; dy <= 1; dy++)
                {
                    int nly = ly + dy;
                    if (nly < 3 || nly > WinH - 2)
                        continue;
                    int nwy = wy + dy;

                    // Stepping up requires headroom above current head
                    float headHaz;
                    if (dy == -1 && !IsRowClear(wx, wy - 3, out headHaz))
                        continue;

                    float boxHaz;
                    if (!IsBoxClear(nwx, nwy, out boxHaz))
                        continue;

                    // Skip if already standable
                    bool platOnly;
                    float fp;
                    if (HasStandableFloor(nwx, nwy, out platOnly, out fp))
                        continue;

                    // Leading foot floor tile connects directly to current support column
                    int auxX = (dx > 0) ? (nwx + 1) : nwx;
                    int auxY = nwy + 1;

                    TileNavClass auxCls = GetTileClass(auxX, auxY, out dt);
                    if (auxCls != TileNavClass.Air && auxCls != TileNavClass.Water)
                        continue;
                    if (GuildTileSafety.IsInsideProtectedBaseOrHouse(auxX, auxY))
                        continue;

                    // Probe 1..6 tiles below auxY for lava, shimmer, water, or dry solid ground
                    int lavaDist = 99;
                    int solidDist = 99;
                    bool hazardOrLiquidBelow = (auxCls == TileNavClass.Water);

                    for (int d = 1; d <= 6; d++)
                    {
                        TileNavClass bc = GetTileClass(auxX, auxY + d, out dt);
                        if (bc == TileNavClass.Lava)
                        {
                            if (d < lavaDist) lavaDist = d;
                            hazardOrLiquidBelow = true;
                            break;
                        }
                        if (bc == TileNavClass.Shimmer || bc == TileNavClass.Water || bc == TileNavClass.Honey || bc == TileNavClass.DangerousHazard)
                        {
                            hazardOrLiquidBelow = true;
                        }
                        if (bc == TileNavClass.SolidDiggable || bc == TileNavClass.FallingSand || bc == TileNavClass.Protected || bc == TileNavClass.Unmineable)
                        {
                            solidDist = d;
                            break;
                        }
                    }

                    MicroAction bridgeAct;
                    float baseCost;
                    if (lavaDist <= 6)
                    {
                        // Over lava: MUST use solid blocks at least 2 tiles above lavaTop (lavaDist >= 2)
                        if (!prof.HasSolidBlocks || lavaDist < 2)
                            continue;
                        bridgeAct = MicroAction.PlaceBlock;
                        baseCost = 5.5f;
                    }
                    else
                    {
                        if (prof.HasPlatforms)
                        {
                            bridgeAct = MicroAction.PlacePlatform;
                            baseCost = 4.5f;
                        }
                        else if (prof.HasSolidBlocks)
                        {
                            bridgeAct = MicroAction.PlaceBlock;
                            baseCost = 5.5f;
                        }
                        else
                        {
                            continue;
                        }
                    }

                    if (dy == -1)
                        baseCost += 1.5f;
                    else if (dy == 1)
                        baseCost += 0.6f;

                    // 3x penalty on dry surface unless crossing a gap or hazard
                    bool drySurfaceNoGap = (wy < surfaceY) && (solidDist <= 4) && !hazardOrLiquidBelow;
                    if (drySurfaceNoGap)
                        baseCost *= 3.0f;

                    Relax(u, nlx, nly, MicroStance.Grounded, gU + baseCost + boxHaz, bridgeAct, PackAux(auxX, auxY), 0, 42, fullWingUnits);
                }
            }
        }

        private void ExpandGrappleTransitions(ushort u, int wx, int wy, float gU)
        {
            float maxRange = Math.Min(prof.HookReachTiles, 28f);
            float startX = wx + 1.0f;
            float startY = wy - 1.0f;
            ushort dt;

            // v5.0.2: 4 directional rays (r = 2, 3, 6, 7 -> +/-45° and +/-75°) at 1.0-tile stride (4x faster!)
            for (int r = 2; r < 8; r += (r == 3 ? 3 : 1))
            {
                float rdx = GrappleRayDx[r];
                float rdy = GrappleRayDy[r];

                int prevTx = wx;
                int prevTy = wy - 1;
                int hitX = -1;
                int hitY = -1;
                float hitDist = 0f;
                bool aborted = false;

                for (float dist = 2.0f; dist <= maxRange; dist += 1.0f)
                {
                    int tx = (int)Math.Floor(startX + rdx * dist);
                    int ty = (int)Math.Floor(startY + rdy * dist);
                    if (tx == prevTx && ty == prevTy)
                        continue;

                    TileNavClass c = GetTileClass(tx, ty, out dt);
                    if ((c == TileNavClass.Lava && !prof.LavaImmune) ||
                        (c == TileNavClass.Shimmer && !prof.ShimmerImmune))
                    {
                        aborted = true;
                        break;
                    }

                    if (IsTileSolidForHook(c))
                    {
                        hitX = tx;
                        hitY = ty;
                        hitDist = dist;
                        break;
                    }

                    prevTx = tx;
                    prevTy = ty;
                }

                if (aborted || hitX < 0 || hitDist < 5.0f)
                    continue;

                // Evaluate candidate clear 2x3 landing positions near the anchor
                int landX = -1;
                int landY = -1;
                MicroStance landStance = MicroStance.Grounded;
                float landHaz = 0f;

                // Prefer standing atop the anchor ledge first
                if (TryValidateGrappleLanding(hitX, hitY - 1, out landStance, out landHaz))
                {
                    landX = hitX;
                    landY = hitY - 1;
                }
                else if (TryValidateGrappleLanding(hitX - 1, hitY - 1, out landStance, out landHaz))
                {
                    landX = hitX - 1;
                    landY = hitY - 1;
                }
                else
                {
                    // Otherwise pull to the clear space right before the anchor (offset to foot tile)
                    int candX = rdx > 0f ? (prevTx - 1) : prevTx;
                    int candY = prevTy + 1;
                    if (TryValidateGrappleLanding(candX, candY, out landStance, out landHaz))
                    {
                        landX = candX;
                        landY = candY;
                    }
                    else if (TryValidateGrappleLanding(prevTx, candY, out landStance, out landHaz))
                    {
                        landX = prevTx;
                        landY = candY;
                    }
                }

                if (landX < 0)
                    continue;

                int llx = landX - originX;
                int lly = landY - originY;
                if (llx < 1 || llx > WinW - 3 || lly < 3 || lly > WinH - 2)
                    continue;

                float cost = 0.9f * hitDist + 2.2f + landHaz;
                byte expT = (byte)Math.Min(120, 26 + (int)(hitDist * 2.5f));
                Relax(u, llx, lly, landStance, gU + cost, MicroAction.Grapple, PackAux(hitX, hitY), 0, expT, fullWingUnits);
            }
        }

        private bool TryValidateGrappleLanding(int candX, int candY, out MicroStance stance, out float haz)
        {
            stance = MicroStance.Grounded;
            haz = 0f;
            int lx = candX - originX;
            int ly = candY - originY;
            if (lx < 1 || lx > WinW - 3 || ly < 3 || ly > WinH - 2)
                return false;

            if (!IsBoxClear(candX, candY, out haz))
                return false;

            bool platOnly;
            float fp;
            if (HasStandableFloor(candX, candY, out platOnly, out fp))
            {
                haz += fp;
                stance = MicroStance.Grounded;
                return true;
            }
            if (HasRopeInBox(candX, candY))
            {
                stance = MicroStance.Climbing;
                return true;
            }
            if (IsSubmergedAt(candX, candY))
            {
                stance = MicroStance.Swimming;
                return true;
            }
            if (hasFlight)
            {
                stance = MicroStance.Flying;
                return true;
            }
            return false;
        }

        private void ExpandDigTransitions(ushort u, int lx, int ly, int wx, int wy, MicroStance st, float gU)
        {
            // v5.0.5 PRISTINE SURFACE RULE: NEVER dig random holes/craters into the surface landscape!
            // Companions fly/jump over surface terrain cleanly and reserve pickaxe tunneling strictly for caves/caverns!
            if (wy <= surfaceY + 16)
                return;

            int totalTicks;
            int digX, digY;
            float haz;
            ushort dt;

            float surfaceDigPenalty = 3.5f;

            // 11. Dig Horizontal (+/-1, 0) & 12. Dig Diag-Up (+/-1, -1) & 13. Dig Diag-Down (+/-1, +1)
            for (int dx = -1; dx <= 1; dx += 2)
            {
                int nlx = lx + dx;
                if (nlx < 1 || nlx > WinW - 3)
                    continue;
                int nwx = wx + dx;

                // 11. Dig Horizontal (DigWalk)
                if (st != MicroStance.Flying)
                {
                    bool platOnly;
                    float fp;
                    bool hasFloor = HasStandableFloor(nwx, wy, out platOnly, out fp);
                    bool sub = IsSubmergedAt(nwx, wy);
                    if ((hasFloor || sub || HasRopeInBox(nwx, wy)) &&
                        TryEvaluateDigBox(nwx, wy, out totalTicks, out digX, out digY, out haz))
                    {
                        float digCost = surfaceDigPenalty + (totalTicks * invWalkTicks) * 1.35f + haz + fp;
                        MicroStance dst = sub ? MicroStance.Swimming : (hasFloor ? MicroStance.Grounded : MicroStance.Climbing);
                        byte expT = (byte)Math.Clamp(totalTicks + 35, 40, 250);
                        Relax(u, nlx, ly, dst, gU + digCost, MicroAction.DigWalk, PackAux(digX, digY), 0, expT, fullWingUnits);
                    }
                }

                // 12. Dig Diagonal Up (45 deg staircase, +/-1, -1)
                if (st != MicroStance.Flying && ly > 3)
                {
                    bool platOnly;
                    float fp;
                    if (HasStandableFloor(nwx, wy - 1, out platOnly, out fp))
                    {
                        int headTicks;
                        int headDigX, headDigY;
                        float headHaz;
                        if (TryEvaluateDigRow(wx, wy - 3, out headTicks, out headDigX, out headDigY, out headHaz) &&
                            TryEvaluateDigBox(nwx, wy - 1, out totalTicks, out digX, out digY, out haz))
                        {
                            int sumTicks = totalTicks + headTicks;
                            if (sumTicks > 0)
                            {
                                if (headTicks > 0 && totalTicks == 0)
                                {
                                    digX = headDigX;
                                    digY = headDigY;
                                }
                                float digCost = surfaceDigPenalty + 1.5f + (sumTicks * invWalkTicks) * 1.35f + haz + headHaz + fp;
                                byte expT = (byte)Math.Clamp(sumTicks + 40, 45, 250);
                                Relax(u, nlx, ly - 1, MicroStance.Grounded, gU + digCost, MicroAction.DigDiagUp, PackAux(digX, digY), 0, expT, fullWingUnits);
                            }
                        }
                    }
                }

                // 13. Dig Diagonal Down (45 deg staircase, +/-1, +1) — NEVER dig down on open surface grass!
                if (st != MicroStance.Flying && ly < WinH - 2 && wy > surfaceY + 20)
                {
                    // Lava/shimmer probe directly below diagonal-down step
                    if (!IsLavaOrShimmerUnsafeBelow(nwx, wy + 2, 3))
                    {
                        bool platOnly;
                        float fp;
                        bool hasFloor = HasStandableFloor(nwx, wy + 1, out platOnly, out fp);
                        bool sub = IsSubmergedAt(nwx, wy + 1);
                        if (hasFloor || sub)
                        {
                            int topTicks;
                            int topDigX, topDigY;
                            float topHaz;
                            if (TryEvaluateDigRow(nwx, wy - 2, out topTicks, out topDigX, out topDigY, out topHaz) &&
                                TryEvaluateDigBox(nwx, wy + 1, out totalTicks, out digX, out digY, out haz))
                            {
                                int sumTicks = totalTicks + topTicks;
                                if (sumTicks > 0)
                                {
                                    if (topTicks > 0 && totalTicks == 0)
                                    {
                                        digX = topDigX;
                                        digY = topDigY;
                                    }
                                    float digCost = surfaceDigPenalty + 1.0f + (sumTicks * invWalkTicks) * 1.35f + haz + topHaz + fp;
                                    MicroStance dst = sub ? MicroStance.Swimming : MicroStance.Grounded;
                                    byte expT = (byte)Math.Clamp(sumTicks + 40, 45, 250);
                                    Relax(u, nlx, ly + 1, dst, gU + digCost, MicroAction.DigDiagDown, PackAux(digX, digY), 0, expT, fullWingUnits);
                                }
                            }
                        }
                    }
                }
            }

            // 14. Dig Shaft Down (0, +1) — NEVER dig random shafts in open surface grass!
            if ((st == MicroStance.Grounded || st == MicroStance.Climbing) && ly < WinH - 2 && wy > surfaceY + 20)
            {
                // Side lava/shimmer breach check on the 2 floor tiles being mined
                TileNavClass sideL = GetTileClass(wx - 1, wy + 1, out dt);
                TileNavClass sideR = GetTileClass(wx + 2, wy + 1, out dt);
                bool sideUnsafe = ((!prof.LavaImmune && (sideL == TileNavClass.Lava || sideR == TileNavClass.Lava)) ||
                                   (!prof.ShimmerImmune && (sideL == TileNavClass.Shimmer || sideR == TileNavClass.Shimmer)));

                if (!sideUnsafe && !IsLavaOrShimmerUnsafeBelow(wx, wy + 2, 5))
                {
                    if (TryEvaluateDigBox(wx, wy + 1, out totalTicks, out digX, out digY, out haz))
                    {
                        bool platOnly;
                        float fp;
                        bool floorImmediatelyBelow = HasStandableFloor(wx, wy + 1, out platOnly, out fp);
                        bool ropeBelow = HasRopeInBox(wx, wy + 1);
                        bool subBelow = IsSubmergedAt(wx, wy + 1);

                        if (floorImmediatelyBelow || ropeBelow || subBelow)
                        {
                            MicroStance dst = subBelow ? MicroStance.Swimming : (floorImmediatelyBelow ? MicroStance.Grounded : MicroStance.Climbing);
                            float digCost = 2.3f + (totalTicks * invWalkTicks) * 1.15f + haz + fp;
                            byte expT = (byte)Math.Clamp(totalTicks + 35, 40, 250);
                            Relax(u, lx, ly + 1, dst, gU + digCost, MicroAction.DigShaftDown, PackAux(digX, digY), 0, expT, fullWingUnits);
                        }
                        else
                        {
                            // Digging through a thin cavern roof: verify drop below is safe and land at safe floor/water!
                            int safeLandY;
                            MicroStance landSt;
                            if (ProbeSafeShaftBreakthrough(wx, wy + 1, out safeLandY, out landSt))
                            {
                                int landLy = safeLandY - originY;
                                if (landLy >= 3 && landLy <= WinH - 2)
                                {
                                    int dropDist = safeLandY - wy;
                                    float digCost = 2.3f + (totalTicks * invWalkTicks) * 1.15f + 0.9f * dropDist + haz;
                                    byte expT = (byte)Math.Clamp(totalTicks + 35 + dropDist * 2, 45, 250);
                                    Relax(u, lx, landLy, landSt, gU + digCost, MicroAction.DigShaftDown, PackAux(digX, digY), 0, expT, fullWingUnits);
                                }
                            }
                        }
                    }
                }
            }

            // 15. Dig Shaft Up (0, -1) — strictly requires rope, platforms, wings, or existing rope!
            if (ly > 3 && (prof.HasRope || prof.HasPlatforms || hasFlight || HasRopeInBox(wx, wy)))
            {
                // Ceiling safety probe at wy - 4 (never mine directly beneath FallingSand, Lava, or Shimmer!)
                TileNavClass above0 = GetTileClass(wx, wy - 4, out dt);
                TileNavClass above1 = GetTileClass(wx + 1, wy - 4, out dt);
                bool ceilingUnsafe =
                    above0 == TileNavClass.FallingSand || above1 == TileNavClass.FallingSand ||
                    (!prof.LavaImmune && (above0 == TileNavClass.Lava || above1 == TileNavClass.Lava)) ||
                    (!prof.ShimmerImmune && (above0 == TileNavClass.Shimmer || above1 == TileNavClass.Shimmer));

                if (!ceilingUnsafe && TryEvaluateDigBox(wx, wy - 1, out totalTicks, out digX, out digY, out haz))
                {
                    MicroStance dst;
                    byte nextWing = fullWingUnits;
                    if (prof.HasRope || HasRopeInBox(wx, wy - 1))
                        dst = MicroStance.Climbing;
                    else if (hasFlight)
                    {
                        dst = MicroStance.Flying;
                        int wCost = ComputeWingUnitsCost(0, -1);
                        byte availW = (st == MicroStance.Flying) ? wingRem[u] : fullWingUnits;
                        if (!prof.HasInfiniteFlight && availW < wCost)
                            return;
                        nextWing = prof.HasInfiniteFlight ? (byte)255 : (byte)(availW - wCost);
                    }
                    else
                        dst = MicroStance.Grounded;

                    float digCost = 3.5f + (totalTicks * invWalkTicks) * 1.15f + haz;
                    byte expT = (byte)Math.Clamp(totalTicks + 45, 50, 250);
                    Relax(u, lx, ly - 1, dst, gU + digCost, MicroAction.DigShaftUp, PackAux(digX, digY), 0, expT, nextWing);
                }
            }
        }

        private bool IsLavaOrShimmerUnsafeBelow(int wx, int startY, int depth)
        {
            ushort dt;
            for (int d = 0; d < depth; d++)
            {
                int py = startY + d;
                TileNavClass c0 = GetTileClass(wx, py, out dt);
                TileNavClass c1 = GetTileClass(wx + 1, py, out dt);
                if (!prof.LavaImmune && !prof.WaterWalkLava && (c0 == TileNavClass.Lava || c1 == TileNavClass.Lava))
                    return true;
                if (!prof.ShimmerImmune && (c0 == TileNavClass.Shimmer || c1 == TileNavClass.Shimmer))
                    return true;
                // Stop scanning if we hit solid rock separating us from deeper hazards
                if (IsTileSolidForHook(c0) && IsTileSolidForHook(c1))
                    return false;
            }
            return false;
        }

        private bool ProbeSafeShaftBreakthrough(int wx, int startY, out int landY, out MicroStance landStance)
        {
            landY = startY;
            landStance = MicroStance.Grounded;
            int maxScan = Math.Min(WinH - 2 - (startY - originY), Math.Max(prof.SafeFallTiles, 40));
            ushort dt;

            for (int d = 1; d <= maxScan; d++)
            {
                int cy = startY + d;
                TileNavClass c0 = GetTileClass(wx, cy, out dt);
                TileNavClass c1 = GetTileClass(wx + 1, cy, out dt);
                if ((!prof.LavaImmune && (c0 == TileNavClass.Lava || c1 == TileNavClass.Lava)) ||
                    (!prof.ShimmerImmune && (c0 == TileNavClass.Shimmer || c1 == TileNavClass.Shimmer)))
                    return false;

                if (c0 == TileNavClass.Water || c1 == TileNavClass.Water || c0 == TileNavClass.Honey || c1 == TileNavClass.Honey)
                {
                    landY = cy;
                    landStance = MicroStance.Swimming;
                    return true;
                }

                float dummy;
                if (!IsRowClear(wx, cy, out dummy))
                    return false;

                bool plat;
                float fp;
                if (HasStandableFloor(wx, cy, out plat, out fp))
                {
                    if (d <= prof.SafeFallTiles || prof.NoFallDamage || hasFlight)
                    {
                        landY = cy;
                        landStance = MicroStance.Grounded;
                        return true;
                    }
                    return false;
                }
            }

            // Deep shaft without immediate floor: safe only if agent has wings or rope
            if (hasFlight || prof.HasRope)
            {
                landY = startY;
                landStance = prof.HasRope ? MicroStance.Climbing : MicroStance.Flying;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Evaluates a 2x3 box [bx..bx+1] x [by-2..by] for safe pickaxe digging.
        /// Requires at least 1 SolidDiggable tile and ZERO Protected/Unmineable/FallingSand/DoorClosed/Lava/Shimmer tiles.
        /// </summary>
        private bool TryEvaluateDigBox(int bx, int by, out int totalDigTicks, out int firstDigX, out int firstDigY, out float haz)
        {
            totalDigTicks = 0;
            firstDigX = 0;
            firstDigY = 0;
            haz = 0f;
            bool anyDig = false;
            ushort dt;

            for (int ty = by - 2; ty <= by; ty++)
            {
                for (int tx = bx; tx <= bx + 1; tx++)
                {
                    TileNavClass c = GetTileClass(tx, ty, out dt);
                    bool solidClearable = (c == TileNavClass.ClearableHazard) && GuildTileSafety.IsSolidBlockingTile(Main.tile[tx, ty]);
                    if (c == TileNavClass.SolidDiggable || solidClearable)
                    {
                        if (dt == 0 || dt >= 60000)
                            return false;
                        // Prevent mining directly beneath FallingSand column
                        if (ty == by - 2)
                        {
                            ushort adt;
                            if (GetTileClass(tx, ty - 1, out adt) == TileNavClass.FallingSand)
                                return false;
                        }
                        totalDigTicks += dt;
                        if (!anyDig)
                        {
                            anyDig = true;
                            firstDigX = tx;
                            firstDigY = ty;
                        }
                    }
                    else
                    {
                        // NEVER dig Protected, Unmineable, FallingSand, DoorClosed, Lava, Shimmer, DangerousHazard
                        float p;
                        if (!IsTilePassable(c, tx, ty, out p))
                            return false;
                        if (p > haz) haz = p;
                    }
                }
            }

            return anyDig;
        }

        /// <summary>
        /// Evaluates a 2x1 row [bx..bx+1] x [ty] that may be passable OR SolidDiggable (for DigDiagUp headroom / DigDiagDown entry).
        /// </summary>
        private bool TryEvaluateDigRow(int bx, int ty, out int rowTicks, out int firstDigX, out int firstDigY, out float haz)
        {
            rowTicks = 0;
            firstDigX = 0;
            firstDigY = 0;
            haz = 0f;
            ushort dt;

            for (int tx = bx; tx <= bx + 1; tx++)
            {
                TileNavClass c = GetTileClass(tx, ty, out dt);
                bool solidClearable = (c == TileNavClass.ClearableHazard) && GuildTileSafety.IsSolidBlockingTile(Main.tile[tx, ty]);
                if (c == TileNavClass.SolidDiggable || solidClearable)
                {
                    if (dt == 0 || dt >= 60000)
                        return false;
                    ushort adt;
                    if (GetTileClass(tx, ty - 1, out adt) == TileNavClass.FallingSand)
                        return false;
                    rowTicks += dt;
                    if (firstDigX == 0)
                    {
                        firstDigX = tx;
                        firstDigY = ty;
                    }
                }
                else
                {
                    float p;
                    if (!IsTilePassable(c, tx, ty, out p))
                        return false;
                    if (p > haz) haz = p;
                }
            }
            return true;
        }

        private bool IsEdgeBlacklisted(int wx, int wy, MicroAction act)
        {
            if (blacklistCount <= 0)
                return false;

            uint packedAct = PackBlacklistEdge(wx, wy, act);
            uint packedExecutor = (uint)((wx & 0xFFFF) | ((wy & 0xFFFF) << 16));

            for (int i = 0; i < blacklistCount; i++)
            {
                uint b = blacklist[i];
                if (b == packedAct || b == packedExecutor)
                    return true;
            }
            return false;
        }

        private void Relax(
            ushort fromState,
            int nlx,
            int nly,
            MicroStance nextStance,
            float tentativeG,
            MicroAction act,
            ushort aux,
            byte flags,
            byte expTicks,
            byte nextWing)
        {
            if (nlx < 1 || nlx > WinW - 3 || nly < 3 || nly > WinH - 2)
                return;

            int nwx = originX + nlx;
            int nwy = originY + nly;

            if (blacklistCount > 0 && IsEdgeBlacklisted(nwx, nwy, act))
            {
                // Skip blacklisted edges unless literally entering the goal tile (where we heavily penalize)
                if (Math.Abs(nwx - goalTx) <= goalTolX && Math.Abs(nwy - goalTy) <= goalTolY)
                    tentativeG += 250f;
                else
                    return;
            }

            ushort next = PackState(nlx, nly, nextStance);
            ushort st = stamp[next];
            if (st == (ushort)(currentGen + 1))
                return;

            if (st < currentGen)
            {
                gScore[next] = tentativeG;
                parent[next] = fromState;
                actionAndFlags[next] = (byte)(((int)act & 0x1F) | ((flags & 0x07) << 5));
                auxPacked[next] = aux;
                wingRem[next] = nextWing;
                stamp[next] = currentGen;
                heapPos[next] = NotInHeap;

                float f = tentativeG + HeuristicWeight * ComputeHeuristic(nwx, nwy);
                HeapPushOrDecrease(next, f);
            }
            else if (tentativeG < gScore[next])
            {
                gScore[next] = tentativeG;
                parent[next] = fromState;
                actionAndFlags[next] = (byte)(((int)act & 0x1F) | ((flags & 0x07) << 5));
                auxPacked[next] = aux;
                wingRem[next] = nextWing;

                float f = tentativeG + HeuristicWeight * ComputeHeuristic(nwx, nwy);
                HeapPushOrDecrease(next, f);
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
