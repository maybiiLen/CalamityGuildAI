using System;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI17
{
    public struct MpcControlOutput
    {
        public bool Left;
        public bool Right;
        public bool Jump;
        public bool ReleaseJump;
        public bool Down;
        public bool Valid;
    }

    public struct LiveMoveStats
    {
        public float MaxRun;
        public float AccRun;
        public float RunAcc;
        public float RunSlow;
        public float Gravity;
        public float MaxFall;
        public float JumpSpeed;
        public int JumpHeight;
        public int WingTimeMax;
        public int Width;
        public int Height;
        public bool HasWings;
        public bool HasDoubleJump;
        public bool Valid;

        /// <summary>
        /// Snapshots live per-player physics stats (intended to be called inside ModPlayer.PostUpdateRunSpeeds,
        /// with safe fallback defaults if any stat is uninitialized or zero).
        /// </summary>
        public static LiveMoveStats Capture(Player p)
        {
            LiveMoveStats s = new LiveMoveStats
            {
                MaxRun = 3.0f,
                AccRun = 3.0f,
                RunAcc = 0.08f,
                RunSlow = 0.2f,
                Gravity = 0.4f,
                MaxFall = 10.0f,
                JumpSpeed = 5.01f,
                JumpHeight = 15,
                WingTimeMax = 0,
                Width = 20,
                Height = 42,
                HasWings = false,
                HasDoubleJump = false,
                Valid = false
            };

            if (p == null)
                return s;

            s.MaxRun = p.maxRunSpeed > 0.1f ? p.maxRunSpeed : 3.0f;
            float accRun = p.accRunSpeed > 0.1f ? p.accRunSpeed : s.MaxRun;
            s.AccRun = accRun > s.MaxRun ? accRun : s.MaxRun;
            s.RunAcc = p.runAcceleration > 0.005f ? p.runAcceleration : 0.08f;
            s.RunSlow = p.runSlowdown > 0.005f ? p.runSlowdown : 0.2f;

            // Keep dry gravity/maxFall when submerged so forward simulation handles wet transitions accurately.
            if (!p.wet || p.ignoreWater || p.merman)
            {
                s.Gravity = p.gravity > 0.01f ? p.gravity : 0.4f;
                s.MaxFall = p.maxFallSpeed > 0.5f ? p.maxFallSpeed : 10.0f;
            }

            // Recompute per-player jump stats without relying on shared static Player.jumpSpeed / Player.jumpHeight.
            int jumpH = 15;
            float jumpSpd = 5.01f;
            if (p.mount != null && p.mount.Active)
            {
                try
                {
                    jumpH = p.mount.JumpHeight(p, p.velocity.X);
                    jumpSpd = p.mount.JumpSpeed(p, p.velocity.X);
                }
                catch
                {
                    jumpH = 15;
                    jumpSpd = 5.01f;
                }
            }
            else
            {
                if (p.jumpBoost)
                {
                    jumpH = 20;
                    jumpSpd = 6.51f;
                }
                if (p.moonLordLegs)
                    jumpH += 1;
                if (p.wereWolf)
                {
                    jumpH += 2;
                    jumpSpd += 0.2f;
                }
                if (p.portableStoolInfo.IsInUse)
                    jumpH += 5;

                // Player.UpdateJumpHeight already folded frogLegJumpBoost / empressBrooch / moonLordLegs into jumpSpeedBoost.
                jumpSpd += p.jumpSpeedBoost;
            }

            if (p.sticky)
            {
                jumpH /= 10;
                jumpSpd /= 5f;
            }
            if (p.dazed)
            {
                jumpH /= 5;
                jumpSpd /= 2f;
            }

            s.JumpHeight = jumpH > 0 ? Math.Clamp(jumpH, 1, 40) : 15;
            s.JumpSpeed = jumpSpd > 0.5f ? Math.Clamp(jumpSpd, 1.0f, 20.0f) : 5.01f;

            bool hasWings = p.wingsLogic > 0 ||
                            (p.equippedWings != null && !p.equippedWings.IsAir) ||
                            p.wingTimeMax > 0;
            s.HasWings = hasWings;
            s.WingTimeMax = p.empressBrooch
                ? 9999
                : Math.Max(0, p.wingTimeMax) + Math.Max(0, p.rocketTimeMax) * 6;

            bool hasDoubleJump = false;
            if (!p.blockExtraJumps)
            {
                try
                {
                    int ejCount = ExtraJumpLoader.ExtraJumpCount;
                    for (int i = 0; i < ejCount; i++)
                    {
                        ExtraJump ej = ExtraJumpLoader.Get(i);
                        if (ej != null && p.GetJumpState(ej).Enabled)
                        {
                            hasDoubleJump = true;
                            break;
                        }
                    }
                }
                catch { }
            }
            s.HasDoubleJump = hasDoubleJump;

            s.Width = p.width > 0 ? p.width : 20;
            s.Height = p.height > 0 ? p.height : 42;
            s.Valid = true;
            return s;
        }
    }

    public static class GuildPhysicsUtil
    {
        /// <summary>
        /// Slope-safe grounded test: treats flat rest (vel.Y == 0) AND gentle downward slope walking
        /// (0 &lt; vel.Y &lt;= 1.15 with solid/platform floor right under feet) as grounded.
        /// </summary>
        public static bool IsGroundedSlopeSafe(Player p)
        {
            if (p == null)
                return false;

            return !p.pulley && (
                p.velocity.Y == 0f ||
                (p.velocity.Y > 0f && p.velocity.Y <= 1.15f && p.jump == 0 &&
                 Collision.SolidCollision(new Vector2(p.position.X, p.position.Y + p.height), p.width, 4, true)));
        }

        /// <summary>
        /// Slope/half-tile-corrected 2-tile foot anchor (AutoTerraMod FeetOf):
        /// centers the 2-tile box [footTx..footTx+1] on p.Center.X and lifts footTy by 1 row
        /// when feet are sunk into a half-block or slope while the row above is clear.
        /// </summary>
        public static void GetCorrectedFeetTile(Player p, out int footTx, out int footTy)
        {
            if (p == null || Main.maxTilesX < 10 || Main.maxTilesY < 10)
            {
                footTx = 46;
                footTy = 46;
                return;
            }

            int maxX = Math.Max(2, Main.maxTilesX - 4);
            int maxY = Math.Max(4, Main.maxTilesY - 4);

            int x = Math.Clamp((int)Math.Round(p.Center.X / 16.0) - 1, 2, maxX);
            int y = Math.Clamp((int)((p.position.Y + p.height - 1f) / 16f), 4, maxY);

            bool sunkIntoFloor = IsSolidTile(x, y) || IsSolidTile(x + 1, y);
            if (sunkIntoFloor && !IsSolidTile(x, y - 1) && !IsSolidTile(x + 1, y - 1))
                y--;

            footTx = x;
            footTy = y;
        }

        /// <summary>
        /// Returns true when grounded and within 42px of a drop shaft's center X so the companion
        /// creeps smoothly into 2-tile shafts/hellevators instead of sprinting past them.
        /// </summary>
        public static bool ShouldCreepForDrop(Player p, int dropTileX)
        {
            if (p == null || !IsGroundedSlopeSafe(p))
                return false;

            float dropCenterX = (dropTileX + 1) * 16f;
            return Math.Abs(dropCenterX - p.Center.X) < 42f;
        }

        /// <summary>
        /// Checks 1-2 tiles ahead in moveDir when moving fast (|vel.X| &gt; 2.2) along ground;
        /// returns true when about to overshoot into an unguarded deadly drop (&gt; maxSafeFallTiles)
        /// or into an open Lava/Shimmer pit.
        /// </summary>
        public static bool WouldOvershootDeadlyDrop(Player p, int moveDir, int maxSafeFallTiles, bool noFallDamage)
        {
            if (p == null || moveDir == 0 || p.wet || Main.maxTilesX < 10 || Main.maxTilesY < 10)
                return false;

            int dir = moveDir > 0 ? 1 : -1;
            if (p.velocity.X * dir <= 2.2f)
                return false;

            if (!IsGroundedSlopeSafe(p))
                return false;

            GetCorrectedFeetTile(p, out int footTx, out int footTy);

            int safeFall = maxSafeFallTiles > 0 ? maxSafeFallTiles : 24;
            int maxScan = Math.Min(Main.maxTilesY - 4 - footTy, Math.Max(safeFall + 2, 32));
            if (maxScan <= 0)
                return false;

            bool lavaDangerous = !p.lavaImmune && !p.waterWalk;
            bool shimmerDangerous = !p.shimmerImmune;

            for (int ahead = 1; ahead <= 2; ahead++)
            {
                int col = dir > 0 ? (footTx + 1 + ahead) : (footTx - ahead);
                if (col < 2 || col >= Main.maxTilesX - 2)
                    continue;

                // A solid wall directly at step 1 stops us from overshooting past it.
                if (ahead == 1 && IsSolidTile(col, footTy) && IsSolidTile(col, footTy - 1))
                    return false;

                // Flat ground, 1-tile step-up, or immediate ledge right below is safe.
                if (GuildTileSafety.IsStandableTile(col, footTy) || GuildTileSafety.IsStandableTile(col, footTy + 1))
                    continue;

                bool hitSafeFloor = false;
                for (int d = 1; d <= maxScan; d++)
                {
                    int row = footTy + d;
                    Tile t = Framing.GetTileSafely(col, row);

                    if (t.LiquidAmount >= 24)
                    {
                        if (t.LiquidType == LiquidID.Lava && lavaDangerous)
                            return true;
                        if (t.LiquidType == LiquidID.Shimmer && shimmerDangerous)
                            return true;
                        if (t.LiquidType == LiquidID.Water || t.LiquidType == LiquidID.Honey)
                        {
                            // Water and honey break falls safely.
                            hitSafeFloor = true;
                            break;
                        }
                    }

                    if (GuildTileSafety.IsStandableTile(col, row))
                    {
                        int dropTiles = d - 1;
                        if (!noFallDamage && dropTiles > safeFall)
                            return true;
                        hitSafeFloor = true;
                        break;
                    }
                }

                if (!hitSafeFloor && !noFallDamage && maxScan > safeFall)
                    return true;
            }

            return false;
        }

        private static bool IsSolidTile(int tx, int ty)
        {
            return GuildTileSafety.IsSolidBlockingTile(Framing.GetTileSafely(tx, ty));
        }
    }

    public sealed class GuildMpcController
    {
        public const int TrailCapacity = 48;
        public const int MaxRolloutTicks = 44;

        private const int CandidateCount = 12;
        private const int MaxLookaheadSteps = 4;
        private const float DeviationTolSq = 26f * 26f;
        private const double MaxSearchBudgetMs = 0.12;
        private static readonly long MaxSearchBudgetTicks = Math.Max(1L, (long)(MaxSearchBudgetMs * Stopwatch.Frequency / 1000.0));

        // Terraria water constants (when not ignoreWater/merman)
        private const float WetGravity = 0.2f;
        private const float WetMaxFall = 5.0f;
        private const float WetJumpSpeed = 6.01f;
        private const int WetJumpHeight = 30;

        // Public readable trajectory state for GuildPathVisualizer
        public readonly Vector2[] PredictedTrail = new Vector2[TrailCapacity];
        public int PredictedTrailLen { get; private set; }
        public int CurrentStepIndex { get; private set; }
        public bool IsActive { get; private set; }

        // Pre-allocated zero-GC scratch buffers
        private readonly Vector2[] scratchTrail = new Vector2[TrailCapacity];
        private readonly Vector2[] bestTrail = new Vector2[TrailCapacity];
        private readonly MpcPolicy[] candidates = new MpcPolicy[CandidateCount];
        private readonly Vector2[] lookaheadBottoms = new Vector2[MaxLookaheadSteps];
        private readonly MicroAction[] lookaheadActions = new MicroAction[MaxLookaheadSteps];

        // Committed rollout tracking
        private MpcPolicyRunner committedRunner;
        private int committedSteps;
        private int committedStartCursor = -1;
        private int committedMatchedCursor = -1;
        private ushort committedTargetX;
        private ushort committedTargetY;
        private ushort committedGoalX;
        private ushort committedGoalY;
        private bool committedAirborneSeen;
        private bool lastIssuedJump;

        // Brief backoff when every rollout fails so stalled tiles don't re-search every tick
        private int searchFailBackoff;
        private int lastFailedCursor = -1;
        private ushort lastFailedTargetX;
        private ushort lastFailedTargetY;

        private struct SimInput
        {
            public bool Left;
            public bool Right;
            public bool Jump;
            public bool Down;
        }

        private struct SimState
        {
            public Vector2 Pos;
            public Vector2 Vel;
            public int Jump;
            public float WingTime;
            public bool ReleaseJump;
            public bool DoubleJumpAvail;
            public bool Grounded;
            public bool Airborne;
            public bool WingFlapping;
            public bool Wet;
            public bool HitLava;
            public bool HitShimmer;
            public int CeilingBonks;
        }

        private struct MpcPolicy
        {
            public sbyte PrimaryDir;
            public byte BackstepTicks;
            public byte HorizDelay;
            public byte JumpDelay;
            public byte JumpHold;
            public byte WingAscendTicks;
            public bool UseDoubleJump;
            public bool FeatherGlide;
            public bool StopHorizNearX;
            public bool AimFurtherWingStep;
        }

        private struct MpcPolicyRunner
        {
            public MpcPolicy Policy;
            public float TargetCenterX;
            public float TargetBottomY;
            private int effectiveJumpStart;
            private int effectiveJumpEnd;
            private int wingTicksUsed;
            private int doubleJumpFireTick;
            private bool apexSeen;
            private bool groundJumpReleaseDone;

            public void Init(MpcPolicy policy, float targetCenterX, float targetBottomY, bool startedAirborne, int initialJumpTicks)
            {
                Policy = policy;
                TargetCenterX = targetCenterX;
                TargetBottomY = targetBottomY;
                if (!startedAirborne)
                {
                    effectiveJumpStart = policy.JumpDelay;
                    effectiveJumpEnd = effectiveJumpStart + policy.JumpHold;
                }
                else if (initialJumpTicks > 0 && policy.JumpHold > 0)
                {
                    effectiveJumpStart = 0;
                    effectiveJumpEnd = Math.Min((int)policy.JumpHold, initialJumpTicks);
                }
                else
                {
                    effectiveJumpStart = 0;
                    effectiveJumpEnd = 0;
                }
                wingTicksUsed = 0;
                doubleJumpFireTick = -1;
                apexSeen = startedAirborne && effectiveJumpEnd == 0;
                groundJumpReleaseDone = false;
            }

            public SimInput Next(int t, ref SimState s, ref LiveMoveStats stats)
            {
                SimInput inp = default(SimInput);

                // 1. Horizontal steering
                int dir = 0;
                if (Policy.BackstepTicks > 0 && t < Policy.BackstepTicks)
                {
                    dir = -Policy.PrimaryDir;
                }
                else if (Policy.HorizDelay > 0 && t < Policy.HorizDelay)
                {
                    dir = 0;
                }
                else
                {
                    float dx = TargetCenterX - (s.Pos.X + stats.Width * 0.5f);
                    if (Policy.StopHorizNearX && Math.Abs(dx) <= 6f)
                    {
                        if (Math.Abs(s.Vel.X) > 1.25f)
                            dir = -Math.Sign(s.Vel.X);
                        else
                            dir = 0;
                    }
                    else if (Math.Abs(dx) > 4f)
                    {
                        dir = Math.Sign(dx);
                    }
                    else
                    {
                        dir = Policy.PrimaryDir;
                    }
                }

                inp.Left = dir < 0;
                inp.Right = dir > 0;

                // 2. Vertical control
                float curBottomY = s.Pos.Y + stats.Height;
                bool aboveTarget = curBottomY <= TargetBottomY + 4f;
                bool wellAboveTarget = curBottomY <= TargetBottomY - 12f;
                bool wantJump = false;

                int jumpStart = effectiveJumpStart;
                int jumpEnd = effectiveJumpEnd;
                if (jumpEnd > jumpStart && t >= jumpStart && t < jumpEnd)
                {
                    // If grounded while jump was still held from prior tick, emit 1-tick release first.
                    if (s.Grounded && !s.ReleaseJump && s.Jump == 0 && !groundJumpReleaseDone)
                    {
                        groundJumpReleaseDone = true;
                        wantJump = false;
                    }
                    else
                    {
                        wantJump = true;
                    }
                }

                if (!apexSeen && t >= jumpEnd && !s.Grounded && s.Vel.Y >= -0.6f)
                    apexSeen = true;

                // Double jump fire after apex (with guaranteed 1-tick release edge)
                if (Policy.UseDoubleJump && doubleJumpFireTick < 0 && s.DoubleJumpAvail &&
                    !s.Grounded && t >= jumpEnd && apexSeen && curBottomY > TargetBottomY + 8f)
                {
                    doubleJumpFireTick = s.ReleaseJump ? t : t + 1;
                }
                if (doubleJumpFireTick >= 0)
                {
                    if (t == doubleJumpFireTick - 1)
                    {
                        wantJump = false;
                    }
                    else if (t >= doubleJumpFireTick && t < doubleJumpFireTick + 12)
                    {
                        if (!Policy.FeatherGlide || !wellAboveTarget)
                            wantJump = true;
                    }
                }

                // Wing / Rocket ascent
                if (Policy.WingAscendTicks > 0 && !s.Grounded && s.WingTime > 0f && t >= jumpEnd)
                {
                    bool allowAscend = wingTicksUsed < Policy.WingAscendTicks;
                    if (Policy.FeatherGlide && aboveTarget && s.Vel.Y <= 0.35f)
                        allowAscend = false;

                    if (allowAscend && (!Policy.FeatherGlide || curBottomY > TargetBottomY - 6f))
                    {
                        if (doubleJumpFireTick < 0 || t != doubleJumpFireTick - 1)
                        {
                            wantJump = true;
                            wingTicksUsed++;
                        }
                    }
                }

                // Feather glide when above target Y (prevents rapid WingFly oscillation while descending gently)
                if (!wantJump && Policy.FeatherGlide && stats.HasWings && !s.Grounded && aboveTarget)
                {
                    if (s.WingTime <= 0f && s.Vel.Y > 1.8f)
                        wantJump = true;
                    else if (s.WingTime > 0f && s.Vel.Y > 2.4f && curBottomY >= TargetBottomY - 4f)
                        wantJump = true;
                }

                inp.Jump = wantJump;
                inp.Down = false;
                return inp;
            }
        }

        public void Reset()
        {
            ResetInternal(0);
        }

        private void ResetInternal(int failBackoff)
        {
            IsActive = false;
            PredictedTrailLen = 0;
            CurrentStepIndex = 0;
            committedSteps = 0;
            committedStartCursor = -1;
            committedMatchedCursor = -1;
            committedTargetX = 0;
            committedTargetY = 0;
            committedGoalX = 0;
            committedGoalY = 0;
            committedAirborneSeen = false;
            lastIssuedJump = false;
            searchFailBackoff = failBackoff;
        }

        public bool TryGetControl(
            Player p,
            ref LiveMoveStats stats,
            MicroStep[] microPath,
            int microCursor,
            int microLen,
            out MpcControlOutput ctrl)
        {
            ctrl = default(MpcControlOutput);

            if (p == null || !p.active || p.dead || Main.maxTilesX < 10 || Main.maxTilesY < 10 ||
                microPath == null || microCursor < 0 || microCursor >= microLen || microLen > microPath.Length)
            {
                if (IsActive)
                    Reset();
                return false;
            }

            MicroStep curStep = microPath[microCursor];
            bool isMpcAction = curStep.Action == MicroAction.Jump ||
                               curStep.Action == MicroAction.DoubleJump ||
                               curStep.Action == MicroAction.WingFly;
            if (!isMpcAction || p.pulley || p.grapCount > 0)
            {
                if (IsActive)
                    Reset();
                return false;
            }

            if (!stats.Valid)
                stats = LiveMoveStats.Capture(p);

            bool grounded = GuildPhysicsUtil.IsGroundedSlopeSafe(p);

            // 1. Replay committed trajectory if still aligned within 26px and targeting the same segment.
            if (IsActive && CurrentStepIndex < committedSteps && CurrentStepIndex < PredictedTrailLen)
            {
                bool sameTarget =
                    (curStep.TargetX == committedTargetX && curStep.TargetY == committedTargetY) ||
                    (microCursor >= committedStartCursor &&
                     microCursor <= committedMatchedCursor &&
                     committedMatchedCursor < microLen &&
                     microPath[committedMatchedCursor].TargetX == committedGoalX &&
                     microPath[committedMatchedCursor].TargetY == committedGoalY);

                bool finishedJumpLanding = committedAirborneSeen && grounded &&
                                           CurrentStepIndex >= 4 &&
                                           curStep.Action != MicroAction.WingFly;

                if (sameTarget && !finishedJumpLanding &&
                    Vector2.DistanceSquared(p.Center, PredictedTrail[CurrentStepIndex]) <= DeviationTolSq)
                {
                    if (!grounded)
                        committedAirborneSeen = true;

                    SimState liveState = CaptureSimState(p, ref stats, grounded);
                    SimInput nextInp = committedRunner.Next(CurrentStepIndex, ref liveState, ref stats);
                    CurrentStepIndex++;
                    ctrl = BuildOutput(p, nextInp, ref lastIssuedJump);
                    return true;
                }
            }

            // Clear backoff immediately if cursor or step target changed.
            if (searchFailBackoff > 0)
            {
                if (microCursor != lastFailedCursor ||
                    curStep.TargetX != lastFailedTargetX ||
                    curStep.TargetY != lastFailedTargetY)
                {
                    searchFailBackoff = 0;
                }
                else
                {
                    searchFailBackoff--;
                    IsActive = false;
                    PredictedTrailLen = 0;
                    CurrentStepIndex = 0;
                    return false;
                }
            }

            // 2. Run fast <= 0.12 ms Kinematic MPC Rollout Search across 12 candidate policies.
            return SearchAndCommit(p, ref stats, grounded, microPath, microCursor, microLen, out ctrl);
        }

        private bool SearchAndCommit(
            Player p,
            ref LiveMoveStats stats,
            bool grounded,
            MicroStep[] microPath,
            int microCursor,
            int microLen,
            out MpcControlOutput ctrl)
        {
            ctrl = default(MpcControlOutput);

            long deadline = Stopwatch.GetTimestamp() + MaxSearchBudgetTicks;

            // Populate next 1..4 microPath lookahead targets (zero GC).
            int lookaheadCount = 0;
            int maxLook = Math.Min(MaxLookaheadSteps, microLen - microCursor);
            int furthestWingIdx = 0;
            for (int k = 0; k < maxLook; k++)
            {
                MicroStep st = microPath[microCursor + k];
                if (k > 0 && (st.Action == MicroAction.TeleportPylon || st.Action == MicroAction.TeleportItem))
                    break;

                lookaheadBottoms[lookaheadCount] = new Vector2((st.TargetX + 1) * 16f, (st.TargetY + 1) * 16f);
                lookaheadActions[lookaheadCount] = st.Action;
                if (st.Action == MicroAction.WingFly && lookaheadCount == k &&
                    Vector2.DistanceSquared(p.Bottom, lookaheadBottoms[lookaheadCount]) <= 240f * 240f)
                {
                    furthestWingIdx = lookaheadCount;
                }
                lookaheadCount++;
            }

            if (lookaheadCount <= 0)
            {
                Reset();
                return false;
            }

            SimState s0 = CaptureSimState(p, ref stats, grounded);
            MicroStep step0 = microPath[microCursor];
            Vector2 primaryBottom = lookaheadBottoms[0];
            Vector2 wingAimBottom = lookaheadBottoms[furthestWingIdx];

            // Determine primary horizontal direction toward step (fallback to lookahead or facing direction).
            float dx0 = primaryBottom.X - p.Center.X;
            sbyte dir = 0;
            if (Math.Abs(dx0) > 6f)
                dir = dx0 > 0f ? (sbyte)1 : (sbyte)-1;
            else if (lookaheadCount > 1)
            {
                float dx1 = lookaheadBottoms[1].X - p.Center.X;
                if (Math.Abs(dx1) > 6f)
                    dir = dx1 > 0f ? (sbyte)1 : (sbyte)-1;
            }
            if (dir == 0)
                dir = p.direction < 0 ? (sbyte)-1 : (sbyte)1;

            bool hasFlight = stats.HasWings || stats.WingTimeMax > 0;
            bool hasDJ = stats.HasDoubleJump || s0.DoubleJumpAvail;
            bool isWingStep = step0.Action == MicroAction.WingFly;
            bool isDoubleJumpStep = step0.Action == MicroAction.DoubleJump;

            BuildCandidatePolicies(dir, grounded, hasFlight, hasDJ, isWingStep, isDoubleJumpStep);

            bool lavaImmune = p.lavaImmune;
            bool shimmerImmune = p.shimmerImmune;
            bool ignoreWater = p.ignoreWater || p.merman;
            bool fallSafe = stats.HasWings || p.noFallDmg || p.slowFall;

            float startDist0 = Vector2.Distance(p.Bottom, primaryBottom);

            float bestScore = float.MinValue;
            int bestIdx = -1;
            int bestMatchedK = -1;
            int bestSimTicks = 0;
            int bestTrailLen = 0;
            int bestCeilingBonks = 0;
            float bestProgressPx = 0f;
            float bestAimX = primaryBottom.X;
            float bestAimY = primaryBottom.Y;

            for (int i = 0; i < CandidateCount; i++)
            {
                if (i > 0 && Stopwatch.GetTimestamp() >= deadline)
                    break;

                MpcPolicy pol = candidates[i];
                Vector2 aimBottom = (pol.AimFurtherWingStep && furthestWingIdx > 0) ? wingAimBottom : primaryBottom;

                float score = EvaluateCandidate(
                    pol,
                    s0,
                    ref stats,
                    aimBottom.X,
                    aimBottom.Y,
                    lookaheadCount,
                    startDist0,
                    lavaImmune,
                    shimmerImmune,
                    ignoreWater,
                    fallSafe,
                    out int simTicks,
                    out int matchedK,
                    out int ceilingBonks,
                    out float progressPx);

                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                    bestMatchedK = matchedK;
                    bestSimTicks = simTicks;
                    bestTrailLen = Math.Min(TrailCapacity, simTicks + 1);
                    bestCeilingBonks = ceilingBonks;
                    bestProgressPx = progressPx;
                    bestAimX = aimBottom.X;
                    bestAimY = aimBottom.Y;
                    Array.Copy(scratchTrail, 0, bestTrail, 0, bestTrailLen);
                }
            }

            // Reject if all rollouts hit Lava/Shimmer or stalled hopelessly into a ceiling.
            if (bestIdx < 0 || bestScore <= -50000f ||
                (bestMatchedK < 0 && bestProgressPx < 6f && bestCeilingBonks >= 3))
            {
                lastFailedCursor = microCursor;
                lastFailedTargetX = step0.TargetX;
                lastFailedTargetY = step0.TargetY;
                ResetInternal(6);
                return false;
            }

            // Commit winning trajectory and expose its trail for GuildPathVisualizer.
            Array.Copy(bestTrail, 0, PredictedTrail, 0, bestTrailLen);
            PredictedTrailLen = bestTrailLen;
            committedSteps = Math.Max(1, bestSimTicks);
            committedStartCursor = microCursor;
            committedMatchedCursor = microCursor + Math.Max(0, bestMatchedK);
            committedTargetX = step0.TargetX;
            committedTargetY = step0.TargetY;
            committedGoalX = microPath[committedMatchedCursor].TargetX;
            committedGoalY = microPath[committedMatchedCursor].TargetY;
            committedAirborneSeen = !grounded;
            IsActive = true;

            committedRunner.Init(candidates[bestIdx], bestAimX, bestAimY, !grounded, s0.Jump);
            SimInput u0 = committedRunner.Next(0, ref s0, ref stats);
            CurrentStepIndex = 1;
            ctrl = BuildOutput(p, u0, ref lastIssuedJump);
            return true;
        }

        private void BuildCandidatePolicies(
            sbyte dir,
            bool grounded,
            bool hasFlight,
            bool hasDJ,
            bool isWingStep,
            bool isDoubleJumpStep)
        {
            // 0: Direct full jump + adaptive wing/double-jump + feather glide
            candidates[0] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 0,
                JumpDelay = 0,
                JumpHold = 15,
                WingAscendTicks = isWingStep ? (byte)24 : (hasFlight ? (byte)12 : (byte)0),
                UseDoubleJump = isDoubleJumpStep || !hasFlight,
                FeatherGlide = true,
                StopHorizNearX = false,
                AimFurtherWingStep = isWingStep
            };

            // 1: Controlled low/medium hop (8t hold, no wing burn, avoids low ceilings)
            candidates[1] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 0,
                JumpDelay = 0,
                JumpHold = 8,
                WingAscendTicks = 0,
                UseDoubleJump = false,
                FeatherGlide = true,
                StopHorizNearX = true,
                AimFurtherWingStep = false
            };

            // 2: High climb / long wing ascent (38t wing + full hold)
            candidates[2] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 0,
                JumpDelay = 0,
                JumpHold = 15,
                WingAscendTicks = hasFlight ? (byte)38 : (byte)0,
                UseDoubleJump = hasDJ,
                FeatherGlide = true,
                StopHorizNearX = true,
                AimFurtherWingStep = true
            };

            // 3: Overhang escape: 3-tick backstep + 3-tick jumpDelay + 15t hold + 12t wing
            candidates[3] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 3,
                HorizDelay = 0,
                JumpDelay = 3,
                JumpHold = 15,
                WingAscendTicks = hasFlight ? (byte)12 : (byte)0,
                UseDoubleJump = hasDJ,
                FeatherGlide = true,
                StopHorizNearX = false,
                AimFurtherWingStep = false
            };

            // 4: Overhang escape into tall shaft: 3-tick backstep + 3-tick jumpDelay + 24t wing
            candidates[4] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 3,
                HorizDelay = 0,
                JumpDelay = 3,
                JumpHold = 15,
                WingAscendTicks = hasFlight ? (byte)24 : (byte)0,
                UseDoubleJump = hasDJ,
                FeatherGlide = true,
                StopHorizNearX = false,
                AimFurtherWingStep = true
            };

            // 5: Running start across horizontal gap: 3-tick run-up + 15t jump + double jump
            candidates[5] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 0,
                JumpDelay = 3,
                JumpHold = 15,
                WingAscendTicks = 0,
                UseDoubleJump = hasDJ,
                FeatherGlide = false,
                StopHorizNearX = false,
                AimFurtherWingStep = false
            };

            // 6: Pure Jump + DoubleJump (no wing burn, tight ledge centering)
            candidates[6] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 0,
                JumpDelay = 0,
                JumpHold = 15,
                WingAscendTicks = 0,
                UseDoubleJump = true,
                FeatherGlide = true,
                StopHorizNearX = true,
                AimFurtherWingStep = false
            };

            // 7: Sustained diagonal wing cruise (24t wing, no early feather cutoff)
            candidates[7] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 0,
                JumpDelay = 0,
                JumpHold = 8,
                WingAscendTicks = hasFlight ? (byte)24 : (byte)0,
                UseDoubleJump = hasDJ,
                FeatherGlide = false,
                StopHorizNearX = false,
                AimFurtherWingStep = true
            };

            // 8: Feather-glide / controlled settle onto target Y (eliminates WingFly bounce!)
            candidates[8] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 0,
                JumpDelay = 0,
                JumpHold = grounded ? (byte)8 : (byte)0,
                WingAscendTicks = 0,
                UseDoubleJump = false,
                FeatherGlide = true,
                StopHorizNearX = true,
                AimFurtherWingStep = false
            };

            // 9: Vertical-first shaft climb (8-tick horizontal delay to clear lip before steering in)
            candidates[9] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 8,
                JumpDelay = 0,
                JumpHold = 15,
                WingAscendTicks = hasFlight ? (byte)24 : (byte)0,
                UseDoubleJump = hasDJ,
                FeatherGlide = true,
                StopHorizNearX = true,
                AimFurtherWingStep = true
            };

            // 10: Immediate overhang backstep + short hop + max 38t wing sweep
            candidates[10] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 3,
                HorizDelay = 0,
                JumpDelay = 0,
                JumpHold = 8,
                WingAscendTicks = hasFlight ? (byte)38 : (byte)0,
                UseDoubleJump = hasDJ,
                FeatherGlide = true,
                StopHorizNearX = false,
                AimFurtherWingStep = true
            };

            // 11: Low-ceiling running hop + short 12t wing assist
            candidates[11] = new MpcPolicy
            {
                PrimaryDir = dir,
                BackstepTicks = 0,
                HorizDelay = 0,
                JumpDelay = 3,
                JumpHold = 8,
                WingAscendTicks = hasFlight ? (byte)12 : (byte)0,
                UseDoubleJump = false,
                FeatherGlide = true,
                StopHorizNearX = false,
                AimFurtherWingStep = false
            };
        }

        private float EvaluateCandidate(
            MpcPolicy policy,
            SimState s,
            ref LiveMoveStats stats,
            float aimCenterX,
            float aimBottomY,
            int lookaheadCount,
            float startDist0,
            bool lavaImmune,
            bool shimmerImmune,
            bool ignoreWater,
            bool fallSafe,
            out int simTicks,
            out int bestMatchedK,
            out int ceilingBonks,
            out float progressPx)
        {
            MpcPolicyRunner runner = default(MpcPolicyRunner);
            runner.Init(policy, aimCenterX, aimBottomY, !s.Grounded, s.Jump);

            float halfW = stats.Width * 0.5f;
            float halfH = stats.Height * 0.5f;

            bestMatchedK = -1;
            int bestMatchedTick = MaxRolloutTicks;
            float minDistPrimary = float.MaxValue;
            int stallTicks = 0;

            int t = 0;
            for (; t < MaxRolloutTicks; t++)
            {
                Vector2 prevPos = s.Pos;
                scratchTrail[t] = new Vector2(s.Pos.X + halfW, s.Pos.Y + halfH);

                SimInput inp = runner.Next(t, ref s, ref stats);
                SimStep(ref s, ref stats, inp, lavaImmune, shimmerImmune, ignoreWater);

                if (s.HitLava || s.HitShimmer)
                {
                    t++;
                    break;
                }

                float dxMove = s.Pos.X - prevPos.X;
                float dyMove = s.Pos.Y - prevPos.Y;
                if (dxMove * dxMove + dyMove * dyMove < 0.12f)
                    stallTicks++;

                float botX = s.Pos.X + halfW;
                float botY = s.Pos.Y + stats.Height;

                float d0 = Vector2.Distance(new Vector2(botX, botY), lookaheadBottoms[0]);
                if (d0 < minDistPrimary)
                    minDistPrimary = d0;

                // Check reaching ANY of the next 1..4 microPath steps (prefer further steps!).
                for (int k = lookaheadCount - 1; k >= 0; k--)
                {
                    float tolX = lookaheadActions[k] == MicroAction.WingFly ? 24f : 18f;
                    float tolY = lookaheadActions[k] == MicroAction.WingFly ? 28f : 22f;
                    if (Math.Abs(botX - lookaheadBottoms[k].X) <= tolX &&
                        Math.Abs(botY - lookaheadBottoms[k].Y) <= tolY)
                    {
                        if (k > bestMatchedK)
                        {
                            bestMatchedK = k;
                            bestMatchedTick = t + 1;
                        }
                        break;
                    }
                }

                // Early exit once furthest lookahead step is cleanly reached (or grounded on a reached jump step).
                if (bestMatchedK == lookaheadCount - 1 &&
                    (s.Grounded || lookaheadActions[bestMatchedK] == MicroAction.WingFly))
                {
                    t++;
                    break;
                }

                if (t >= 8 && bestMatchedK >= 0 && s.Grounded && lookaheadActions[0] != MicroAction.WingFly)
                {
                    t++;
                    break;
                }
            }

            simTicks = t;
            if (simTicks < TrailCapacity)
                scratchTrail[simTicks] = new Vector2(s.Pos.X + halfW, s.Pos.Y + halfH);

            ceilingBonks = s.CeilingBonks;

            Vector2 finalBottom = new Vector2(s.Pos.X + halfW, s.Pos.Y + stats.Height);
            float finalDist0 = Vector2.Distance(finalBottom, lookaheadBottoms[0]);
            progressPx = startDist0 - finalDist0;

            if (s.HitLava || s.HitShimmer)
                return -100000f;

            float score = 0f;

            // (a) Strong bonus for reaching ANY of the next 1..4 steps (escalating for further advancement).
            if (bestMatchedK >= 0)
            {
                score += 600f + bestMatchedK * 450f;
                score -= bestMatchedTick * 2.5f;
                if (s.Grounded && lookaheadActions[0] != MicroAction.WingFly)
                    score += 60f;
            }

            // (b) Minimize final distance to the furthest reachable lookahead step + reward real progress.
            int nextGoalIdx = bestMatchedK >= 0 ? Math.Min(lookaheadCount - 1, bestMatchedK + 1) : 0;
            float finalDistNext = Vector2.Distance(finalBottom, lookaheadBottoms[nextGoalIdx]);
            float finalDistFurthest = Vector2.Distance(finalBottom, lookaheadBottoms[lookaheadCount - 1]);

            score -= finalDistNext * 1.2f;
            score -= finalDistFurthest * 0.25f;
            if (minDistPrimary < float.MaxValue)
                score -= minDistPrimary * 0.4f;
            score += progressPx * 0.5f;

            // (c) Heavy penalties for ceiling stalls, wall grinding, and unsafe deep drops without wings.
            score -= s.CeilingBonks * 180f;
            score -= stallTicks * 8f;

            if (!fallSafe && s.Vel.Y > 7.5f && finalBottom.Y > lookaheadBottoms[0].Y + 128f)
                score -= 260f;

            return score;
        }

        private static SimState CaptureSimState(Player p, ref LiveMoveStats stats, bool grounded)
        {
            SimState s = default(SimState);
            s.Pos = p.position;
            s.Vel = p.velocity;
            s.Jump = p.jump;
            s.ReleaseJump = p.releaseJump;
            s.Grounded = grounded;
            s.Airborne = !grounded;
            s.DoubleJumpAvail = !p.blockExtraJumps && (grounded ? stats.HasDoubleJump : p.AnyExtraJumpUsable());
            s.WingTime = p.empressBrooch
                ? 9999f
                : (grounded ? (float)stats.WingTimeMax : Math.Max(0f, p.wingTime) + Math.Max(0, p.rocketTime) * 6f);
            s.WingFlapping = !grounded && p.jump <= 0 && p.velocity.Y < 0f && (stats.HasWings || stats.WingTimeMax > 0) && s.WingTime > 0f;
            s.Wet = p.wet && !p.lavaWet && !p.shimmerWet && !p.ignoreWater && !p.merman;
            s.HitLava = false;
            s.HitShimmer = false;
            s.CeilingBonks = 0;
            return s;
        }

        private static void SimStep(
            ref SimState s,
            ref LiveMoveStats stats,
            SimInput c,
            bool lavaImmune,
            bool shimmerImmune,
            bool ignoreWater)
        {
            bool grounded = s.Grounded;
            bool wet = s.Wet && !ignoreWater;
            float gravity = wet ? WetGravity : stats.Gravity;
            float maxFall = wet ? WetMaxFall : stats.MaxFall;
            float jumpSpeed = wet ? WetJumpSpeed : stats.JumpSpeed;
            int jumpHeight = wet ? WetJumpHeight : stats.JumpHeight;

            // 1. Horizontal acceleration / friction
            float vx = s.Vel.X;
            if (c.Left && vx > -stats.MaxRun)
            {
                if (vx > stats.RunSlow) vx -= stats.RunSlow;
                vx -= stats.RunAcc;
            }
            else if (c.Right && vx < stats.MaxRun)
            {
                if (vx < -stats.RunSlow) vx += stats.RunSlow;
                vx += stats.RunAcc;
            }
            else if (c.Left && vx > -stats.AccRun)
            {
                if (grounded || stats.HasWings)
                {
                    if (vx > stats.RunSlow) vx -= stats.RunSlow;
                    vx -= stats.RunAcc * (grounded ? 0.25f : 0.65f);
                }
            }
            else if (c.Right && vx < stats.AccRun)
            {
                if (grounded || stats.HasWings)
                {
                    if (vx < -stats.RunSlow) vx += stats.RunSlow;
                    vx += stats.RunAcc * (grounded ? 0.25f : 0.65f);
                }
            }
            else if (!c.Left && !c.Right)
            {
                float slow = grounded ? stats.RunSlow : stats.RunSlow * 0.5f;
                if (vx > slow) vx -= slow;
                else if (vx < -slow) vx += slow;
                else vx = 0f;
            }
            s.Vel.X = vx;

            // 2. Jump, Double Jump, and Wing / Rocket Ascent
            if (c.Jump)
            {
                if (s.Jump > 0)
                {
                    if (s.Vel.Y == 0f)
                    {
                        s.Jump = 0;
                    }
                    else
                    {
                        s.Vel.Y = -jumpSpeed;
                        s.Jump--;
                    }
                }
                else if (grounded && s.ReleaseJump)
                {
                    s.Vel.Y = -jumpSpeed;
                    s.Jump = jumpHeight;
                    s.DoubleJumpAvail = stats.HasDoubleJump;
                    s.WingTime = stats.WingTimeMax;
                    s.Grounded = false;
                    grounded = false;
                }
                else if (!grounded && s.DoubleJumpAvail && s.ReleaseJump)
                {
                    s.DoubleJumpAvail = false;
                    s.Vel.Y = -jumpSpeed;
                    s.Jump = (int)(jumpHeight * 0.75f);
                }
                else if (!grounded && s.WingTime > 0f && (s.WingFlapping || s.ReleaseJump || s.Vel.Y > 0f))
                {
                    s.WingFlapping = true;
                    s.WingTime -= 1f;
                    if (s.Vel.Y > 0f)
                        s.Vel.Y -= 0.9f + gravity;
                    else
                        s.Vel.Y -= 0.55f + gravity;

                    float maxClimb = Math.Max(6.0f, jumpSpeed * 1.15f);
                    if (s.Vel.Y < -maxClimb)
                        s.Vel.Y = -maxClimb;
                }
                s.ReleaseJump = false;
            }
            else
            {
                s.Jump = 0;
                s.WingFlapping = false;
                s.ReleaseJump = true;
            }

            // 3. Gravity & Feather Glide cap
            s.Vel.Y += gravity;
            if (c.Jump && stats.HasWings && s.WingTime <= 0f && s.Vel.Y > 2.5f)
                s.Vel.Y = 2.5f;
            else if (s.Vel.Y > maxFall)
                s.Vel.Y = maxFall;

            // 4. Real Terraria tile & slope collision
            int w = stats.Width;
            int h = stats.Height;

            if (s.Vel.Y >= gravity && !c.Down)
            {
                float stepSpeed = 1f;
                float gfxOffY = 0f;
                Collision.StepUp(ref s.Pos, ref s.Vel, w, h, ref stepSpeed, ref gfxOffY, 1, false);
            }

            Vector2 v = Collision.TileCollision(s.Pos, s.Vel, w, h, c.Down, false, 1);
            bool hitCeiling = Collision.up;

            if (wet)
            {
                Vector2 disp = v * 0.5f;
                if (v.X != s.Vel.X) disp.X = v.X;
                if (v.Y != s.Vel.Y) disp.Y = v.Y;
                s.Pos += disp;
            }
            else
            {
                s.Pos += v;
            }
            s.Vel = v;

            if (!hitCeiling)
            {
                Vector4 sc = Collision.SlopeCollision(s.Pos, s.Vel, w, h, gravity, c.Down);
                s.Pos.X = sc.X;
                s.Pos.Y = sc.Y;
                s.Vel.X = sc.Z;
                s.Vel.Y = sc.W;
            }

            if (hitCeiling)
            {
                s.Vel.Y = 0.01f;
                s.Jump = 0;
                s.WingFlapping = false;
                s.CeilingBonks++;
            }

            // 5. Grounding refresh (matches GuildPhysicsUtil.IsGroundedSlopeSafe)
            bool landedNow = s.Vel.Y == 0f ||
                             (s.Vel.Y > 0f && s.Vel.Y <= 1.15f && s.Jump == 0 &&
                              Collision.SolidCollision(new Vector2(s.Pos.X, s.Pos.Y + h), w, 4, true));
            s.Grounded = landedNow;
            if (landedNow)
            {
                s.WingFlapping = false;
                s.DoubleJumpAvail = stats.HasDoubleJump;
                s.WingTime = stats.WingTimeMax;
            }
            else
            {
                s.Airborne = true;
            }

            // 6. Fast direct tile check for Lava, Shimmer, and Water inside hitbox
            int x0 = Math.Clamp((int)(s.Pos.X / 16f), 1, Main.maxTilesX - 2);
            int x1 = Math.Clamp((int)((s.Pos.X + w - 1f) / 16f), 1, Main.maxTilesX - 2);
            int y0 = Math.Clamp((int)(s.Pos.Y / 16f), 1, Main.maxTilesY - 2);
            int y1 = Math.Clamp((int)((s.Pos.Y + h - 1f) / 16f), 1, Main.maxTilesY - 2);

            bool nowWet = false;
            for (int tx = x0; tx <= x1; tx++)
            {
                for (int ty = y0; ty <= y1; ty++)
                {
                    Tile t = Main.tile[tx, ty];
                    if (t.LiquidAmount < 24)
                        continue;

                    int lt = t.LiquidType;
                    if (lt == LiquidID.Lava)
                    {
                        if (!lavaImmune)
                            s.HitLava = true;
                    }
                    else if (lt == LiquidID.Shimmer)
                    {
                        if (!shimmerImmune)
                            s.HitShimmer = true;
                    }
                    else if (!ignoreWater)
                    {
                        nowWet = true;
                    }
                }
            }
            s.Wet = nowWet;
        }

        private static MpcControlOutput BuildOutput(Player p, SimInput inp, ref bool lastJump)
        {
            MpcControlOutput o = default(MpcControlOutput);
            o.Left = inp.Left;
            o.Right = inp.Right;
            o.Jump = inp.Jump;
            o.Down = inp.Down;
            // Keep releaseJump true whenever not jumping AND on rising edges when Player.releaseJump is armed,
            // so InjectControlsInRunSpeeds never suppresses a ground jump or ExtraJump trigger!
            o.ReleaseJump = !inp.Jump || (!lastJump && p.releaseJump);
            o.Valid = true;
            lastJump = inp.Jump;
            return o;
        }
    }
}
