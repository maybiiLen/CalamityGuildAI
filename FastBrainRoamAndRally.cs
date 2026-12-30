using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    public class GuildBossTracker : GlobalNPC
    {
        public static bool BossKilledThisEncounter;
        public static string LastKilledBossName = "";
        public static Vector2 LastKilledBossCenter;

        public override bool PreAI(NPC npc)
        {
            RedirectAiBossAwayFromKirito(npc);
            return true;
        }

        public override void PostAI(NPC npc)
        {
            RedirectAiBossAwayFromKirito(npc);
        }

        private static void RedirectAiBossAwayFromKirito(NPC npc)
        {
            if (Main.netMode == 0 && npc != null && npc.active && npc.boss &&
                FastBrainRoamAndRally.IsAiSummonedBossActive)
            {
                Player kirito = Main.LocalPlayer;
                if (kirito != null && kirito.active && npc.target == kirito.whoAmI &&
                    Vector2.Distance(kirito.Center, npc.Center) > 55f * 16f)
                {
                    int bestSlot = FastBrainRoamAndRally.FindClosestAliveCompanionSlot(npc.Center, 260f * 16f);
                    if (bestSlot >= 0)
                        npc.target = bestSlot;
                }
            }
        }

        public override void OnKill(NPC npc)
        {
            if (npc == null)
                return;
            if (npc.boss || npc.type == NPCID.EaterofWorldsHead)
            {
                BossKilledThisEncounter = true;
                LastKilledBossName = !string.IsNullOrWhiteSpace(npc.GivenOrTypeName) ? npc.GivenOrTypeName : "the boss";
                LastKilledBossCenter = npc.Center;
                BossLootManager.OnBossNpcKilled(npc);
                if (FastBrainRoamAndRally.IsAiSummonedBossActive)
                    GuildEconomySystem.Instance?.ScheduleRemoteLootScoop(npc.Center);
            }
        }
    }

    public class GuildRespawnPlayer : ModPlayer
    {
        public override void Kill(double damage, int hitDirection, bool pvp, Terraria.DataStructures.PlayerDeathReason damageSource)
        {
            if (Main.dedServ || Player.whoAmI != Main.myPlayer)
                return;
            var cfg = GuildAIConfig.Instance;
            int bossSec = cfg != null ? cfg.BossRespawnSeconds : 30;
            if (bossSec > 0 && FastBrainRoamAndRally.IsKiritoNearActiveBoss(Player))
            {
                int targetTicks = bossSec * 60;
                if (Player.respawnTimer < targetTicks)
                    Player.respawnTimer = targetTicks;
            }
        }

        public override void UpdateDead()
        {
            if (Main.dedServ || Player.whoAmI != Main.myPlayer)
                return;
            int enforced = FastBrainRoamAndRally.GetEnforcedKiritoBossRespawnTicks();
            if (enforced > 0 && FastBrainRoamAndRally.IsAnyBossAlive() && Player.respawnTimer < enforced)
                Player.respawnTimer = enforced;
        }
    }

    public class FastBrainRoamAndRally : ModSystem
    {
        private const float RallyThreshold = 35f * 16f;
        internal static readonly Color RallyColor = new Color(255, 88, 88);

        private bool bossWasAlive;
        private int bossGraceTicks;
        private int bossEnforceTick;
        private int returnToRoamTimer;
        private int mapRevealTick;
        private bool kiritoWasDead;
        private int kiritoBossRespawnTicks;

        public static bool IsAiSummonedBossActive { get; private set; }
        public static int AiBossSummonerSlot { get; private set; } = -1;
        public static string AiBossSummonerName { get; private set; } = "";
        public static Vector2 AiBossArenaPos { get; private set; }
        private int aiBossPendingTicks;
        private readonly Dictionary<int, int> bossStallTicks = new Dictionary<int, int>();

        private FieldInfo profileRogueStealthWaitField;

        private struct SavedPhantomMode
        {
            public int Mode;
            public bool WheelActive;
        }
        private readonly Dictionary<int, SavedPhantomMode> ralliedPrevMode = new Dictionary<int, SavedPhantomMode>();
        private readonly Dictionary<int, int> ralliedPrevTmateIntent = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> ScoutDirection = new Dictionary<int, int>();

        private class ExpeditionState
        {
            public string GoalId;
            public Vector2 TargetPos;
            public Vector2 TrackedPos;
            public bool HasTrackedPos;
            public int DwellTicks;
            public int RetargetTicks;
            public int PylonHopCooldown;
            public bool Arrived;
        }
        private readonly Dictionary<int, ExpeditionState> expeditions = new Dictionary<int, ExpeditionState>();

        // MoreAIPlayer reflection handles
        private Type companionPlayerType;
        private PropertyInfo profilesProp;
        private PropertyInfo profileIdProp;
        private FieldInfo profileModeField;
        private FieldInfo profileWheelActiveField;
        private FieldInfo profileWorkModeField;
        private FieldInfo profileExploreCmdField;
        private Type companionModeEnumType;
        private object modeAttackValue;
        private object modeFreeRoamValue;
        private MethodInfo getBySlotMethod;
        private MethodInfo tryGetContextMethod;
        private MethodInfo freeRoamWanderMethod;
        private FieldInfo instReviveTicksField;

        // Terramate reflection handles
        private Type tmatePlayerType;
        private MethodInfo tmateOfMethod;
        private FieldInfo tmateIntentField;
        private FieldInfo tmateEffectiveIntentField;
        private FieldInfo tmateRespawnTimerField;
        private FieldInfo tmateGambitsField;
        private readonly HashSet<int> trackedDeadSlots = new HashSet<int>();
        private FieldInfo tmateBrainBodyField;
        private FieldInfo tmateBrainCpField;
        private FieldInfo tmateBrainPerField;
        private FieldInfo tmateBrainTaskField;
        private MethodInfo tmateBrainHealSelfMethod;
        private MethodInfo tmateBrainExecAttackMethod;
        private FieldInfo tmatePerBossField;
        private FieldInfo tmateTaskActionField;
        private FieldInfo tmateTaskTargetNpcField;
        private FieldInfo tmateTaskDoneField;
        private FieldInfo tmateTaskCommitUntilField;
        private FieldInfo tmateGambitCondField;
        private FieldInfo tmateGambitParamField;
        private FieldInfo tmateGambitActionField;
        private Type tmateGambitCondEnumType;
        private Type tmateGambitActionEnumType;
        private Type tmateIntentEnumType;
        private object tmateIntentFollowValue;
        private object tmateIntentExploreValue;
        private object tmateIntentBossValue;
        private bool repairedGambitsThisWorld;
        private int stickyExploreTick;

        private delegate Vector2 OrigPickFreeRoamGoal(Player me, Vector2 home, float ownerDistance, Rectangle? commandArea);
        private delegate void OrigFollowOwner(object brain, Player me, Player owner, float sideOffset, float idleReachX, int squadOrdinal, int squadCount, float spreadSpacing);
        private delegate bool OrigUpdateStuck(object brain, Player me, Player owner);
        private delegate void OrigTeleportBeside(object brain, Player me, Player owner);
        private delegate bool OrigTeleportNearOwner(object brain, Player me, Player owner);
        private delegate bool OrigUseWormhole(object brain, string reason, bool manual);
        private delegate void OrigBrainNoArg(object brain);

        public static FastBrainRoamAndRally Instance { get; private set; }

        public static int GetEnforcedKiritoBossRespawnTicks()
        {
            return Instance != null ? Instance.kiritoBossRespawnTicks : 0;
        }

        public static bool IsBossCombatActive()
        {
            return IsAnyBossAlive() || (Instance != null && Instance.bossGraceTicks > 0);
        }

        public static float GetCombatTargetRangePx()
        {
            return IsBossCombatActive() ? 4200f : 800f;
        }

        public void BeginAiSummonedBoss(int summonerSlot, string summonerName, string bossName, Vector2 arenaPos)
        {
            IsAiSummonedBossActive = true;
            AiBossSummonerSlot = summonerSlot;
            AiBossSummonerName = summonerName ?? "";
            AiBossArenaPos = arenaPos;
            aiBossPendingTicks = 240;
        }

        public static void ClearAiSummonedBoss()
        {
            IsAiSummonedBossActive = false;
            AiBossSummonerSlot = -1;
            AiBossSummonerName = "";
            AiBossArenaPos = Vector2.Zero;
            if (Instance != null)
                Instance.aiBossPendingTicks = 0;
        }

        public static NPC FindPrimaryActiveBoss(Vector2 nearPos)
        {
            NPC best = null;
            float bestD2 = float.MaxValue;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active)
                    continue;
                bool isBoss = n.boss || n.GetBossHeadTextureIndex() >= 0 ||
                    (n.type >= NPCID.EaterofWorldsHead && n.type <= NPCID.EaterofWorldsTail);
                if (!isBoss)
                    continue;
                float d2 = Vector2.DistanceSquared(nearPos, n.Center);
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    best = n;
                }
            }
            return best;
        }

        public static bool IsKiritoNearActiveBoss(Player kirito)
        {
            if (kirito == null)
                return false;
            NPC boss = FindPrimaryActiveBoss(kirito.Center);
            if (boss == null)
                return false;
            if (!IsAiSummonedBossActive)
                return true;
            return Vector2.Distance(kirito.Center, boss.Center) <= 130f * 16f;
        }

        public static int FindClosestAliveCompanionSlot(Vector2 worldPos, float maxDistPx)
        {
            int bestSlot = -1;
            float bestD2 = maxDistPx * maxDistPx;
            for (int i = 0; i < Main.maxPlayers; i++)
            {
                if (!CompanionBridge.IsActiveCompanion(i, out Player cp) || cp.dead || cp.ghost)
                    continue;
                float d2 = Vector2.DistanceSquared(worldPos, cp.Center);
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    bestSlot = i;
                }
            }
            return bestSlot;
        }

        public static Player GetBossRallyAnchor(Player owner, Player excludeSelf = null)
        {
            if (IsAiSummonedBossActive)
            {
                if (AiBossSummonerSlot >= 0 && CompanionBridge.IsActiveCompanion(AiBossSummonerSlot, out Player sum) && !sum.dead)
                    return sum;
                NPC boss = FindPrimaryActiveBoss(AiBossArenaPos != Vector2.Zero ? AiBossArenaPos : (owner != null ? owner.Center : Vector2.Zero));
                Vector2 refPos = boss != null ? boss.Center : AiBossArenaPos;
                int alt = FindClosestAliveCompanionSlot(refPos, 300f * 16f);
                if (alt >= 0 && Main.player[alt] != excludeSelf)
                    return Main.player[alt];
            }

            if (owner != null && IsBossCombatActive())
            {
                NPC boss = FindPrimaryActiveBoss(owner.Center);
                if (boss != null && (owner.dead || Vector2.Distance(owner.Center, boss.Center) > 95f * 16f))
                {
                    int nearBoss = FindClosestAliveCompanionSlot(boss.Center, 220f * 16f);
                    if (nearBoss >= 0 && Main.player[nearBoss] != excludeSelf)
                        return Main.player[nearBoss];
                }
            }

            return owner;
        }

        private static bool IsWholeWorldEnabled()
        {
            var cfg = GuildAIConfig.Instance;
            return cfg == null || (cfg.EnableFreeRoam && cfg.WholeWorldRoam);
        }

        private static float GetRoamLeashPx()
        {
            var cfg = GuildAIConfig.Instance;
            if (cfg != null && !cfg.EnableFreeRoam)
                return 40f * 16f;
            if (cfg == null || cfg.WholeWorldRoam)
                return Math.Max(4200, Main.maxTilesX) * 16f;
            return Math.Clamp(cfg.RoamRadiusTiles, 80, 500) * 16f;
        }

        private static float GetTeleportDistPx()
        {
            return GetRoamLeashPx() + 200f * 16f;
        }

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            Instance = null;
            ScoutDirection.Clear();
            expeditions.Clear();
            ralliedPrevMode.Clear();
            ralliedPrevTmateIntent.Clear();
            WorldBiomeLocator.Reset();
        }

        public override void OnWorldUnload()
        {
            bossWasAlive = false;
            bossGraceTicks = 0;
            bossEnforceTick = 0;
            returnToRoamTimer = 0;
            repairedGambitsThisWorld = false;
            kiritoWasDead = false;
            kiritoBossRespawnTicks = 0;
            trackedDeadSlots.Clear();
            ClearAiSummonedBoss();
            bossStallTicks.Clear();
            GuildBossTracker.BossKilledThisEncounter = false;
            GuildBossTracker.LastKilledBossName = "";
            RaidDpsTracker.ResetAll();
            ralliedPrevMode.Clear();
            ralliedPrevTmateIntent.Clear();
            ScoutDirection.Clear();
            expeditions.Clear();
            WorldBiomeLocator.Reset();
        }

        public override void PostSetupContent()
        {
            if (Main.dedServ)
                return;

            PatchMoreAIPlayer();
            PatchTerramate();
            PatchBackgroundRun();
        }

        private void PatchBackgroundRun()
        {
            try
            {
                MethodInfo doUpdate = typeof(Main).GetMethod("DoUpdate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                FieldInfo hasFocusField = typeof(Main).GetField("hasFocus", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo netModeField = typeof(Main).GetField("netMode", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (doUpdate == null || hasFocusField == null || netModeField == null)
                    return;

                bool hooked = false;
                MonoModHooks.Modify(doUpdate, il =>
                {
                    var c = new ILCursor(il);
                    if (c.TryGotoNext(MoveType.After,
                            i => i.MatchLdsfld(hasFocusField),
                            i => i.MatchBrtrue(out _),
                            i => i.MatchLdsfld(netModeField),
                            i => i.MatchBrtrue(out _)))
                    {
                        c.Index -= 3; // Directly after ldsfld Main::hasFocus, before brtrue!
                        c.EmitDelegate<Func<bool, bool>>(ShouldTreatFocusedForPause);
                        hooked = true;
                    }
                });
                if (hooked)
                    Mod.Logger.Info("CalamityGuildAI20: Hooked Main.DoUpdate for Single Player KeepRunningWhenTabbedOut.");
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI20: KeepRunningWhenTabbedOut hook skipped: " + ex.Message);
            }
        }

        private static bool ShouldTreatFocusedForPause(bool hasFocus)
        {
            if (hasFocus)
                return true;
            var cfg = GuildAIConfig.Instance;
            return !Main.gameMenu && Main.netMode == 0 && (cfg == null || cfg.KeepRunningWhenTabbedOut);
        }

        private void PatchMoreAIPlayer()
        {
            try
            {
                if (!ModLoader.TryGetMod("MoreAIPlayer", out Mod moreAi) || moreAi.Code == null)
                    return;

                Assembly asm = moreAi.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                companionPlayerType = asm.GetType("MoreAIPlayer.Companion.CompanionPlayer");
                Type profileType = asm.GetType("MoreAIPlayer.Companion.CompanionProfile");
                companionModeEnumType = asm.GetType("MoreAIPlayer.Companion.CompanionMode");
                Type entitySysType = asm.GetType("MoreAIPlayer.Companion.CompanionEntitySystem");
                Type instanceType = asm.GetType("MoreAIPlayer.Companion.CompanionInstance");
                Type brainType = asm.GetType("MoreAIPlayer.Companion.AI.CompanionBrain");

                if (companionPlayerType != null && profileType != null && companionModeEnumType != null)
                {
                    profilesProp = companionPlayerType.GetProperty("Profiles", any);
                    profileIdProp = profileType.GetProperty("Id", any);
                    profileModeField = profileType.GetField("Mode", any);
                    profileWheelActiveField = profileType.GetField("WheelCommandsActive", any);
                    profileWorkModeField = profileType.GetField("WorkMode", any);
                    profileExploreCmdField = profileType.GetField("ExplorationCommand", any);
                    profileRogueStealthWaitField = profileType.GetField("RogueStealthWait", any);
                    modeAttackValue = Enum.ToObject(companionModeEnumType, 0);
                    modeFreeRoamValue = Enum.ToObject(companionModeEnumType, 6);
                }

                if (entitySysType != null)
                    getBySlotMethod = entitySysType.GetMethod("GetBySlot", any);
                if (instanceType != null)
                {
                    tryGetContextMethod = instanceType.GetMethod("TryGetContext", any);
                    instReviveTicksField = instanceType.GetField("ReviveTicksLeft", any);
                }

                if (brainType == null)
                    return;

                int patched = 0;

                freeRoamWanderMethod = brainType.GetMethod("FreeRoamWander", any);
                if (freeRoamWanderMethod != null)
                {
                    MonoModHooks.Modify(freeRoamWanderMethod, il =>
                    {
                        var c = new ILCursor(il);
                        while (c.TryGotoNext(MoveType.After, i => i.MatchLdcR4(640f)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<float>>(GetRoamLeashPx);
                        }
                        c.Index = 0;
                        while (c.TryGotoNext(i => i.MatchLdcI4(300)))
                            c.Next.Operand = 900;
                    });
                    patched++;
                }

                MethodInfo pickGoal = brainType.GetMethod("PickFreeRoamGoal", any);
                if (pickGoal != null)
                {
                    MonoModHooks.Add(pickGoal, (Func<OrigPickFreeRoamGoal, Player, Vector2, float, Rectangle?, Vector2>)DetourPickFreeRoamGoal);
                    patched++;
                }

                MethodInfo followOwner = brainType.GetMethod("FollowOwner", any);
                if (followOwner != null && freeRoamWanderMethod != null && getBySlotMethod != null && tryGetContextMethod != null)
                {
                    MonoModHooks.Add(followOwner, (Action<OrigFollowOwner, object, Player, Player, float, float, int, int, float>)DetourFollowOwner);
                    patched++;
                }

                MethodInfo updateMethod = brainType.GetMethod("Update", any);
                if (updateMethod != null)
                {
                    MonoModHooks.Modify(updateMethod, il =>
                    {
                        var c = new ILCursor(il);
                        while (c.TryGotoNext(MoveType.After, i => i.MatchLdcR4(640f)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<float>>(GetRoamLeashPx);
                        }
                    });
                    patched++;
                }

                MethodInfo tpPolicy = brainType.GetMethod("UpdateTeleportPolicy", any);
                if (tpPolicy != null)
                {
                    MonoModHooks.Modify(tpPolicy, il =>
                    {
                        var c = new ILCursor(il);
                        while (c.TryGotoNext(MoveType.After, i => i.MatchLdcR4(800f)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<float>>(GetTeleportDistPx);
                        }
                        if (profileModeField != null)
                        {
                            c.Index = 0;
                            while (c.TryGotoNext(MoveType.Before, i => i.MatchStfld(profileModeField)))
                            {
                                c.Emit(OpCodes.Pop);
                                c.Emit(OpCodes.Dup);
                                c.EmitDelegate<Func<object, int>>(PreserveModeOnRevive);
                                c.Index++;
                            }
                        }
                    });
                    patched++;
                }

                // v3.3.1 FIX: Stop MoreAIPlayer HandleDeathAndRevive from hardcoding profile.Mode = Attack(0) when Phantoms revive!
                MethodInfo handleRevive = brainType.GetMethod("HandleDeathAndRevive", any);
                if (handleRevive != null && profileModeField != null)
                {
                    MonoModHooks.Modify(handleRevive, il =>
                    {
                        var c = new ILCursor(il);
                        while (c.TryGotoNext(MoveType.Before, i => i.MatchStfld(profileModeField)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.Emit(OpCodes.Dup);
                            c.EmitDelegate<Func<object, int>>(PreserveModeOnRevive);
                            c.Index++;
                        }
                    });
                    patched++;
                }

                MethodInfo vertRescue = brainType.GetMethod("UpdateVerticalFollowRescue", any);
                if (vertRescue != null)
                {
                    MonoModHooks.Modify(vertRescue, il =>
                    {
                        var c = new ILCursor(il);
                        ILLabel runOrig = c.DefineLabel();
                        c.Emit(OpCodes.Ldarg_3);
                        c.Emit(OpCodes.Ldc_I4_5);
                        c.Emit(OpCodes.Blt_S, runOrig);
                        c.Emit(OpCodes.Ldc_I4_0);
                        c.Emit(OpCodes.Ret);
                        c.MarkLabel(runOrig);
                    });
                    patched++;
                }

                MethodInfo stuckDet = brainType.GetMethod("UpdateStuckDetection", any);
                if (stuckDet != null)
                {
                    MonoModHooks.Add(stuckDet, (Func<OrigUpdateStuck, object, Player, Player, bool>)DetourUpdateStuckDetection);
                    patched++;
                }

                MethodInfo tpBeside = brainType.GetMethod("TeleportBeside", any);
                if (tpBeside != null)
                {
                    MonoModHooks.Add(tpBeside, (Action<OrigTeleportBeside, object, Player, Player>)DetourTeleportBeside);
                    patched++;
                }

                MethodInfo tpNear = brainType.GetMethod("TeleportNearOwnerSafely", any);
                if (tpNear != null)
                {
                    MonoModHooks.Add(tpNear, (Func<OrigTeleportNearOwner, object, Player, Player, bool>)DetourTeleportNearOwner);
                    patched++;
                }

                MethodInfo selectTarget = brainType.GetMethod("SelectTarget", any);
                if (selectTarget != null)
                {
                    MonoModHooks.Modify(selectTarget, il =>
                    {
                        var c = new ILCursor(il);
                        while (c.TryGotoNext(MoveType.After, i => i.MatchLdcR4(800f)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<float>>(GetCombatTargetRangePx);
                        }
                    });
                    patched++;
                }

                Mod.Logger.Info("CalamityGuildAI20: Patched " + patched + "/11 MoreAIPlayer Fast-Brain & Boss Combat methods.");
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI20: MoreAIPlayer patch skipped: " + ex.Message);
            }
        }

        private void PatchTerramate()
        {
            try
            {
                if (!ModLoader.TryGetMod("AICompanion", out Mod tmate) || tmate.Code == null)
                    return;

                Assembly asm = tmate.Code;
                Type brainType = asm.GetType("AICompanion.Common.AI.CompanionBrain");
                tmatePlayerType = asm.GetType("AICompanion.Common.Players.CompanionPlayer");
                tmateIntentEnumType = asm.GetType("AICompanion.Common.Intent");
                if (brainType == null)
                    return;

                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                tmateBrainBodyField = brainType.GetField("body", any);
                tmateBrainCpField = brainType.GetField("cp", any);
                tmateBrainPerField = brainType.GetField("per", any);
                tmateBrainTaskField = brainType.GetField("Task", any);
                tmateBrainHealSelfMethod = brainType.GetMethod("HealSelf", any);
                tmateBrainExecAttackMethod = brainType.GetMethod("ExecuteAttack", any);

                if (tmateBrainPerField != null)
                    tmatePerBossField = tmateBrainPerField.FieldType.GetField("Boss", any);
                if (tmateBrainTaskField != null)
                {
                    Type taskType = tmateBrainTaskField.FieldType;
                    tmateTaskActionField = taskType.GetField("Action", any);
                    tmateTaskTargetNpcField = taskType.GetField("TargetNpc", any);
                    tmateTaskDoneField = taskType.GetField("Done", any);
                    tmateTaskCommitUntilField = taskType.GetField("CommitUntil", any);
                }

                if (tmatePlayerType != null)
                {
                    tmateOfMethod = tmatePlayerType.GetMethod("Of", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(Player), typeof(int) }, null);
                    tmateIntentField = tmatePlayerType.GetField("Intent", any);
                    tmateEffectiveIntentField = tmatePlayerType.GetField("EffectiveIntent", any);
                    tmateRespawnTimerField = tmatePlayerType.GetField("RespawnTimer", any);
                    tmateGambitsField = tmatePlayerType.GetField("Gambits", any);
                }
                if (tmateIntentEnumType != null)
                {
                    tmateIntentFollowValue = Enum.ToObject(tmateIntentEnumType, 1);  // Intent.Follow
                    tmateIntentExploreValue = Enum.ToObject(tmateIntentEnumType, 4); // Intent.Explore
                    tmateIntentBossValue = Enum.ToObject(tmateIntentEnumType, 5);    // Intent.Boss
                }

                int patched = 0;

                MethodInfo execExplore = brainType.GetMethod("ExecuteExplore", any);
                if (execExplore != null)
                {
                    MonoModHooks.Modify(execExplore, il =>
                    {
                        var c = new ILCursor(il);
                        if (c.TryGotoNext(MoveType.After, i => i.MatchLdcR4(640f)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<float>>(GetRoamLeashPx);
                        }
                    });
                    patched++;
                }

                MethodInfo pickExplore = brainType.GetMethod("PickExploreGoal", any);
                if (pickExplore != null)
                {
                    MonoModHooks.Modify(pickExplore, il =>
                    {
                        var c = new ILCursor(il);
                        if (c.TryGotoNext(MoveType.After, i => i.MatchLdcI4(35)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<int>>(() => (int)(GetRoamLeashPx() / 16f));
                        }
                    });
                    patched++;
                }

                MethodInfo decide = brainType.GetMethod("Decide", any);
                if (decide != null)
                {
                    MonoModHooks.Modify(decide, il =>
                    {
                        var c = new ILCursor(il);
                        while (c.TryGotoNext(MoveType.After, i => i.MatchLdcR4(960f)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<float>>(() => GetRoamLeashPx() + 320f);
                        }
                        c.Index = 0;
                        while (c.TryGotoNext(MoveType.After, i => i.MatchLdcR4(1360f)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<float>>(() => GetRoamLeashPx() + 960f);
                        }
                    });
                    patched++;
                }

                MethodInfo farAway = brainType.GetMethod("HandleFarAway", any);
                if (farAway != null)
                {
                    MonoModHooks.Modify(farAway, il =>
                    {
                        var c = new ILCursor(il);
                        if (c.TryGotoNext(MoveType.After, i => i.MatchLdcR4(1760f)))
                        {
                            c.Emit(OpCodes.Pop);
                            c.EmitDelegate<Func<float>>(GetTeleportDistPx);
                        }
                    });
                    patched++;
                }

                MethodInfo checkCond = brainType.GetMethod("CheckCondition", any);
                Type gambitType = asm.GetType("AICompanion.Common.Gambit");
                tmateGambitCondEnumType = asm.GetType("AICompanion.Common.GambitCondition");
                tmateGambitActionEnumType = asm.GetType("AICompanion.Common.GambitAction");
                if (gambitType != null)
                {
                    tmateGambitCondField = gambitType.GetField("Condition", any);
                    tmateGambitParamField = gambitType.GetField("Param", any);
                    tmateGambitActionField = gambitType.GetField("Action", any);
                }
                if (checkCond != null && gambitType != null && tmateGambitCondEnumType != null && tmateGambitCondField != null && tmateGambitParamField != null)
                {
                    int playerFarEnumVal = Convert.ToInt32(Enum.Parse(tmateGambitCondEnumType, "PlayerFartherThan"));
                    MonoModHooks.Modify(checkCond, il =>
                    {
                        var c = new ILCursor(il);
                        if (c.TryGotoNext(MoveType.After, i => i.MatchLdfld(tmateGambitParamField)))
                        {
                            c.Emit(OpCodes.Ldarg_1);
                            c.EmitDelegate<Func<int, object, int>>((paramVal, gambitObj) =>
                            {
                                var cfg = GuildAIConfig.Instance;
                                if (cfg != null && cfg.EnableFreeRoam && gambitObj != null && !IsAnyBossAlive())
                                {
                                    object cond = tmateGambitCondField.GetValue(gambitObj);
                                    if (cond != null && Convert.ToInt32(cond) == playerFarEnumVal)
                                        return (int)(GetRoamLeashPx() / 16f);
                                }
                                return paramVal;
                            });
                        }
                    });
                    patched++;
                }

                MethodInfo useWormhole = brainType.GetMethod("UseWormhole", any);
                if (useWormhole != null)
                {
                    MonoModHooks.Add(useWormhole, (Func<OrigUseWormhole, object, string, bool, bool>)DetourUseWormhole);
                    patched++;
                }

                MethodInfo freezeWd = brainType.GetMethod("FreezeWatchdog", any);
                if (freezeWd != null)
                {
                    MonoModHooks.Add(freezeWd, (Action<OrigBrainNoArg, object>)DetourTerramateReturnBlock);
                    patched++;
                }

                MethodInfo doReturn = brainType.GetMethod("DoReturn", any);
                if (doReturn != null)
                {
                    MonoModHooks.Add(doReturn, (Action<OrigBrainNoArg, object>)DetourTerramateDoReturn);
                    patched++;
                }

                // v3.1 FIX #1 & #2: Suppress Boss Survive/Flee idle stall + Explore ReturnToPlayer ("Coming back to you")!
                MethodInfo trySelect = brainType.GetMethod("TrySelect", any);
                if (trySelect != null && !trySelect.ReturnType.IsValueType && gambitType != null && !gambitType.IsValueType && tmateGambitActionField != null)
                {
                    MonoModHooks.Modify(trySelect, il =>
                    {
                        var c = new ILCursor(il);
                        ILLabel runOrig = c.DefineLabel();
                        c.Emit(OpCodes.Ldarg_0);
                        c.Emit(OpCodes.Ldarg_1);
                        c.EmitDelegate<Func<object, object, bool>>(ShouldSuppressTerramateGambit);
                        c.Emit(OpCodes.Brfalse_S, runOrig);
                        c.Emit(OpCodes.Ldnull);
                        c.Emit(OpCodes.Ret);
                        c.MarkLabel(runOrig);
                    });
                    patched++;
                }

                MethodInfo doFlee = brainType.GetMethod("DoFlee", any);
                if (doFlee != null)
                {
                    MonoModHooks.Add(doFlee, (Action<OrigBrainNoArg, object>)DetourTerramateDoFlee);
                    patched++;
                }

                Mod.Logger.Info("CalamityGuildAI20: Patched " + patched + "/10 Terramate Fast-Brain & Boss Combat methods.");
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI20: Terramate patch skipped: " + ex.Message);
            }
        }

        private bool IsPhantomRoaming(Player me)
        {
            if (me == null || getBySlotMethod == null || tryGetContextMethod == null)
                return false;
            try
            {
                object inst = getBySlotMethod.Invoke(null, new object[] { me.whoAmI });
                if (inst == null) return false;
                object[] args = new object[] { null, null };
                if (!(bool)tryGetContextMethod.Invoke(inst, args) || args[1] == null)
                    return false;
                return IsProfileRoaming(args[1]);
            }
            catch { return false; }
        }

        private int PreserveModeOnRevive(object profile)
        {
            try
            {
                var cfg = GuildAIConfig.Instance;
                bool exploreWanted = GuildWorldData.Instance == null || GuildWorldData.Instance.SquadExploreActive;
                if ((cfg == null || cfg.EnableFreeRoam) && !IsBossCombatActive() && (exploreWanted || IsProfileRoaming(profile)))
                    return 6; // CompanionMode.FreeRoam
            }
            catch { }
            return 0; // CompanionMode.Attack
        }

        private bool IsProfileRoaming(object profile)
        {
            if (profile == null || profileModeField == null)
                return false;
            int mode = Convert.ToInt32(profileModeField.GetValue(profile));
            if (mode == 6) return true;
            if (mode == 5 && IsWheelFreeExplore(profile)) return true;
            return false;
        }

        private bool IsTerramateExploring(object cp)
        {
            if (cp == null || tmateIntentField == null)
                return false;
            try
            {
                return Convert.ToInt32(tmateIntentField.GetValue(cp)) == 4; // Intent.Explore
            }
            catch { return false; }
        }

        private bool IsMemberExploring(GuildMember m)
        {
            if (m == null || m.Body == null || m.Body.dead)
                return false;
            return m.IsTerramate ? IsTerramateExploring(m.RawProfile) : IsProfileRoaming(m.RawProfile);
        }

        private bool DetourUpdateStuckDetection(OrigUpdateStuck orig, object brain, Player me, Player owner)
        {
            if (IsBossCombatActive())
                return false;
            var cfg = GuildAIConfig.Instance;
            if ((cfg == null || cfg.EnableFreeRoam) && me != null && !me.dead && IsPhantomRoaming(me))
                return false;
            return orig(brain, me, owner);
        }

        private void DetourTeleportBeside(OrigTeleportBeside orig, object brain, Player me, Player owner)
        {
            return;
        }

        private bool DetourTeleportNearOwner(OrigTeleportNearOwner orig, object brain, Player me, Player owner)
        {
            return false;
        }

        private bool DetourUseWormhole(OrigUseWormhole orig, object brain, string reason, bool manual)
        {
            try
            {
                Player body = (brain != null && tmateBrainBodyField != null) ? tmateBrainBodyField.GetValue(brain) as Player : null;
                if (manual && body != null && expeditions.TryGetValue(body.whoAmI, out ExpeditionState mSt))
                    mSt.HasTrackedPos = false;
                if (!manual)
                    return false;
            }
            catch { }
            return orig(brain, reason, manual);
        }

        private static bool ShouldSuppressTerramateOwnerPull(Player body)
        {
            if (body == null || body.dead)
                return false;
            if (IsBossCombatActive())
            {
                if (IsAiSummonedBossActive)
                    return true;
                Player kirito = Main.LocalPlayer;
                NPC boss = FindPrimaryActiveBoss(body.Center);
                if (boss != null && (kirito == null || kirito.dead || Vector2.Distance(kirito.Center, boss.Center) > 85f * 16f))
                    return true;
            }
            return false;
        }

        private void DetourTerramateReturnBlock(OrigBrainNoArg orig, object brain)
        {
            try
            {
                if (brain != null)
                {
                    Player body = tmateBrainBodyField != null ? tmateBrainBodyField.GetValue(brain) as Player : null;
                    if (ShouldSuppressTerramateOwnerPull(body))
                        return;
                    if (IsWholeWorldEnabled() && !IsAnyBossAlive())
                    {
                        object cp = tmateBrainCpField != null ? tmateBrainCpField.GetValue(brain) : null;
                        if (body != null && !body.dead && IsTerramateExploring(cp))
                            return;
                    }
                }
            }
            catch { }
            orig(brain);
        }

        private void DetourTerramateDoReturn(OrigBrainNoArg orig, object brain)
        {
            try
            {
                if (brain != null)
                {
                    Player body = tmateBrainBodyField != null ? tmateBrainBodyField.GetValue(brain) as Player : null;
                    bool suppress = ShouldSuppressTerramateOwnerPull(body);
                    if (!suppress && IsWholeWorldEnabled() && !IsAnyBossAlive())
                    {
                        object cp = tmateBrainCpField != null ? tmateBrainCpField.GetValue(brain) : null;
                        suppress = body != null && !body.dead && IsTerramateExploring(cp);
                    }
                    if (suppress)
                    {
                        object task = tmateBrainTaskField?.GetValue(brain);
                        if (task != null)
                        {
                            tmateTaskDoneField?.SetValue(task, true);
                            tmateTaskCommitUntilField?.SetValue(task, 0L);
                        }
                        return;
                    }
                }
            }
            catch { }
            orig(brain);
        }

        private bool ShouldSuppressTerramateGambit(object brain, object gambit)
        {
            try
            {
                if (brain == null || gambit == null || tmateGambitActionField == null)
                    return false;

                int action = Convert.ToInt32(tmateGambitActionField.GetValue(gambit));

                if (action == 7 && IsAnyBossAlive())
                {
                    try { tmateBrainHealSelfMethod?.Invoke(brain, null); } catch { }
                    return true;
                }

                if (action == 16 || action == 5 || action == 26)
                {
                    Player body = tmateBrainBodyField?.GetValue(brain) as Player;
                    if (ShouldSuppressTerramateOwnerPull(body))
                        return true;
                    if (IsWholeWorldEnabled() && !IsAnyBossAlive())
                    {
                        object cp = tmateBrainCpField?.GetValue(brain);
                        if (body != null && !body.dead && IsTerramateExploring(cp))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void DetourTerramateDoFlee(OrigBrainNoArg orig, object brain)
        {
            try
            {
                if (brain != null && IsAnyBossAlive())
                {
                    try { tmateBrainHealSelfMethod?.Invoke(brain, null); } catch { }
                    object per = tmateBrainPerField?.GetValue(brain);
                    NPC boss = (per != null && tmatePerBossField != null) ? (tmatePerBossField.GetValue(per) as NPC) : null;
                    object task = tmateBrainTaskField?.GetValue(brain);
                    if (boss != null && boss.active && task != null && tmateGambitActionEnumType != null && tmateBrainExecAttackMethod != null)
                    {
                        tmateTaskActionField?.SetValue(task, Enum.ToObject(tmateGambitActionEnumType, 2)); // GambitAction.AttackBoss = 2
                        tmateTaskTargetNpcField?.SetValue(task, boss.whoAmI);
                        tmateTaskDoneField?.SetValue(task, false);
                        tmateTaskCommitUntilField?.SetValue(task, 0L);
                        tmateBrainExecAttackMethod.Invoke(brain, null);
                        return;
                    }
                }
            }
            catch { }
            orig(brain);
        }

        public void RepairTerramateExploreGambits(Player owner)
        {
            if (owner == null || tmateOfMethod == null || tmateGambitsField == null ||
                tmateGambitCondField == null || tmateGambitParamField == null || tmateGambitActionField == null ||
                tmateGambitCondEnumType == null)
                return;

            try
            {
                object condPlayerFar = Enum.ToObject(tmateGambitCondEnumType, 9); // PlayerFartherThan
                for (int who = 0; who < 2; who++)
                {
                    object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                    if (cp == null) continue;
                    var gambits = tmateGambitsField.GetValue(cp) as IList;
                    if (gambits == null) continue;

                    foreach (object g in gambits)
                    {
                        if (g == null) continue;
                        int cond = Convert.ToInt32(tmateGambitCondField.GetValue(g));
                        int param = Convert.ToInt32(tmateGambitParamField.GetValue(g));
                        int act = Convert.ToInt32(tmateGambitActionField.GetValue(g));
                        // Repair corrupted rule: IntentIs(Explore=4) -> ReturnToPlayer(16) back to PlayerFartherThan(50) -> ReturnToPlayer(16)
                        if (cond == 18 && param == 4 && act == 16)
                        {
                            tmateGambitCondField.SetValue(g, condPlayerFar);
                            tmateGambitParamField.SetValue(g, 50);
                            Mod.Logger.Info("CalamityGuildAI20: Repaired corrupted Explore->ReturnToPlayer gambit on Terramate slot " + who + "!");
                        }
                    }
                }
            }
            catch { }
        }

        public bool IsAnyMemberExploring(Player owner)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            foreach (GuildMember m in members)
                if (IsMemberExploring(m))
                    return true;
            return false;
        }

        private Vector2 DetourPickFreeRoamGoal(OrigPickFreeRoamGoal orig, Player me, Vector2 home, float ownerDistance, Rectangle? commandArea)
        {
            try
            {
                var cfg = GuildAIConfig.Instance;
                if (me == null || (cfg != null && !cfg.EnableFreeRoam))
                    return orig(me, home, ownerDistance, commandArea);

                if (expeditions.TryGetValue(me.whoAmI, out ExpeditionState st))
                {
                    int stepDir = st.TargetPos.X >= me.Center.X ? 1 : -1;
                    int tx = Math.Clamp((int)(me.Center.X / 16f) + stepDir * 24, 60, Main.maxTilesX - 60);
                    int ty = (int)(me.Bottom.Y / 16f);
                    if (TryFindStandableGround(tx, ty, 50, out int gy))
                        return new Vector2(tx * 16f + 8f, gy * 16f);
                }

                if (!ScoutDirection.TryGetValue(me.whoAmI, out int dir) || dir == 0)
                    dir = (me.whoAmI % 2 == 0) ? 1 : -1;

                float maxDist = GetRoamLeashPx() - 20f * 16f;
                int meTileX = (int)(me.Center.X / 16f);
                int meTileY = (int)(me.Bottom.Y / 16f);

                if (ownerDistance > maxDist) dir = home.X >= me.Center.X ? 1 : -1;
                else if (meTileX < 120) dir = 1;
                else if (meTileX > Main.maxTilesX - 120) dir = -1;
                else if (Main.rand.NextBool(14)) dir = -dir;

                int[] steps = new int[] { 32, 24, 16 };
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    foreach (int step in steps)
                    {
                        int tx = Math.Clamp(meTileX + dir * step, 60, Main.maxTilesX - 60);
                        if (TryFindStandableGround(tx, meTileY, 55, out int groundY))
                        {
                            ScoutDirection[me.whoAmI] = dir;
                            return new Vector2(tx * 16f + 8f, groundY * 16f);
                        }
                    }
                    dir = -dir;
                }
                ScoutDirection[me.whoAmI] = dir;
            }
            catch { }
            return orig(me, home, ownerDistance, commandArea);
        }

        private static bool TryFindStandableGround(int tx, int startY, int maxScan, out int standY)
        {
            standY = startY;
            for (int dy = 0; dy <= maxScan; dy++)
            {
                if (dy == 0)
                {
                    if (IsStandable(tx, startY)) { standY = startY; return true; }
                }
                else
                {
                    if (startY - dy > 45 && IsStandable(tx, startY - dy)) { standY = startY - dy; return true; }
                    if (startY + dy < Main.maxTilesY - 50 && IsStandable(tx, startY + dy)) { standY = startY + dy; return true; }
                }
            }
            return false;
        }

        private static bool IsStandable(int x, int y)
        {
            if (x < 45 || x >= Main.maxTilesX - 45 || y < 45 || y >= Main.maxTilesY - 45)
                return false;
            Tile floor = Framing.GetTileSafely(x, y);
            bool solidFloor = floor.HasTile && (Main.tileSolid[floor.TileType] || Main.tileSolidTop[floor.TileType]);
            if (!solidFloor)
                return false;
            for (int h = 1; h <= 3; h++)
            {
                Tile above = Framing.GetTileSafely(x, y - h);
                if (above.HasTile && Main.tileSolid[above.TileType] && !Main.tileSolidTop[above.TileType])
                    return false;
                if (above.LiquidAmount > 40 && above.LiquidType == LiquidID.Lava)
                    return false;
            }
            return true;
        }

        private void DetourFollowOwner(OrigFollowOwner orig, object brain, Player me, Player owner, float sideOffset, float idleReachX, int squadOrdinal, int squadCount, float spreadSpacing)
        {
            try
            {
                if (IsBossCombatActive())
                {
                    Player anchor = GetBossRallyAnchor(owner, me);
                    if (anchor != null && anchor != owner && anchor != me)
                    {
                        orig(brain, me, anchor, sideOffset, idleReachX, squadOrdinal, squadCount, spreadSpacing);
                        return;
                    }
                    if (IsAiSummonedBossActive || (owner != null && owner.dead))
                        return;
                }

                var cfg = GuildAIConfig.Instance;
                if ((cfg == null || cfg.EnableFreeRoam) && me != null && owner != null && !owner.dead && !IsAnyBossAlive())
                {
                    object inst = getBySlotMethod.Invoke(null, new object[] { me.whoAmI });
                    if (inst != null)
                    {
                        object[] args = new object[] { null, null };
                        bool ok = (bool)tryGetContextMethod.Invoke(inst, args);
                        object profile = args[1];
                        if (ok && profile != null && IsProfileRoaming(profile))
                        {
                            freeRoamWanderMethod.Invoke(brain, new object[] { inst, profile, me, owner });
                            return;
                        }
                    }
                }
            }
            catch { }
            orig(brain, me, owner, sideOffset, idleReachX, squadOrdinal, squadCount, spreadSpacing);
        }

        private bool IsWheelFreeExplore(object profile)
        {
            if (profileWheelActiveField == null || profileWorkModeField == null || profileExploreCmdField == null)
                return false;
            bool wheelOn = (bool)profileWheelActiveField.GetValue(profile);
            if (!wheelOn)
                return false;
            int workMode = Convert.ToInt32(profileWorkModeField.GetValue(profile));
            int expCmd = Convert.ToInt32(profileExploreCmdField.GetValue(profile));
            return workMode == 2 && expCmd == 1;
        }

        public override void PostUpdatePlayers()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            try
            {
                Player me = Main.LocalPlayer;
                if (me == null || !me.active)
                    return;

                if (IsBossCombatActive())
                {
                    foreach (var kv in expeditions)
                        kv.Value.HasTrackedPos = false;
                    UpdateBossFightAntiStall(me);
                    return;
                }

                if (bossStallTicks.Count > 0)
                    bossStallTicks.Clear();

                if (!IsWholeWorldEnabled())
                {
                    foreach (var kv in expeditions)
                        kv.Value.HasTrackedPos = false;
                    return;
                }

                UpdateWholeWorldExpeditions(me);
            }
            catch { }
        }

        private void UpdateBossFightAntiStall(Player owner)
        {
            try
            {
                var members = CompanionBridge.GetAllActiveMembers(owner);
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    Player p = m.Body;
                    if (p == null || !p.active || p.dead)
                    {
                        bossStallTicks.Remove(m.SlotIndex);
                        continue;
                    }

                    NPC boss = FindPrimaryActiveBoss(p.Center);
                    if (boss == null)
                    {
                        bossStallTicks.Remove(m.SlotIndex);
                        continue;
                    }

                    float dist = Vector2.Distance(p.Center, boss.Center);
                    bool canHit = Collision.CanHitLine(p.Center, 1, 1, boss.Center, 1, 1);
                    bool stuckOrFar = dist > 720f || (!canHit && dist > 260f && p.velocity.LengthSquared() < 2.25f) ||
                                      (owner.dead && dist > 480f && p.velocity.LengthSquared() < 1.2f);

                    if (!stuckOrFar)
                    {
                        bossStallTicks[m.SlotIndex] = 0;
                        continue;
                    }

                    int ticks = bossStallTicks.TryGetValue(m.SlotIndex, out int cur) ? (cur + 1) : 1;
                    bossStallTicks[m.SlotIndex] = ticks;

                    if (ticks < 24)
                        continue;

                    float side = ((m.SlotIndex % 2 == 0) ? 1f : -1f) * (260f + (m.SlotIndex % 4) * 45f);
                    float yOff = -48f - (m.SlotIndex % 3) * 32f;
                    Vector2 vantage = boss.Center + new Vector2(side, yOff);
                    vantage.X = MathHelper.Clamp(vantage.X, 60f * 16f, (Main.maxTilesX - 60) * 16f);
                    vantage.Y = MathHelper.Clamp(vantage.Y, 60f * 16f, (Main.maxTilesY - 65) * 16f);

                    Vector2 toVantage = vantage - p.Center;
                    float vd = toVantage.Length();
                    if (vd > 24f)
                    {
                        float stepSpeed = dist > 1400f ? 15f : 10.5f;
                        Vector2 step = (toVantage / vd) * Math.Min(stepSpeed, vd);
                        Vector2 nextPos = p.position + step;

                        int nTx = Math.Clamp((int)((nextPos.X + p.width * 0.5f) / 16f), 50, Main.maxTilesX - 50);
                        int nTy = Math.Clamp((int)((nextPos.Y + p.height * 0.5f) / 16f), 50, Main.maxTilesY - 50);
                        Tile ahead = Framing.GetTileSafely(nTx, nTy);
                        if (ahead.LiquidAmount > 60 && ahead.LiquidType == LiquidID.Lava)
                            nextPos.Y = p.position.Y - stepSpeed;

                        p.position = nextPos;
                        p.velocity = step * 0.45f;
                        p.direction = (boss.Center.X >= p.Center.X) ? 1 : -1;
                        p.fallStart = (int)(p.position.Y / 16f);
                        p.breath = p.breathMax;
                    }
                }
            }
            catch { }
        }

        public static int LiveSpeedOverride { get; set; }

        private void UpdateWholeWorldExpeditions(Player owner)
        {
            var cfg = GuildAIConfig.Instance;
            bool useDijkstra = cfg != null && cfg.EnableDijkstraTraversal && !cfg.AllowLegacyGhostTraversal;
            int rawSpeed = LiveSpeedOverride > 0 ? LiveSpeedOverride : (cfg != null ? cfg.ExpeditionSpeed : 42);
            float tilesPerSec = Math.Clamp(rawSpeed, 8, 80);
            float pxPerTick = (tilesPerSec * 16f) / 60f;

            // P0 FIX #3: Clear TrackedPos for any slot that is currently dead or inactive so respawn never snaps back!
            foreach (var kv in expeditions)
            {
                int sl = kv.Key;
                if (sl < 0 || sl >= Main.maxPlayers || Main.player[sl] == null || !Main.player[sl].active || Main.player[sl].dead)
                {
                    kv.Value.HasTrackedPos = false;
                    GuildPathScheduler.ClearTarget(sl);
                }
            }

            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return;

            foreach (GuildMember m in members)
            {
                Player p = m.Body;
                if (p == null || !p.active || p.dead)
                {
                    if (expeditions.TryGetValue(m.SlotIndex, out ExpeditionState deadSt))
                        deadSt.HasTrackedPos = false;
                    GuildPathScheduler.ClearTarget(m.SlotIndex);
                    continue;
                }

                if (!IsMemberExploring(m))
                {
                    if (expeditions.TryGetValue(m.SlotIndex, out ExpeditionState idleSt))
                        idleSt.HasTrackedPos = false;
                    GuildPathScheduler.ClearTarget(m.SlotIndex);
                    continue;
                }

                if (!expeditions.TryGetValue(m.SlotIndex, out ExpeditionState st))
                {
                    st = new ExpeditionState();
                    expeditions[m.SlotIndex] = st;
                }

                // v4.0 Life-Skill Destination Priority (Architect / Shimmer Scout / Angler — yields immediately on boss combat!)
                bool onLifeSkill = false;
                if (GuildLifeSkillController.Instance != null &&
                    GuildLifeSkillController.Instance.TryGetLifeSkillDestination(m.SlotIndex, out Vector2 lifeTarget, out bool anchored))
                {
                    onLifeSkill = true;
                    if (anchored)
                    {
                        st.TargetPos = lifeTarget;
                        st.Arrived = true;
                        if (useDijkstra)
                        {
                            GuildPathScheduler.ClearTarget(m.SlotIndex);
                        }
                        else
                        {
                            p.velocity = Vector2.Zero;
                            p.fallStart = (int)(p.position.Y / 16f);
                            p.breath = p.breathMax;
                            st.TrackedPos = p.position;
                            st.HasTrackedPos = true;
                        }
                        continue;
                    }
                    st.TargetPos = lifeTarget;
                    st.Arrived = false;
                    st.RetargetTicks = 120;
                }

                string goalId = SlowBrainDirector.Instance != null
                    ? SlowBrainDirector.Instance.GetGoalId(m)
                    : "forest_forage";
                if (string.IsNullOrEmpty(goalId))
                    goalId = "forest_forage";

                bool needTarget = !onLifeSkill && (st.TargetPos == Vector2.Zero ||
                    !string.Equals(st.GoalId, goalId, StringComparison.OrdinalIgnoreCase) ||
                    --st.RetargetTicks <= 0);

                if (needTarget)
                {
                    st.GoalId = goalId;
                    st.TargetPos = WorldBiomeLocator.PickWaypointForGoal(goalId, p.Center, m.SlotIndex);
                    st.Arrived = false;
                    st.DwellTicks = 0;
                    st.RetargetTicks = Main.rand.Next(2400, 3800);
                }

                // === v5.0 TRUE NON-GHOSTING HPA* / DIJKSTRA REAL-PHYSICS TRAVERSAL ===
                if (useDijkstra)
                {
                    st.HasTrackedPos = false;
                    string tag = onLifeSkill ? "life_skill" : goalId;
                    GuildPathScheduler.RequestMoveTo(m, st.TargetPos, tag, onLifeSkill);

                    NavStatus navSt = GuildPathScheduler.GetStatus(m.SlotIndex);
                    float curDist = Vector2.Distance(p.Center, st.TargetPos);
                    float dijkstraArrive = onLifeSkill ? (5f * 16f) : (24f * 16f);

                    if (navSt == NavStatus.Arrived || curDist <= dijkstraArrive)
                    {
                        st.Arrived = true;
                        if (!onLifeSkill)
                        {
                            st.DwellTicks++;
                            if (st.DwellTicks >= 420)
                            {
                                st.TargetPos = WorldBiomeLocator.PickWaypointForGoal(goalId, p.Center, m.SlotIndex);
                                st.DwellTicks = 0;
                                st.Arrived = false;
                                st.RetargetTicks = Main.rand.Next(2400, 3800);
                                GuildPathScheduler.RequestMoveTo(m, st.TargetPos, tag, false);
                            }
                        }
                    }
                    else if (navSt == NavStatus.Unreachable && !onLifeSkill)
                    {
                        // Pick a fresh reachable waypoint in the target biome cleanly!
                        st.TargetPos = WorldBiomeLocator.PickWaypointForGoal(goalId, p.Center, m.SlotIndex);
                        st.DwellTicks = 0;
                        st.Arrived = false;
                        st.RetargetTicks = Main.rand.Next(1800, 3000);
                        GuildPathScheduler.RequestMoveTo(m, st.TargetPos, tag, false);
                    }
                    else
                    {
                        st.Arrived = false;
                    }
                    continue;
                }

                float distToOwner = Vector2.Distance(owner.Center, p.Center);

                // P0 FIX #3 safety guard: if companion just respawned/recalled right next to Kirito while TrackedPos is far away, re-sync!
                if (st.HasTrackedPos && distToOwner < 20f * 16f && Vector2.Distance(p.position, st.TrackedPos) > 100f * 16f)
                    st.HasTrackedPos = false;

                // Pause free-roam navigation briefly only if a visible hostile mob is right on top of the companion near Kirito (never freezes surface builders!)
                if (!onLifeSkill && distToOwner < 32f * 16f && HasNearbyHostile(p.Center, 10f * 16f))
                {
                    st.TrackedPos = p.position;
                    st.HasTrackedPos = true;
                    continue;
                }

                Vector2 curPos = p.position;
                if (st.HasTrackedPos && (distToOwner > 45f * 16f || Vector2.Distance(curPos, st.TrackedPos) > 40f * 16f))
                    curPos = st.TrackedPos;

                Vector2 curCenter = curPos + new Vector2(p.width * 0.5f, p.height * 0.5f);
                Vector2 toTarget = st.TargetPos - curCenter;
                float dist = toTarget.Length();

                if (st.PylonHopCooldown > 0)
                    st.PylonHopCooldown--;

                // v5.2.0 FastGhost + Real Pylon Hops: if target is > 550 tiles away and an active Pylon slashes travel by >= 400 tiles,
                // hop cleanly through the Pylon network (zero boss/danger bypass, zero Shimmer landing, 6s cooldown)!
                if (dist > 550f * 16f && st.PylonHopCooldown <= 0 && !IsBossCombatActive() && !NPC.AnyDanger(false, false))
                {
                    if (TryFindShortcutPylon(curCenter, st.TargetPos, dist, out Vector2 pylonDest))
                    {
                        curPos = pylonDest;
                        p.position = curPos;
                        p.velocity = Vector2.Zero;
                        p.fallStart = (int)(curPos.Y / 16f);
                        p.breath = p.breathMax;
                        st.TrackedPos = curPos;
                        st.HasTrackedPos = true;
                        st.PylonHopCooldown = 360;
                        try
                        {
                            for (int d = 0; d < 12; d++)
                                Dust.NewDust(p.position, p.width, p.height, DustID.MagicMirror);
                        }
                        catch { }
                        continue;
                    }
                }

                float arriveDist = onLifeSkill ? (4f * 16f) : (26f * 16f);
                if (dist <= arriveDist)
                {
                    st.Arrived = true;
                    if (onLifeSkill)
                    {
                        p.velocity = Vector2.Zero;
                    }
                    else
                    {
                        st.DwellTicks++;
                        if (st.DwellTicks >= 420)
                        {
                            st.TargetPos = WorldBiomeLocator.PickWaypointForGoal(goalId, curCenter, m.SlotIndex);
                            st.DwellTicks = 0;
                            st.Arrived = false;
                            st.RetargetTicks = Main.rand.Next(2400, 3800);
                        }
                        float swayX = (float)Math.Sin((Main.GameUpdateCount + m.SlotIndex * 37) * 0.04f) * (pxPerTick * 0.45f);
                        curPos.X = MathHelper.Clamp(curPos.X + swayX, 60f * 16f, (Main.maxTilesX - 60) * 16f);
                        p.direction = swayX >= 0f ? 1 : -1;
                        p.velocity = new Vector2(swayX, 0f);
                    }
                }
                else
                {
                    Vector2 stepVec;
                    bool isSurfaceGoal = !onLifeSkill && goalId.Equals("forest_forage", StringComparison.OrdinalIgnoreCase);

                    float departDistPx = onLifeSkill ? (18f * 16f) : (38f * 16f);
                    bool useSurfaceDeparture = isSurfaceGoal || (distToOwner < departDistPx && st.TargetPos.Y > curCenter.Y + 80f && Math.Abs(toTarget.X) > 120f);

                    float activePxPerTick = onLifeSkill ? (pxPerTick * 1.4f) : pxPerTick;

                    if (useSurfaceDeparture)
                    {
                        float dirX = Math.Sign(toTarget.X);
                        if (dirX == 0f) dirX = (m.SlotIndex % 2 == 0) ? 1f : -1f;
                        float nextX = curPos.X + dirX * activePxPerTick;
                        int nextTileX = Math.Clamp((int)((nextX + p.width * 0.5f) / 16f), 60, Main.maxTilesX - 60);
                        float desiredY = WorldBiomeLocator.FindSurfaceY(nextTileX) * 16f - p.height;
                        float dy = MathHelper.Clamp(desiredY - curPos.Y, -activePxPerTick * 1.25f, activePxPerTick * 1.25f);
                        stepVec = new Vector2(dirX * activePxPerTick, dy);
                    }
                    else
                    {
                        int cTx = Math.Clamp((int)(curCenter.X / 16f), 50, Main.maxTilesX - 50);
                        int cTy = Math.Clamp((int)(curCenter.Y / 16f), 50, Main.maxTilesY - 50);
                        bool inOpenAir = WorldBiomeLocator.IsOpenSpace(cTx, cTy);
                        float speed = inOpenAir ? activePxPerTick : (activePxPerTick * 0.94f);

                        Vector2 dir = toTarget / dist;
                        stepVec = dir * speed;

                        int nTx = Math.Clamp((int)((curCenter.X + stepVec.X) / 16f), 50, Main.maxTilesX - 50);
                        int nTy = Math.Clamp((int)((curCenter.Y + stepVec.Y) / 16f), 50, Main.maxTilesY - 50);
                        Tile ahead = Framing.GetTileSafely(nTx, nTy);
                        if ((ahead.LiquidAmount > 60 && ahead.LiquidType == LiquidID.Lava) ||
                            (ahead.LiquidAmount > 16 && ahead.LiquidType == LiquidID.Shimmer))
                            stepVec.Y = -speed;
                    }

                    curPos += stepVec;
                    curPos.X = MathHelper.Clamp(curPos.X, 55f * 16f, (Main.maxTilesX - 55) * 16f);
                    curPos.Y = MathHelper.Clamp(curPos.Y, 55f * 16f, (Main.maxTilesY - 55) * 16f);

                    p.direction = stepVec.X >= 0f ? 1 : -1;
                    p.velocity = stepVec;
                }

                p.position = curPos;
                p.fallStart = (int)(curPos.Y / 16f);
                p.breath = p.breathMax;
                p.gfxOffY = 0f;
                st.TrackedPos = curPos;
                st.HasTrackedPos = true;
            }
        }

        private static bool TryFindShortcutPylon(Vector2 curCenter, Vector2 targetWorld, float curDistPx, out Vector2 landingPos)
        {
            landingPos = Vector2.Zero;
            try
            {
                WorldMacroGraph graph = WorldMacroGraph.Instance;
                if (graph == null || graph.ActivePylonCount < 2 || graph.ActivePylons == null)
                    return false;

                float bestDist = curDistPx - 400f * 16f;
                int bestIdx = -1;
                for (int i = 0; i < graph.ActivePylonCount; i++)
                {
                    ActivePylonNode pn = graph.ActivePylons[i];
                    if (pn.TileX <= 45 || pn.TileY <= 45)
                        continue;
                    Vector2 pWorld = new Vector2(pn.TileX * 16f + 8f, (pn.TileY - 2) * 16f);
                    float dToTarget = Vector2.Distance(pWorld, targetWorld);
                    if (dToTarget < bestDist)
                    {
                        // Never land in Shimmer or Lava
                        Tile lt = Framing.GetTileSafely(pn.TileX, Math.Max(45, pn.TileY - 1));
                        if (lt.LiquidAmount > 16 && (lt.LiquidType == LiquidID.Shimmer || lt.LiquidType == LiquidID.Lava))
                            continue;
                        bestDist = dToTarget;
                        bestIdx = i;
                    }
                }

                if (bestIdx < 0)
                    return false;

                ActivePylonNode win = graph.ActivePylons[bestIdx];
                landingPos = new Vector2(win.TileX * 16f, Math.Max(55, win.TileY - 3) * 16f);
                return true;
            }
            catch
            {
                return false;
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

        public bool IsMemberAtBiome(int slotIndex)
        {
            return expeditions.TryGetValue(slotIndex, out ExpeditionState st) && st.Arrived;
        }

        public int SetAllExploring(Player owner)
        {
            int count = 0;
            if (GuildWorldData.Instance != null)
                GuildWorldData.Instance.SquadExploreActive = true;
            try
            {
                if (companionPlayerType != null && profilesProp != null && profileModeField != null && modeFreeRoamValue != null)
                {
                    ModPlayer mp = FindModPlayer(owner, companionPlayerType);
                    if (mp != null && profilesProp.GetValue(mp) is IList profiles)
                    {
                        foreach (object prof in profiles)
                        {
                            if (prof == null) continue;
                            profileModeField.SetValue(prof, modeFreeRoamValue);
                            if (profileWheelActiveField != null)
                                profileWheelActiveField.SetValue(prof, false);
                            count++;
                        }
                    }
                }

                if (tmateOfMethod != null && tmateIntentField != null && tmateIntentExploreValue != null)
                {
                    for (int who = 0; who < 2; who++)
                    {
                        if (CompanionBridge.GetTerramateActiveBody(who) == null)
                            continue;
                        object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                        if (cp != null)
                        {
                            tmateIntentField.SetValue(cp, tmateIntentExploreValue);
                            tmateEffectiveIntentField?.SetValue(cp, tmateIntentExploreValue);
                            count++;
                        }
                    }
                }

                expeditions.Clear();
                RepairTerramateExploreGambits(owner);
            }
            catch { }
            return count;
        }

        // /guild follow: cleanly pulls everyone off expeditions into Combat Follow (Attack for Phantoms, Follow for Asuna/Eugeo)
        public int SetAllFollowing(Player owner)
        {
            int count = 0;
            if (GuildWorldData.Instance != null)
                GuildWorldData.Instance.SquadExploreActive = false;
            try
            {
                if (companionPlayerType != null && profilesProp != null && profileModeField != null && modeAttackValue != null)
                {
                    ModPlayer mp = FindModPlayer(owner, companionPlayerType);
                    if (mp != null && profilesProp.GetValue(mp) is IList profiles)
                    {
                        foreach (object prof in profiles)
                        {
                            if (prof == null) continue;
                            profileModeField.SetValue(prof, modeAttackValue);
                            if (profileWheelActiveField != null)
                                profileWheelActiveField.SetValue(prof, false);
                            count++;
                        }
                    }
                }

                if (tmateOfMethod != null && tmateIntentField != null && tmateIntentFollowValue != null)
                {
                    for (int who = 0; who < 2; who++)
                    {
                        if (CompanionBridge.GetTerramateActiveBody(who) == null)
                            continue;
                        object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                        if (cp != null)
                        {
                            tmateIntentField.SetValue(cp, tmateIntentFollowValue);
                            tmateEffectiveIntentField?.SetValue(cp, tmateIntentFollowValue);
                            count++;
                        }
                    }
                }

                expeditions.Clear();
                RallySquadToOwner(owner, false);
            }
            catch { }
            return count;
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            try
            {
                Player me = Main.LocalPlayer;
                if (me == null || !me.active)
                    return;

                if (!repairedGambitsThisWorld)
                {
                    repairedGambitsThisWorld = true;
                    RepairTerramateExploreGambits(me);
                }

                WorldBiomeLocator.TickHardmodeWatch();

                var cfg = GuildAIConfig.Instance;

                if ((cfg == null || cfg.EnableMapReveal) && ++mapRevealTick >= 10)
                {
                    mapRevealTick = 0;
                    RevealMapAroundCompanions();
                }

                if (cfg == null || cfg.EnableBossRally)
                {
                    bool rawBossAlive = IsAnyBossAlive();
                    if (rawBossAlive)
                    {
                        bossGraceTicks = 180;
                        aiBossPendingTicks = 0;
                    }
                    else if (bossGraceTicks > 0)
                    {
                        bossGraceTicks--;
                    }
                    else if (aiBossPendingTicks > 0)
                    {
                        aiBossPendingTicks--;
                        if (aiBossPendingTicks == 0 && IsAiSummonedBossActive)
                            ClearAiSummonedBoss();
                    }

                    bool bossCombat = rawBossAlive || bossGraceTicks > 0;
                    UpdateCompanionBossRespawnTimers(me, rawBossAlive, cfg);

                    if (rawBossAlive && !bossWasAlive)
                    {
                        GuildBossTracker.BossKilledThisEncounter = false;
                        GuildBossTracker.LastKilledBossName = "";
                        returnToRoamTimer = 0;
                        bossEnforceTick = 0;
                        BossLootManager.ResetEncounter();
                        RaidDpsTracker.BeginEncounter(me);
                        PlayerKitManager.DismountGroundMountsForBoss(me);
                        Player rallyAnchor = GetBossRallyAnchor(me);
                        RallySquadToAnchor(me, rallyAnchor, true);
                        GuildBuffService.TryDrinkAllGuildCombatBuffs(me, true);
                    }
                    else if (!rawBossAlive && bossWasAlive)
                    {
                        bool trueVictory = GuildBossTracker.BossKilledThisEncounter;
                        RaidDpsTracker.FinishEncounter(me, trueVictory, GuildBossTracker.LastKilledBossName);

                        if (trueVictory)
                        {
                            if (GuildWorldData.Instance != null)
                                GuildWorldData.Instance.BossKills++;
                            SlowBrainDirector.Instance?.OnTrueBossVictory(me, GuildBossTracker.LastKilledBossName);
                            Player photoFocus = GetBossRallyAnchor(me);
                            GuildPhotographerSystem.Instance?.OnBossVictory(GuildBossTracker.LastKilledBossName, photoFocus != null ? photoFocus.Center : me.Center);
                        }
                        GuildBossTracker.BossKilledThisEncounter = false;
                        ClearAiSummonedBoss();

                        if (ralliedPrevMode.Count > 0 || ralliedPrevTmateIntent.Count > 0 ||
                            (GuildWorldData.Instance != null && GuildWorldData.Instance.SquadExploreActive))
                            returnToRoamTimer = 180;
                    }

                    // v3.4.1 Boss Combat Follow Lock + v4.0 Boss Buff Top-Up: continuously keep ALL 9 teammates in Combat Follow!
                    if (bossCombat)
                    {
                        if (++bossEnforceTick >= 15)
                        {
                            bossEnforceTick = 0;
                            EnforceBossCombatFollow(me);
                        }
                        if (Main.GameUpdateCount % 3600 == 120)
                            GuildBuffService.TryDrinkAllGuildCombatBuffs(me, true);
                    }
                    else if (Main.GameUpdateCount % 10800 == 300)
                    {
                        GuildBuffService.TryDrinkAllGuildCombatBuffs(me, false);
                    }

                    if (!bossCombat && returnToRoamTimer > 0)
                    {
                        // Wait until Kirito is alive before sending everyone back out
                        if (!me.dead)
                        {
                            returnToRoamTimer--;
                            if (returnToRoamTimer == 0)
                                RestoreRoamModes(me);
                        }
                    }

                    // v3.3.1 Sticky Explore Watchdog: ONLY runs when no boss is active AND grace/return timers are done!
                    if (!bossCombat && returnToRoamTimer == 0 && !me.dead && (cfg == null || cfg.EnableFreeRoam) &&
                        GuildWorldData.Instance != null && GuildWorldData.Instance.SquadExploreActive &&
                        ++stickyExploreTick >= 60)
                    {
                        stickyExploreTick = 0;
                        EnforceStickyExplore(me);
                    }

                    bossWasAlive = rawBossAlive;
                }
            }
            catch { }
        }

        private void EnforceStickyExplore(Player owner)
        {
            try
            {
                if (companionPlayerType != null && profilesProp != null && profileModeField != null && modeFreeRoamValue != null)
                {
                    ModPlayer mp = FindModPlayer(owner, companionPlayerType);
                    if (mp != null && profilesProp.GetValue(mp) is IList profiles)
                    {
                        foreach (object prof in profiles)
                        {
                            if (prof == null) continue;
                            int curMode = Convert.ToInt32(profileModeField.GetValue(prof));
                            if (curMode == 0) // Reset to Attack/Follow by revive or reload -> restore FreeRoam!
                            {
                                profileModeField.SetValue(prof, modeFreeRoamValue);
                                if (profileWheelActiveField != null)
                                    profileWheelActiveField.SetValue(prof, false);
                            }
                        }
                    }
                }

                if (tmateOfMethod != null && tmateIntentField != null && tmateIntentExploreValue != null)
                {
                    for (int who = 0; who < 2; who++)
                    {
                        Player body = CompanionBridge.GetTerramateActiveBody(who);
                        if (body == null || body.dead)
                            continue;
                        object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                        if (cp == null) continue;
                        int curIntent = Convert.ToInt32(tmateIntentField.GetValue(cp));
                        if (curIntent == 1 || curIntent == 5) // Follow or lingering Boss intent -> restore Explore!
                        {
                            tmateIntentField.SetValue(cp, tmateIntentExploreValue);
                            tmateEffectiveIntentField?.SetValue(cp, tmateIntentExploreValue);
                        }
                    }
                }
            }
            catch { }
        }

        private void UpdateCompanionBossRespawnTimers(Player owner, bool bossAlive, GuildAIConfig cfg)
        {
            int bossSec = cfg != null ? cfg.BossRespawnSeconds : 30;
            if (bossSec <= 0)
            {
                trackedDeadSlots.Clear();
                kiritoWasDead = owner != null && owner.dead;
                kiritoBossRespawnTicks = 0;
                return;
            }
            int targetTicks = bossSec * 60;

            if (owner.dead)
            {
                if (!kiritoWasDead)
                {
                    kiritoWasDead = true;
                    kiritoBossRespawnTicks = ((bossAlive || bossWasAlive) && IsKiritoNearActiveBoss(owner)) ? targetTicks : 0;
                }

                if (kiritoBossRespawnTicks > 0)
                {
                    if (bossAlive)
                    {
                        kiritoBossRespawnTicks--;
                        if (owner.respawnTimer < kiritoBossRespawnTicks)
                            owner.respawnTimer = kiritoBossRespawnTicks;
                    }
                    else
                    {
                        // Boss died or despawned (raid wipe) -> snap Kirito back down to <= 3s so you never sit dead on an empty screen!
                        kiritoBossRespawnTicks = Math.Min(kiritoBossRespawnTicks, 180);
                        if (owner.respawnTimer > 180)
                            owner.respawnTimer = 180;
                    }
                }
                else if (!bossAlive && owner.respawnTimer > 180)
                {
                    owner.respawnTimer = 180;
                }
            }
            else
            {
                kiritoWasDead = false;
                kiritoBossRespawnTicks = 0;
            }

            // 1. Terramate (dynamic slots)
            if (tmateOfMethod != null && tmateRespawnTimerField != null)
            {
                for (int who = 0; who < 2; who++)
                {
                    int slot = CompanionBridge.GetTerramateBodySlot(who);
                    try
                    {
                        object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                        if (cp == null) continue;
                        int rt = (int)tmateRespawnTimerField.GetValue(cp);
                        if (rt > 0)
                        {
                            if (bossAlive && trackedDeadSlots.Add(slot) && rt < targetTicks)
                                tmateRespawnTimerField.SetValue(cp, targetTicks);
                            else if (!bossAlive && rt > 180)
                                tmateRespawnTimerField.SetValue(cp, 180); // Quick 3s revive once fight ends!
                        }
                        else
                        {
                            trackedDeadSlots.Remove(slot);
                        }
                    }
                    catch { }
                }
            }

            // 2. MoreAIPlayer Phantoms (slots 0..252)
            if (getBySlotMethod != null && instReviveTicksField != null)
            {
                for (int slot = Main.maxPlayers - 1; slot >= 0; slot--)
                {
                    if (slot == Main.myPlayer || CompanionBridge.IsTerramateSlot(slot))
                        continue;
                    try
                    {
                        object inst = getBySlotMethod.Invoke(null, new object[] { slot });
                        if (inst == null) { trackedDeadSlots.Remove(slot); continue; }
                        int rt = (int)instReviveTicksField.GetValue(inst);
                        if (rt > 0)
                        {
                            if (bossAlive && trackedDeadSlots.Add(slot) && rt < targetTicks)
                                instReviveTicksField.SetValue(inst, targetTicks);
                            else if (!bossAlive && rt > 180)
                                instReviveTicksField.SetValue(inst, 180); // Quick 3s revive once fight ends!
                        }
                        else
                        {
                            trackedDeadSlots.Remove(slot);
                        }
                    }
                    catch { }
                }
            }
        }

        public static bool IsAnyBossAlive()
        {
            if (Main.CurrentFrameFlags.AnyActiveBossNPC)
                return true;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active)
                    continue;
                if (n.boss ||
                    n.GetBossHeadTextureIndex() >= 0 ||
                    (n.type >= NPCID.EaterofWorldsHead && n.type <= NPCID.EaterofWorldsTail))
                    return true;
            }
            return false;
        }

        private void EnforceBossCombatFollow(Player owner)
        {
            try
            {
                if (companionPlayerType != null && profilesProp != null && profileModeField != null && modeAttackValue != null)
                {
                    ModPlayer mp = FindModPlayer(owner, companionPlayerType);
                    if (mp != null && profilesProp.GetValue(mp) is IList profiles)
                    {
                        foreach (object prof in profiles)
                        {
                            if (prof == null) continue;
                            int curMode = Convert.ToInt32(profileModeField.GetValue(prof));
                            bool wheelOn = profileWheelActiveField != null && (bool)profileWheelActiveField.GetValue(prof);
                            if (curMode != 0 || wheelOn)
                            {
                                profileModeField.SetValue(prof, modeAttackValue);
                                if (profileWheelActiveField != null)
                                    profileWheelActiveField.SetValue(prof, false);
                            }
                            if (profileRogueStealthWaitField != null && (bool)profileRogueStealthWaitField.GetValue(prof))
                                profileRogueStealthWaitField.SetValue(prof, false);
                        }
                    }
                }

                bool remoteOrKiritoFar = IsAiSummonedBossActive || owner.dead || !IsKiritoNearActiveBoss(owner);
                int desiredIntentInt = (remoteOrKiritoFar && tmateIntentBossValue != null) ? 5 : 1;
                object desiredIntentObj = (remoteOrKiritoFar && tmateIntentBossValue != null) ? tmateIntentBossValue : tmateIntentFollowValue;

                if (tmateOfMethod != null && tmateIntentField != null && desiredIntentObj != null)
                {
                    for (int who = 0; who < 2; who++)
                    {
                        Player body = CompanionBridge.GetTerramateActiveBody(who);
                        if (body == null || body.dead)
                            continue;
                        object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                        if (cp == null) continue;
                        int curIntent = Convert.ToInt32(tmateIntentField.GetValue(cp));
                        if (curIntent != desiredIntentInt)
                        {
                            tmateIntentField.SetValue(cp, desiredIntentObj);
                            tmateEffectiveIntentField?.SetValue(cp, desiredIntentObj);
                        }
                    }
                }
            }
            catch { }
        }

        public void RallySquadToOwner(Player me, bool isBoss)
        {
            RallySquadToAnchor(me, me, isBoss);
        }

        public void RallySquadToAnchor(Player owner, Player anchor, bool isBoss)
        {
            if (anchor == null || !anchor.active)
                anchor = owner;
            if (anchor == null)
                return;

            int ralliedCount = 0;
            foreach (var kv in expeditions)
                kv.Value.HasTrackedPos = false;

            for (int i = 0; i < Main.maxPlayers; i++)
            {
                if (!CompanionBridge.IsActiveCompanion(i, out Player p) || p.dead)
                    continue;
                GuildPathScheduler.ClearTarget(i);
                if (p.whoAmI == anchor.whoAmI)
                    continue;

                if (!isBoss || Vector2.Distance(anchor.Center, p.Center) > RallyThreshold)
                {
                    if (GuildWormholeSystem.WormholeToPlayer(p, anchor, isBoss ? "Boss Fight" : "Rally", false))
                        ralliedCount++;
                }
            }

            int modeSwitched = isBoss ? SwitchRoamToAttack(owner) : 0;
            if (ralliedCount > 0 || modeSwitched > 0)
            {
                string targetLabel = !string.IsNullOrWhiteSpace(anchor.name) ? anchor.name : "the summoner";
                string msg = isBoss
                    ? (IsAiSummonedBossActive
                        ? "[Wormhole] AI Farm Boss engaged! Squad wormholed to " + targetLabel + " (you're safe at base)!"
                        : "[Wormhole] Boss detected! Squad wormholed to " + targetLabel + " (Boss Combat Mode)!")
                    : "[Wormhole] Rallied " + ralliedCount + " teammates to " + targetLabel + "!";
                Main.NewText(msg, RallyColor);
            }
        }

        // P0 FIX #2: Switches BOTH Phantoms (clearing WheelCommandsActive) AND Asuna/Eugeo (Intent + EffectiveIntent -> Boss)!
        private int SwitchRoamToAttack(Player me)
        {
            int count = 0;

            if (companionPlayerType != null && profilesProp != null && profileIdProp != null && profileModeField != null)
            {
                ModPlayer mp = FindModPlayer(me, companionPlayerType);
                if (mp != null && profilesProp.GetValue(mp) is IList profiles)
                {
                    foreach (object prof in profiles)
                    {
                        if (prof == null) continue;
                        int curMode = Convert.ToInt32(profileModeField.GetValue(prof));
                        bool wheelOn = profileWheelActiveField != null && (bool)profileWheelActiveField.GetValue(prof);
                        if (curMode == 6 || (curMode == 5 && IsWheelFreeExplore(prof)))
                        {
                            int id = (int)profileIdProp.GetValue(prof);
                            ralliedPrevMode[id] = new SavedPhantomMode { Mode = curMode, WheelActive = wheelOn };
                            profileModeField.SetValue(prof, modeAttackValue);
                            if (profileWheelActiveField != null)
                                profileWheelActiveField.SetValue(prof, false);
                            count++;
                        }
                    }
                }
            }

            if (tmateOfMethod != null && tmateIntentField != null && tmateIntentFollowValue != null)
            {
                for (int who = 0; who < 2; who++)
                {
                    if (CompanionBridge.GetTerramateActiveBody(who) == null)
                        continue;
                    try
                    {
                        object cp = tmateOfMethod.Invoke(null, new object[] { me, who });
                        if (cp == null) continue;
                        int curIntent = Convert.ToInt32(tmateIntentField.GetValue(cp));
                        if (curIntent != 1) // Switch Terramate straight into Combat Follow (1) for boss fights!
                        {
                            ralliedPrevTmateIntent[who] = curIntent;
                            tmateIntentField.SetValue(cp, tmateIntentFollowValue);
                            tmateEffectiveIntentField?.SetValue(cp, tmateIntentFollowValue);
                            count++;
                        }
                    }
                    catch { }
                }
            }

            return count;
        }

        private void RestoreRoamModes(Player me)
        {
            int restored = 0;

            if (companionPlayerType != null && profilesProp != null && profileIdProp != null && profileModeField != null)
            {
                ModPlayer mp = FindModPlayer(me, companionPlayerType);
                if (mp != null && profilesProp.GetValue(mp) is IList profiles)
                {
                    foreach (object prof in profiles)
                    {
                        if (prof == null) continue;
                        int id = (int)profileIdProp.GetValue(prof);
                        if (ralliedPrevMode.TryGetValue(id, out SavedPhantomMode saved))
                        {
                            int curMode = Convert.ToInt32(profileModeField.GetValue(prof));
                            if (curMode == 0)
                            {
                                profileModeField.SetValue(prof, Enum.ToObject(companionModeEnumType, saved.Mode));
                                if (profileWheelActiveField != null)
                                    profileWheelActiveField.SetValue(prof, saved.WheelActive);
                                restored++;
                            }
                        }
                    }
                }
            }
            ralliedPrevMode.Clear();

            if (tmateOfMethod != null && tmateIntentField != null && tmateIntentEnumType != null)
            {
                foreach (var kv in ralliedPrevTmateIntent)
                {
                    try
                    {
                        object cp = tmateOfMethod.Invoke(null, new object[] { me, kv.Key });
                        if (cp == null) continue;
                        int curIntent = Convert.ToInt32(tmateIntentField.GetValue(cp));
                        if (curIntent == 1 || curIntent == 5) // Restore after boss fight if still in Boss/Follow mode!
                        {
                            object prevObj = Enum.ToObject(tmateIntentEnumType, kv.Value);
                            tmateIntentField.SetValue(cp, prevObj);
                            tmateEffectiveIntentField?.SetValue(cp, prevObj);
                            restored++;
                        }
                    }
                    catch { }
                }
            }
            ralliedPrevTmateIntent.Clear();

            if (restored > 0)
                Main.NewText("[Guild] Fight over — guildmates heading back out across the world!", new Color(255, 175, 175));
        }

        private static ModPlayer FindModPlayer(Player player, Type targetType)
        {
            foreach (ModPlayer mp in player.ModPlayers)
            {
                if (mp != null && mp.GetType() == targetType)
                    return mp;
            }
            return null;
        }

        private static void RevealMapAroundCompanions()
        {
            if (Main.Map == null || !Main.mapEnabled)
                return;

            const int radius = 15;
            const int r2 = radius * radius;
            bool touched = false;

            for (int i = 0; i < Main.maxPlayers; i++)
            {
                if (!CompanionBridge.IsActiveCompanion(i, out Player p) || p.dead)
                    continue;

                int cx = (int)(p.Center.X / 16f);
                int cy = (int)(p.Center.Y / 16f);
                int minX = Math.Max(10, cx - radius);
                int maxX = Math.Min(Main.maxTilesX - 10, cx + radius);
                int minY = Math.Max(10, cy - radius);
                int maxY = Math.Min(Main.maxTilesY - 10, cy + radius);

                for (int x = minX; x <= maxX; x++)
                {
                    int dx = x - cx;
                    for (int y = minY; y <= maxY; y++)
                    {
                        int dy = y - cy;
                        if (dx * dx + dy * dy <= r2)
                        {
                            if (Main.Map.UpdateLighting(x, y, 255))
                                touched = true;
                        }
                    }
                }
            }

            if (touched)
                Main.refreshMap = true;
        }
    }
}
