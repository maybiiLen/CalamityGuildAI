using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    public class GuildNavModPlayer : ModPlayer
    {
        public override void PostUpdateRunSpeeds()
        {
            if (Main.dedServ || Main.netMode != 0 || Main.gameMenu)
                return;
            if (Player == null || !Player.active || Player.dead)
                return;

            // v5.0.4 Shimmer Anti-Phase Guard: prevent AI companions (e.g. Asuna building near the Aether pool!)
            // from accidentally phasing through 150 tiles of solid earth into caverns/granite caves!
            if (Player.whoAmI != Main.myPlayer)
            {
                bool hasShimmerBuff = Player.HasBuff(BuffID.Shimmer);
                if (Player.shimmering || hasShimmerBuff)
                {
                    Player.shimmering = false;
                    Player.shimmerWet = false;
                    if (hasShimmerBuff)
                    {
                        int bIdx = Player.FindBuffIndex(BuffID.Shimmer);
                        if (bIdx >= 0)
                            Player.DelBuff(bIdx);
                    }

                    // If already phasing inside solid stone or hovering directly over Shimmer, lift cleanly to nearest dry air!
                    if (Collision.SolidCollision(Player.position, Player.width, Player.height))
                    {
                        int px = Math.Clamp((int)(Player.Center.X / 16f), 50, Main.maxTilesX - 50);
                        int py = Math.Clamp((int)(Player.Bottom.Y / 16f), 50, Main.maxTilesY - 50);
                        for (int dy = 1; dy <= 55; dy++)
                        {
                            int tryY = Math.Max(50, py - dy);
                            if (WorldBiomeLocator.IsOpenSpace(px, tryY))
                            {
                                Tile t = Framing.GetTileSafely(px, tryY);
                                if (t.LiquidAmount < 16 || t.LiquidType != LiquidID.Shimmer)
                                {
                                    Player.position = new Vector2(px * 16f, (tryY - 3) * 16f);
                                    Player.velocity = Vector2.Zero;
                                    Player.fallStart = tryY - 3;
                                    break;
                                }
                            }
                        }
                    }
                    else if (Player.velocity.Y > 0f)
                    {
                        Player.velocity.Y = -4.5f;
                    }
                }
            }

            GuildPathScheduler.ApplyPhysicsControlsInRunSpeeds(Player);
        }
    }

    public sealed class GuildPathExecutor
    {
        public const int MaxMacroPath = 256;
        public const int MaxMicroPath = 128;
        public const int MaxEdgeBlacklist = 8;
        public const int MaxMacroBlacklist = 8;
        private const int MaxTrackedDoors = 4;

        // Identity & mission target
        public int SlotIndex;
        public GuildMember Member;
        public string MemberName = "";
        public string MissionTag = "";
        public Vector2 TargetWorld;
        public int TargetTileX;
        public int TargetTileY;
        public bool TightArrival;
        public NavStatus Status;
        public MicroAction CurrentAction;

        // Zero-GC fixed-size path & blacklist buffers
        public readonly int[] MacroPath = new int[MaxMacroPath];
        public readonly ushort[] MacroPortalX = new ushort[MaxMacroPath];
        public readonly ushort[] MacroPortalY = new ushort[MaxMacroPath];
        public int MacroPathLength;
        public int MacroCursor;

        public readonly MicroStep[] MicroPath = new MicroStep[MaxMicroPath];
        public int MicroPathLength;
        public int MicroCursor;

        public readonly uint[] EdgeBlacklist = new uint[MaxEdgeBlacklist];
        private readonly int[] edgeBlacklistExpiry = new int[MaxEdgeBlacklist];
        public int EdgeBlacklistCount;

        public readonly int[] MacroBlacklist = new int[MaxMacroBlacklist];
        private readonly int[] macroBlacklistExpiry = new int[MaxMacroBlacklist];
        public int MacroBlacklistCount;

        // Tracked opened house doors to close behind at night
        private readonly int[] openedDoorX = new int[MaxTrackedDoors];
        private readonly int[] openedDoorY = new int[MaxTrackedDoors];
        private readonly int[] openedDoorTick = new int[MaxTrackedDoors];
        private int openedDoorCount;

        // Control frame injected in ModPlayer.PostUpdateRunSpeeds()
        public bool HasControlFrame;
        public bool WantLeft;
        public bool WantRight;
        public bool WantUp;
        public bool WantDown;
        public bool WantDownHold;
        public bool WantJump;
        public bool WantReleaseJump;
        private bool jumpHeldLastTick;

        // Physics state
        private int horizontalMoveDir;
        private int airDirLock;
        private int wingRechargeTicks;
        private int swimTick;
        private int ledgeHopTicks;
        private int stepTicks;

        // Live mobility profile + v5.0.3 Kinematic MPC rollout + Async TrapEscape worker
        public AgentMobilityProfile Profile;
        private int profileRefreshCooldown;
        private LiveMoveStats liveStats;
        private readonly GuildMpcController mpc = new GuildMpcController();
        private readonly GuildTrapEscape trapEscape = new GuildTrapEscape();

        public Vector2[] MpcTrail => mpc.PredictedTrail;
        public int MpcTrailLen => mpc.IsActive ? mpc.PredictedTrailLen : 0;
        public bool IsEscapeAsyncActive => trapEscape.IsSearching;

        // Planning coordination flags (read by GuildPathScheduler)
        public bool NeedsMacroPlan;
        public bool NeedsMicroPlan;
        public int PendingMicroGoalX;
        public int PendingMicroGoalY;
        private int macroReplanCooldown;
        private int microReplanCooldown;
        private int microOriginChunkX;
        private int microOriginChunkY;
        private int microOriginChunkRev;

        // Pickaxe mining authorization & cadence
        public bool HasAuthorizedDig;
        public int AuthorizedDigX;
        public int AuthorizedDigY;
        private int pickSwingCooldown;
        private int pickActiveTicks;
        private int sandWaitTicks;

        // Grappling hook execution state
        private bool hookLaunchedForStep;
        private int hookTicks;
        private int hookCooldown;

        // Mirror / Recall / Conch channel state
        private int recallChannelTicks;
        private int recallChannelTotal;
        private byte recallItemKind;
        private bool recallFromTier4;

        // Pylon hop state
        private int activePylonSrcX;
        private int activePylonSrcY;
        private int activePylonDestX;
        private int activePylonDestY;
        private int activePylonType;
        private bool hasPendingMacroPylonHop;

        // 4-tier progressive non-ghosting stuck ladder
        public int StuckTier;
        private int stallTicks;
        private Vector2 stallOrigin;
        private int oscTicks;
        private float oscMinX;
        private float oscMaxX;
        private float oscMinY;
        private float oscMaxY;
        private int macroProgressTicks;
        private float bestMacroDist;
        private int overhangBackstepTicks;
        private int overhangBackstepDir;
        private int tier1ActionCooldown;
        private int tier2ActionCooldown;
        private int tier3ActionCooldown;

        // Combat yield tracking (with 4s deadlock watchdog so Rogue stealth / cave mobs never freeze nav!)
        public bool YieldedToCombat;
        public int CombatYieldHoldTicks;
        private int combatYieldStallTicks;
        private int combatYieldSuppressTicks;
        private Vector2 combatYieldAnchor;

        // Telemetry counters
        public int PylonHops;
        public int MirrorRecalls;
        public int TilesMined;
        public int AidsPlaced;

        public GuildPathExecutor(int slotIndex)
        {
            SlotIndex = slotIndex;
            Status = NavStatus.Idle;
            CurrentAction = MicroAction.Walk;
        }

        public void SetTarget(GuildMember member, Vector2 worldTarget, string missionTag, bool tightArrival)
        {
            Member = member;
            MemberName = (member != null && !string.IsNullOrWhiteSpace(member.Name)) ? member.Name : "";
            MissionTag = missionTag ?? "";
            TightArrival = tightArrival;
            profileRefreshCooldown = 0;

            int tx = Math.Clamp((int)(worldTarget.X / 16f), 46, Main.maxTilesX - 47);
            int ty = Math.Clamp((int)(worldTarget.Y / 16f), 46, Main.maxTilesY - 47);

            bool sameTarget = Status != NavStatus.Idle &&
                              Status != NavStatus.Unreachable &&
                              Math.Abs(tx - TargetTileX) <= 3 &&
                              Math.Abs(ty - TargetTileY) <= 3;

            TargetWorld = new Vector2(tx * 16f + 8f, ty * 16f + 8f);
            TargetTileX = tx;
            TargetTileY = ty;

            if (sameTarget && Status != NavStatus.Arrived)
                return;

            MacroPathLength = 0;
            MacroCursor = 0;
            MicroPathLength = 0;
            MicroCursor = 0;
            bool closeDirect = member != null && member.Body != null && member.Body.active &&
                               Vector2.DistanceSquared(member.Body.Center, TargetWorld) <= 512f * 512f;
            if (closeDirect)
            {
                NeedsMacroPlan = false;
                NeedsMicroPlan = true;
                PendingMicroGoalX = TargetTileX;
                PendingMicroGoalY = TargetTileY;
                Status = NavStatus.PlanningMicro;
            }
            else
            {
                NeedsMacroPlan = true;
                NeedsMicroPlan = false;
                Status = NavStatus.PlanningMacro;
            }
            CurrentAction = MicroAction.Walk;
            ResetStepActionState();
            ResetStuckState();
            ClearControlFrame();
        }

        public void Clear()
        {
            Status = NavStatus.Idle;
            CurrentAction = MicroAction.Walk;
            MacroPathLength = 0;
            MacroCursor = 0;
            MicroPathLength = 0;
            MicroCursor = 0;
            NeedsMacroPlan = false;
            NeedsMicroPlan = false;
            YieldedToCombat = false;
            CombatYieldHoldTicks = 0;
            hasPendingMacroPylonHop = false;
            recallChannelTicks = 0;
            recallFromTier4 = false;
            mpc.Reset();
            trapEscape.Cancel();
            ResetStepActionState();
            ResetStuckState();
            ClearControlFrame();
        }

        public void OnMacroPathReady(int length, bool usedStartTeleportItem = false, byte startTeleportItemKind = 0)
        {
            NeedsMacroPlan = false;
            MacroPathLength = Math.Clamp(length, 0, MaxMacroPath);
            // MacroPath[0] is startNode when length > 1; advance cursor directly to first portal/step
            MacroCursor = MacroPathLength > 1 ? 1 : 0;
            MicroPathLength = 0;
            MicroCursor = 0;
            hasPendingMacroPylonHop = false;
            macroReplanCooldown = 90;

            if (usedStartTeleportItem && MacroPathLength > 1)
            {
                // Edge 0 -> 1 is an authentic Mirror / Recall / Conch fast-travel jump!
                BeginRecallChannel(startTeleportItemKind, false);
                MacroCursor = MacroPathLength > 2 ? 2 : 1;
                return;
            }

            NeedsMicroPlan = true;
            Status = NavStatus.PlanningMicro;
        }

        public void OnMacroUnreachable()
        {
            NeedsMacroPlan = false;
            MacroPathLength = 0;
            MacroCursor = 0;
            macroReplanCooldown = 180;
            // Try direct local micro search before giving up completely
            NeedsMicroPlan = true;
            Status = NavStatus.PlanningMicro;
        }

        public void OnMicroPathReady(int length, int originChunkX, int originChunkY, int chunkRev)
        {
            NeedsMicroPlan = false;
            MicroPathLength = Math.Clamp(length, 0, MaxMicroPath);
            MicroCursor = 0;
            microOriginChunkX = originChunkX;
            microOriginChunkY = originChunkY;
            microOriginChunkRev = chunkRev;
            microReplanCooldown = 20;
            mpc.Reset();
            ResetStepActionState();

            if (MicroPathLength > 0)
            {
                CurrentAction = MicroPath[0].Action;
                if (Status != NavStatus.StuckRecovering && Status != NavStatus.Recalling)
                    Status = NavStatus.Moving;
            }
            else
            {
                microReplanCooldown = 45;
            }
        }

        public void OnMicroUnreachable(int nowTick)
        {
            NeedsMicroPlan = false;
            MicroPathLength = 0;
            MicroCursor = 0;
            microReplanCooldown = 60;

            // Blacklist current macro waypoint briefly and request fresh macro route
            if (MacroPathLength > 0 && MacroCursor < MacroPathLength)
                AddMacroBlacklist(MacroPath[MacroCursor], nowTick + 3600);

            if (macroReplanCooldown <= 0)
            {
                NeedsMacroPlan = true;
                Status = NavStatus.PlanningMacro;
            }
        }

        public void ClearControlFrame()
        {
            HasControlFrame = false;
            WantLeft = false;
            WantRight = false;
            WantUp = false;
            WantDown = false;
            WantDownHold = false;
            WantJump = false;
            WantReleaseJump = false;
            HasAuthorizedDig = false;
        }

        public void PauseForBossCombat(Player p)
        {
            ClearControlFrame();
            NeedsMacroPlan = false;
            NeedsMicroPlan = false;
            recallChannelTicks = 0;
            recallFromTier4 = false;
            pickActiveTicks = 0;
            hasPendingMacroPylonHop = false;
            if (hookLaunchedForStep && p != null && p.active)
                p.RemoveAllGrapplingHooks();
            hookLaunchedForStep = false;
            hookTicks = 0;
            mpc.Reset();
            trapEscape.Cancel();
            YieldedToCombat = true;
            if (Status != NavStatus.Idle && Status != NavStatus.Arrived)
                Status = NavStatus.YieldedToCombat;
        }

        private static bool HasNearbyVisibleHostile(Player p, float radiusPx)
        {
            if (p == null)
                return false;
            float r2 = radiusPx * radiusPx;
            Vector2 center = p.Center;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active || n.friendly || n.townNPC || n.CountsAsACritter || n.dontTakeDamage || n.lifeMax <= 5)
                    continue;
                if (Vector2.DistanceSquared(center, n.Center) <= r2 &&
                    Collision.CanHitLine(p.position, p.width, p.height, n.position, n.width, n.height))
                {
                    return true;
                }
            }
            return false;
        }

        public void InjectControlsInRunSpeeds(Player p)
        {
            if (p == null || !p.active || p.dead)
                return;

            // Capture exact live post-equipment movement stats inside PostUpdateRunSpeeds() for Kinematic MPC!
            liveStats = LiveMoveStats.Capture(p);

            if (!HasControlFrame || YieldedToCombat)
                return;

            p.controlLeft = WantLeft;
            p.controlRight = WantRight;
            p.controlUp = WantUp;
            p.controlDown = WantDown;
            p.controlDownHold = WantDownHold;
            p.controlJump = WantJump;
            p.releaseJump = WantReleaseJump;
            p.controlHook = false; // Never let Terramate/MoreAIPlayer hijack our grapple hook!
            jumpHeldLastTick = WantJump;
        }

        public NavTelemetrySnapshot BuildTelemetry()
        {
            return new NavTelemetrySnapshot
            {
                MemberName = MemberName,
                SlotIndex = SlotIndex,
                Status = Status,
                CurrentAction = CurrentAction,
                TargetX = TargetTileX,
                TargetY = TargetTileY,
                MacroStepsRemaining = Math.Max(0, MacroPathLength - MacroCursor),
                MicroStepsRemaining = Math.Max(0, MicroPathLength - MicroCursor),
                StuckTier = StuckTier,
                PylonHops = PylonHops,
                MirrorRecalls = MirrorRecalls,
                TilesMined = TilesMined,
                AidsPlaced = AidsPlaced
            };
        }

        public void UpdateTick(Player p, int nowTick, bool externalCombatYield)
        {
            if (p == null || !p.active || p.dead)
            {
                ClearControlFrame();
                return;
            }

            if (Status == NavStatus.Idle)
            {
                ClearControlFrame();
                return;
            }

            // Expire blacklists and manage night-time house doors
            PruneBlacklists(nowTick);
            TickNightDoorCloser(p, nowTick);

            if (pickSwingCooldown > 0) pickSwingCooldown--;
            if (pickActiveTicks > 0) pickActiveTicks--;
            if (sandWaitTicks > 0) sandWaitTicks--;
            if (hookCooldown > 0) hookCooldown--;
            if (macroReplanCooldown > 0) macroReplanCooldown--;
            if (microReplanCooldown > 0) microReplanCooldown--;
            if (tier1ActionCooldown > 0) tier1ActionCooldown--;
            if (tier2ActionCooldown > 0) tier2ActionCooldown--;
            if (tier3ActionCooldown > 0) tier3ActionCooldown--;
            if (ledgeHopTicks > 0) ledgeHopTicks--;

            // Refresh mobility profile every 20 ticks (or first tick)
            if (profileRefreshCooldown <= 0)
            {
                if (Member != null)
                {
                    Member.Body = p;
                    Profile = WorldHazardOracle.SampleMobilityProfile(Member);
                    if (FastBrainRoamAndRally.IsBossCombatActive())
                        Profile.AllowTerrainEdit = false;
                }
                profileRefreshCooldown = 20;
            }
            else
            {
                profileRefreshCooldown--;
            }

            // Boss combat hard safety pause
            if (FastBrainRoamAndRally.IsBossCombatActive())
            {
                PauseForBossCombat(p);
                return;
            }

            // Combat / survival yield handoff to Terramate / MoreAIPlayer (v5.2.0: requires real Line-of-Sight + 3s hard Crimson-cave breakout!)
            if (combatYieldSuppressTicks > 0)
                combatYieldSuppressTicks--;

            bool nearHostile = HasNearbyVisibleHostile(p, 112f);
            bool allowYield = combatYieldSuppressTicks <= 0;
            if (allowYield && (externalCombatYield || nearHostile))
            {
                CombatYieldHoldTicks = nearHostile ? 8 : 5;
            }
            else if (CombatYieldHoldTicks > 0)
            {
                CombatYieldHoldTicks--;
            }

            if (CombatYieldHoldTicks > 0)
            {
                if (combatYieldAnchor == Vector2.Zero || Vector2.DistanceSquared(p.Center, combatYieldAnchor) > 160f * 160f)
                {
                    combatYieldAnchor = p.Center;
                    combatYieldStallTicks = 0;
                }
                else
                {
                    combatYieldStallTicks++;
                }

                // Hard 3-second breakout when stuck fighting infinite cave/Crimson spawns inside a 10-tile zone!
                if (combatYieldStallTicks >= 180)
                {
                    CombatYieldHoldTicks = 0;
                    combatYieldStallTicks = 0;
                    combatYieldSuppressTicks = 300; // 5-second unobstructed Dijkstra walk-out window!
                    YieldedToCombat = false;
                }
                else
                {
                    YieldedToCombat = true;
                    ClearControlFrame();
                    if (Status != NavStatus.Arrived)
                        Status = NavStatus.YieldedToCombat;
                    return;
                }
            }
            else
            {
                combatYieldStallTicks = 0;
                combatYieldAnchor = Vector2.Zero;
            }

            if (YieldedToCombat)
            {
                YieldedToCombat = false;
                if (Status == NavStatus.YieldedToCombat)
                    Status = MicroPathLength > 0 ? NavStatus.Moving : NavStatus.PlanningMicro;
            }

            // Exact AutoTerraMod FeetOf with slope/half-tile floor-sink correction!
            GuildPhysicsUtil.GetCorrectedFeetTile(p, out int curFootTx, out int curFootTy);

            // Check goal arrival
            float arriveDistPx = TightArrival ? 36f : 120f;
            float distToGoal = Vector2.Distance(p.Center, TargetWorld);
            if (distToGoal <= arriveDistPx && !p.lavaWet && !p.shimmerWet)
            {
                Status = NavStatus.Arrived;
                CurrentAction = MicroAction.Walk;
                ClearControlFrame();
                ResetStuckState();
                return;
            }

            if (Status == NavStatus.Arrived && distToGoal > arriveDistPx * 1.45f)
            {
                Status = NavStatus.PlanningMicro;
                NeedsMicroPlan = true;
            }

            // Active Mirror / Recall / Conch channel takes priority
            if (recallChannelTicks > 0)
            {
                TickRecallChannel(p, nowTick);
                return;
            }

            // Check emergency lethal hazards (Tier 4 immediate recall - NEVER RoD in Abyss!)
            if (CheckEmergencyRecallNeeded(p, curFootTx, curFootTy))
            {
                BeginTier4Recovery(p, curFootTx, curFootTy, nowTick);
                return;
            }

            // Auto-dismount if entering a tight <5-tile tunnel
            CheckAutoDismountTightHeadroom(p, curFootTx, curFootTy);

            // Advance Macro cursor when near current macro portal
            UpdateMacroProgress(p, curFootTx, curFootTy, nowTick);

            // Handle Macro-level Pylon / Mirror / Conch shortcut if scheduled
            if (hasPendingMacroPylonHop)
            {
                if (TickMacroPylonHop(p, curFootTx, curFootTy))
                    return;
            }

            // Check if local chunk terrain changed under our current micro path
            WorldMacroGraph graph = WorldMacroGraph.Instance;
            if (graph != null && MicroPathLength > 0 && microReplanCooldown <= 0)
            {
                int curRev = graph.GetChunkRevision(microOriginChunkX, microOriginChunkY);
                if (curRev != microOriginChunkRev)
                {
                    MicroPathLength = 0;
                    MicroCursor = 0;
                    NeedsMicroPlan = true;
                }
            }

            // Poll background-thread Async TrapEscape result (zero main-thread lag!)
            if (trapEscape.HasCompletedResult)
            {
                if (trapEscape.TryConsumeEscapePath(MicroPath, MaxMicroPath, out int escLen) && escLen > 0)
                {
                    MicroPathLength = escLen;
                    MicroCursor = 0;
                    NeedsMicroPlan = false;
                    microReplanCooldown = 30;
                    CurrentAction = MicroPath[0].Action;
                    Status = NavStatus.Moving;
                    mpc.Reset();
                    ResetStepActionState();
                }
            }

            // Ensure we have a macro/micro plan queued
            if (MacroPathLength == 0 && !NeedsMacroPlan && macroReplanCooldown <= 0 && distToGoal > 768f)
            {
                NeedsMacroPlan = true;
                Status = NavStatus.PlanningMacro;
            }

            // v5.0.2 FIX: When waiting for a long-distance Macro route (dist > 48t), DO NOT launch a blind
            // diagonal Micro A* straight down into Spawn's front yard dirt! Wait cleanly for MacroPathfinder
            // (which routes via Forest Pylon / Hellevator / open caves in < 1s)!
            bool waitingForMacroRoute = MacroPathLength == 0 && NeedsMacroPlan && distToGoal > 768f;
            if (!waitingForMacroRoute && MicroPathLength == 0 && !NeedsMicroPlan && microReplanCooldown <= 0)
            {
                ComputeMicroSubgoal(curFootTx, curFootTy, out PendingMicroGoalX, out PendingMicroGoalY);
                NeedsMicroPlan = true;
                if (Status != NavStatus.StuckRecovering)
                    Status = NavStatus.PlanningMicro;
            }

            // Run 4-tier non-ghosting stuck detector (paused during anchored jobs, macro planning, CC, mining, combat)
            bool isAnchoredLifeSkill = GuildLifeSkillController.Instance != null &&
                                       GuildLifeSkillController.Instance.TryGetLifeSkillDestination(SlotIndex, out _, out bool anchored) &&
                                       anchored;
            bool pauseStuck = isAnchoredLifeSkill || waitingForMacroRoute || p.shimmering || p.stoned || p.frozen || pickActiveTicks > 0 || recallChannelTicks > 0;
            if (!pauseStuck)
                UpdateStuckLadder(p, curFootTx, curFootTy, nowTick);

            // Active overhang back-step override from Tier 1 stuck recovery
            if (overhangBackstepTicks > 0)
            {
                TickOverhangBackstep(p);
                return;
            }

            // Execute active MicroStep (or gentle approach toward nearest Pylon/surface while Macro computes)
            if (MicroPathLength > 0 && MicroCursor < MicroPathLength)
            {
                ExecuteCurrentMicroStep(p, curFootTx, curFootTy, nowTick);
            }
            else if (waitingForMacroRoute)
            {
                // While waiting 0.3-1s for Macro Dijkstra, if a Pylon is nearby walk gently toward it; otherwise hold clean!
                if (TryFindMatchingActivePylon(curFootTx, curFootTy, 45, out ActivePylonNode nearPylon))
                    ExecuteFallbackApproach(p, curFootTx, curFootTy, nearPylon.TileX, nearPylon.TileY);
                else
                    ClearControlFrame();
            }
            else
            {
                ComputeMicroSubgoal(curFootTx, curFootTy, out int subX, out int subY);
                ExecuteFallbackApproach(p, curFootTx, curFootTy, subX, subY);
            }
        }

        private void ResetStepActionState()
        {
            HasAuthorizedDig = false;
            hookLaunchedForStep = false;
            hookTicks = 0;
            stepTicks = 0;
            sandWaitTicks = 0;
            wingRechargeTicks = 0;
        }

        private void ResetStuckState()
        {
            StuckTier = 0;
            stallTicks = 0;
            oscTicks = 0;
            macroProgressTicks = 0;
            bestMacroDist = float.MaxValue;
            overhangBackstepTicks = 0;
        }

        private void BeginControlFrame()
        {
            HasControlFrame = true;
            WantLeft = false;
            WantRight = false;
            WantUp = false;
            WantDown = false;
            WantDownHold = false;
            WantJump = false;
            WantReleaseJump = false;
            HasAuthorizedDig = false;
        }

        private void ComputeMicroSubgoal(int curFootTx, int curFootTy, out int goalX, out int goalY)
        {
            int rawX = TargetTileX;
            int rawY = TargetTileY;

            if (MacroPathLength > 0 && MacroCursor < MacroPathLength)
            {
                int px = MacroPortalX[MacroCursor];
                int py = MacroPortalY[MacroCursor];
                if (px > 0 && py > 0)
                {
                    rawX = px;
                    rawY = py;
                }
                else if (WorldMacroGraph.Instance != null)
                {
                    WorldMacroGraph.Instance.GetNodeWorldTile(MacroPath[MacroCursor], out int nx, out int ny);
                    if (nx > 0 && ny > 0)
                    {
                        rawX = nx;
                        rawY = ny;
                    }
                }
            }

            // Clamp micro goal inside rolling 128x96 window (max +/- 54 tiles X, +/- 40 tiles Y)
            int dx = rawX - curFootTx;
            int dy = rawY - curFootTy;
            if (Math.Abs(dx) > 52 || Math.Abs(dy) > 38)
            {
                float scaleX = dx != 0 ? (52f / Math.Abs(dx)) : 1f;
                float scaleY = dy != 0 ? (38f / Math.Abs(dy)) : 1f;
                float scale = Math.Min(1f, Math.Min(scaleX, scaleY));
                goalX = Math.Clamp(curFootTx + (int)Math.Round(dx * scale), 46, Main.maxTilesX - 47);
                goalY = Math.Clamp(curFootTy + (int)Math.Round(dy * scale), 46, Main.maxTilesY - 47);
            }
            else
            {
                goalX = Math.Clamp(rawX, 46, Main.maxTilesX - 47);
                goalY = Math.Clamp(rawY, 46, Main.maxTilesY - 47);
            }
        }

        private void UpdateMacroProgress(Player p, int curFootTx, int curFootTy, int nowTick)
        {
            if (MacroPathLength <= 0 || MacroCursor >= MacroPathLength)
                return;

            WorldMacroGraph graph = WorldMacroGraph.Instance;
            int nodeId = MacroPath[MacroCursor];

            // Detect Pylon Hub node directly in macro path!
            // MacroPortal[MacroCursor] = source pylon tile; MacroPortal[MacroCursor+1] = destination pylon tile.
            if (graph != null && nodeId == graph.PylonHubNodeId)
            {
                if (MacroCursor + 1 < MacroPathLength)
                {
                    int sx = MacroPortalX[MacroCursor];
                    int sy = MacroPortalY[MacroCursor];
                    int dx = MacroPortalX[MacroCursor + 1];
                    int dy = MacroPortalY[MacroCursor + 1];
                    if (dx <= 0 || dy <= 0)
                        graph.GetNodeWorldTile(MacroPath[MacroCursor + 1], out dx, out dy);
                    if (TryFindMatchingActivePylon(dx, dy, 48, out ActivePylonNode destPylon))
                    {
                        hasPendingMacroPylonHop = true;
                        activePylonSrcX = sx > 0 ? sx : curFootTx;
                        activePylonSrcY = sy > 0 ? sy : curFootTy;
                        activePylonDestX = destPylon.TileX;
                        activePylonDestY = destPylon.TileY;
                        activePylonType = destPylon.PylonTypeInt;
                        return;
                    }
                }
                MacroCursor++;
                return;
            }

            // Detect Macro inventory teleport jump (Mirror / Recall / Conch) from start node!
            int portalX = MacroPortalX[MacroCursor];
            int portalY = MacroPortalY[MacroCursor];
            if (portalX <= 0 || portalY <= 0)
            {
                if (graph != null)
                {
                    graph.GetNodeWorldTile(nodeId, out portalX, out portalY);
                }
                else
                {
                    portalX = TargetTileX;
                    portalY = TargetTileY;
                }
            }

            int manhattan = Math.Abs(portalX - curFootTx) + Math.Abs(portalY - curFootTy);
            if (MacroCursor <= 1 && manhattan > 140)
            {
                // Check if macro edge is a Spawn Mirror/Recall jump
                if (Math.Abs(portalX - Main.spawnTileX) <= 48 && Math.Abs(portalY - Main.spawnTileY) <= 48)
                {
                    if (Profile.HasMirror || Profile.HasRecallPotion)
                    {
                        BeginRecallChannel(Profile.HasMirror ? (byte)0 : (byte)1, false);
                        MacroCursor++;
                        return;
                    }
                }
                // Check Magic Conch jump to Ocean
                if ((portalX < 400 || portalX > Main.maxTilesX - 400) && portalY < (int)Main.worldSurface + 80 && Profile.HasMagicConch)
                {
                    BeginRecallChannel(2, false);
                    MacroCursor++;
                    return;
                }
                // Check Demon Conch jump to Underworld
                if (portalY > Main.maxTilesY - 230 && Profile.HasDemonConch)
                {
                    BeginRecallChannel(3, false);
                    MacroCursor++;
                    return;
                }
            }

            // Normal portal arrival: within 14 tiles of current macro portal -> advance to next chunk portal
            if (Math.Abs(portalX - curFootTx) <= 14 && Math.Abs(portalY - curFootTy) <= 14)
            {
                MacroCursor++;
                bestMacroDist = float.MaxValue;
                macroProgressTicks = 0;

                if (MacroCursor < MacroPathLength)
                {
                    ComputeMicroSubgoal(curFootTx, curFootTy, out PendingMicroGoalX, out PendingMicroGoalY);
                    NeedsMicroPlan = true;
                }
            }
        }

        private bool TickMacroPylonHop(Player p, int curFootTx, int curFootTy)
        {
            if (FastBrainRoamAndRally.IsBossCombatActive() || NPC.AnyDanger(false, false))
            {
                hasPendingMacroPylonHop = false;
                return false;
            }

            ActivePylonNode srcPylon;
            if (!TryFindMatchingActivePylon(activePylonSrcX, activePylonSrcY, 32, out srcPylon) &&
                !TryFindMatchingActivePylon(curFootTx, curFootTy, 64, out srcPylon))
            {
                hasPendingMacroPylonHop = false;
                return false;
            }

            float distToSrc = Vector2.Distance(p.Center, new Vector2(srcPylon.TileX * 16f + 8f, srcPylon.TileY * 16f + 8f));
            if (distToSrc <= 12f * 16f)
            {
                if (TryExecutePylonTeleport(p, srcPylon.TileX, srcPylon.TileY, activePylonDestX, activePylonDestY, activePylonType))
                {
                    hasPendingMacroPylonHop = false;
                    // Advance past hub + dest node
                    MacroCursor = Math.Min(MacroPathLength, MacroCursor + 2);
                    MicroPathLength = 0;
                    MicroCursor = 0;
                    NeedsMicroPlan = true;
                    return true;
                }
                hasPendingMacroPylonHop = false;
                return false;
            }

            // Walk toward source pylon via local Micro A*
            if (MicroPathLength == 0 && !NeedsMicroPlan && microReplanCooldown <= 0)
            {
                PendingMicroGoalX = srcPylon.TileX;
                PendingMicroGoalY = srcPylon.TileY;
                NeedsMicroPlan = true;
            }
            return false;
        }

        private void ExecuteCurrentMicroStep(Player p, int curFootTx, int curFootTy, int nowTick)
        {
            MicroStep step = MicroPath[MicroCursor];
            CurrentAction = step.Action;
            stepTicks++;

            // Opportunistic lookahead skip if momentum already carried us onto the next walk/jump/fly step
            if (MicroCursor + 1 < MicroPathLength && IsSimpleMovementAction(step.Action))
            {
                MicroStep next = MicroPath[MicroCursor + 1];
                if (IsSimpleMovementAction(next.Action))
                {
                    float nx = (next.TargetX + 1) * 16f;
                    float ny = (next.TargetY + 1) * 16f;
                    if (Math.Abs(p.Center.X - nx) <= 14f && Math.Abs(p.Bottom.Y - ny) <= 18f)
                    {
                        AdvanceMicroStep(p);
                        if (MicroCursor >= MicroPathLength)
                            return;
                        step = MicroPath[MicroCursor];
                        CurrentAction = step.Action;
                    }
                }
            }

            // Proactively open any closed door/gate within 3 tiles ahead
            TryOpenNearbyBlockingDoor(p, curFootTx, curFootTy, Math.Sign((step.TargetX + 1) * 16f - p.Center.X), nowTick);

            switch (step.Action)
            {
                case MicroAction.OpenDoor:
                    ExecuteOpenDoorStep(p, step, curFootTx, curFootTy, nowTick);
                    break;
                case MicroAction.Grapple:
                    ExecuteGrappleStep(p, step, curFootTx, curFootTy, nowTick);
                    break;
                case MicroAction.DigWalk:
                case MicroAction.DigDiagUp:
                case MicroAction.DigDiagDown:
                case MicroAction.DigShaftDown:
                case MicroAction.DigShaftUp:
                    ExecuteDigStep(p, step, curFootTx, curFootTy, nowTick);
                    break;
                case MicroAction.PlacePlatform:
                case MicroAction.PlaceRope:
                case MicroAction.PlaceBlock:
                    ExecutePlaceStep(p, step, curFootTx, curFootTy, nowTick);
                    break;
                case MicroAction.TeleportPylon:
                    ExecuteTeleportPylonStep(p, step, curFootTx, curFootTy, nowTick);
                    break;
                case MicroAction.TeleportItem:
                    ExecuteTeleportItemStep(p, step);
                    break;
                default:
                    ExecuteMovementStep(p, step, curFootTx, curFootTy, nowTick);
                    break;
            }

            // Per-step stall timeout -> blacklist failed step edge & replan micro
            int budget = Math.Max(55, step.ExpectedTicks * 2 + 20);
            bool exempt = pickActiveTicks > 0 || recallChannelTicks > 0 || sandWaitTicks > 0;
            if (!exempt && stepTicks > budget)
            {
                AddEdgeBlacklist(MicroPathfinder.PackBlacklistEdge(step.TargetX, step.TargetY, step.Action), nowTick + 3600);
                if (hookLaunchedForStep)
                    p.RemoveAllGrapplingHooks();
                MicroPathLength = 0;
                MicroCursor = 0;
                ResetStepActionState();
                NeedsMicroPlan = true;
            }
        }

        private void ExecuteMovementStep(Player p, MicroStep step, int curFootTx, int curFootTy, int nowTick)
        {
            BeginControlFrame();

            float targetCenterX = (step.TargetX + 1) * 16f;
            float targetBottomY = (step.TargetY + 1) * 16f;
            float dx = targetCenterX - p.Center.X;
            float dy = targetBottomY - p.Bottom.Y;
            bool tight = (step.Flags & 1) != 0;

            bool grounded = GuildPhysicsUtil.IsGroundedSlopeSafe(p);

            // v5.0.3 Short-Horizon Kinematic MPC for Jump / DoubleJump / WingFly (runs real Collision.TileCollision rollouts!)
            bool isAerialStep = step.Action == MicroAction.Jump || step.Action == MicroAction.DoubleJump || step.Action == MicroAction.WingFly;
            if (isAerialStep && ledgeHopTicks <= 0 && !p.pulley && liveStats.Valid)
            {
                if (mpc.TryGetControl(p, ref liveStats, MicroPath, MicroCursor, MicroPathLength, out MpcControlOutput mpcCtrl) && mpcCtrl.Valid)
                {
                    WantLeft = mpcCtrl.Left;
                    WantRight = mpcCtrl.Right;
                    WantJump = mpcCtrl.Jump;
                    WantReleaseJump = mpcCtrl.ReleaseJump;
                    WantDown = mpcCtrl.Down;
                    WantDownHold = mpcCtrl.Down;

                    // Multi-step lookahead arrival check (1..4 steps ahead) so MPC landing advances smoothly!
                    int maxCheck = Math.Min(MicroPathLength - 1, MicroCursor + 3);
                    for (int k = maxCheck; k >= MicroCursor; k--)
                    {
                        MicroStep cand = MicroPath[k];
                        float cdx = (cand.TargetX + 1) * 16f - p.Center.X;
                        float cdy = (cand.TargetY + 1) * 16f - p.Bottom.Y;
                        float cTolX = (cand.Action == MicroAction.WingFly) ? 24f : 18f;
                        float cTolY = (cand.Action == MicroAction.WingFly) ? 28f : 22f;
                        if (Math.Abs(cdx) <= cTolX && Math.Abs(cdy) <= cTolY)
                        {
                            MicroCursor = k;
                            AdvanceMicroStep(p);
                            break;
                        }
                    }
                    return;
                }
            }
            else if (!isAerialStep && mpc.IsActive)
            {
                mpc.Reset();
            }

            // Horizontal hysteresis (<4px stop, >10px start)
            if (Math.Abs(dx) < 4f)
                horizontalMoveDir = 0;
            else if (Math.Abs(dx) > 10f)
                horizontalMoveDir = Math.Sign(dx);

            // Air direction lock (prevents mid-air oscillation around ledges)
            if (!grounded && !p.pulley && Math.Abs(dy) <= 48f && airDirLock != 0)
            {
                if (Math.Sign(dx) != -airDirLock || Math.Abs(dx) <= 20f)
                    horizontalMoveDir = airDirLock;
            }
            else if (grounded)
            {
                airDirLock = horizontalMoveDir;
            }

            // Arrival braking + AutoTerraMod CreepToDrop (hellevators!) + Deadly-Drop Brake!
            bool shouldBrake = tight && Math.Abs(p.velocity.X) > 1.4f &&
                               Math.Sign(p.velocity.X) == Math.Sign(dx) &&
                               Math.Abs(dx) <= Math.Abs(p.velocity.X) * 7f + 2f;

            if (!shouldBrake && grounded && (step.Action == MicroAction.Walk || step.Action == MicroAction.StepUp) && horizontalMoveDir != 0)
            {
                if (GuildPhysicsUtil.WouldOvershootDeadlyDrop(p, horizontalMoveDir, Profile.SafeFallTiles, Profile.NoFallDamage))
                    shouldBrake = true;
            }

            bool creepDrop = grounded && step.Action == MicroAction.Drop && GuildPhysicsUtil.ShouldCreepForDrop(p, step.TargetX);
            if (creepDrop && Math.Abs(p.velocity.X) > 1.3f)
                shouldBrake = true;

            if (!shouldBrake)
            {
                if (horizontalMoveDir < 0) WantLeft = true;
                else if (horizontalMoveDir > 0) WantRight = true;
            }

            // Ledge hop impulse right after grappling release
            if (ledgeHopTicks > 0)
            {
                WantJump = true;
            }
            else if (step.Action == MicroAction.ClimbRope)
            {
                if (dy < -8f)
                    WantUp = true;
                else if (dy > 10f && !IsLavaOrShimmerBelow(curFootTx, curFootTy, 8))
                    WantDown = true;

                // Grab rope if not on pulley yet
                if (!p.pulley && Math.Abs(dx) <= 18f)
                    WantUp = true;
            }
            else if (step.Action == MicroAction.Swim || (p.wet && !p.lavaWet))
            {
                if (dy < -6f || (p.breathMax > 0 && p.breath < p.breathMax * 0.55f))
                {
                    swimTick++;
                    bool pulse = (swimTick % 8) < 5;
                    WantJump = pulse;
                    WantReleaseJump = !pulse;
                }
                else if (dy > 14f && !IsLavaOrShimmerBelow(curFootTx, curFootTy, 8))
                {
                    WantDown = true;
                }
            }
            else if (step.Action == MicroAction.Drop || (step.Flags & 2) != 0)
            {
                bool lavaOrShimmerUnder = IsLavaOrShimmerBelow(curFootTx, curFootTy, 10);
                // NEVER press controlDown over Lava/Shimmer (especially with Terraspark/Lava Waders!)
                if (!lavaOrShimmerUnder && dy > 6f)
                {
                    WantDown = true;
                    WantDownHold = true;
                }
            }
            else if (step.Action == MicroAction.WingFly)
            {
                // Intermediate wing recharge pause on safe ground when fuel is low
                if (!Profile.HasInfiniteFlight && grounded && p.wingTimeMax > 0 && p.wingTime < 12f && p.rocketTime <= 0)
                {
                    wingRechargeTicks = 4;
                }

                if (wingRechargeTicks > 0)
                {
                    wingRechargeTicks--;
                    WantLeft = false;
                    WantRight = false;
                    WantJump = false;
                    WantReleaseJump = true;
                    return;
                }

                // v5.0.2 FIX: Smooth wing takeoff & 24px vertical hysteresis band (kills rapid WingFly bounce!)
                bool takingOff = p.jump > 0 && p.Bottom.Y > targetBottomY - 12f;
                bool needClimb = p.Bottom.Y > targetBottomY + 6f;
                bool featherHover = p.velocity.Y > 0.35f && p.Bottom.Y > targetBottomY - 14f;
                if (takingOff || needClimb || featherHover)
                {
                    if (grounded && jumpHeldLastTick)
                    {
                        WantJump = false;
                        WantReleaseJump = true;
                    }
                    else
                    {
                        WantJump = true;
                    }
                }
                else
                {
                    WantJump = false;
                    WantReleaseJump = true;
                }
            }
            else if (step.Action == MicroAction.Jump || step.Action == MicroAction.DoubleJump)
            {
                if (grounded)
                {
                    if (jumpHeldLastTick)
                    {
                        WantJump = false;
                        WantReleaseJump = true;
                    }
                    else
                    {
                        WantJump = true;
                        airDirLock = horizontalMoveDir;
                    }
                }
                else
                {
                    if (step.Action == MicroAction.DoubleJump && p.velocity.Y >= 0f && p.AnyExtraJumpUsable() && p.Bottom.Y > targetBottomY + 8f)
                    {
                        // 1-tick release edge to fire ExtraJump
                        if (jumpHeldLastTick)
                        {
                            WantJump = false;
                            WantReleaseJump = true;
                        }
                        else
                        {
                            WantJump = true;
                        }
                    }
                    else if ((p.Bottom.Y > targetBottomY - 8f || (p.Bottom.Y > targetBottomY - 14f && Math.Abs(dx) > 10f)) &&
                             (p.velocity.Y < 0f || p.wingTime > 0f || p.rocketTime > 0))
                    {
                        WantJump = true;
                    }
                }
            }
            else if (step.Action == MicroAction.StepUp)
            {
                // Auto step-up handles 1 tile natively; tap jump only if stalled against lip
                if (stepTicks > 14 && grounded)
                {
                    WantJump = !jumpHeldLastTick;
                    WantReleaseJump = jumpHeldLastTick;
                }
            }

            // Step completion check (slightly wider envelope during WingFly so mid-air gliding never oscillates!)
            float tolX = tight ? 10f : (step.Action == MicroAction.WingFly ? 24f : 18f);
            float tolY = tight ? 14f : (step.Action == MicroAction.WingFly ? 28f : 24f);
            if (Math.Abs(dx) <= tolX && Math.Abs(dy) <= tolY)
            {
                AdvanceMicroStep(p);
            }
        }

        private void ExecuteOpenDoorStep(Player p, MicroStep step, int curFootTx, int curFootTy, int nowTick)
        {
            int doorX = step.AuxX > 0 ? step.AuxX : step.TargetX;
            int doorY = step.AuxY > 0 ? step.AuxY : (step.TargetY - 1);
            float dist = Vector2.Distance(p.Center, new Vector2(doorX * 16f + 8f, doorY * 16f + 8f));

            if (dist <= 3.5f * 16f && IsClosedDoorAt(doorX, doorY))
            {
                int dir = doorX * 16 + 8 >= p.Center.X ? 1 : -1;
                if (GuildTileSafety.TryOpenDoorOrGate(doorX, doorY, dir))
                    RecordOpenedHouseDoor(doorX, doorY, nowTick);
            }

            // Walk through once opened (or walk toward door to get within 3 tiles)
            ExecuteMovementStep(p, step, curFootTx, curFootTy, nowTick);
        }

        private void ExecuteGrappleStep(Player p, MicroStep step, int curFootTx, int curFootTy, int nowTick)
        {
            BeginControlFrame();

            int anchorX = step.AuxX > 0 ? step.AuxX : step.TargetX;
            int anchorY = step.AuxY > 0 ? step.AuxY : Math.Max(46, step.TargetY - 2);
            Vector2 anchorPos = new Vector2(anchorX * 16f + 8f, anchorY * 16f + 8f);
            Vector2 targetPos = new Vector2((step.TargetX + 1) * 16f, (step.TargetY + 1) * 16f);

            if (Profile.HookProjType <= 0 || Profile.HookReachTiles <= 0f)
            {
                AddEdgeBlacklist(MicroPathfinder.PackBlacklistEdge(step.TargetX, step.TargetY, step.Action), nowTick + 3600);
                MicroPathLength = 0;
                NeedsMicroPlan = true;
                return;
            }

            if (!hookLaunchedForStep)
            {
                if (hookCooldown > 0)
                    return;

                float distToAnchor = Vector2.Distance(p.Center, anchorPos);
                if (distToAnchor > Profile.HookReachTiles * 16f + 24f)
                {
                    // Step slightly closer first
                    if (anchorPos.X < p.Center.X - 6f) WantLeft = true;
                    else if (anchorPos.X > p.Center.X + 6f) WantRight = true;
                    return;
                }

                // NEVER call Player.QuickGrapple() off-screen! Dismount + spawn real hook projectile!
                LaunchRealGrappleHook(p, anchorPos);
                hookLaunchedForStep = true;
                hookTicks = 0;
                return;
            }

            hookTicks++;
            if (targetPos.X < p.Center.X - 8f) WantLeft = true;
            else if (targetPos.X > p.Center.X + 8f) WantRight = true;

            float distToTarget = Vector2.Distance(p.Bottom, targetPos);
            float distToAnchorNow = Vector2.Distance(p.Center, anchorPos);
            bool arrived = distToTarget <= 36f || distToAnchorNow <= 34f;
            bool timedOut = hookTicks > 100;
            bool lostHook = hookTicks > 14 && p.grapCount <= 0 && !HasActiveHookProjectile(p.whoAmI);

            if (arrived || timedOut || lostHook)
            {
                p.RemoveAllGrapplingHooks();
                hookLaunchedForStep = false;
                hookCooldown = 14;

                if (arrived)
                {
                    // Crisp ledge hop over top edge upon grapple arrival
                    ledgeHopTicks = 4;
                    WantJump = !jumpHeldLastTick;
                    AdvanceMicroStep(p);
                }
                else
                {
                    AddEdgeBlacklist(MicroPathfinder.PackBlacklistEdge(step.TargetX, step.TargetY, step.Action), nowTick + 3600);
                    MicroPathLength = 0;
                    NeedsMicroPlan = true;
                }
            }
        }

        private void ExecuteDigStep(Player p, MicroStep step, int curFootTx, int curFootTy, int nowTick)
        {
            BeginControlFrame();

            if (FastBrainRoamAndRally.IsBossCombatActive() || !Profile.AllowTerrainEdit || Profile.PickPower <= 0)
            {
                MicroPathLength = 0;
                NeedsMicroPlan = true;
                return;
            }

            // Wait briefly for cascading sand to settle into the 2x3 footprint
            if (sandWaitTicks > 0)
                return;

            // Find next solid block inside target 2x3 footprint [TargetX..TargetX+1, TargetY-2..TargetY]
            if (TryFindNextDigTileInFootprint(step.TargetX, step.TargetY, step.AuxX, step.AuxY, out int bx, out int by))
            {
                Vector2 tileCenter = new Vector2(bx * 16f + 8f, by * 16f + 8f);
                float dist = Vector2.Distance(p.Center, tileCenter);

                if (dist > 5.2f * 16f)
                {
                    // Walk within real pickaxe reach first
                    if (tileCenter.X < p.Center.X - 6f) WantLeft = true;
                    else if (tileCenter.X > p.Center.X + 6f) WantRight = true;
                    if (tileCenter.Y < p.Center.Y - 24f && (p.wingTime > 0f || Math.Abs(p.velocity.Y) < 0.05f))
                        WantJump = !jumpHeldLastTick;
                    return;
                }

                // Re-verify GuildTileSafety right before every real swing!
                if (!GuildTileSafety.CanSafelyMineTile(bx, by, p, Profile.PickPower))
                {
                    AddEdgeBlacklist(MicroPathfinder.PackBlacklistEdge(step.TargetX, step.TargetY, step.Action), nowTick + 3600);
                    MicroPathLength = 0;
                    NeedsMicroPlan = true;
                    return;
                }

                MineTileAuthentically(p, bx, by);
                return;
            }

            // Footprint is completely clear -> walk into cleared 2x3 space!
            ExecuteMovementStep(p, step, curFootTx, curFootTy, nowTick);
        }

        private void ExecutePlaceStep(Player p, MicroStep step, int curFootTx, int curFootTy, int nowTick)
        {
            BeginControlFrame();

            if (FastBrainRoamAndRally.IsBossCombatActive() || !Profile.AllowTerrainEdit)
            {
                MicroPathLength = 0;
                NeedsMicroPlan = true;
                return;
            }

            int px = step.AuxX > 0 ? step.AuxX : step.TargetX;
            int py = step.AuxY > 0 ? step.AuxY : (step.TargetY + 1);

            Tile existing = Framing.GetTileSafely(px, py);
            if (existing.HasTile)
            {
                // Tile already placed/present -> proceed with movement onto step
                ExecuteMovementStep(p, step, curFootTx, curFootTy, nowTick);
                return;
            }

            Vector2 placeWorld = new Vector2(px * 16f + 8f, py * 16f + 8f);
            float dist = Vector2.Distance(p.Center, placeWorld);
            if (dist > 6.0f * 16f)
            {
                if (placeWorld.X < p.Center.X - 6f) WantLeft = true;
                else if (placeWorld.X > p.Center.X + 6f) WantRight = true;
                return;
            }

            int slot = -1;
            if (step.Action == MicroAction.PlacePlatform)
            {
                slot = WorldHazardOracle.FindPlatformSlot(p);
            }
            else if (step.Action == MicroAction.PlaceRope)
            {
                slot = WorldHazardOracle.FindRopeSlot(p);
            }
            else
            {
                bool overLava = IsLavaOrShimmerBelow(px, py, 6);
                slot = WorldHazardOracle.FindBestBlockSlot(p, overLava);
            }

            if (slot < 0 || !TryPlaceTileFromBag(p, px, py, slot))
            {
                // Out of items or unsafe spot -> refresh profile & replan without placing
                profileRefreshCooldown = 0;
                AddEdgeBlacklist(MicroPathfinder.PackBlacklistEdge(step.TargetX, step.TargetY, step.Action), nowTick + 3600);
                MicroPathLength = 0;
                NeedsMicroPlan = true;
                return;
            }

            ExecuteMovementStep(p, step, curFootTx, curFootTy, nowTick);
        }

        private void ExecuteTeleportPylonStep(Player p, MicroStep step, int curFootTx, int curFootTy, int nowTick)
        {
            if (FastBrainRoamAndRally.IsBossCombatActive() || NPC.AnyDanger(false, false))
            {
                MicroPathLength = 0;
                NeedsMacroPlan = true;
                return;
            }

            int srcX = step.TargetX;
            int srcY = step.TargetY;
            int dstX = step.AuxX;
            int dstY = step.AuxY;
            int pylonType = step.ExtraData;

            float distToSrc = Vector2.Distance(p.Center, new Vector2(srcX * 16f + 8f, srcY * 16f + 8f));
            if (distToSrc > 12f * 16f)
            {
                ExecuteMovementStep(p, step, curFootTx, curFootTy, nowTick);
                return;
            }

            if (TryExecutePylonTeleport(p, srcX, srcY, dstX, dstY, pylonType))
            {
                AdvanceMicroStep(p);
            }
            else
            {
                MicroPathLength = 0;
                NeedsMacroPlan = true;
            }
        }

        private void ExecuteTeleportItemStep(Player p, MicroStep step)
        {
            byte kind = step.ExtraData;
            BeginRecallChannel(kind, false);
            AdvanceMicroStep(p);
        }

        private void ExecuteFallbackApproach(Player p, int curFootTx, int curFootTy, int subX, int subY)
        {
            BeginControlFrame();
            float targetX = (subX + 1) * 16f;
            float targetY = (subY + 1) * 16f;
            float dx = targetX - p.Center.X;
            float dy = targetY - p.Bottom.Y;

            if (Math.Abs(dx) > 10f)
            {
                if (dx < 0f) WantLeft = true;
                else WantRight = true;
            }

            TryOpenNearbyBlockingDoor(p, curFootTx, curFootTy, Math.Sign(dx), (int)Main.GameUpdateCount);

            bool grounded = Math.Abs(p.velocity.Y) < 0.05f;
            if (dy < -24f && (grounded || p.wingTime > 0f || p.rocketTime > 0))
            {
                WantJump = !(grounded && jumpHeldLastTick);
                WantReleaseJump = !WantJump;
            }
            else if (p.wet && !p.lavaWet && dy < -8f)
            {
                swimTick++;
                WantJump = (swimTick % 8) < 5;
                WantReleaseJump = !WantJump;
            }
            else if (dy > 24f && !IsLavaOrShimmerBelow(curFootTx, curFootTy, 10))
            {
                WantDown = true;
                WantDownHold = true;
            }
        }

        private void AdvanceMicroStep(Player p)
        {
            MicroCursor++;
            ResetStepActionState();
            if (MicroCursor >= MicroPathLength)
            {
                MicroPathLength = 0;
                MicroCursor = 0;
                NeedsMicroPlan = true;
            }
        }

        // === Real Terraria Action Implementations ===

        private void LaunchRealGrappleHook(Player p, Vector2 anchorPos)
        {
            if (p.mount != null && p.mount.Active)
                p.mount.Dismount(p);
            p.RemoveAllGrapplingHooks();

            Vector2 dir = anchorPos - p.Center;
            float len = dir.Length();
            if (len > 0.01f)
                dir /= len;
            else
                dir = new Vector2(p.direction != 0 ? p.direction : 1, -0.5f);

            float shootSpeed = Profile.HookShootSpeed > 4f ? Profile.HookShootSpeed : 13.5f;
            Projectile.NewProjectile(
                p.GetSource_Misc("GuildHook"),
                p.Center,
                dir * shootSpeed,
                Profile.HookProjType,
                0,
                0f,
                p.whoAmI);
        }

        private void MineTileAuthentically(Player p, int bx, int by)
        {
            HasAuthorizedDig = true;
            AuthorizedDigX = bx;
            AuthorizedDigY = by;

            if (Profile.PickSlot >= 0 && p.inventory != null && Profile.PickSlot < p.inventory.Length)
                p.selectedItem = Profile.PickSlot;

            p.direction = (bx * 16 + 8 >= p.Center.X) ? 1 : -1;
            pickActiveTicks = 18;

            if (pickSwingCooldown > 0)
                return;

            int useTime = Math.Max(1, Profile.PickUseTime);
            if (Profile.PickSlot >= 0 && p.inventory != null && Profile.PickSlot < p.inventory.Length)
            {
                Item bestPick = p.inventory[Profile.PickSlot];
                if (bestPick != null && !bestPick.IsAir && bestPick.pick > 0)
                    useTime = Math.Max(1, (int)Math.Round(bestPick.useTime * Math.Max(0.15f, p.pickSpeed)));
            }

            Tile before = Framing.GetTileSafely(bx, by);
            bool wasFalling = before.HasTile && GuildTileSafety.IsFallingTile(before.TileType);

            p.itemAnimation = useTime;
            p.itemAnimationMax = useTime;
            p.itemTime = useTime;
            int prevTx = Player.tileTargetX;
            int prevTy = Player.tileTargetY;
            try
            {
                Player.tileTargetX = bx;
                Player.tileTargetY = by;
                p.PickTile(bx, by, Profile.PickPower);
            }
            finally
            {
                Player.tileTargetX = prevTx;
                Player.tileTargetY = prevTy;
            }
            pickSwingCooldown = useTime;

            Tile after = Framing.GetTileSafely(bx, by);
            if (!after.HasTile)
            {
                TilesMined++;
                WorldMacroGraph.Instance?.MarkTileDirty(bx, by);
                if (wasFalling)
                {
                    // Allow cascading sand column above to settle into the 2x3 box cleanly
                    sandWaitTicks = 6;
                }
            }
        }

        private bool TryPlaceTileFromBag(Player p, int px, int py, int invSlot)
        {
            if (p.inventory == null || invSlot < 0 || invSlot >= p.inventory.Length)
                return false;
            Item it = p.inventory[invSlot];
            if (it == null || it.IsAir || it.stack <= 0 || it.createTile < 0)
                return false;
            if (!GuildTileSafety.CanSafelyPlaceTile(px, py, it.createTile, it.placeStyle, p))
                return false;

            if (WorldGen.PlaceTile(px, py, it.createTile, false, false, p.whoAmI, it.placeStyle))
            {
                WorldGen.SquareTileFrame(px, py, true);
                it.stack--;
                if (it.stack <= 0)
                    it.TurnToAir();
                p.itemAnimation = 10;
                p.itemAnimationMax = 10;
                AidsPlaced++;
                WorldMacroGraph.Instance?.MarkTileDirty(px, py);
                return true;
            }
            return false;
        }

        private bool TryExecutePylonTeleport(Player p, int srcX, int srcY, int dstX, int dstY, int pylonType)
        {
            if (FastBrainRoamAndRally.IsBossCombatActive() || NPC.AnyDanger(false, false))
                return false;

            // Read-only Pylon validation (NEVER calls Main.PylonSystem.HandleTeleportRequest!)
            if (Main.PylonSystem == null || Main.PylonSystem.Pylons == null)
                return false;

            bool srcValid = false;
            bool dstValid = false;
            Point16 srcPt = new Point16(srcX, srcY);
            Point16 dstPt = new Point16(dstX, dstY);

            var pylons = Main.PylonSystem.Pylons;
            for (int i = 0; i < pylons.Count; i++)
            {
                TeleportPylonInfo info = pylons[i];
                if (Math.Abs(info.PositionInTiles.X - srcX) <= 12 && Math.Abs(info.PositionInTiles.Y - srcY) <= 12)
                {
                    srcPt = info.PositionInTiles;
                    srcValid = TeleportPylonsSystem.DoesPositionHaveEnoughNPCs(2, srcPt);
                }
                if (Math.Abs(info.PositionInTiles.X - dstX) <= 12 && Math.Abs(info.PositionInTiles.Y - dstY) <= 12)
                {
                    dstPt = info.PositionInTiles;
                    pylonType = (int)info.TypeOfPylon;
                    dstValid = TeleportPylonsSystem.DoesPositionHaveEnoughNPCs(2, dstPt);
                }
            }

            if (!srcValid || !dstValid)
            {
                if (!dstValid)
                    WorldMacroGraph.Instance?.RecordPylonRefusal(dstX, dstY);
                return false;
            }

            Vector2 dest = GuildWormholeSystem.FindSafeTileTeleportPos(dstPt.X, dstPt.Y, p.height);
            if (p.mount != null && p.mount.Active)
                p.mount.Dismount(p);
            p.RemoveAllGrapplingHooks();

            p.Teleport(dest, TeleportationStyleID.TeleportationPylon, pylonType);
            p.velocity = Vector2.Zero;
            p.fallStart = (int)(p.position.Y / 16f);
            p.fallStart2 = p.fallStart;
            p.gfxOffY = 0f;
            SoundEngine.PlaySound(SoundID.Item6, dest);
            PylonHops++;
            ResetStuckState();
            return true;
        }

        private void BeginRecallChannel(byte itemKind, bool fromTier4)
        {
            recallItemKind = itemKind;
            recallFromTier4 = fromTier4;
            recallChannelTotal = (itemKind == 1) ? 30 : 40;
            recallChannelTicks = recallChannelTotal;
            Status = NavStatus.Recalling;
            CurrentAction = MicroAction.TeleportItem;
            ClearControlFrame();
        }

        private void TickRecallChannel(Player p, int nowTick)
        {
            BeginControlFrame(); // Hold still while channeling
            if (recallChannelTicks == recallChannelTotal)
                SoundEngine.PlaySound(SoundID.Item6, p.Center);

            if ((recallChannelTicks % 3) == 0)
            {
                for (int d = 0; d < 6; d++)
                {
                    Dust dust = Dust.NewDustDirect(p.position, p.width, p.height, DustID.MagicMirror, 0f, 0f, 120, default(Color), 1.25f);
                    dust.noGravity = true;
                    dust.velocity *= 1.6f;
                }
            }

            recallChannelTicks--;
            if (recallChannelTicks > 0)
                return;

            // Execute authentic Mirror / Recall Potion / Conch completion
            p.RemoveAllGrapplingHooks();
            if (p.mount != null && p.mount.Active)
                p.mount.Dismount(p);

            if (recallItemKind == 2 && Profile.HasMagicConch)
            {
                p.MagicConch();
                SoundEngine.PlaySound(SoundID.Item6, p.Center);
            }
            else if (recallItemKind == 3 && Profile.HasDemonConch)
            {
                p.DemonConch();
                SoundEngine.PlaySound(SoundID.Item6, p.Center);
            }
            else
            {
                // Consume 1 Recall Potion if using potion instead of permanent mirror
                if (recallItemKind == 1)
                    ConsumeOneRecallPotion(p);

                // NEVER call Player.Shellphone_Spawn() so spawn tiles are never broken!
                Vector2 safeSpawn = GuildWormholeSystem.FindSafeTileTeleportPos(Main.spawnTileX, Main.spawnTileY, p.height);
                p.Teleport(safeSpawn, TeleportationStyleID.RecallPotion, 0);
                p.velocity = Vector2.Zero;
                p.fallStart = (int)(p.position.Y / 16f);
                p.fallStart2 = p.fallStart;
                p.gfxOffY = 0f;
                SoundEngine.PlaySound(SoundID.Item6, safeSpawn);

                for (int d = 0; d < 20; d++)
                {
                    Dust dust = Dust.NewDustDirect(p.position, p.width, p.height, DustID.MagicMirror, 0f, 0f, 110, default(Color), 1.35f);
                    dust.noGravity = true;
                    dust.velocity *= 2.0f;
                }
            }

            MirrorRecalls++;
            ResetStepActionState();
            ResetStuckState();

            if (recallFromTier4)
            {
                // Blacklist unreachable node for 5 minutes (18000 ticks) and re-route cleanly from Spawn via Pylon network!
                if (MacroPathLength > 0 && MacroCursor < MacroPathLength)
                    AddMacroBlacklist(MacroPath[MacroCursor], nowTick + 18000);
                recallFromTier4 = false;
                MacroPathLength = 0;
                MacroCursor = 0;
                MicroPathLength = 0;
                MicroCursor = 0;
                NeedsMacroPlan = true;
                Status = NavStatus.PlanningMacro;
            }
            else
            {
                MicroPathLength = 0;
                MicroCursor = 0;
                NeedsMicroPlan = true;
                Status = NavStatus.PlanningMicro;
            }
        }

        // === 4-Tier Progressive Non-Ghosting Stuck Ladder ===

        private void UpdateStuckLadder(Player p, int curFootTx, int curFootTy, int nowTick)
        {
            // 1. Displacement stall (45t)
            if (stallOrigin == Vector2.Zero || Vector2.DistanceSquared(p.Center, stallOrigin) > 20f * 20f)
            {
                stallOrigin = p.Center;
                stallTicks = 0;
            }
            else
            {
                stallTicks++;
            }

            // 2. Oscillation box (120t inside 64x64px)
            if (oscTicks == 0)
            {
                oscMinX = oscMaxX = p.Center.X;
                oscMinY = oscMaxY = p.Center.Y;
                oscTicks = 1;
            }
            else
            {
                if (p.Center.X < oscMinX) oscMinX = p.Center.X;
                if (p.Center.X > oscMaxX) oscMaxX = p.Center.X;
                if (p.Center.Y < oscMinY) oscMinY = p.Center.Y;
                if (p.Center.Y > oscMaxY) oscMaxY = p.Center.Y;

                if ((oscMaxX - oscMinX) <= 64f && (oscMaxY - oscMinY) <= 64f)
                    oscTicks++;
                else
                    oscTicks = 0;
            }

            // 3. Macro non-progress (180t)
            float curGoalDist = Vector2.Distance(p.Center, TargetWorld);
            if (curGoalDist < bestMacroDist - 48f)
            {
                bestMacroDist = curGoalDist;
                macroProgressTicks = 0;
            }
            else
            {
                macroProgressTicks++;
            }

            int score = stallTicks;
            if (oscTicks >= 120 && oscTicks > score) score = oscTicks;
            if (macroProgressTicks >= 180 && macroProgressTicks > score) score = macroProgressTicks;

            // v5.2.0 SKY-ISLAND BOUNCE GUARD: if trying to climb >45 tiles straight up into open sky with finite Pre-HM wings,
            // stop bouncing in place so FastBrainRoamAndRally immediately retargets a reachable destination!
            if (TargetTileY < (int)(Main.worldSurface * 0.56f) && !Profile.HasInfiniteFlight &&
                curFootTy - TargetTileY > 45 &&
                !(GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(SlotIndex)) &&
                !(GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(SlotIndex)))
            {
                Status = NavStatus.Unreachable;
                ClearControlFrame();
                return;
            }

            if (score < 45)
            {
                if (StuckTier > 0 && stallTicks == 0 && oscTicks < 40)
                {
                    StuckTier = 0;
                    if (Status == NavStatus.StuckRecovering)
                        Status = NavStatus.Moving;
                }
                return;
            }

            Status = NavStatus.StuckRecovering;

            if (score < 120)
            {
                StuckTier = 1;
                RunTier1Recovery(p, curFootTx, curFootTy, nowTick);
            }
            else if (score < 270)
            {
                StuckTier = 2;
                RunTier2Recovery(p, curFootTx, curFootTy, nowTick);
            }
            else if (score < 510)
            {
                StuckTier = 3;
                RunTier3Recovery(p, curFootTx, curFootTy, nowTick);
            }
            else
            {
                StuckTier = 4;
                BeginTier4Recovery(p, curFootTx, curFootTy, nowTick);
            }
        }

        private void RunTier1Recovery(Player p, int curFootTx, int curFootTy, int nowTick)
        {
            if (tier1ActionCooldown > 0)
                return;
            tier1ActionCooldown = 18;

            // Auto-dismount
            if (p.mount != null && p.mount.Active)
                p.mount.Dismount(p);

            // Clear adjacent Cobweb / Thorns
            if (Profile.PickPower > 0)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    for (int dy = -3; dy <= 1; dy++)
                    {
                        int tx = curFootTx + dx;
                        int ty = curFootTy + dy;
                        Tile t = Framing.GetTileSafely(tx, ty);
                        if (t.HasTile && GuildTileSafety.IsExplicitlyClearableHazard(t.TileType) &&
                            GuildTileSafety.CanSafelyMineTile(tx, ty, p, Profile.PickPower))
                        {
                            MineTileAuthentically(p, tx, ty);
                            return;
                        }
                    }
                }
            }

            // Open any nearby closed Doors/Trapdoors/Gates
            int goalDir = TargetWorld.X >= p.Center.X ? 1 : -1;
            if (TryOpenNearbyBlockingDoor(p, curFootTx, curFootTy, goalDir, nowTick))
                return;

            // Overhang back-step + jump past lip
            overhangBackstepDir = -goalDir;
            overhangBackstepTicks = 18;
        }

        private void TickOverhangBackstep(Player p)
        {
            BeginControlFrame();
            overhangBackstepTicks--;
            if (overhangBackstepTicks > 9)
            {
                if (overhangBackstepDir < 0) WantLeft = true;
                else WantRight = true;
            }
            else
            {
                if (overhangBackstepDir < 0) WantRight = true;
                else WantLeft = true;
                WantJump = !jumpHeldLastTick || p.velocity.Y < 0f || p.wingTime > 0f;
            }
        }

        private void RunTier2Recovery(Player p, int curFootTx, int curFootTy, int nowTick)
        {
            if (tier2ActionCooldown > 0)
                return;
            tier2ActionCooldown = 36;

            // v5.0.3 TerraBlind Async TrapEscape: fire off-thread coarse-state A* immediately when trapped in U-pit / cavern overhang!
            if (!trapEscape.IsSearching && !trapEscape.HasCompletedResult)
            {
                trapEscape.BeginEscapeAsync(curFootTx, curFootTy, TargetTileX, TargetTileY, Profile);
            }

            int goalDir = TargetWorld.X >= p.Center.X ? 1 : -1;
            bool needUp = TargetWorld.Y < p.Bottom.Y - 24f;

            // 1. Try real Grappling Hook to a clear solid anchor in goal direction
            if (Profile.HookProjType > 0 && Profile.HookReachTiles >= 6f && hookCooldown <= 0)
            {
                if (TryFindClearGrappleAnchor(p, curFootTx, curFootTy, goalDir, needUp, out Vector2 anchor))
                {
                    LaunchRealGrappleHook(p, anchor);
                    hookCooldown = 40;
                    return;
                }
            }

            // 2. Place 1-3 safe real Platforms / Rope / Stone bridge blocks (STRICTLY underground — ZERO surface clutter!)
            bool inSurfaceZone = curFootTy <= (int)Main.worldSurface + 16;
            if (!inSurfaceZone && Profile.AllowTerrainEdit && !FastBrainRoamAndRally.IsBossCombatActive())
            {
                if (needUp)
                {
                    int ropeSlot = WorldHazardOracle.FindRopeSlot(p);
                    if (ropeSlot >= 0)
                    {
                        int placed = 0;
                        for (int dy = 1; dy <= 3; dy++)
                        {
                            if (TryPlaceTileFromBag(p, curFootTx, curFootTy - dy, ropeSlot))
                                placed++;
                        }
                        if (placed > 0)
                            return;
                    }

                    int platSlot = WorldHazardOracle.FindPlatformSlot(p);
                    if (platSlot >= 0)
                    {
                        if (TryPlaceTileFromBag(p, curFootTx + goalDir, curFootTy - 2, platSlot) ||
                            TryPlaceTileFromBag(p, curFootTx, curFootTy - 2, platSlot))
                            return;
                    }
                }
                else
                {
                    bool overLava = IsLavaOrShimmerBelow(curFootTx + goalDir, curFootTy, 6);
                    int slot = overLava ? WorldHazardOracle.FindBestBlockSlot(p, true) : WorldHazardOracle.FindPlatformSlot(p);
                    if (slot < 0)
                        slot = WorldHazardOracle.FindBestBlockSlot(p, overLava);
                    if (slot >= 0)
                    {
                        int placed = 0;
                        for (int stepX = 1; stepX <= 2; stepX++)
                        {
                            if (TryPlaceTileFromBag(p, curFootTx + goalDir * stepX, curFootTy + 1, slot))
                                placed++;
                        }
                        if (placed > 0)
                            return;
                    }
                }
            }

            // 3. Wing / extra-jump burst
            BeginControlFrame();
            if (goalDir < 0) WantLeft = true;
            else WantRight = true;
            WantJump = !jumpHeldLastTick;
            WantReleaseJump = jumpHeldLastTick;
        }

        private void RunTier3Recovery(Player p, int curFootTx, int curFootTy, int nowTick)
        {
            if (tier3ActionCooldown > 0)
                return;

            int goalDir = TargetWorld.X >= p.Center.X ? 1 : -1;

            // Validate & real-pickaxe mine surgical 2x3 escape notch (STRICTLY underground — ZERO surface holes!)
            bool inSurfaceZone = curFootTy <= (int)Main.worldSurface + 16;
            if (!inSurfaceZone && Profile.AllowTerrainEdit && Profile.PickPower > 0 && !FastBrainRoamAndRally.IsBossCombatActive())
            {
                int notchBaseX = curFootTx + (goalDir > 0 ? 2 : -1);
                int notchBaseY = curFootTy;
                if (TargetWorld.Y < p.Bottom.Y - 48f) notchBaseY = curFootTy - 1;
                else if (TargetWorld.Y > p.Bottom.Y + 48f) notchBaseY = curFootTy + 1;

                if (TryFindNextDigTileInFootprint(notchBaseX, notchBaseY, 0, 0, out int bx, out int by) &&
                    GuildTileSafety.CanSafelyMineTile(bx, by, p, Profile.PickPower))
                {
                    MineTileAuthentically(p, bx, by);
                    return;
                }
            }

            tier3ActionCooldown = 60;
            // Blacklist failed edge & request fresh Micro + Macro replan
            if (MicroPathLength > 0 && MicroCursor < MicroPathLength)
            {
                MicroStep curStep = MicroPath[MicroCursor];
                AddEdgeBlacklist(MicroPathfinder.PackBlacklistEdge(curStep.TargetX, curStep.TargetY, curStep.Action), nowTick + 3600);
            }
            MicroPathLength = 0;
            MicroCursor = 0;
            NeedsMicroPlan = true;
            if (macroReplanCooldown <= 0)
                NeedsMacroPlan = true;
        }

        private void BeginTier4Recovery(Player p, int curFootTx, int curFootTy, int nowTick)
        {
            // NEVER use Rod of Discord in Abyss! Only authentic Pylon or Magic Mirror / Recall Potion!
            bool emergencyHazard = CheckEmergencyRecallNeeded(p, curFootTx, curFootTy);

            // 1. If standing near an active valid Pylon and not in danger, jump via Pylon toward target (or Spawn)!
            if (!FastBrainRoamAndRally.IsBossCombatActive() && !NPC.AnyDanger(false, false) &&
                TryFindMatchingActivePylon(curFootTx, curFootTy, 24, out ActivePylonNode srcPylon))
            {
                // Prefer hopping straight to the active Pylon closest to our destination!
                ActivePylonNode destPylon = default(ActivePylonNode);
                bool hasDest = TryFindMatchingActivePylon(TargetTileX, TargetTileY, 3000, out destPylon) &&
                               (destPylon.TileX != srcPylon.TileX || destPylon.TileY != srcPylon.TileY);
                if (!hasDest)
                {
                    hasDest = TryFindMatchingActivePylon(Main.spawnTileX, Main.spawnTileY, 300, out destPylon) &&
                              (destPylon.TileX != srcPylon.TileX || destPylon.TileY != srcPylon.TileY);
                }

                if (hasDest && TryExecutePylonTeleport(p, srcPylon.TileX, srcPylon.TileY, destPylon.TileX, destPylon.TileY, destPylon.PylonTypeInt))
                {
                    if (MacroPathLength > 0 && MacroCursor < MacroPathLength)
                        AddMacroBlacklist(MacroPath[MacroCursor], nowTick + 18000);
                    MacroPathLength = 0;
                    MicroPathLength = 0;
                    NeedsMacroPlan = true;
                    Status = NavStatus.PlanningMacro;
                    return;
                }
            }

            // v5.0.2 FIX: NEVER waste a Mirror Recall when already at Spawn (<110t), near destination (<90t),
            // or actively building at a site (kills Asuna/Eugeo 13x Spawn recall loops & mid-build recalls!).
            if (!emergencyHazard)
            {
                float distToSpawnTiles = Vector2.Distance(p.Center, new Vector2(Main.spawnTileX * 16f, Main.spawnTileY * 16f)) / 16f;
                float distToGoalTiles = Vector2.Distance(p.Center, TargetWorld) / 16f;
                bool nearBuildSite = distToGoalTiles < 95f &&
                                     GuildArchitectSystem.Instance != null &&
                                     GuildArchitectSystem.Instance.IsMemberBuilding(SlotIndex);

                if (distToSpawnTiles < 110f || distToGoalTiles < 85f || nearBuildSite)
                {
                    if (MicroPathLength > 0 && MicroCursor < MicroPathLength)
                    {
                        MicroStep curStep = MicroPath[MicroCursor];
                        AddEdgeBlacklist(MicroPathfinder.PackBlacklistEdge(curStep.TargetX, curStep.TargetY, curStep.Action), nowTick + 3600);
                    }
                    if (MacroPathLength > 0 && MacroCursor < MacroPathLength)
                        AddMacroBlacklist(MacroPath[MacroCursor], nowTick + 3600);

                    ResetStuckState();
                    MicroPathLength = 0;
                    MicroCursor = 0;
                    if (distToGoalTiles > 48f)
                    {
                        MacroPathLength = 0;
                        MacroCursor = 0;
                        NeedsMacroPlan = true;
                        Status = NavStatus.PlanningMacro;
                    }
                    else
                    {
                        NeedsMicroPlan = true;
                        Status = NavStatus.PlanningMicro;
                    }
                    // Give a crisp real jump + step away from wall/overhang
                    overhangBackstepDir = TargetWorld.X >= p.Center.X ? 1 : -1;
                    overhangBackstepTicks = 16;
                    return;
                }
            }

            // 2. Authentic Magic Mirror / Ice Mirror / Cell Phone / Shellphone / Recall Potion channel back to Spawn!
            byte kind = Profile.HasMirror ? (byte)0 : (Profile.HasRecallPotion ? (byte)1 : (byte)0);
            BeginRecallChannel(kind, true);
        }

        // === Helpers ===

        private bool CheckEmergencyRecallNeeded(Player p, int curFootTx, int curFootTy)
        {
            if (p.dead || !p.active)
                return false;

            // Drowning < 25% breath
            if (p.wet && !Profile.UnlimitedBreath && p.breathMax > 0 && p.breath < (int)(p.breathMax * 0.25f))
                return true;

            // Calamity Abyss crush (< 45% HP inside Abyss)
            if (WorldHazardOracle.IsAbyssWallOrTile(curFootTx, curFootTy) && p.statLife < (int)(p.statLifeMax2 * 0.45f))
                return true;

            // Lava trap without immunity
            if (p.lavaWet && !Profile.LavaImmune && p.lavaTime <= 10 && p.statLife < (int)(p.statLifeMax2 * 0.55f))
                return true;

            return false;
        }

        private static bool IsPlayerGrounded(Player p)
        {
            if (p == null || p.pulley || Math.Abs(p.velocity.Y) >= 0.05f)
                return false;
            int fy = Math.Clamp((int)((p.Bottom.Y + 2f) / 16f), 4, Main.maxTilesY - 5);
            int lx = Math.Clamp((int)((p.Left.X + 2f) / 16f), 4, Main.maxTilesX - 5);
            int rx = Math.Clamp((int)((p.Right.X - 2f) / 16f), 4, Main.maxTilesX - 5);
            return GuildTileSafety.IsStandableTile(lx, fy) || GuildTileSafety.IsStandableTile(rx, fy);
        }

        private static bool IsSolidBlockingAt(int tx, int ty)
        {
            return GuildTileSafety.IsSolidBlockingTile(Framing.GetTileSafely(tx, ty));
        }

        private static bool IsClosedDoorAt(int tx, int ty)
        {
            return GuildTileSafety.IsClosedDoorOrGate(Framing.GetTileSafely(tx, ty));
        }

        private void CheckAutoDismountTightHeadroom(Player p, int curFootTx, int curFootTy)
        {
            if (p.mount == null || !p.mount.Active)
                return;

            for (int dx = -1; dx <= 2; dx++)
            {
                for (int dy = 0; dy <= 4; dy++)
                {
                    if (IsSolidBlockingAt(curFootTx + dx, curFootTy - dy))
                    {
                        p.mount.Dismount(p);
                        return;
                    }
                }
            }
        }

        private bool TryOpenNearbyBlockingDoor(Player p, int curFootTx, int curFootTy, int moveDir, int nowTick)
        {
            int dir = moveDir != 0 ? moveDir : (p.direction != 0 ? p.direction : 1);
            for (int stepX = -1; stepX <= 3; stepX++)
            {
                int tx = curFootTx + dir * stepX;
                for (int dy = -2; dy <= 0; dy++)
                {
                    int ty = curFootTy + dy;
                    if (IsClosedDoorAt(tx, ty))
                    {
                        if (GuildTileSafety.TryOpenDoorOrGate(tx, ty, dir))
                        {
                            RecordOpenedHouseDoor(tx, ty, nowTick);
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private void RecordOpenedHouseDoor(int tx, int ty, int nowTick)
        {
            // Only track doors touching Main.wallHouse so we close them behind us at night!
            bool isHouse = false;
            for (int dx = -1; dx <= 1 && !isHouse; dx++)
            {
                for (int dy = -1; dy <= 1 && !isHouse; dy++)
                {
                    Tile t = Framing.GetTileSafely(tx + dx, ty + dy);
                    if (t.WallType > 0 && Main.wallHouse[t.WallType])
                        isHouse = true;
                }
            }
            if (!isHouse)
                return;

            for (int i = 0; i < openedDoorCount; i++)
            {
                if (Math.Abs(openedDoorX[i] - tx) <= 1 && Math.Abs(openedDoorY[i] - ty) <= 2)
                {
                    openedDoorTick[i] = nowTick;
                    return;
                }
            }

            int idx = openedDoorCount < MaxTrackedDoors ? openedDoorCount++ : 0;
            openedDoorX[idx] = tx;
            openedDoorY[idx] = ty;
            openedDoorTick[idx] = nowTick;
        }

        private void TickNightDoorCloser(Player p, int nowTick)
        {
            if (openedDoorCount <= 0)
                return;
            if (Main.dayTime)
            {
                openedDoorCount = 0;
                return;
            }

            for (int i = openedDoorCount - 1; i >= 0; i--)
            {
                int dx = openedDoorX[i];
                int dy = openedDoorY[i];
                int age = nowTick - openedDoorTick[i];
                if (age < 30)
                    continue;

                float dist = Vector2.Distance(p.Center, new Vector2(dx * 16f + 8f, dy * 16f + 8f));
                if (dist >= 56f || age > 300)
                {
                    TryCloseDoorOrGate(dx, dy);
                    // Remove by swap-with-last (zero GC)
                    int last = openedDoorCount - 1;
                    openedDoorX[i] = openedDoorX[last];
                    openedDoorY[i] = openedDoorY[last];
                    openedDoorTick[i] = openedDoorTick[last];
                    openedDoorCount = last;
                }
            }
        }

        private static void TryCloseDoorOrGate(int tx, int ty)
        {
            Tile t = Framing.GetTileSafely(tx, ty);
            if (!t.HasTile)
                return;
            if (t.TileType == TileID.OpenDoor)
                WorldGen.CloseDoor(tx, ty, false);
            else if (t.TileType == TileID.TrapdoorOpen)
                WorldGen.ShiftTrapdoor(tx, ty, true, 0);
            else if (t.TileType == TileID.TallGateOpen)
                WorldGen.ShiftTallGate(tx, ty, true, false);
        }

        private bool TryFindNextDigTileInFootprint(int footX, int footY, int auxX, int auxY, out int bx, out int by)
        {
            bx = 0;
            by = 0;

            // Check explicit aux tile first if solid
            if (auxX > 0 && auxY > 0 && IsSolidBlockingAt(auxX, auxY))
            {
                bx = auxX;
                by = auxY;
                return true;
            }

            // Scan top-down (handles cascading sand cleanly!)
            for (int dy = 2; dy >= 0; dy--)
            {
                int y = footY - dy;
                for (int dx = 0; dx <= 1; dx++)
                {
                    int x = footX + dx;
                    if (IsSolidBlockingAt(x, y))
                    {
                        bx = x;
                        by = y;
                        return true;
                    }
                }
            }
            return false;
        }

        private bool TryFindClearGrappleAnchor(Player p, int curFootTx, int curFootTy, int goalDir, bool needUp, out Vector2 anchorWorld)
        {
            anchorWorld = Vector2.Zero;
            int maxR = Math.Min(26, (int)Profile.HookReachTiles);
            for (int dist = 5; dist <= maxR; dist += 2)
            {
                int tx = curFootTx + goalDir * (needUp ? (dist / 2) : dist);
                int ty = curFootTy - (needUp ? dist : (dist / 2 + 2));
                if (tx < 48 || tx >= Main.maxTilesX - 48 || ty < 48 || ty >= Main.maxTilesY - 48)
                    continue;
                if (IsSolidBlockingAt(tx, ty))
                {
                    Vector2 candidate = new Vector2(tx * 16f + 8f, ty * 16f + 8f);
                    if (Collision.CanHitLine(p.Center, 4, 4, candidate, 4, 4))
                    {
                        anchorWorld = candidate;
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool TryFindMatchingActivePylon(int nearTx, int nearTy, int maxTiles, out ActivePylonNode best)
        {
            best = default(ActivePylonNode);
            WorldMacroGraph graph = WorldMacroGraph.Instance;
            if (graph == null || graph.ActivePylons == null || graph.ActivePylonCount <= 0)
                return false;

            int bestDist2 = maxTiles * maxTiles;
            bool found = false;
            int count = Math.Min(graph.ActivePylonCount, graph.ActivePylons.Length);
            for (int i = 0; i < count; i++)
            {
                ActivePylonNode n = graph.ActivePylons[i];
                if (!n.Valid)
                    continue;
                int dx = n.TileX - nearTx;
                int dy = n.TileY - nearTy;
                int d2 = dx * dx + dy * dy;
                if (d2 <= bestDist2)
                {
                    bestDist2 = d2;
                    best = n;
                    found = true;
                }
            }
            return found;
        }

        private static bool IsLavaOrShimmerBelow(int footTx, int footTy, int depth)
        {
            for (int dx = 0; dx <= 1; dx++)
            {
                int x = Math.Clamp(footTx + dx, 46, Main.maxTilesX - 47);
                for (int dy = 1; dy <= depth; dy++)
                {
                    int y = Math.Clamp(footTy + dy, 46, Main.maxTilesY - 47);
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.LiquidAmount > 24 && (t.LiquidType == LiquidID.Lava || t.LiquidType == LiquidID.Shimmer))
                        return true;
                    if (t.HasTile && !t.IsActuated && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                        break;
                }
            }
            return false;
        }

        private static bool HasActiveHookProjectile(int ownerWhoAmI)
        {
            for (int i = 0; i < Main.maxProjectiles; i++)
            {
                Projectile pr = Main.projectile[i];
                if (pr != null && pr.active && pr.owner == ownerWhoAmI && pr.aiStyle == ProjAIStyleID.Hook)
                    return true;
            }
            return false;
        }

        private static void ConsumeOneRecallPotion(Player p)
        {
            if (p == null || p.inventory == null)
                return;
            for (int i = 0; i < 58 && i < p.inventory.Length; i++)
            {
                Item it = p.inventory[i];
                if (it != null && !it.IsAir && it.type == ItemID.RecallPotion && it.stack > 0)
                {
                    it.stack--;
                    if (it.stack <= 0)
                        it.TurnToAir();
                    return;
                }
            }
        }

        private static bool HasNearbyHostile(Vector2 center, float radiusPx)
        {
            float r2 = radiusPx * radiusPx;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active || n.friendly || n.townNPC || n.CountsAsACritter || n.dontTakeDamage || n.lifeMax <= 5)
                    continue;
                if (Vector2.DistanceSquared(center, n.Center) <= r2)
                    return true;
            }
            return false;
        }

        private static bool IsSimpleMovementAction(MicroAction a)
        {
            return a == MicroAction.Walk || a == MicroAction.StepUp || a == MicroAction.Drop ||
                   a == MicroAction.Jump || a == MicroAction.DoubleJump || a == MicroAction.WingFly ||
                   a == MicroAction.Swim || a == MicroAction.ClimbRope;
        }

        private void AddEdgeBlacklist(uint key, int expireTick)
        {
            for (int i = 0; i < EdgeBlacklistCount; i++)
            {
                if (EdgeBlacklist[i] == key)
                {
                    edgeBlacklistExpiry[i] = expireTick;
                    return;
                }
            }
            int idx = EdgeBlacklistCount < MaxEdgeBlacklist ? EdgeBlacklistCount++ : 0;
            EdgeBlacklist[idx] = key;
            edgeBlacklistExpiry[idx] = expireTick;
        }

        private void AddMacroBlacklist(int nodeId, int expireTick)
        {
            for (int i = 0; i < MacroBlacklistCount; i++)
            {
                if (MacroBlacklist[i] == nodeId)
                {
                    macroBlacklistExpiry[i] = expireTick;
                    return;
                }
            }
            int idx = MacroBlacklistCount < MaxMacroBlacklist ? MacroBlacklistCount++ : 0;
            MacroBlacklist[idx] = nodeId;
            macroBlacklistExpiry[idx] = expireTick;
        }

        private void PruneBlacklists(int nowTick)
        {
            for (int i = EdgeBlacklistCount - 1; i >= 0; i--)
            {
                if (nowTick >= edgeBlacklistExpiry[i])
                {
                    int last = EdgeBlacklistCount - 1;
                    EdgeBlacklist[i] = EdgeBlacklist[last];
                    edgeBlacklistExpiry[i] = edgeBlacklistExpiry[last];
                    EdgeBlacklistCount = last;
                }
            }
            for (int i = MacroBlacklistCount - 1; i >= 0; i--)
            {
                if (nowTick >= macroBlacklistExpiry[i])
                {
                    int last = MacroBlacklistCount - 1;
                    MacroBlacklist[i] = MacroBlacklist[last];
                    macroBlacklistExpiry[i] = macroBlacklistExpiry[last];
                    MacroBlacklistCount = last;
                }
            }
        }
    }
}
