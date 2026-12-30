using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    public class GuildPathScheduler : ModSystem
    {
        public static GuildPathScheduler Instance { get; private set; }

        private const int MaxActiveCompanions = 12;
        private const int MacroBudgetPerTick = 120;
        private const int MicroBudgetPerTick = 64;
        private const double MacroWallClockBudgetMs = 0.45;
        private const double MicroWallClockBudgetMs = 0.55;
        private const int DirtyChunksNormalBudget = 1;
        private const int DirtyChunksWarmupBudget = 2;
        private const int WarmupDurationTicks = 240;

        // Zero-GC live millisecond profiler (exported into state.json perf block!)
        public static double AvgNavMsPerTick { get; private set; }
        public static double AvgMacroMsPerTick { get; private set; }
        public static double AvgMicroMsPerTick { get; private set; }
        public static double AvgExecMsPerTick { get; private set; }
        private static long profNavTicks;
        private static long profMacroTicks;
        private static long profMicroTicks;
        private static long profExecTicks;
        private static int profSampleCount;

        // Shared zero-GC pathfinder pools (3 concurrent Macro + 2 concurrent Micro kills Spawn PlanningMacro queues!)
        private readonly MacroPathfinder[] macroPool = new MacroPathfinder[]
        {
            new MacroPathfinder(),
            new MacroPathfinder(),
            new MacroPathfinder()
        };
        private readonly MicroPathfinder[] microPool = new MicroPathfinder[]
        {
            new MicroPathfinder(),
            new MicroPathfinder()
        };

        // Per-slot active navigation executors (max 12 companions)
        private readonly Dictionary<int, GuildPathExecutor> executors = new Dictionary<int, GuildPathExecutor>(16);
        private readonly List<int> slotSnapshot = new List<int>(16);
        private readonly bool[] tmateYieldCache = new bool[Main.maxPlayers];

        private int pylonRefreshCounter;
        private int worldWarmupTicks;
        private int macroRoundRobinCursor;
        private int microRoundRobinCursor;

        // === Reflection handles: Terramate (AICompanion.dll) ===
        private delegate void OrigTmatePreBodyUpdate(Player body, Player owner, object cp);

        private static MethodInfo tmateBrainOfMethod;
        private static MethodInfo tmateWhoOfSlotMethod;
        private static FieldInfo tmateBrainBodyField;
        private static FieldInfo tmateBrainModeField;
        private static PropertyInfo tmateBrainInDangerProp;
        private static PropertyInfo tmateBrainBreathingProp;
        private static PropertyInfo tmateBrainHoldingBossProp;
        private static FieldInfo tmateBrainPerField;
        private static FieldInfo tmatePerBossPresentField;
        private static FieldInfo tmateBossesField;
        private static FieldInfo tmatePerFirstField;
        private static FieldInfo tmatePerSecondField;
        private static PropertyInfo tmateBossCtrlActiveProp;

        // === Reflection handles: Phantoms (MoreAIPlayer.dll) ===
        private delegate NPC OrigPhantomSelectTarget(object brain, Player me, Player owner, object data, object profile, float huntRadius);

        private static MethodInfo moreGetBySlotMethod;
        private static PropertyInfo moreInstEntityProp;
        private static PropertyInfo moreInstSlotProp;
        private static PropertyInfo moreInstBrainProp;
        private static FieldInfo moreCombatLeashActiveField;
        private static PropertyInfo moreAttackStateProp;
        private static PropertyInfo moreAvoidanceRiskProp;
        private static PropertyInfo moreVisibleThreatsProp;

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            CancelAllSearches();
            executors.Clear();
            slotSnapshot.Clear();
            Array.Clear(tmateYieldCache, 0, tmateYieldCache.Length);
            Instance = null;
        }

        public override void OnWorldLoad()
        {
            ResetWorldRuntime();
        }

        public override void OnWorldUnload()
        {
            ResetWorldRuntime();
        }

        private void ResetWorldRuntime()
        {
            CancelAllSearches();
            executors.Clear();
            slotSnapshot.Clear();
            Array.Clear(tmateYieldCache, 0, tmateYieldCache.Length);
            pylonRefreshCounter = 60;
            worldWarmupTicks = 0;
            macroRoundRobinCursor = 0;
            microRoundRobinCursor = 0;
        }

        public override void PostSetupContent()
        {
            if (Main.dedServ)
                return;

            InstallTerramateHooks();
            InstallMoreAIPlayerHooks();
        }

        // === Public Static API ===

        public static void RequestMoveTo(GuildMember m, Vector2 worldTarget, string missionTag, bool tightArrival = false)
        {
            if (Main.dedServ || Main.netMode != 0 || Instance == null || m == null)
                return;
            int slot = m.SlotIndex;
            if (slot < 0 || slot >= Main.maxPlayers || slot == Main.myPlayer)
                return;

            GuildPathExecutor exec;
            if (!Instance.executors.TryGetValue(slot, out exec))
            {
                if (Instance.executors.Count >= MaxActiveCompanions)
                    Instance.PruneInactiveExecutors();
                if (Instance.executors.Count >= MaxActiveCompanions)
                    return;

                exec = new GuildPathExecutor(slot);
                Instance.executors[slot] = exec;
            }

            exec.SetTarget(m, worldTarget, missionTag, tightArrival);
        }

        public static void ClearTarget(int slotIndex)
        {
            if (Instance == null || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return;

            if (Instance.executors.TryGetValue(slotIndex, out GuildPathExecutor exec))
                exec.Clear();

            for (int i = 0; i < Instance.macroPool.Length; i++)
            {
                if (Instance.macroPool[i].IsBusy && Instance.macroPool[i].ActiveOwnerSlot == slotIndex)
                    Instance.macroPool[i].Cancel();
            }

            for (int i = 0; i < Instance.microPool.Length; i++)
            {
                if (Instance.microPool[i].IsBusy && Instance.microPool[i].ActiveOwnerSlot == slotIndex)
                    Instance.microPool[i].Cancel();
            }

            Instance.tmateYieldCache[slotIndex] = false;
        }

        public static bool IsNavActive(int slotIndex)
        {
            if (Instance == null || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return false;
            if (!Instance.executors.TryGetValue(slotIndex, out GuildPathExecutor exec))
                return false;
            return exec.Status != NavStatus.Idle && exec.Status != NavStatus.Arrived;
        }

        public static bool IsArrived(int slotIndex)
        {
            if (Instance == null || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return false;
            if (!Instance.executors.TryGetValue(slotIndex, out GuildPathExecutor exec))
                return false;
            return exec.Status == NavStatus.Arrived;
        }

        public static NavStatus GetStatus(int slotIndex)
        {
            if (Instance == null || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return NavStatus.Idle;
            if (!Instance.executors.TryGetValue(slotIndex, out GuildPathExecutor exec))
                return NavStatus.Idle;
            return exec.Status;
        }

        public static NavTelemetrySnapshot GetTelemetry(int slotIndex)
        {
            if (Instance != null && slotIndex >= 0 && slotIndex < Main.maxPlayers &&
                Instance.executors.TryGetValue(slotIndex, out GuildPathExecutor exec))
            {
                return exec.BuildTelemetry();
            }

            return new NavTelemetrySnapshot
            {
                MemberName = "",
                SlotIndex = slotIndex,
                Status = NavStatus.Idle,
                CurrentAction = MicroAction.Walk
            };
        }

        public static bool ShouldSuppressCompanionNativeNav(int slotIndex)
        {
            if (Main.netMode != 0 || Instance == null || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            if (!Instance.executors.TryGetValue(slotIndex, out GuildPathExecutor exec))
                return false;
            if (exec.Status == NavStatus.Idle || exec.Status == NavStatus.Arrived)
                return false;
            if (exec.YieldedToCombat)
                return false;
            if (Instance.tmateYieldCache[slotIndex])
                return false;
            if (IsPhantomYieldingToCombat(slotIndex))
                return false;
            return true;
        }

        public static bool IsAuthorizedDigTarget(int slotIndex, int tx, int ty)
        {
            if (Main.netMode != 0 || Instance == null || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            if (!Instance.executors.TryGetValue(slotIndex, out GuildPathExecutor exec))
                return false;
            if (!exec.HasAuthorizedDig || exec.YieldedToCombat)
                return false;
            return exec.AuthorizedDigX == tx && exec.AuthorizedDigY == ty;
        }

        public static void ApplyPhysicsControlsInRunSpeeds(Player player)
        {
            if (Main.netMode != 0 || Main.dedServ || Instance == null || player == null)
                return;
            int slot = player.whoAmI;
            if (slot < 0 || slot >= Main.maxPlayers || slot == Main.myPlayer)
                return;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return;

            if (!Instance.executors.TryGetValue(slot, out GuildPathExecutor exec))
                return;
            if (exec.Status == NavStatus.Idle || exec.Status == NavStatus.Arrived)
                return;

            // Instant live combat/dodge yield check right before injecting physics controls!
            bool combatYield = Instance.tmateYieldCache[slot] || IsPhantomYieldingToCombat(slot);
            if (combatYield)
            {
                exec.YieldedToCombat = true;
                return;
            }

            exec.InjectControlsInRunSpeeds(player);
        }

        // === Per-Tick Scheduler & Hard CPU Budget ===

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            try
            {
                WorldMacroGraph graph = WorldMacroGraph.Instance;

                // Boss combat guard: immediately pause all nav, digging, placing & active searches!
                if (FastBrainRoamAndRally.IsBossCombatActive())
                {
                    CancelAllSearches();
                    SnapshotActiveSlots();
                    for (int i = 0; i < slotSnapshot.Count; i++)
                    {
                        int sl = slotSnapshot[i];
                        if (executors.TryGetValue(sl, out GuildPathExecutor ex))
                        {
                            Player body = (sl >= 0 && sl < Main.maxPlayers) ? Main.player[sl] : null;
                            ex.PauseForBossCombat(body);
                        }
                    }
                    return;
                }

                // Refresh Pylon cache every 60 ticks (used by BOTH FastGhost Pylon Hops and HPA*/Dijkstra!)
                if (graph != null)
                {
                    if (++pylonRefreshCounter >= 60)
                    {
                        pylonRefreshCounter = 0;
                        graph.RefreshPylonCache();
                    }
                }

                var cfg = GuildAIConfig.Instance;
                bool useDijkstra = cfg != null && cfg.EnableDijkstraTraversal && !cfg.AllowLegacyGhostTraversal;
                if (!useDijkstra)
                {
                    if (executors.Count > 0)
                    {
                        CancelAllSearches();
                        executors.Clear();
                    }
                    AvgNavMsPerTick = 0.0;
                    AvgMacroMsPerTick = 0.0;
                    AvgMicroMsPerTick = 0.0;
                    AvgExecMsPerTick = 0.0;
                    return;
                }

                if (graph != null)
                {
                    // Hard CPU budget: max 2 dirty chunks (4 warmup chunks during initial warmup)
                    int warmupBudget = (worldWarmupTicks < WarmupDurationTicks) ? DirtyChunksWarmupBudget : 0;
                    graph.ProcessDirtyQueue(DirtyChunksNormalBudget, warmupBudget);
                }

                worldWarmupTicks++;
                int nowTick = (int)(Main.GameUpdateCount & 0x7FFFFFFF);

                long tStart = Stopwatch.GetTimestamp();
                // Tick all active GuildPathExecutors
                SnapshotActiveSlots();
                for (int i = 0; i < slotSnapshot.Count; i++)
                {
                    int sl = slotSnapshot[i];
                    if (!executors.TryGetValue(sl, out GuildPathExecutor exec))
                        continue;

                    Player body = (sl >= 0 && sl < Main.maxPlayers) ? Main.player[sl] : null;
                    if (body == null || !body.active || body.dead)
                    {
                        exec.ClearControlFrame();
                        tmateYieldCache[sl] = false;
                        continue;
                    }

                    bool externalYield = tmateYieldCache[sl] || IsPhantomYieldingToCombat(sl);
                    exec.UpdateTick(body, nowTick, externalYield);
                }
                long tAfterExec = Stopwatch.GetTimestamp();

                // Step shared MacroPathfinder
                StepMacroPool(nowTick);
                long tAfterMacro = Stopwatch.GetTimestamp();

                // Step 2 pooled MicroPathfinders
                StepMicroPool(nowTick);
                long tEnd = Stopwatch.GetTimestamp();

                // Push live Dijkstra + MPC visualization snapshots ONLY when [Paths] toggle is ON (zero cost when OFF!)
                if (GuildPathVisualizer.Enabled)
                {
                    GuildPathVisualizer.ClearFrameSnapshots();
                    for (int i = 0; i < slotSnapshot.Count; i++)
                    {
                        int sl = slotSnapshot[i];
                        if (!executors.TryGetValue(sl, out GuildPathExecutor ex))
                            continue;
                        if (ex.Status == NavStatus.Idle)
                            continue;
                        GuildPathVisualizer.SubmitPathSnapshot(
                            sl,
                            ex.MemberName,
                            ex.Status,
                            ex.StuckTier,
                            ex.IsEscapeAsyncActive,
                            ex.TargetTileX,
                            ex.TargetTileY,
                            ex.MicroPath,
                            ex.MicroCursor,
                            ex.MicroPathLength,
                            ex.MacroPortalX,
                            ex.MacroPortalY,
                            ex.MacroCursor,
                            ex.MacroPathLength,
                            ex.MpcTrail,
                            ex.MpcTrailLen);
                    }
                }

                profExecTicks += (tAfterExec - tStart);
                profMacroTicks += (tAfterMacro - tAfterExec);
                profMicroTicks += (tEnd - tAfterMacro);
                profNavTicks += (tEnd - tStart);
                if (++profSampleCount >= 60)
                {
                    double inv = 1000.0 / (Stopwatch.Frequency * profSampleCount);
                    AvgExecMsPerTick = Math.Round(profExecTicks * inv, 3);
                    AvgMacroMsPerTick = Math.Round(profMacroTicks * inv, 3);
                    AvgMicroMsPerTick = Math.Round(profMicroTicks * inv, 3);
                    AvgNavMsPerTick = Math.Round(profNavTicks * inv, 3);
                    profExecTicks = 0;
                    profMacroTicks = 0;
                    profMicroTicks = 0;
                    profNavTicks = 0;
                    profSampleCount = 0;
                }
            }
            catch { }
        }

        private void StepMacroPool(int nowTick)
        {
            WorldMacroGraph graph = WorldMacroGraph.Instance;
            if (graph == null)
                return;

            // Cancel orphaned searches if owner went idle/dead
            for (int pIdx = 0; pIdx < macroPool.Length; pIdx++)
            {
                MacroPathfinder mp = macroPool[pIdx];
                if (!mp.IsBusy)
                    continue;
                int owner = mp.ActiveOwnerSlot;
                if (!executors.TryGetValue(owner, out GuildPathExecutor ownerExec) ||
                    ownerExec.Status == NavStatus.Idle || ownerExec.Status == NavStatus.Arrived)
                {
                    mp.Cancel();
                }
            }

            // Assign idle pooled macro searchers to waiting executors round-robin
            if (slotSnapshot.Count > 0)
            {
                int count = slotSnapshot.Count;
                for (int pIdx = 0; pIdx < macroPool.Length; pIdx++)
                {
                    MacroPathfinder mp = macroPool[pIdx];
                    if (mp.IsBusy)
                        continue;

                    for (int k = 0; k < count; k++)
                    {
                        int idx = (macroRoundRobinCursor + k) % count;
                        int sl = slotSnapshot[idx];
                        if (IsSlotInMacroPool(sl))
                            continue;
                        if (!executors.TryGetValue(sl, out GuildPathExecutor exec))
                            continue;
                        if (!exec.NeedsMacroPlan || exec.YieldedToCombat || exec.Status == NavStatus.Idle || exec.Status == NavStatus.Arrived)
                            continue;

                        Player body = Main.player[sl];
                        if (body == null || !body.active || body.dead)
                            continue;

                        int startTx = Math.Clamp((int)((body.Center.X - 8f) / 16f), 46, Main.maxTilesX - 47);
                        int startTy = Math.Clamp((int)((body.Bottom.Y - 2f) / 16f), 46, Main.maxTilesY - 47);
                        bool allowPylons = !FastBrainRoamAndRally.IsBossCombatActive() && !NPC.AnyDanger(false, false);

                        mp.BeginSearch(
                            sl,
                            startTx,
                            startTy,
                            exec.TargetTileX,
                            exec.TargetTileY,
                            ref exec.Profile,
                            allowPylons,
                            exec.MacroBlacklist,
                            exec.MacroBlacklistCount);

                        // v5.2.0 FIX: If BeginSearch aborted immediately (startNode < 0 or goalNode < 0),
                        // notify exec.OnMacroUnreachable() instead of leaving Eugeo/Argo frozen in PlanningMacro forever!
                        if (!mp.IsBusy)
                            exec.OnMacroUnreachable();

                        macroRoundRobinCursor = (idx + 1) % count;
                        break;
                    }
                }
            }

            int busyCount = 0;
            for (int pIdx = 0; pIdx < macroPool.Length; pIdx++)
            {
                if (macroPool[pIdx].IsBusy)
                    busyCount++;
            }
            if (busyCount == 0)
                return;

            long macroDeadline = Stopwatch.GetTimestamp() + (long)(MacroWallClockBudgetMs * Stopwatch.Frequency / 1000.0);
            int perBudget = Math.Max(24, MacroBudgetPerTick / busyCount);
            for (int pIdx = 0; pIdx < macroPool.Length; pIdx++)
            {
                if (pIdx > 0 && Stopwatch.GetTimestamp() >= macroDeadline)
                    break;
                MacroPathfinder mp = macroPool[pIdx];
                if (!mp.IsBusy)
                    continue;

                int owner = mp.ActiveOwnerSlot;
                MacroSearchStatus st = mp.Step(perBudget);
                if (st == MacroSearchStatus.Found)
                {
                    if (executors.TryGetValue(owner, out GuildPathExecutor exec))
                    {
                        int len = mp.ExtractPath(
                            exec.MacroPath,
                            exec.MacroPortalX,
                            exec.MacroPortalY,
                            GuildPathExecutor.MaxMacroPath);
                        exec.OnMacroPathReady(
                            len,
                            mp.UsedStartTeleportItem,
                            mp.StartTeleportItemKind);
                    }
                }
                else if (st == MacroSearchStatus.Unreachable)
                {
                    if (executors.TryGetValue(owner, out GuildPathExecutor exec))
                        exec.OnMacroUnreachable();
                }
            }
        }

        private bool IsSlotInMacroPool(int slotIndex)
        {
            for (int i = 0; i < macroPool.Length; i++)
            {
                if (macroPool[i].IsBusy && macroPool[i].ActiveOwnerSlot == slotIndex)
                    return true;
            }
            return false;
        }

        private void StepMicroPool(int nowTick)
        {
            WorldMacroGraph graph = WorldMacroGraph.Instance;

            // Cancel orphaned micro searches
            for (int pIdx = 0; pIdx < microPool.Length; pIdx++)
            {
                MicroPathfinder mp = microPool[pIdx];
                if (!mp.IsBusy)
                    continue;
                int owner = mp.ActiveOwnerSlot;
                if (!executors.TryGetValue(owner, out GuildPathExecutor ex) ||
                    ex.Status == NavStatus.Idle || ex.Status == NavStatus.Arrived)
                {
                    mp.Cancel();
                }
            }

            // Assign idle pooled micro searchers to waiting executors round-robin
            if (slotSnapshot.Count > 0)
            {
                int count = slotSnapshot.Count;
                for (int pIdx = 0; pIdx < microPool.Length; pIdx++)
                {
                    MicroPathfinder mp = microPool[pIdx];
                    if (mp.IsBusy)
                        continue;

                    for (int k = 0; k < count; k++)
                    {
                        int idx = (microRoundRobinCursor + k) % count;
                        int sl = slotSnapshot[idx];
                        if (IsSlotInMicroPool(sl))
                            continue;
                        if (!executors.TryGetValue(sl, out GuildPathExecutor exec))
                            continue;
                        if (!exec.NeedsMicroPlan || exec.YieldedToCombat || exec.Status == NavStatus.Idle || exec.Status == NavStatus.Arrived)
                            continue;

                        Player body = Main.player[sl];
                        if (body == null || !body.active || body.dead)
                            continue;

                        int startTx = Math.Clamp((int)((body.Center.X - 8f) / 16f), 46, Main.maxTilesX - 47);
                        int startTy = Math.Clamp((int)((body.Bottom.Y - 2f) / 16f), 46, Main.maxTilesY - 47);
                        int goalTx = exec.PendingMicroGoalX > 0 ? exec.PendingMicroGoalX : exec.TargetTileX;
                        int goalTy = exec.PendingMicroGoalY > 0 ? exec.PendingMicroGoalY : exec.TargetTileY;

                        bool exactGoal = exec.TightArrival &&
                                         Math.Abs(goalTx - exec.TargetTileX) <= 3 &&
                                         Math.Abs(goalTy - exec.TargetTileY) <= 3;

                        mp.BeginSearch(
                            sl,
                            startTx,
                            startTy,
                            goalTx,
                            goalTy,
                            ref exec.Profile,
                            exec.EdgeBlacklist,
                            exec.EdgeBlacklistCount,
                            exactGoal);

                        microRoundRobinCursor = (idx + 1) % count;
                        break;
                    }
                }
            }

            // Enforce hard combined wall-clock deadline (0.55 ms/tick) + expansion cap for locked 60 TPS!
            int busyCount = 0;
            for (int pIdx = 0; pIdx < microPool.Length; pIdx++)
            {
                if (microPool[pIdx].IsBusy)
                    busyCount++;
            }
            if (busyCount == 0)
                return;

            long microDeadline = Stopwatch.GetTimestamp() + (long)(MicroWallClockBudgetMs * Stopwatch.Frequency / 1000.0);
            int perSearcherBudget = MicroBudgetPerTick / busyCount;
            for (int pIdx = 0; pIdx < microPool.Length; pIdx++)
            {
                if (pIdx > 0 && Stopwatch.GetTimestamp() >= microDeadline)
                    break;
                MicroPathfinder mp = microPool[pIdx];
                if (!mp.IsBusy)
                    continue;

                int owner = mp.ActiveOwnerSlot;
                MicroSearchStatus st = mp.Step(perSearcherBudget, microDeadline);
                if (st == MicroSearchStatus.Found || st == MicroSearchStatus.PartialBest)
                {
                    if (executors.TryGetValue(owner, out GuildPathExecutor exec))
                    {
                        int len = mp.ExtractSteps(exec.MicroPath, GuildPathExecutor.MaxMicroPath);
                        Player body = (owner >= 0 && owner < Main.maxPlayers) ? Main.player[owner] : null;
                        int cx = body != null ? ((int)(body.Center.X / 16f) >> 5) : 0;
                        int cy = body != null ? ((int)(body.Bottom.Y / 16f) >> 5) : 0;
                        ushort rev = graph != null ? graph.GetChunkRevision(cx, cy) : (ushort)0;
                        exec.OnMicroPathReady(len, cx, cy, rev);
                    }
                }
                else if (st == MicroSearchStatus.Unreachable)
                {
                    if (executors.TryGetValue(owner, out GuildPathExecutor exec))
                        exec.OnMicroUnreachable(nowTick);
                }
            }
        }

        private bool IsSlotInMicroPool(int slotIndex)
        {
            for (int i = 0; i < microPool.Length; i++)
            {
                if (microPool[i].IsBusy && microPool[i].ActiveOwnerSlot == slotIndex)
                    return true;
            }
            return false;
        }

        private void CancelAllSearches()
        {
            for (int i = 0; i < macroPool.Length; i++)
                macroPool[i].Cancel();
            for (int i = 0; i < microPool.Length; i++)
                microPool[i].Cancel();
        }

        private void SnapshotActiveSlots()
        {
            slotSnapshot.Clear();
            foreach (KeyValuePair<int, GuildPathExecutor> kv in executors)
                slotSnapshot.Add(kv.Key);
        }

        private void PruneInactiveExecutors()
        {
            SnapshotActiveSlots();
            for (int i = 0; i < slotSnapshot.Count; i++)
            {
                int sl = slotSnapshot[i];
                Player p = (sl >= 0 && sl < Main.maxPlayers) ? Main.player[sl] : null;
                if (p == null || !p.active || (executors.TryGetValue(sl, out GuildPathExecutor ex) && ex.Status == NavStatus.Idle))
                    executors.Remove(sl);
            }
        }

        // === IL-Verified Off-Screen Combat Handoff Hooks: Terramate (AICompanion.dll) ===

        private void InstallTerramateHooks()
        {
            try
            {
                if (!ModLoader.TryGetMod("AICompanion", out Mod tmate) || tmate.Code == null)
                    return;

                Assembly asm = tmate.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                Type aiType = asm.GetType("AICompanion.Common.AI.CompanionAI");
                Type brainType = asm.GetType("AICompanion.Common.AI.CompanionBrain");
                Type ctxType = asm.GetType("AICompanion.Common.Body.CompanionCtx");
                Type bossCtrlType = asm.GetType("AICompanion.Common.AI.BossCombatController");

                if (ctxType != null)
                    tmateWhoOfSlotMethod = ctxType.GetMethod("WhoOfSlot", any, null, new Type[] { typeof(int) }, null);

                if (bossCtrlType != null)
                    tmateBossCtrlActiveProp = bossCtrlType.GetProperty("Active", any);

                int hooked = 0;

                if (aiType != null)
                {
                    tmateBrainOfMethod = aiType.GetMethod("BrainOf", any, null, new Type[] { typeof(int) }, null);
                    tmateBossesField = aiType.GetField("bosses", any);
                    if (tmateBossesField != null)
                    {
                        Type perBossType = tmateBossesField.FieldType;
                        tmatePerFirstField = perBossType.GetField("first", any);
                        tmatePerSecondField = perBossType.GetField("second", any);
                    }

                    MethodInfo preBodyUpdate = aiType.GetMethod("PreBodyUpdate", any);
                    if (preBodyUpdate != null && preBodyUpdate.IsStatic && preBodyUpdate.GetParameters().Length == 3)
                    {
                        MonoModHooks.Add(preBodyUpdate, (Action<OrigTmatePreBodyUpdate, Player, Player, object>)DetourTmatePreBodyUpdate);
                        hooked++;
                    }
                }

                if (brainType != null)
                {
                    tmateBrainBodyField = brainType.GetField("body", any);
                    tmateBrainModeField = brainType.GetField("Mode", any);
                    tmateBrainInDangerProp = brainType.GetProperty("InDanger", any);
                    tmateBrainBreathingProp = brainType.GetProperty("Breathing", any);
                    tmateBrainHoldingBossProp = brainType.GetProperty("HoldingBossFight", any);
                    tmateBrainPerField = brainType.GetField("per", any);
                    if (tmateBrainPerField != null)
                        tmatePerBossPresentField = tmateBrainPerField.FieldType.GetField("BossPresent", any);

                    string[] safetyMethods = new string[] { "HookSafety", "RopeSafety", "FreezeWatchdog" };
                    for (int i = 0; i < safetyMethods.Length; i++)
                    {
                        MethodInfo sm = brainType.GetMethod(safetyMethods[i], any, null, Type.EmptyTypes, null);
                        if (sm != null)
                        {
                            MonoModHooks.Modify(sm, il =>
                            {
                                var c = new ILCursor(il);
                                ILLabel runOrig = c.DefineLabel();
                                c.Emit(OpCodes.Ldarg_0); // CompanionBrain this
                                c.EmitDelegate<Func<object, bool>>(ShouldSuppressTerramateSafety);
                                c.Emit(OpCodes.Brfalse_S, runOrig);
                                c.Emit(OpCodes.Ret);
                                c.MarkLabel(runOrig);
                            });
                            hooked++;
                        }
                    }

                    MethodInfo mayBreak = brainType.GetMethod("MayBreakTile", any, null, new Type[] { typeof(Point) }, null);
                    if (mayBreak != null)
                    {
                        MonoModHooks.Modify(mayBreak, il =>
                        {
                            var c = new ILCursor(il);
                            ILLabel runOrig = c.DefineLabel();
                            c.Emit(OpCodes.Ldarg_0); // CompanionBrain this
                            c.Emit(OpCodes.Ldarg_1); // Point tile
                            c.EmitDelegate<Func<object, Point, bool>>(IsTerramateMayBreakAuthorized);
                            c.Emit(OpCodes.Brfalse_S, runOrig);
                            c.Emit(OpCodes.Ldc_I4_1);
                            c.Emit(OpCodes.Ret);
                            c.MarkLabel(runOrig);
                        });
                        hooked++;
                    }
                }

                Mod.Logger.Info("CalamityGuildAI20: Installed " + hooked + "/5 Terramate v5.0 off-screen traversal & combat handoff hooks.");
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI20: Terramate v5.0 hooks skipped: " + ex.Message);
            }
        }

        private static void DetourTmatePreBodyUpdate(OrigTmatePreBodyUpdate orig, Player body, Player owner, object cp)
        {
            Player effectiveOwner = owner;
            bool navOwns = body != null && IsNavActive(body.whoAmI) && !FastBrainRoamAndRally.IsBossCombatActive();
            if (navOwns)
                effectiveOwner = body; // Neutralizes all 4 owner-distance leaks at 3,000+ tiles!

            orig(body, effectiveOwner, cp);

            if (body != null && body.whoAmI >= 0 && body.whoAmI < Main.maxPlayers)
            {
                if (navOwns)
                    RefreshTerramateCombatYield(body);
                else if (Instance != null)
                    Instance.tmateYieldCache[body.whoAmI] = false;
            }
        }

        private static void RefreshTerramateCombatYield(Player body)
        {
            if (Instance == null || body == null || tmateBrainOfMethod == null)
                return;

            try
            {
                int who = GetTerramateWhoOfSlot(body.whoAmI);
                if (who < 0)
                    return;

                object brain = tmateBrainOfMethod.Invoke(null, new object[] { who });
                if (brain == null)
                    return;

                bool yield = false;

                // BrainMode: Survive=1, Boss=2, Combat=3
                if (tmateBrainModeField != null)
                {
                    int mode = Convert.ToInt32(tmateBrainModeField.GetValue(brain));
                    if (mode == 1 || mode == 2 || mode == 3)
                        yield = true;
                }

                if (!yield && tmateBrainInDangerProp != null && (bool)tmateBrainInDangerProp.GetValue(brain))
                    yield = true;

                if (!yield && tmateBrainBreathingProp != null && (bool)tmateBrainBreathingProp.GetValue(brain))
                    yield = true;

                if (!yield && tmateBrainHoldingBossProp != null && (bool)tmateBrainHoldingBossProp.GetValue(brain))
                    yield = true;

                if (!yield && tmateBrainPerField != null && tmatePerBossPresentField != null)
                {
                    object per = tmateBrainPerField.GetValue(brain);
                    if (per != null && (bool)tmatePerBossPresentField.GetValue(per))
                        yield = true;
                }

                if (!yield && tmateBossesField != null && tmateBossCtrlActiveProp != null)
                {
                    object perBoss = tmateBossesField.GetValue(null);
                    if (perBoss != null)
                    {
                        object bossCtrl = (who == 0 && tmatePerFirstField != null)
                            ? tmatePerFirstField.GetValue(perBoss)
                            : ((who == 1 && tmatePerSecondField != null) ? tmatePerSecondField.GetValue(perBoss) : null);
                        if (bossCtrl != null && (bool)tmateBossCtrlActiveProp.GetValue(bossCtrl))
                            yield = true;
                    }
                }

                Instance.tmateYieldCache[body.whoAmI] = yield;
                if (yield && Instance.executors.TryGetValue(body.whoAmI, out GuildPathExecutor exec))
                    exec.YieldedToCombat = true;
            }
            catch { }
        }

        private static int GetTerramateWhoOfSlot(int slot)
        {
            try
            {
                if (tmateWhoOfSlotMethod != null)
                    return (int)tmateWhoOfSlotMethod.Invoke(null, new object[] { slot });
            }
            catch { }
            if (slot == 254) return 0;
            if (slot == 253) return 1;
            return -1;
        }

        private static bool ShouldSuppressTerramateSafety(object brain)
        {
            if (brain == null || tmateBrainBodyField == null)
                return false;
            try
            {
                Player body = tmateBrainBodyField.GetValue(brain) as Player;
                return body != null && ShouldSuppressCompanionNativeNav(body.whoAmI);
            }
            catch { return false; }
        }

        private static bool IsTerramateMayBreakAuthorized(object brain, Point tile)
        {
            if (brain == null || tmateBrainBodyField == null)
                return false;
            try
            {
                Player body = tmateBrainBodyField.GetValue(brain) as Player;
                return body != null && IsAuthorizedDigTarget(body.whoAmI, tile.X, tile.Y);
            }
            catch { return false; }
        }

        // === IL-Verified Off-Screen Combat Handoff Hooks: Phantoms (MoreAIPlayer.dll) ===

        private void InstallMoreAIPlayerHooks()
        {
            try
            {
                if (!ModLoader.TryGetMod("MoreAIPlayer", out Mod moreAi) || moreAi.Code == null)
                    return;

                Assembly asm = moreAi.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                Type entitySysType = asm.GetType("MoreAIPlayer.Companion.CompanionEntitySystem");
                Type instType = asm.GetType("MoreAIPlayer.Companion.CompanionInstance");
                Type brainType = asm.GetType("MoreAIPlayer.Companion.AI.CompanionBrain");
                Type threatAvoidType = asm.GetType("MoreAIPlayer.Companion.AI.CompanionThreatAvoidance");

                if (entitySysType != null)
                    moreGetBySlotMethod = entitySysType.GetMethod("GetBySlot", any);

                if (instType != null)
                {
                    moreInstEntityProp = instType.GetProperty("Entity", any);
                    moreInstSlotProp = instType.GetProperty("Slot", any);
                    moreInstBrainProp = instType.GetProperty("Brain", any);
                }

                int hooked = 0;

                if (brainType != null)
                {
                    moreCombatLeashActiveField = brainType.GetField("combatLeashActive", any);
                    moreAttackStateProp = brainType.GetProperty("AttackState", any);
                    moreAvoidanceRiskProp = brainType.GetProperty("AvoidanceRisk", any);
                    moreVisibleThreatsProp = brainType.GetProperty("VisibleThreats", any);

                    // 1. UpdateTeleportPolicy: return early while IsNavActive(slot)
                    MethodInfo tpPolicy = brainType.GetMethod("UpdateTeleportPolicy", any);
                    if (tpPolicy != null && tpPolicy.GetParameters().Length >= 2 && tpPolicy.GetParameters()[1].ParameterType == typeof(Player))
                    {
                        MonoModHooks.Modify(tpPolicy, il =>
                        {
                            var c = new ILCursor(il);
                            ILLabel runOrig = c.DefineLabel();
                            c.Emit(OpCodes.Ldarg_2); // Player me (arg0=this, arg1=instance, arg2=me)
                            c.EmitDelegate<Func<Player, bool>>(ShouldSuppressPhantomTeleportPolicy);
                            c.Emit(OpCodes.Brfalse_S, runOrig);
                            c.Emit(OpCodes.Ret);
                            c.MarkLabel(runOrig);
                        });
                        hooked++;
                    }

                    // 2. SelectTarget: filter returned NPC > 960px from Phantom while IsNavActive
                    MethodInfo selectTarget = brainType.GetMethod("SelectTarget", any);
                    if (selectTarget != null && selectTarget.GetParameters().Length == 5 && selectTarget.ReturnType == typeof(NPC))
                    {
                        MonoModHooks.Add(selectTarget, (Func<OrigPhantomSelectTarget, object, Player, Player, object, object, float, NPC>)DetourPhantomSelectTarget);
                        hooked++;
                    }

                    // 3. Travel: clear combatLeashActive while IsNavActive
                    MethodInfo travel = brainType.GetMethod("Travel", any);
                    if (travel != null && travel.GetParameters().Length >= 1 && travel.GetParameters()[0].ParameterType == typeof(Player))
                    {
                        MonoModHooks.Modify(travel, il =>
                        {
                            var c = new ILCursor(il);
                            c.Emit(OpCodes.Ldarg_0); // CompanionBrain this
                            c.Emit(OpCodes.Ldarg_1); // Player me
                            c.EmitDelegate<Action<object, Player>>(ClearPhantomCombatLeashIfNav);
                        });
                        hooked++;
                    }
                }

                // 4. CompanionThreatAvoidance.Update: set owner = null while IsNavActive(slot)
                //    Disables +23,285 OwnerSoftLeash at 3,000 tiles while keeping 100% projectile/lava dodge!
                if (threatAvoidType != null)
                {
                    MethodInfo taUpdate = threatAvoidType.GetMethod("Update", any);
                    if (taUpdate != null && taUpdate.GetParameters().Length >= 2 && taUpdate.GetParameters()[1].ParameterType == typeof(Player))
                    {
                        MonoModHooks.Modify(taUpdate, il =>
                        {
                            var c = new ILCursor(il);
                            c.Emit(OpCodes.Ldarg_1); // CompanionInstance instance
                            c.Emit(OpCodes.Ldarg_2); // Player owner
                            c.EmitDelegate<Func<object, Player, Player>>(SelectPhantomThreatAvoidanceOwner);
                            c.Emit(OpCodes.Starg_S, (byte)2);
                        });
                        hooked++;
                    }
                }

                Mod.Logger.Info("CalamityGuildAI20: Installed " + hooked + "/4 MoreAIPlayer Phantom v5.0 off-screen traversal & combat handoff hooks.");
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI20: MoreAIPlayer v5.0 hooks skipped: " + ex.Message);
            }
        }

        private static bool ShouldSuppressPhantomTeleportPolicy(Player me)
        {
            return me != null && IsNavActive(me.whoAmI) && !FastBrainRoamAndRally.IsBossCombatActive();
        }

        private static Player SelectPhantomThreatAvoidanceOwner(object instance, Player owner)
        {
            if (instance == null || owner == null || FastBrainRoamAndRally.IsBossCombatActive())
                return owner;
            try
            {
                int slot = -1;
                if (moreInstSlotProp != null)
                {
                    slot = (int)moreInstSlotProp.GetValue(instance);
                }
                else if (moreInstEntityProp != null)
                {
                    Player ent = moreInstEntityProp.GetValue(instance) as Player;
                    if (ent != null) slot = ent.whoAmI;
                }

                if (slot >= 0 && IsNavActive(slot))
                    return null;
            }
            catch { }
            return owner;
        }

        private static NPC DetourPhantomSelectTarget(OrigPhantomSelectTarget orig, object brain, Player me, Player owner, object data, object profile, float huntRadius)
        {
            NPC target = orig(brain, me, owner, data, profile, huntRadius);
            if (target != null && me != null && IsNavActive(me.whoAmI) && !FastBrainRoamAndRally.IsBossCombatActive())
            {
                if (Vector2.DistanceSquared(me.Center, target.Center) > 960f * 960f)
                    return null;
            }
            return target;
        }

        private static void ClearPhantomCombatLeashIfNav(object brain, Player me)
        {
            if (brain == null || me == null || moreCombatLeashActiveField == null)
                return;
            if (!IsNavActive(me.whoAmI) || FastBrainRoamAndRally.IsBossCombatActive())
                return;
            try
            {
                moreCombatLeashActiveField.SetValue(brain, false);
            }
            catch { }
        }

        private static bool IsPhantomYieldingToCombat(int slotIndex)
        {
            if (moreGetBySlotMethod == null || moreInstBrainProp == null)
                return false;
            if (CompanionBridge.IsTerramateSlot(slotIndex))
                return false;
            if (slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return false;

            Player body = Main.player[slotIndex];
            if (body == null || !body.active || body.dead)
                return false;

            try
            {
                object inst = moreGetBySlotMethod.Invoke(null, new object[] { slotIndex });
                if (inst == null)
                    return false;
                object brain = moreInstBrainProp.GetValue(inst);
                if (brain == null)
                    return false;

                // v5.0.2 FIX (kills Argo permanent YieldedToCombat freeze!):
                // Only yield for AttackState >= 4 when an actual hostile enemy is within 14 tiles (224px),
                // NEVER for idle Rogue stealth waiting or mobs locked behind walls 40 tiles underground!
                if (moreAttackStateProp != null)
                {
                    int attackState = Convert.ToInt32(moreAttackStateProp.GetValue(brain));
                    if (attackState >= 4 && HasNearbyRealHostile(body.Center, 224f))
                        return true;
                }

                if (moreAvoidanceRiskProp != null && moreVisibleThreatsProp != null)
                {
                    float risk = Convert.ToSingle(moreAvoidanceRiskProp.GetValue(brain));
                    int threats = Convert.ToInt32(moreVisibleThreatsProp.GetValue(brain));
                    if (risk >= 22f && threats > 0)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool HasNearbyRealHostile(Vector2 center, float radiusPx)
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
    }
}
