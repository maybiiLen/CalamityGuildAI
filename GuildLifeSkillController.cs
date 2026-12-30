using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI16
{
    public class GuildLifeSkillController : ModSystem
    {
        public static GuildLifeSkillController Instance { get; private set; }

        private static readonly Color AmbientChatColor = new Color(175, 235, 255);
        private const int SchedulerIntervalTicks = 300; // 5 seconds (fast All-Hands crew assignment!)
        private const int AmbientChatCooldownTicks = 7200; // 120 seconds minimum between ambient lines
        private const int MaxOrderResultHistory = 12;

        // Reflection handles for prefix anchoring detours
        private static PropertyInfo moreInstEntityProp;
        private static PropertyInfo moreInstSlotProp;
        private static FieldInfo moreInstWantsUseField;
        private static FieldInfo moreInstWantsAltField;
        private static MethodInfo tmateOutputResetMethod;

        private sealed class OrderResultEntry
        {
            public string OrderId;
            public string Directive;
            public string Status;
            public string Summary;
            public string TimestampUtc;
        }

        private readonly List<OrderResultEntry> recentOrders = new List<OrderResultEntry>();
        private int schedulerTick;
        private int ambientChatTick;
        private int lastChatterIndex = -1;

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            Instance = null;
            recentOrders.Clear();
            schedulerTick = 0;
            ambientChatTick = 0;
        }

        public override void OnWorldLoad()
        {
            schedulerTick = 600; // First hobby check ~10s after entering world
            ambientChatTick = 2400;
            recentOrders.Clear();
        }

        public override void OnWorldUnload()
        {
            schedulerTick = 0;
            ambientChatTick = 0;
            recentOrders.Clear();
        }

        public override void PostSetupContent()
        {
            if (Main.dedServ)
                return;

            InstallMoreAIAnchorHook();
            InstallTerramateAnchorHook();
        }

        private void InstallMoreAIAnchorHook()
        {
            try
            {
                if (!ModLoader.TryGetMod("MoreAIPlayer", out Mod moreAi) || moreAi.Code == null)
                    return;

                Assembly asm = moreAi.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                Type instType = asm.GetType("MoreAIPlayer.Companion.CompanionInstance");
                Type brainType = asm.GetType("MoreAIPlayer.Companion.AI.CompanionBrain");
                if (instType == null || brainType == null)
                    return;

                moreInstEntityProp = instType.GetProperty("Entity", any);
                moreInstSlotProp = instType.GetProperty("Slot", any);
                moreInstWantsUseField = instType.GetField("WantsUseItem", any);
                moreInstWantsAltField = instType.GetField("WantsAltUse", any);

                MethodInfo updateMethod = brainType.GetMethod("Update", any);
                if (updateMethod == null)
                    return;

                ParameterInfo[] ps = updateMethod.GetParameters();
                if (ps.Length < 3 || !instType.IsAssignableFrom(ps[0].ParameterType))
                    return;

                MonoModHooks.Modify(updateMethod, il =>
                {
                    var c = new ILCursor(il);
                    ILLabel runOrig = c.DefineLabel();
                    c.Emit(OpCodes.Ldarg_1); // CompanionInstance instance
                    c.EmitDelegate<Func<object, bool>>(ShouldSuppressMoreAIUpdate);
                    c.Emit(OpCodes.Brfalse_S, runOrig);
                    c.Emit(OpCodes.Ret);
                    c.MarkLabel(runOrig);
                });

                Mod.Logger.Info("CalamityGuildAI16: Installed MoreAIPlayer CompanionBrain.Update life-skill anchor prefix.");
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI16: MoreAIPlayer anchor hook skipped: " + ex.Message);
            }
        }

        private void InstallTerramateAnchorHook()
        {
            try
            {
                if (!ModLoader.TryGetMod("AICompanion", out Mod tmate) || tmate.Code == null)
                    return;

                Assembly asm = tmate.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                Type brainType = asm.GetType("AICompanion.Common.AI.CompanionBrain");
                if (brainType == null)
                    return;

                MethodInfo tickMethod = brainType.GetMethod("Tick", any);
                if (tickMethod == null)
                    return;

                ParameterInfo[] ps = tickMethod.GetParameters();
                if (ps.Length < 2 || ps[0].ParameterType != typeof(Player))
                    return;

                bool hasOutputParam = ps.Length >= 9 && ps[8].ParameterType.Name == "ControlOutput";
                if (hasOutputParam)
                    tmateOutputResetMethod = ps[8].ParameterType.GetMethod("Reset", any, null, Type.EmptyTypes, null);

                MonoModHooks.Modify(tickMethod, il =>
                {
                    var c = new ILCursor(il);
                    ILLabel runOrig = c.DefineLabel();
                    if (hasOutputParam && il.Method != null && il.Method.Parameters.Count >= 9)
                    {
                        c.Emit(OpCodes.Ldarg_1);          // Player body (arg 0 is 'this')
                        c.Emit(OpCodes.Ldarg_S, (byte)9); // ControlOutput output (9th explicit param = IL arg 9)
                        c.EmitDelegate<Func<Player, object, bool>>(ShouldSuppressTerramateTickWithOutput);
                    }
                    else
                    {
                        c.Emit(OpCodes.Ldarg_1); // Player body
                        c.EmitDelegate<Func<Player, bool>>(ShouldSuppressTerramateTick);
                    }
                    c.Emit(OpCodes.Brfalse_S, runOrig);
                    c.Emit(OpCodes.Ret);
                    c.MarkLabel(runOrig);
                });

                Mod.Logger.Info("CalamityGuildAI16: Installed AICompanion CompanionBrain.Tick life-skill anchor prefix.");
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI16: Terramate anchor hook skipped: " + ex.Message);
            }
        }

        private static bool ShouldSuppressMoreAIUpdate(object inst)
        {
            if (Main.netMode != 0 || Main.dedServ || Instance == null || inst == null)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;

            try
            {
                Player body = moreInstEntityProp != null ? (moreInstEntityProp.GetValue(inst) as Player) : null;
                if (body == null && moreInstSlotProp != null)
                {
                    int sl = (int)moreInstSlotProp.GetValue(inst);
                    if (sl >= 0 && sl < Main.maxPlayers)
                        body = Main.player[sl];
                }

                if (body == null || !body.active || body.dead)
                    return false;

                if (!Instance.TryGetLifeSkillDestination(body.whoAmI, out _, out bool anchored))
                    return false;

                if (HasNearbyHostile(body.Center, 128f))
                    return false;

                // v5.0.2 FIX: ONLY brake velocity & zero movement controls when ANCHORED at the build/fishing/shimmer site!
                // During Dijkstra transit (anchored == false), suppress MoreAIPlayer's idle wandering WITHOUT braking physics!
                if (anchored)
                {
                    body.controlLeft = false;
                    body.controlRight = false;
                    body.controlJump = false;
                    body.controlUp = false;
                    body.controlDown = false;
                    body.velocity.X *= 0.6f;
                }
                body.controlUseItem = false;
                body.controlUseTile = false;

                if (moreInstWantsUseField != null)
                    moreInstWantsUseField.SetValue(inst, false);
                if (moreInstWantsAltField != null)
                    moreInstWantsAltField.SetValue(inst, false);

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool ShouldSuppressTerramateTick(Player body)
        {
            return ShouldSuppressTerramateTickWithOutput(body, null);
        }

        private static bool ShouldSuppressTerramateTickWithOutput(Player body, object output)
        {
            if (Main.netMode != 0 || Main.dedServ || Instance == null || body == null)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;

            try
            {
                if (!body.active || body.dead)
                    return false;

                if (!Instance.TryGetLifeSkillDestination(body.whoAmI, out _, out bool anchored))
                    return false;

                if (HasNearbyHostile(body.Center, 128f))
                    return false;

                if (output != null && tmateOutputResetMethod != null &&
                    tmateOutputResetMethod.DeclaringType != null &&
                    tmateOutputResetMethod.DeclaringType.IsInstanceOfType(output))
                {
                    tmateOutputResetMethod.Invoke(output, null);
                }

                // v5.0.2 FIX: ONLY brake velocity & zero movement controls when ANCHORED at the job site!
                // During Dijkstra transit (anchored == false), let GuildPathExecutor drive Asuna/Eugeo freely!
                if (anchored)
                {
                    body.controlLeft = false;
                    body.controlRight = false;
                    body.controlJump = false;
                    body.controlUp = false;
                    body.controlDown = false;
                    body.velocity.X *= 0.6f;
                }
                body.controlUseItem = false;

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

        // === Public Coordination API ===

        public bool IsAnchoredOnJob(int slotIndex)
        {
            if (slotIndex < 0 || FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            // Suppress idle tree-chopping / wandering detours BOTH while anchored AND while in LifeSkill transit
            // (still allows instant 8-tile self-defense against mobs & instant Boss Combat Lock!)
            return TryGetLifeSkillDestination(slotIndex, out _, out _);
        }

        public bool TryGetLifeSkillDestination(int slotIndex, out Vector2 worldTarget, out bool anchored)
        {
            worldTarget = Vector2.Zero;
            anchored = false;

            if (slotIndex < 0 || FastBrainRoamAndRally.IsBossCombatActive())
                return false;

            GuildEconomySystem econ = GuildEconomySystem.Instance;
            if (econ != null && econ.TryGetFarmTransitTarget(slotIndex, out worldTarget, out anchored))
                return true;

            GuildNpcRescueSystem rescue = GuildNpcRescueSystem.Instance;
            if (rescue != null && rescue.TryGetRescueTarget(slotIndex, out worldTarget, out anchored))
                return true;

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch != null && arch.TryGetBuildTarget(slotIndex, out worldTarget, out anchored))
                return true;

            GuildShimmerSystem shim = GuildShimmerSystem.Instance;
            if (shim != null && shim.TryGetScoutTarget(slotIndex, out worldTarget, out anchored))
                return true;

            GuildFishingSystem fish = GuildFishingSystem.Instance;
            if (fish != null && fish.TryGetFishingTarget(slotIndex, out worldTarget, out anchored))
                return true;

            return false;
        }

        public string GetActivityDisplayName(string stableId, string memberName)
        {
            GuildEconomySystem econ = GuildEconomySystem.Instance;
            if (econ != null && econ.IsMemberSummoningFarmBoss(stableId, memberName))
            {
                return econ.IsFarmTransitActive
                    ? ("Heading to " + econ.PendingFarmBiomeLabel + " (" + econ.PendingFarmBossName + ")")
                    : ("Summoning " + econ.PendingFarmBossName + " (" + econ.PendingFarmSecondsLeft + "s)");
            }

            GuildNpcRescueSystem rescue = GuildNpcRescueSystem.Instance;
            if (rescue != null && rescue.IsMemberRescuing(stableId, memberName))
            {
                string label = !string.IsNullOrWhiteSpace(rescue.CurrentMissionLabel) ? rescue.CurrentMissionLabel : "Hunting Lost NPCs";
                string b = rescue.CurrentBiomeLabel;
                return !string.IsNullOrWhiteSpace(b) ? (label + " (" + b + ")") : label;
            }

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch != null && arch.HasActiveProject &&
                !string.IsNullOrEmpty(memberName) &&
                arch.TryGetMemberProjectSummary(memberName, out string memberBuildSum, out int memberBuildPct))
            {
                if (memberBuildSum.IndexOf('%') >= 0)
                    return memberBuildSum;
                if (memberBuildSum.StartsWith("Building ", StringComparison.OrdinalIgnoreCase) || memberBuildSum.StartsWith("Co-op ", StringComparison.OrdinalIgnoreCase))
                    return memberBuildSum + " (" + memberBuildPct + "%)";
                return "Building " + memberBuildSum + " (" + memberBuildPct + "%)";
            }

            GuildShimmerSystem shim = GuildShimmerSystem.Instance;
            if (shim != null && shim.HasActiveScout &&
                ((!string.IsNullOrEmpty(stableId) && string.Equals(shim.ActiveScoutStableId, stableId, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrEmpty(memberName) && string.Equals(shim.ActiveScoutAssigneeName, memberName, StringComparison.OrdinalIgnoreCase))))
            {
                return "Scouting Aether Shimmer";
            }

            GuildFishingSystem fish = GuildFishingSystem.Instance;
            if (fish != null && fish.TryGetJobForMember(stableId, memberName, out FishingJob job))
            {
                return "Fishing " + GuildFishingSystem.FormatBiomeName(job.BiomeKey) + " Pond";
            }

            return "";
        }

        public string GetActivityShortTag(string stableId, string memberName)
        {
            GuildEconomySystem econ = GuildEconomySystem.Instance;
            if (econ != null && econ.IsMemberSummoningFarmBoss(stableId, memberName))
                return "FARM";

            GuildNpcRescueSystem rescue = GuildNpcRescueSystem.Instance;
            if (rescue != null && rescue.IsMemberRescuing(stableId, memberName))
                return "SCOUT";

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch != null && arch.HasActiveProject &&
                !string.IsNullOrEmpty(memberName) &&
                arch.IsMemberNameBuilding(memberName))
            {
                return "BUILD";
            }

            GuildShimmerSystem shim = GuildShimmerSystem.Instance;
            if (shim != null && shim.HasActiveScout &&
                ((!string.IsNullOrEmpty(stableId) && string.Equals(shim.ActiveScoutStableId, stableId, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrEmpty(memberName) && string.Equals(shim.ActiveScoutAssigneeName, memberName, StringComparison.OrdinalIgnoreCase))))
            {
                return "SHIMMER";
            }

            GuildFishingSystem fish = GuildFishingSystem.Instance;
            if (fish != null && fish.TryGetJobForMember(stableId, memberName, out _))
            {
                return "FISH";
            }

            return "";
        }

        public void RecordOrderResult(string orderId, string directive, string status, string summary)
        {
            recentOrders.Add(new OrderResultEntry
            {
                OrderId = orderId ?? "",
                Directive = directive ?? "",
                Status = status ?? "",
                Summary = summary ?? "",
                TimestampUtc = DateTime.UtcNow.ToString("o")
            });

            while (recentOrders.Count > MaxOrderResultHistory)
                recentOrders.RemoveAt(0);
        }

        public List<object> GetRecentOrderResultsDto()
        {
            var list = new List<object>(recentOrders.Count);
            for (int i = 0; i < recentOrders.Count; i++)
            {
                OrderResultEntry r = recentOrders[i];
                list.Add(new
                {
                    orderId = r.OrderId,
                    directive = r.Directive,
                    status = r.Status,
                    summary = r.Summary,
                    timestampUtc = r.TimestampUtc
                });
            }
            return list;
        }

        public List<object> GetActiveProjectsDto()
        {
            var list = new List<object>();

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch != null && arch.HasActiveProject)
            {
                list.AddRange(arch.GetActiveProjectsDto());
            }

            GuildNpcRescueSystem rescue = GuildNpcRescueSystem.Instance;
            if (rescue != null && rescue.HasActiveMission)
            {
                list.Add(new
                {
                    id = "npc_finder",
                    kind = "npc_rescue",
                    summary = rescue.CurrentMissionLabel + (!string.IsNullOrEmpty(rescue.CurrentBiomeLabel) ? (" (" + rescue.CurrentBiomeLabel + ")") : ""),
                    assignee = rescue.ScoutName,
                    progressPercent = 0
                });
            }

            GuildShimmerSystem shim = GuildShimmerSystem.Instance;
            if (shim != null && shim.HasActiveScout)
            {
                list.Add(new
                {
                    id = "scout_shimmer",
                    kind = "shimmer",
                    summary = "Scouting Aether Shimmer Pool",
                    assignee = shim.ActiveScoutAssigneeName,
                    progressPercent = 0
                });
            }

            GuildFishingSystem fish = GuildFishingSystem.Instance;
            if (fish != null)
            {
                var jobs = fish.GetActiveJobsSnapshot();
                for (int i = 0; i < jobs.Count; i++)
                {
                    FishingJob j = jobs[i];
                    list.Add(new
                    {
                        id = "fish_" + (j.BiomeKey ?? "forest").ToLowerInvariant(),
                        kind = "fishing",
                        summary = "Fishing " + GuildFishingSystem.FormatBiomeName(j.BiomeKey) + " (" + j.CatchesThisSession + " catches)",
                        assignee = j.AssigneeName,
                        progressPercent = Math.Clamp(100 - (int)(j.TicksRemaining * 100L / (5L * 3600L)), 0, 99)
                    });
                }
            }

            GuildEconomySystem econ = GuildEconomySystem.Instance;
            if (econ != null && econ.IsFarmBossPending)
            {
                string farmSum = econ.IsFarmTransitActive
                    ? ("Traveling to " + econ.PendingFarmBiomeLabel + " for " + econ.PendingFarmBossName)
                    : ("Summoning " + econ.PendingFarmBossName + " in " + econ.PendingFarmBiomeLabel + " (" + econ.PendingFarmSecondsLeft + "s)");
                list.Add(new
                {
                    id = "autofarm_boss",
                    kind = "economy",
                    summary = farmSum,
                    assignee = !string.IsNullOrEmpty(econ.PendingFarmRequester) ? econ.PendingFarmRequester : "Yuuki",
                    progressPercent = econ.IsFarmTransitActive ? 15 : Math.Clamp(100 - econ.PendingFarmSecondsLeft * 100 / 15, 0, 99)
                });
            }

            return list;
        }

        public void CancelAllProjects()
        {
            GuildArchitectSystem.Instance?.CancelActiveProject();
            GuildNpcRescueSystem.Instance?.CancelMission();
            GuildShimmerSystem.Instance?.CancelScout();
            GuildFishingSystem.Instance?.CancelFishing(null);
            GuildEconomySystem.Instance?.CancelPendingFarm();
        }

        // === Autonomous SAO Hobby Scheduler + In-Character Chatter ===

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            try
            {
                Player owner = Main.LocalPlayer;
                if (owner == null || !owner.active || owner.dead)
                    return;

                if (FastBrainRoamAndRally.IsBossCombatActive())
                    return;

                GuildWorldData data = GuildWorldData.Instance;
                if (data != null && !data.SquadExploreActive)
                    return;

                if (AntigravityBridge.Instance != null && AntigravityBridge.Instance.IsAntigravityOverrideActive)
                    return;

                var cfg = GuildAIConfig.Instance;

                if (++schedulerTick >= SchedulerIntervalTicks)
                {
                    schedulerTick = 0;
                    RunHobbySchedulerTick(owner, data, cfg);
                }

                if (++ambientChatTick >= AmbientChatCooldownTicks)
                {
                    ambientChatTick = 0;
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        TryEmitAmbientSaoChatter(owner);
                }
            }
            catch { }
        }

        private static void RunHobbySchedulerTick(Player owner, GuildWorldData data, GuildAIConfig cfg)
        {
            // 1. Aether Shimmer Scout (Argo — finishes in 1 trip, then joins construction!)
            if (data != null && data.AetherFound && !data.AetherScouted && (cfg == null || cfg.EnableGuildShimmer))
            {
                GuildShimmerSystem shim = GuildShimmerSystem.Instance;
                if (shim != null && !shim.HasActiveScout)
                    shim.QueueScoutShimmer("");
            }

            // 2. All-Hands Construction Crew (up to 10 concurrent projects + Co-Op Helper doubling/tripling build speed!)
            bool allHandsBuild = cfg == null || cfg.EnableAllHandsBuildPriority;
            bool buildsActiveOrQueued = false;
            if (cfg == null || cfg.EnableLivingWorldBuilder)
            {
                GuildArchitectSystem arch = GuildArchitectSystem.Instance;
                if (arch != null)
                {
                    int attempts = allHandsBuild ? 8 : 1;
                    for (int k = 0; k < attempts && arch.CanAcceptMoreProjects; k++)
                    {
                        bool queued = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.TryQueueNextIdleWorldBuild(owner, bypassCooldown: allHandsBuild);
                        if (!queued && arch.CanAcceptMoreProjects)
                            queued = arch.TryStartNextAutoBuild(owner);
                        if (!queued)
                            break;
                    }

                    buildsActiveOrQueued = arch.HasActiveProject;

                    // In All-Hands Build Priority, pull idle anglers & roamers onto Co-Op Construction Crews (keeping 1 Dedicated NPC Finder!)
                    if (allHandsBuild && buildsActiveOrQueued)
                    {
                        GuildFishingSystem fishCancel = GuildFishingSystem.Instance;
                        if (fishCancel != null && fishCancel.ActiveJobCount > 0)
                            fishCancel.CancelFishing(null);

                        arch.AssignIdleHelpersToActiveProjects(owner);
                    }
                }
            }

            // 3. Guild Fishing Rotation (automatically resumes once all priority builds finish, or runs alongside if AllHandsBuildPriority is OFF!)
            if ((cfg == null || cfg.EnableGuildFishing) && !(allHandsBuild && buildsActiveOrQueued))
            {
                GuildFishingSystem fish = GuildFishingSystem.Instance;
                if (fish != null && fish.ActiveJobCount < 2)
                    TryScheduleNextHobbyAngler(owner, fish);
            }
        }

        private static void TryScheduleNextHobbyAngler(Player owner, GuildFishingSystem fish)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            var counts = heart != null ? MagicStorageBridge.GetUnfavoritedItemCounts(heart) : new Dictionary<int, int>();

            // Collect biomes already actively fished so our 2 anglers spread out
            var busyBiomes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeJobs = fish.GetActiveJobsSnapshot();
            for (int i = 0; i < activeJobs.Count; i++)
                busyBiomes.Add(activeJobs[i].BiomeKey);

            // Try Eugeo first, then Silica
            string[] hobbyAnglers = new string[] { "Eugeo", "Silica" };
            for (int a = 0; a < hobbyAnglers.Length && fish.ActiveJobCount < 2; a++)
            {
                GuildMember candidate = FindFreeMemberByName(members, hobbyAnglers[a]);
                if (candidate == null)
                    continue;

                string chosenBiome = PickLowestPotionFishBiome(hobbyAnglers[a], counts, busyBiomes);
                if (!string.IsNullOrEmpty(chosenBiome) && fish.AssignFishing(owner, candidate.Name, chosenBiome, 5, true))
                    busyBiomes.Add(chosenBiome);
            }
        }

        private static GuildMember FindFreeMemberByName(List<GuildMember> members, string name)
        {
            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m.Body == null || !m.Body.active || m.Body.dead)
                    continue;
                if (!string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(m.SlotIndex))
                    return null;
                if (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex))
                    return null;
                if (GuildFishingSystem.Instance != null && GuildFishingSystem.Instance.IsMemberFishing(m.SlotIndex))
                    return null;
                return m;
            }
            return null;
        }

        private static string PickLowestPotionFishBiome(string anglerName, Dictionary<int, int> counts, HashSet<string> busyBiomes)
        {
            var options = new List<KeyValuePair<string, int>>();
            GuildStage stage = CalamityProgressionDB.GetCurrentStage();

            if (string.Equals(anglerName, "Eugeo", StringComparison.OrdinalIgnoreCase))
            {
                if (Main.hardMode)
                    options.Add(new KeyValuePair<string, int>("Hallow", GetCount(counts, ItemID.Prismite)));
                options.Add(new KeyValuePair<string, int>("Cavern", GetCount(counts, ItemID.ArmoredCavefish)));
                options.Add(new KeyValuePair<string, int>("Snow", GetCount(counts, ItemID.FrostMinnow)));
                if (stage >= GuildStage.PostScourge)
                    options.Add(new KeyValuePair<string, int>("sunken_sea", GetCount(counts, ItemID.ArmoredCavefish) + 2));
                options.Add(new KeyValuePair<string, int>("Ocean", GetCount(counts, ItemID.Shrimp)));
                options.Add(new KeyValuePair<string, int>("Forest", GetCount(counts, ItemID.Bass) + 10));
            }
            else
            {
                options.Add(new KeyValuePair<string, int>("Jungle", GetCount(counts, ItemID.VariegatedLardfish) + GetCount(counts, ItemID.DoubleCod)));
                if (WorldGen.crimson)
                    options.Add(new KeyValuePair<string, int>("Crimson", GetCount(counts, ItemID.Hemopiranha)));
                else
                    options.Add(new KeyValuePair<string, int>("Corrupt", GetCount(counts, ItemID.Ebonkoi)));
                options.Add(new KeyValuePair<string, int>("Honey", GetCount(counts, ItemID.Honeyfin)));
                if (stage >= GuildStage.PostSkeletron)
                    options.Add(new KeyValuePair<string, int>("Hell", GetCount(counts, ItemID.Obsidifish) + GetCount(counts, ItemID.FlarefinKoi)));
                options.Add(new KeyValuePair<string, int>("Cavern", GetCount(counts, ItemID.SpecularFish)));
            }

            options.Sort((x, y) => x.Value.CompareTo(y.Value));

            for (int i = 0; i < options.Count; i++)
            {
                if (!busyBiomes.Contains(options[i].Key))
                    return options[i].Key;
            }
            return options.Count > 0 ? options[0].Key : "Forest";
        }

        private static int GetCount(Dictionary<int, int> counts, int itemType)
        {
            if (counts != null && itemType > 0 && counts.TryGetValue(itemType, out int v))
                return v;
            return 0;
        }

        private void TryEmitAmbientSaoChatter(Player owner)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return;

            var lines = new List<string>();

            GuildArchitectSystem arch = GuildArchitectSystem.Instance;
            if (arch != null && arch.HasActiveProject && !string.IsNullOrWhiteSpace(arch.ActiveAssigneeName))
            {
                string builder = arch.ActiveAssigneeName;
                string sum = arch.ActiveProjectSummary ?? "our new outpost";
                if (string.Equals(builder, "Asuna", StringComparison.OrdinalIgnoreCase))
                    lines.Add("[Asuna] Framing " + sum + " nicely — the villagers are going to love this place!");
                else if (string.Equals(builder, "Alice", StringComparison.OrdinalIgnoreCase))
                    lines.Add("[Alice] Fortifying " + sum + " with proper footing for the squad.");
                else
                    lines.Add("[" + builder + "] Making steady progress on " + sum + " (" + Convert.ToInt32(arch.ActiveProgressPercent) + "%)!");
            }

            GuildFishingSystem fish = GuildFishingSystem.Instance;
            if (fish != null)
            {
                var jobs = fish.GetActiveJobsSnapshot();
                for (int i = 0; i < jobs.Count; i++)
                {
                    FishingJob j = jobs[i];
                    string bName = GuildFishingSystem.FormatBiomeName(j.BiomeKey);
                    if (string.Equals(j.AssigneeName, "Eugeo", StringComparison.OrdinalIgnoreCase))
                        lines.Add("[Eugeo] Quiet waters out here in " + bName + "... got a nice nibble on the line!");
                    else if (string.Equals(j.AssigneeName, "Silica", StringComparison.OrdinalIgnoreCase))
                        lines.Add("[Silica] Pina keeps trying to swat the bobber while I fish in " + bName + "!");
                    else
                        lines.Add("[" + j.AssigneeName + "] Hauling in potion fish from " + bName + " for the next boss!");
                }
            }

            GuildShimmerSystem shim = GuildShimmerSystem.Instance;
            if (shim != null && shim.HasActiveScout)
            {
                string sc = string.IsNullOrWhiteSpace(shim.ActiveScoutAssigneeName) ? "Argo" : shim.ActiveScoutAssigneeName;
                lines.Add("[" + sc + "] Heh, my intel puts the Aether Shimmer right ahead — map pin incoming!");
            }

            GuildEconomySystem econ = GuildEconomySystem.Instance;
            if (econ != null && !string.IsNullOrEmpty(econ.NeedsStorageMiningGoal) && HasActiveMember(members, "Leafa"))
                lines.Add("[Leafa] Magic Storage is getting cozy — digging up upgrade mats so we never run out of room!");

            if (HasActiveMember(members, "Yui") && GuildWorldData.Instance != null && GuildWorldData.Instance.AetherScouted)
                lines.Add("[Yui] Papa, Shimmer upgrades and squad vitals are all tracking smoothly!");

            if (HasActiveMember(members, "Yuuki"))
                lines.Add("[Yuuki] Whenever you're ready for the next boss, Kirito, I've got the front line!");

            if (HasActiveMember(members, "Sinon"))
                lines.Add("[Sinon] Holding high ground and keeping watch over the perimeter.");

            if (lines.Count == 0)
                return;

            int idx = Main.rand.Next(lines.Count);
            if (lines.Count > 1 && idx == lastChatterIndex)
                idx = (idx + 1) % lines.Count;
            lastChatterIndex = idx;

            Main.NewText(lines[idx], AmbientChatColor);
        }

        private static bool HasActiveMember(List<GuildMember> members, string name)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Body != null && members[i].Body.active && !members[i].Body.dead &&
                    string.Equals(members[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}
