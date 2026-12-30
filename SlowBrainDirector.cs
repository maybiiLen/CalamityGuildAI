using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI18
{
    public class SlowBrainDirector : ModSystem
    {
        public static SlowBrainDirector Instance { get; private set; }

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        private static readonly Color GuildChatColor = new Color(135, 225, 255);
        private static readonly Color LootChatColor = new Color(145, 245, 175);
        private static readonly Color GearChatColor = new Color(255, 220, 120);
        private static readonly Color VictoryChatColor = new Color(255, 235, 130);

        private readonly Dictionary<string, string> nameToGoalCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentQueue<OllamaPlanResult> pendingLlmResults = new ConcurrentQueue<OllamaPlanResult>();

        private int worldSessionId;
        private int gatherTickCounter;
        private int gearTickCounter;
        private int llmTickCounter;
        private int dupNameCheckTick = 240;
        private int postBossGearCountdown;
        private int nextGatherIdx;
        private int nextGearIdx;
        private GuildStage lastObservedStage = (GuildStage)(-1);
        private volatile bool llmRequestInFlight;
        private string lastBrainStatus = "Deterministic";

        private class OllamaPlanResult
        {
            public int SessionId;
            public Dictionary<string, string> Goals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string ChatLine;
            public bool IsVictoryCheer;
        }

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            Instance = null;
            CalamityProgressionDB.Reset();
            ReforgeManager.Reset();
            MagicStorageBridge.Reset();
            TownShopBridge.Reset();
        }

        public override void PostSetupContent()
        {
            CalamityProgressionDB.Initialize();
        }

        public override void PostAddRecipes()
        {
            MagicStorageBridge.BuildRecipeIndex();
        }

        public override void OnWorldLoad()
        {
            worldSessionId++;
            nameToGoalCache.Clear();
            postBossGearCountdown = 0;
            TownShopBridge.ClearCache();
        }

        public override void OnWorldUnload()
        {
            worldSessionId++;
            nameToGoalCache.Clear();
            lastObservedStage = (GuildStage)(-1);
            gatherTickCounter = 0;
            gearTickCounter = 0;
            llmTickCounter = 0;
            postBossGearCountdown = 0;
            TownShopBridge.ClearCache();
            while (pendingLlmResults.TryDequeue(out _)) { }
        }

        public void AssignDirectGoal(GuildMember m, string goalId)
        {
            if (m == null || string.IsNullOrWhiteSpace(goalId))
                return;
            GuildWorldData.Instance?.SetGoalId(m, goalId);
            nameToGoalCache[m.Name] = goalId;
        }

        public string GetGoalId(GuildMember m)
        {
            if (m == null)
                return "forest_forage";
            string gid = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetGoalId(m) : "";
            if (!string.IsNullOrEmpty(gid))
            {
                nameToGoalCache[m.Name] = gid;
                return gid;
            }
            if (nameToGoalCache.TryGetValue(m.Name, out string cached))
                return cached;
            return "forest_forage";
        }

        public string GetGoalShortTag(string memberName)
        {
            if (string.IsNullOrEmpty(memberName))
                return "";
            if (GuildLifeSkillController.Instance != null)
            {
                string lifeTag = GuildLifeSkillController.Instance.GetActivityShortTag("", memberName);
                if (!string.IsNullOrEmpty(lifeTag))
                    return lifeTag;
            }
            if (nameToGoalCache.TryGetValue(memberName, out string gid))
            {
                GuildGoalDef def = CalamityProgressionDB.GetGoalById(gid);
                if (def != null)
                    return def.ShortTag;
            }
            return "";
        }

        public string GetGoalDisplayName(string stableId, string memberName)
        {
            if (GuildLifeSkillController.Instance != null)
            {
                string lifeAct = GuildLifeSkillController.Instance.GetActivityDisplayName(stableId, memberName);
                if (!string.IsNullOrEmpty(lifeAct))
                    return lifeAct;
            }
            string gid = "";
            if (!string.IsNullOrEmpty(stableId) && GuildWorldData.Instance != null && GuildWorldData.Instance.Records.TryGetValue(stableId, out MemberRecord rec))
                gid = rec.GoalId;
            if (string.IsNullOrEmpty(gid) && !string.IsNullOrEmpty(memberName))
                nameToGoalCache.TryGetValue(memberName, out gid);
            if (!string.IsNullOrEmpty(gid))
            {
                GuildGoalDef def = CalamityProgressionDB.GetGoalById(gid);
                if (def != null)
                    return def.DisplayName;
            }
            return "Scouting";
        }

        public void OnTrueBossVictory(Player owner, string bossName)
        {
            var cfg = GuildAIConfig.Instance;
            postBossGearCountdown = 480; // ~8 seconds later: let Kirito open Treasure Bags & quick-stack, then whole squad upgrades!

            if (cfg == null || cfg.ShowGuildChatUpdates)
                Main.NewText("[Guild] VICTORY! " + bossName + " defeated! Dump boss loot into Magic Storage — guild gear check in 8s!", VictoryChatColor);

            TriggerSlowBrainCycle(owner, "The SAO guild just defeated " + bossName + "! Celebrate the kill in character!", true);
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

                CalamityProgressionDB.Initialize();
                var cfg = GuildAIConfig.Instance;

                while (pendingLlmResults.TryDequeue(out OllamaPlanResult res))
                    ApplyPlanResult(me, res, cfg);

                if (FastBrainRoamAndRally.IsAnyBossAlive())
                    return;

                // Post-boss delayed gear & crystal pass
                if (postBossGearCountdown > 0 && --postBossGearCountdown == 0)
                {
                    if (cfg == null || cfg.EnableMagicStorageAutoGear)
                    {
                        int n = RunAutoGearAll(me);
                        if (n > 0 && (cfg == null || cfg.ShowGuildChatUpdates))
                            Main.NewText("[Guild] Post-boss gear pass complete (" + n + " upgrades equipped across the squad)!", GearChatColor);
                    }
                }

                GuildStage stage = CalamityProgressionDB.GetCurrentStage();
                if (lastObservedStage != (GuildStage)(-1) && stage > lastObservedStage)
                {
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] World stage advanced to " + stage + "! Updating guild progression targets...", GuildChatColor);
                    TriggerSlowBrainCycle(me, "World progression just unlocked " + stage + "!", false);
                }
                lastObservedStage = stage;

                // 0. Automatic vanity-safe duplicate Phantom name deduper (fixes wrapped phantom:7/8 -> Klein/Lisbeth!)
                if (++dupNameCheckTick >= 300)
                {
                    dupNameCheckTick = 0;
                    EnsureUniquePhantomNamesVanitySafe(me);
                }

                // 1. Staggered Magic Storage Auto-Gear, Auto-Smelt, Crystals, Potions & Bag Offload (1 member every 12s)
                if ((cfg == null || cfg.EnableMagicStorageAutoGear) && ++gearTickCounter >= 720)
                {
                    gearTickCounter = 0;
                    RunAutoGearForOne(me, cfg);
                }

                // 2. Staggered Biome Gathering
                int gatherSec = cfg != null ? Math.Clamp(cfg.GatherIntervalSeconds, 20, 120) : 45;
                int gatherIntervalTicks = Math.Max(300, (gatherSec * 60) / 3);
                if ((cfg == null || cfg.EnableBiomeGathering) && ++gatherTickCounter >= gatherIntervalTicks)
                {
                    gatherTickCounter = 0;
                    RunBiomeGatherForOne(me, cfg);
                }

                // 3. Slow Brain Planning Cycle
                int llmSec = cfg != null ? Math.Clamp(cfg.OllamaIntervalSeconds, 20, 180) : 45;
                if (++llmTickCounter >= llmSec * 60)
                {
                    llmTickCounter = 0;
                    TriggerSlowBrainCycle(me, null, false);
                }
            }
            catch { }
        }

        private static void EnsureUniquePhantomNamesVanitySafe(Player owner)
        {
            try
            {
                var members = CompanionBridge.GetAllActiveMembers(owner);
                if (members.Count < 8)
                    return;

                var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string[] fallbackSaoNames = new string[] { "Klein", "Lisbeth", "Agil", "Sachi", "Ronie", "Tiese" };

                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m == null || string.IsNullOrWhiteSpace(m.Name))
                        continue;

                    if (seenNames.Add(m.Name))
                        continue;

                    // Duplicate name found on a later Phantom slot! Rename cleanly WITHOUT touching vanity!
                    if (m.IsTerramate)
                        continue;

                    string chosen = null;
                    if (string.Equals(m.StableId, "phantom:7", StringComparison.OrdinalIgnoreCase) && !seenNames.Contains("Klein"))
                        chosen = "Klein";
                    else if (string.Equals(m.StableId, "phantom:8", StringComparison.OrdinalIgnoreCase) && !seenNames.Contains("Lisbeth"))
                        chosen = "Lisbeth";
                    else
                    {
                        for (int k = 0; k < fallbackSaoNames.Length; k++)
                        {
                            if (!seenNames.Contains(fallbackSaoNames[k]))
                            {
                                chosen = fallbackSaoNames[k];
                                break;
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(chosen) && CompanionBridge.RenameMember(m, chosen))
                    {
                        seenNames.Add(chosen);
                        MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                        if (rec != null)
                        {
                            if (chosen == "Klein")
                            {
                                rec.Class = GuildClass.Melee;
                                rec.Archetype = GuildArchetype.SylphBruiser;
                                rec.HobbyId = "fortifier";
                            }
                            else if (chosen == "Lisbeth")
                            {
                                rec.Class = GuildClass.Mage;
                                rec.Archetype = GuildArchetype.BattleMage;
                                rec.HobbyId = "architect";
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public void TriggerSlowBrainCycle(Player owner, string eventNote, bool isVictory = false)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return;

            GuildStage stage = CalamityProgressionDB.GetCurrentStage();
            EnsureDeterministicGoals(members, stage);

            var cfg = GuildAIConfig.Instance;
            if (cfg != null && !cfg.EnableOllamaSlowBrain)
            {
                lastBrainStatus = "Deterministic (Ollama disabled)";
                return;
            }

            // Respect active Antigravity Live Brain orders unless triggered by a boss victory or explicit event!
            if (AntigravityBridge.Instance != null && AntigravityBridge.Instance.IsAntigravityOverrideActive &&
                string.IsNullOrEmpty(eventNote) && !isVictory)
            {
                lastBrainStatus = AntigravityBridge.Instance.LastBridgeStatus;
                return;
            }

            if (llmRequestInFlight)
                return;

            string url = (cfg != null && !string.IsNullOrWhiteSpace(cfg.OllamaUrl)) ? cfg.OllamaUrl.TrimEnd('/') : "http://127.0.0.1:11434";
            string model = (cfg != null && !string.IsNullOrWhiteSpace(cfg.OllamaModel)) ? cfg.OllamaModel.Trim() : "qwen3:4b";

            int maxPick = 35;
            foreach (GuildMember m in members)
            {
                int pk = CompanionBridge.GetPickaxePower(m);
                if (pk > maxPick) maxPick = pk;
            }

            var validGoalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            sb.Append("Stage: ").Append(CalamityProgressionDB.GetStageSummary()).Append('\n');
            if (AntigravityBridge.Instance != null && !string.IsNullOrWhiteSpace(AntigravityBridge.Instance.CurrentPriorityNote))
                sb.Append("Leader Priority: ").Append(AntigravityBridge.Instance.CurrentPriorityNote).Append('\n');
            if (!string.IsNullOrEmpty(eventNote))
                sb.Append("Event: ").Append(eventNote).Append('\n');

            sb.Append("Valid goals: ");
            var stageGoals = CalamityProgressionDB.GetValidGoals(stage, maxPick);
            for (int i = 0; i < stageGoals.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(stageGoals[i].Id).Append("(minPick=").Append(stageGoals[i].MinPickPower).Append(')');
                validGoalIds.Add(stageGoals[i].Id);
            }
            sb.Append("\nGuildmates:\n");

            foreach (GuildMember m in members)
            {
                GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
                Item helm = CompanionBridge.GetArmor(m, 0);
                Item wep = CompanionBridge.GetPrimaryWeapon(m);
                int pick = CompanionBridge.GetPickaxePower(m);
                string curGoal = GetGoalId(m);
                sb.Append("- ").Append(m.Name)
                  .Append(" [class=").Append(cls)
                  .Append(", pick=").Append(pick)
                  .Append(", armor=").Append(helm != null && !helm.IsAir ? helm.Name : "None")
                  .Append(", weapon=").Append(wep != null && !wep.IsAir ? wep.Name : "None")
                  .Append(", cur=").Append(curGoal).Append("]\n");
            }

            string snapshot = sb.ToString();
            int capturedSession = worldSessionId;
            llmRequestInFlight = true;

            Task.Run(async () =>
            {
                try
                {
                    OllamaPlanResult res = await QueryOllamaAsync(url, model, snapshot, validGoalIds, capturedSession, isVictory);
                    if (res != null)
                        pendingLlmResults.Enqueue(res);
                }
                catch
                {
                    lastBrainStatus = "Deterministic (Ollama offline)";
                }
                finally
                {
                    llmRequestInFlight = false;
                }
            });
        }

        private async Task<OllamaPlanResult> QueryOllamaAsync(string baseUrl, string model, string snapshot, HashSet<string> validGoals, int sessionId, bool isVictory)
        {
            string sysPrompt =
                "You are the Slow-Brain Guild Director for Kirito's 6-member SAO Terraria Calamity raid guild (Asuna, Eugeo, Alice, Sinon, Yuuki, Silica). " +
                "Assign each guildmate one goal ID from Valid goals where their pick >= minPick, spreading them across different useful biomes. " +
                (isVictory
                    ? "Write ONE hype, casual in-character victory cheer from one guildmate (under 15 words) celebrating the boss kill with Kirito! "
                    : "Write ONE short, fun, casual in-character chat line from one guildmate (under 14 words) mentioning their class or biome plan. ") +
                "Return ONLY valid JSON: {\"assignments\":[{\"name\":\"...\",\"goal\":\"...\"}],\"chat\":\"[Name] ...\"}";

            var payloadObj = new
            {
                model = model,
                stream = false,
                think = false,
                keep_alive = "15m",
                format = new
                {
                    type = "object",
                    properties = new
                    {
                        assignments = new
                        {
                            type = "array",
                            items = new
                            {
                                type = "object",
                                properties = new
                                {
                                    name = new { type = "string" },
                                    goal = new { type = "string" }
                                },
                                required = new[] { "name", "goal" }
                            }
                        },
                        chat = new { type = "string" }
                    },
                    required = new[] { "assignments", "chat" }
                },
                options = new { temperature = 0.55, num_predict = 380 },
                messages = new object[]
                {
                    new { role = "system", content = sysPrompt },
                    new { role = "user", content = snapshot }
                }
            };

            string jsonBody = JsonSerializer.Serialize(payloadObj);
            using (var content = new StringContent(jsonBody, Encoding.UTF8, "application/json"))
            using (var resp = await Http.PostAsync(baseUrl + "/api/chat", content))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    lastBrainStatus = "Deterministic (Ollama HTTP " + (int)resp.StatusCode + ")";
                    return null;
                }

                string respText = await resp.Content.ReadAsStringAsync();
                using (JsonDocument outer = JsonDocument.Parse(respText))
                {
                    string msgContent = outer.RootElement.GetProperty("message").GetProperty("content").GetString();
                    if (string.IsNullOrWhiteSpace(msgContent))
                        return null;

                    msgContent = msgContent.Trim();
                    if (msgContent.StartsWith("```"))
                    {
                        int firstNl = msgContent.IndexOf('\n');
                        int lastFence = msgContent.LastIndexOf("```");
                        if (firstNl > 0 && lastFence > firstNl)
                            msgContent = msgContent.Substring(firstNl + 1, lastFence - firstNl - 1).Trim();
                    }

                    using (JsonDocument inner = JsonDocument.Parse(msgContent))
                    {
                        var result = new OllamaPlanResult { SessionId = sessionId, IsVictoryCheer = isVictory };
                        if (inner.RootElement.TryGetProperty("assignments", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement el in arr.EnumerateArray())
                            {
                                string nm = el.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                                string gl = el.TryGetProperty("goal", out JsonElement gEl) ? gEl.GetString() : null;
                                if (!string.IsNullOrWhiteSpace(nm) && !string.IsNullOrWhiteSpace(gl) && validGoals.Contains(gl))
                                    result.Goals[nm] = gl;
                            }
                        }
                        if (inner.RootElement.TryGetProperty("chat", out JsonElement cEl) && cEl.ValueKind == JsonValueKind.String)
                            result.ChatLine = cEl.GetString();

                        lastBrainStatus = "Ollama (" + model + ") ONLINE";
                        return result;
                    }
                }
            }
        }

        private void ApplyPlanResult(Player owner, OllamaPlanResult res, GuildAIConfig cfg)
        {
            if (res == null || res.SessionId != worldSessionId)
                return;

            var members = CompanionBridge.GetAllActiveMembers(owner);
            var byName = new Dictionary<string, GuildMember>(StringComparer.OrdinalIgnoreCase);
            foreach (GuildMember m in members)
                byName[m.Name] = m;

            foreach (var kv in res.Goals)
            {
                if (byName.TryGetValue(kv.Key, out GuildMember m))
                {
                    GuildGoalDef def = CalamityProgressionDB.GetGoalById(kv.Value);
                    if (def != null && CompanionBridge.GetPickaxePower(m) >= def.MinPickPower)
                    {
                        GuildWorldData.Instance?.SetGoalId(m, def.Id);
                        nameToGoalCache[m.Name] = def.Id;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(res.ChatLine) && (cfg == null || cfg.ShowGuildChatUpdates))
            {
                string line = res.ChatLine.Trim();
                if (line.Length > 150)
                    line = line.Substring(0, 147) + "...";
                Main.NewText(line, res.IsVictoryCheer ? VictoryChatColor : GuildChatColor);
            }
        }

        private void EnsureDeterministicGoals(List<GuildMember> members, GuildStage stage)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GuildMember m in members)
            {
                int pick = CompanionBridge.GetPickaxePower(m);
                var valid = CalamityProgressionDB.GetValidGoals(stage, pick);
                string curId = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetGoalId(m) : "";
                bool hasValid = false;

                if (!string.IsNullOrEmpty(curId))
                {
                    bool skyOutgrown = curId.Equals("sky_aerialite", StringComparison.OrdinalIgnoreCase) && stage >= GuildStage.PostSkeletron && (m.Body == null || !m.Body.empressBrooch);
                    if (!skyOutgrown)
                    {
                        foreach (GuildGoalDef vg in valid)
                        {
                            if (vg.Id.Equals(curId, StringComparison.OrdinalIgnoreCase) && stage <= vg.MaxRecommendedStage + 2)
                            {
                                hasValid = true;
                                used.Add(curId);
                                nameToGoalCache[m.Name] = curId;
                                break;
                            }
                        }
                    }
                }

                if (!hasValid)
                {
                    GuildGoalDef chosen = null;
                    for (int i = valid.Count - 1; i >= 0; i--)
                    {
                        if (valid[i].Id.Equals("sky_aerialite", StringComparison.OrdinalIgnoreCase) && stage >= GuildStage.PostSkeletron && (m.Body == null || !m.Body.empressBrooch))
                            continue;
                        if (!used.Contains(valid[i].Id))
                        {
                            chosen = valid[i];
                            break;
                        }
                    }
                    if (chosen == null)
                        chosen = valid[valid.Count - 1];
                    GuildWorldData.Instance?.SetGoalId(m, chosen.Id);
                    nameToGoalCache[m.Name] = chosen.Id;
                    used.Add(chosen.Id);
                }
            }
        }

        private void RunBiomeGatherForOne(Player owner, GuildAIConfig cfg)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return;

            GuildStage stage = CalamityProgressionDB.GetCurrentStage();
            EnsureDeterministicGoals(members, stage);

            GuildMember m = members[nextGatherIdx % members.Count];
            nextGatherIdx++;

            if (m.Body == null || m.Body.dead)
                return;

            if (Vector2.Distance(owner.Center, m.Body.Center) < 35f * 16f)
                return;

            string goalId = GetGoalId(m);
            GuildGoalDef goal = CalamityProgressionDB.GetGoalById(goalId);
            if (goal == null)
                return;

            int pick = CompanionBridge.GetPickaxePower(m);
            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            var lootedNames = new List<string>();
            int totalQty = 0;

            foreach (BiomeDrop d in goal.Drops)
            {
                if (stage < d.MinStage || pick < d.MinPickPower)
                    continue;
                if (Main.rand.NextFloat() > d.Chance)
                    continue;

                int itemType = CalamityProgressionDB.ResolveItemType(CalamityProgressionDB.ResolveBiomeDropKey(d.ItemKey));
                if (itemType <= 0)
                    continue;

                int qty = Main.rand.Next(d.MinCount, d.MaxCount + 1);
                Item item = new Item();
                item.SetDefaults(itemType);
                item.stack = qty;

                MagicStorageBridge.DepositOrDrop(heart, item, owner);
                lootedNames.Add(qty + "x " + item.Name);
                totalQty += qty;
                if (lootedNames.Count >= 2)
                    break;
            }

            if (totalQty > 0)
            {
                MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                if (rec != null) rec.MatsGathered += totalQty;
            }

            // v3.1: Roaming expeditions also bring back stage-scaled mob coins to self-fund Goblin Tinkerer reforging!
            long mobCopper;
            if (stage >= GuildStage.PostMoonLord)
                mobCopper = Main.rand.Next(30000, 100001); // 3g - 10g
            else if (stage >= GuildStage.EarlyHardmode)
                mobCopper = Main.rand.Next(10000, 40001);  // 1g - 4g
            else
                mobCopper = Main.rand.Next(2500, 8501);    // 25s - 85s

            if (lootedNames.Count > 0 || Main.rand.NextBool(2))
            {
                MagicStorageBridge.DepositCopperCoins(heart, mobCopper, owner);
                lootedNames.Add(ReforgeManager.FormatCopper(mobCopper));
            }

            if (lootedNames.Count > 0 && (cfg == null || cfg.ShowGuildChatUpdates))
            {
                string dest = heart != null ? " -> Magic Storage" : " -> Kirito";
                Main.NewText("[Scout] " + m.Name + " (" + goal.ShortTag + ") gathered " + string.Join(", ", lootedNames) + dest, LootChatColor);
            }

            TryGuildBoundNpcRescue(m, owner);
        }

        // Immersive Guild Rescue: once Kirito legitimately beats the prerequisite boss/event, exploring teammates find & untie underground Bound NPCs!
        private static void TryGuildBoundNpcRescue(GuildMember m, Player owner)
        {
            if (m == null || owner == null || FastBrainRoamAndRally.IsAnyBossAlive())
                return;

            if (NPC.downedGoblins && !NPC.savedGoblin)
            {
                NPC.savedGoblin = true;
                SpawnRescuedTownNpc(NPCID.BoundGoblin, NPCID.GoblinTinkerer, owner);
                Main.NewText("[Guild] " + m.Name + " found the Bound Goblin tied up in the Caverns and untied him! Goblin Tinkerer rescued — Auto-Reforging UNLOCKED!", new Color(120, 255, 165));
                return;
            }

            if (NPC.downedBoss3 && !NPC.savedMech)
            {
                NPC.savedMech = true;
                SpawnRescuedTownNpc(NPCID.BoundMechanic, NPCID.Mechanic, owner);
                Main.NewText("[Guild] " + m.Name + " rescued the Bound Mechanic from the Dungeon!", new Color(120, 255, 165));
                return;
            }

            if (Main.hardMode && !NPC.savedWizard)
            {
                NPC.savedWizard = true;
                SpawnRescuedTownNpc(NPCID.BoundWizard, NPCID.Wizard, owner);
                Main.NewText("[Guild] " + m.Name + " found the Bound Wizard underground and untied him!", new Color(120, 255, 165));
                return;
            }

            if (NPC.downedBoss2 && !NPC.savedBartender)
            {
                NPC.savedBartender = true;
                SpawnRescuedTownNpc(NPCID.BartenderUnconscious, NPCID.DD2Bartender, owner);
                Main.NewText("[Guild] " + m.Name + " woke up the Tavernkeep and escorted him back to base!", new Color(120, 255, 165));
            }
        }

        private static void SpawnRescuedTownNpc(int boundType, int townType, Player owner)
        {
            try
            {
                for (int i = 0; i < Main.maxNPCs; i++)
                {
                    if (Main.npc[i] != null && Main.npc[i].active && Main.npc[i].type == boundType)
                        Main.npc[i].active = false;
                }
                if (!NPC.AnyNPCs(townType))
                {
                    int sx = Main.spawnTileX * 16;
                    int sy = Math.Max(60, Main.spawnTileY - 2) * 16;
                    NPC.NewNPC(owner.GetSource_Misc("CalamityGuildAI_Rescue"), sx, sy, townType);
                }
            }
            catch { }
        }

        public int RunDepositAllBags(Player owner)
        {
            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return 0;
            var members = CompanionBridge.GetAllActiveMembers(owner);
            int total = 0;
            foreach (GuildMember m in members)
            {
                GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
                total += CompanionBridge.TryOffloadMemberBag(m, cls, heart);
            }
            return total;
        }

        public int RunReforgeAll(Player owner)
        {
            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null || !NPC.savedGoblin)
                return 0;
            var cfg = GuildAIConfig.Instance;
            var members = CompanionBridge.GetAllActiveMembers(owner);
            int total = 0;
            foreach (GuildMember m in members)
            {
                GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
                total += ReforgeManager.TryReforgeMember(m, cls, heart, cfg, 5);
            }
            return total;
        }

        public int RunAutoGearAll(Player owner)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            var cfg = GuildAIConfig.Instance;
            bool allowShop = cfg == null || cfg.EnableNpcShopAutoBuy;
            TownShopSnapshot sharedShops = allowShop ? TownShopBridge.GetSnapshot(owner, true) : null;
            int total = 0;
            foreach (GuildMember m in members)
                total += AutoGearMember(m, cfg, sharedShops);
            return total;
        }

        public int RunAutoGearSingle(GuildMember m)
        {
            return AutoGearMember(m, GuildAIConfig.Instance, null);
        }

        private void RunAutoGearForOne(Player owner, GuildAIConfig cfg)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return;
            GuildMember m = members[nextGearIdx % members.Count];
            nextGearIdx++;
            AutoGearMember(m, cfg, null);
        }

        private static long ComputeUpgradeBudget(long availCopper, long reserveCopper, GuildAIConfig cfg)
        {
            long spendable = Math.Max(0L, availCopper - reserveCopper);
            if (cfg != null && cfg.MaxGoldPerNpcUpgrade > 0)
                spendable = Math.Min(spendable, cfg.MaxGoldPerNpcUpgrade * 10000L);
            return spendable;
        }

        private int AutoGearMember(GuildMember m, GuildAIConfig cfg, TownShopSnapshot sharedShops = null)
        {
            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null || m == null || m.Body == null || m.Body.dead)
                return 0;

            GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
            MemberRecord memberRec = GuildWorldData.Instance?.GetOrCreate(m);
            GuildArchetype archetype = memberRec != null ? memberRec.Archetype : GuildArchetype.Balanced;

            // v4.0 Anti-Clone Class-Twin Snapshot: collect items already worn by any other guildmate sharing our class!
            var twinWeapons = new HashSet<int>();
            var twinAccs = new HashSet<int>();
            var twinArmorSets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allMembers = CompanionBridge.GetAllActiveMembers(m.Owner);
            for (int ti = 0; ti < allMembers.Count; ti++)
            {
                GuildMember other = allMembers[ti];
                if (other == null || other.StableId == m.StableId)
                    continue;
                GuildClass oCls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(other) : GuildClass.Summoner;
                if (oCls != cls)
                    continue;
                Item oWep = CompanionBridge.GetPrimaryWeapon(other);
                if (oWep != null && !oWep.IsAir) twinWeapons.Add(oWep.type);
                string oSet = GetArmorSetPrefix(CompanionBridge.GetArmor(other, 0));
                if (!string.IsNullOrEmpty(oSet)) twinArmorSets.Add(oSet);
                var oAccList = CompanionBridge.GetUnlockedAccessories(other, out _);
                for (int ai = 0; ai < oAccList.Count; ai++)
                    if (oAccList[ai] != null && !oAccList[ai].IsAir) twinAccs.Add(oAccList[ai].type);
            }

            // Continuous Bag Offload & Sort (Kit-Aware in v4.0 — keeps potions, torches, rope, platforms, ammo & hobby gear!)
            if (cfg == null || cfg.EnableContinuousBagOffload)
            {
                int offloaded = CompanionBridge.TryOffloadMemberBag(m, cls, heart);
                if (offloaded > 0 && (cfg == null || cfg.ShowGuildChatUpdates))
                    Main.NewText("[Guild] " + m.Name + " deposited & sorted " + offloaded + " stacks into Magic Storage.", LootChatColor);
            }

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            bool allowCraft = cfg == null || cfg.EnableMagicStorageAutoCraft;
            bool allowShop = cfg == null || cfg.EnableNpcShopAutoBuy;
            CraftingContext stations = allowCraft ? MagicStorageBridge.GetAvailableStations(heart) : null;
            TownShopSnapshot shops = allowShop ? (sharedShops ?? TownShopBridge.GetSnapshot(m.Owner)) : null;
            long reserveCopper = (cfg != null ? Math.Max(0, cfg.GoldReserveForKirito) : 25) * 10000L;
            long availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);

            GuildStage stage = CalamityProgressionDB.GetCurrentStage();
            ClassCatalog cat = CalamityProgressionDB.GetCatalog(cls);
            int upgrades = 0;

            if (m.IsTerramate)
                CompanionBridge.ApplyClassCombatStyle(m, cls);

            // 1. Class Armor (Head, Body, Legs): Atomic 3-Piece Set Upgrades w/ Anti-Clone Set Diversity + Strict Set Integrity Guard!
            Item curHelm = CompanionBridge.GetArmor(m, 0);
            Item curBody = CompanionBridge.GetArmor(m, 1);
            Item curLegs = CompanionBridge.GetArmor(m, 2);
            string helmSet = GetArmorSetPrefix(curHelm);
            string bodySet = GetArmorSetPrefix(curBody);
            string legsSet = GetArmorSetPrefix(curLegs);
            bool hasFullSet = !string.IsNullOrEmpty(helmSet) &&
                              helmSet.Equals(bodySet, StringComparison.OrdinalIgnoreCase) &&
                              helmSet.Equals(legsSet, StringComparison.OrdinalIgnoreCase);

            if (hasFullSet)
            {
                int setUpgrades = TryAtomicArmorSetUpgrade(m, cls, cat, helmSet, curHelm, curBody, curLegs,
                    heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cfg, twinArmorSets);
                if (setUpgrades > 0)
                {
                    upgrades += setUpgrades;
                }
                else
                {
                    // Strict 3/3 Set Integrity Guard: NEVER break an active on-class 3/3 set bonus for a lone off-set piece!
                    int curSetScore = GetEffectiveScore(cls, curHelm.type, "") + GetEffectiveScore(cls, curBody.type, "") + GetEffectiveScore(cls, curLegs.type, "");
                    if (curSetScore <= 15)
                    {
                        if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cat.Helmets,
                                () => CompanionBridge.GetArmor(m, 0), it => CompanionBridge.SetArmor(m, 0, it), cfg, "", bodySet, legsSet)) upgrades++;
                        helmSet = GetArmorSetPrefix(CompanionBridge.GetArmor(m, 0));
                        if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cat.Chestplates,
                                () => CompanionBridge.GetArmor(m, 1), it => CompanionBridge.SetArmor(m, 1, it), cfg, "", helmSet, legsSet)) upgrades++;
                        bodySet = GetArmorSetPrefix(CompanionBridge.GetArmor(m, 1));
                        if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cat.Leggings,
                                () => CompanionBridge.GetArmor(m, 2), it => CompanionBridge.SetArmor(m, 2, it), cfg, "", helmSet, bodySet)) upgrades++;
                    }
                }
            }
            else
            {
                if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cat.Helmets,
                        () => CompanionBridge.GetArmor(m, 0), it => CompanionBridge.SetArmor(m, 0, it), cfg, "", bodySet, legsSet)) upgrades++;
                helmSet = GetArmorSetPrefix(CompanionBridge.GetArmor(m, 0));
                if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cat.Chestplates,
                        () => CompanionBridge.GetArmor(m, 1), it => CompanionBridge.SetArmor(m, 1, it), cfg, "", helmSet, legsSet)) upgrades++;
                bodySet = GetArmorSetPrefix(CompanionBridge.GetArmor(m, 1));
                if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cat.Leggings,
                        () => CompanionBridge.GetArmor(m, 2), it => CompanionBridge.SetArmor(m, 2, it), cfg, "", helmSet, bodySet)) upgrades++;
            }

            // 2. Class Primary Weapon (with Anti-Clone Penalty + Character Archetype Sub-Build Preference!)
            if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cat.Weapons,
                    () => CompanionBridge.GetPrimaryWeapon(m), it => CompanionBridge.SetPrimaryWeapon(m, it), cfg, "", "", "",
                    archetype, twinWeapons, 0)) upgrades++;

            // 2B. Multi-Weapon Hotbar: equip a complementary Secondary Wiki Weapon in Hotbar[1] from free Magic Storage stock!
            Item primNow = CompanionBridge.GetPrimaryWeapon(m);
            int primType = (primNow != null && !primNow.IsAir) ? primNow.type : 0;
            if (primType > 0)
            {
                if (TryUpgradeSlot(m, cls, heart, counts, stations, null, ref availCopper, reserveCopper, false, stage, cat.Weapons,
                        () => CompanionBridge.GetSecondaryWeapon(m), it => CompanionBridge.SetSecondaryWeapon(m, it), cfg, "", "", "",
                        GuildArchetype.Balanced, twinWeapons, primType)) upgrades++;
            }

            // 3. Summoner Minion & Sentry Staffs + v5.0.4 Universal 1-Slot Bodyguard Minion for ALL classes!
            if (cls == GuildClass.Summoner)
            {
                string minionRole = archetype == GuildArchetype.TacticalSummoner ? "DoT" : "Swarm";
                if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, CalamityProgressionDB.Minions,
                        () => CompanionBridge.GetMinionStaff(m), it => CompanionBridge.SetMinionStaff(m, it), cfg, minionRole)) upgrades++;
                if (!m.IsTerramate)
                {
                    if (TryUpgradeSlot(m, cls, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, CalamityProgressionDB.Sentries,
                            () => CompanionBridge.GetSentryStaff(m), it => CompanionBridge.SetSentryStaff(m, it), cfg)) upgrades++;
                }
            }
            else
            {
                // Every Terraria player has 1 free base minion slot! Equip a diverse backup Minion Staff from Magic Storage / free crafts!
                var squadMinions = new HashSet<int>();
                for (int mi = 0; mi < allMembers.Count; mi++)
                {
                    GuildMember other = allMembers[mi];
                    if (other == null || other.StableId == m.StableId) continue;
                    Item oMin = CompanionBridge.GetMinionStaff(other);
                    if (oMin != null && !oMin.IsAir) squadMinions.Add(oMin.type);
                }

                if (TryUpgradeSlot(m, GuildClass.Summoner, heart, counts, stations, null, ref availCopper, reserveCopper, allowCraft, stage, CalamityProgressionDB.Minions,
                        () => CompanionBridge.GetMinionStaff(m), it => CompanionBridge.SetMinionStaff(m, it), cfg, "Swarm", "", "",
                        GuildArchetype.Balanced, squadMinions, 0)) upgrades++;

                if (!m.IsTerramate)
                {
                    Item oldSentry = CompanionBridge.GetSentryStaff(m);
                    if (oldSentry != null && !oldSentry.IsAir)
                    {
                        Item removed = CompanionBridge.SetSentryStaff(m, new Item());
                        MagicStorageBridge.DepositOrDrop(heart, removed, m.Owner);
                    }
                }
            }

            // 4. Pickaxe (in-place upgrades + Town NPC buys)
            if (TryUpgradePickaxe(m, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cfg)) upgrades++;

            // 5. Class + Shared Accessories (with Anti-Clone Diversity for non-staple accs — Wings & Boots stay shared!)
            if (TryUpgradeAccessory(m, cls, cat, heart, counts, stations, shops, ref availCopper, reserveCopper, allowCraft, stage, cfg, twinAccs)) upgrades++;

            // 6. Auto-Consume Permanent Crystals/Fruits, Calamity Ripper Boosts, Potions, Ammo & Real Terraria Player Kit!
            if (cfg == null || cfg.EnableAutoCrystalsAndPotions)
            {
                if (m.IsTerramate)
                {
                    upgrades += TryConsumeTerramateCrystals(m, heart, counts, cfg);
                    TryStockTerramateAlchemistBuffs(m, cls, heart, counts, shops, ref availCopper, reserveCopper, cfg);
                }
                TryStockPotionsAndAmmo(m, cls, heart, counts, stations, allowCraft, cfg);
            }
            if (cfg == null || cfg.EnableCalamityRippers)
                upgrades += CalamityRipperSystem.TryConsumeRipperUpgrades(m, heart, cfg);
            if (cfg == null || cfg.EnableRealPlayerKits)
                PlayerKitManager.RestockMemberKit(m, cls, heart, shops, cfg);

            // 7. Personality-Driven Goblin Tinkerer Reforging
            if ((cfg == null || cfg.EnableAutoReforge) && NPC.savedGoblin)
            {
                upgrades += ReforgeManager.TryReforgeMember(m, cls, heart, cfg, 5);
            }

            return upgrades;
        }

        private static string GetArmorSetPrefixByType(int itemType)
        {
            if (itemType <= 0)
                return "";
            string nm = Lang.GetItemNameValue(itemType);
            if (string.IsNullOrWhiteSpace(nm))
                return "";
            int sp = nm.IndexOf(' ');
            return sp > 2 ? nm.Substring(0, sp) : "";
        }

        private static string GetArmorSetPrefix(Item it)
        {
            return (it == null || it.IsAir) ? "" : GetArmorSetPrefixByType(it.type);
        }

        // Atomic 3-Piece Armor Set Upgrade w/ Anti-Clone Class-Twin Diversity!
        private int TryAtomicArmorSetUpgrade(
            GuildMember m, GuildClass cls, ClassCatalog cat, string curSetKey, Item curHelm, Item curBody, Item curLegs,
            TileEntity heart, Dictionary<int, int> counts, CraftingContext stations, TownShopSnapshot shops,
            ref long availCopper, long reserveCopper, bool allowCraft, GuildStage stage, GuildAIConfig cfg, HashSet<string> twinArmorSets = null)
        {
            int curTwinPen = (twinArmorSets != null && twinArmorSets.Contains(curSetKey)) ? 20 : 0;
            int curTotal = GetEffectiveScore(cls, curHelm.type, "") + GetEffectiveScore(cls, curBody.type, "") + GetEffectiveScore(cls, curLegs.type, "") - curTwinPen;

            var helmBySet = new Dictionary<string, TieredItem>(StringComparer.OrdinalIgnoreCase);
            var bodyBySet = new Dictionary<string, TieredItem>(StringComparer.OrdinalIgnoreCase);
            var legsBySet = new Dictionary<string, TieredItem>(StringComparer.OrdinalIgnoreCase);

            foreach (TieredItem t in cat.Helmets)
            {
                string k = GetArmorSetPrefixByType(t.ItemType);
                if (!string.IsNullOrEmpty(k) && (!helmBySet.TryGetValue(k, out TieredItem prev) || t.Score > prev.Score))
                    helmBySet[k] = t;
            }
            foreach (TieredItem t in cat.Chestplates)
            {
                string k = GetArmorSetPrefixByType(t.ItemType);
                if (!string.IsNullOrEmpty(k) && (!bodyBySet.TryGetValue(k, out TieredItem prev) || t.Score > prev.Score))
                    bodyBySet[k] = t;
            }
            foreach (TieredItem t in cat.Leggings)
            {
                string k = GetArmorSetPrefixByType(t.ItemType);
                if (!string.IsNullOrEmpty(k) && (!legsBySet.TryGetValue(k, out TieredItem prev) || t.Score > prev.Score))
                    legsBySet[k] = t;
            }

            long totalBudget = ComputeUpgradeBudget(availCopper, reserveCopper, cfg);
            string bestSetKey = null;
            int bestSetScore = curTotal;
            long bestSetCost = long.MaxValue;
            TieredItem[] bestPieces = null;
            CraftPlan[] bestPlans = null; // null entry = direct free withdraw from storage

            foreach (var kv in helmBySet)
            {
                string setKey = kv.Key;
                if (setKey.Equals(curSetKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!bodyBySet.TryGetValue(setKey, out TieredItem bPiece) || !legsBySet.TryGetValue(setKey, out TieredItem lPiece))
                    continue;

                TieredItem hPiece = kv.Value;
                int twinPen = (twinArmorSets != null && twinArmorSets.Contains(setKey)) ? 25 : 0;
                int setScore = hPiece.Score + bPiece.Score + lPiece.Score - twinPen;
                if (setScore <= curTotal || setScore < bestSetScore)
                    continue;

                // Simulate combined acquisition across all 3 pieces so we never run out of mats/gold mid-set!
                var simCounts = new Dictionary<int, int>(counts);
                long simBudget = totalBudget;
                long simShopTotal = 0L;
                TieredItem[] pieces = new TieredItem[] { hPiece, bPiece, lPiece };
                CraftPlan[] plans = new CraftPlan[3];
                bool allReady = true;

                for (int s = 0; s < 3; s++)
                {
                    TieredItem p = pieces[s];
                    if (simCounts.TryGetValue(p.ItemType, out int av) && av > 0)
                    {
                        simCounts[p.ItemType] = av - 1;
                        plans[s] = null;
                    }
                    else if (p.MinStage <= stage && (allowCraft || shops != null))
                    {
                        CraftPlan pl = MagicStorageBridge.TryPlanAcquire(p.ItemType, simCounts, stations, shops, simBudget, null, 3, allowCraft, shops != null);
                        if (pl == null)
                        {
                            allReady = false;
                            break;
                        }
                        foreach (var w in pl.StorageToWithdraw)
                        {
                            if (simCounts.TryGetValue(w.Key, out int curAv))
                                simCounts[w.Key] = Math.Max(0, curAv - w.Value);
                        }
                        long stepCost = pl.TotalShopCopper + pl.CoinIngredientCopper;
                        simBudget = Math.Max(0L, simBudget - stepCost);
                        simShopTotal += stepCost;
                        plans[s] = pl;
                    }
                    else
                    {
                        allReady = false;
                        break;
                    }
                }

                if (allReady && (setScore > bestSetScore || (setScore == bestSetScore && simShopTotal < bestSetCost)))
                {
                    bestSetKey = setKey;
                    bestSetScore = setScore;
                    bestSetCost = simShopTotal;
                    bestPieces = pieces;
                    bestPlans = plans;
                }
            }

            if (bestPieces == null)
                return 0;

            // Execute all 3 pieces atomically; roll back into Magic Storage if any piece unexpectedly fails!
            Item[] acquired = new Item[3];
            for (int s = 0; s < 3; s++)
            {
                if (bestPlans[s] == null)
                {
                    acquired[s] = MagicStorageBridge.WithdrawExact(heart, bestPieces[s].ItemType, 1);
                    if (acquired[s] != null && counts.ContainsKey(bestPieces[s].ItemType))
                        counts[bestPieces[s].ItemType] = Math.Max(0, counts[bestPieces[s].ItemType] - 1);
                }
                else
                {
                    acquired[s] = MagicStorageBridge.TryExecuteCraftPlan(heart, bestPlans[s], counts, reserveCopper, m.Owner);
                    if (acquired[s] != null && (bestPlans[s].TotalShopCopper > 0 || bestPlans[s].CoinIngredientCopper > 0))
                        availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                }

                if (acquired[s] == null || acquired[s].IsAir)
                {
                    for (int r = 0; r < s; r++)
                        if (acquired[r] != null && !acquired[r].IsAir)
                            MagicStorageBridge.DepositOrDrop(heart, acquired[r], m.Owner);
                    return 0;
                }
            }

            int craftedCount = 0;
            for (int s = 0; s < 3; s++)
            {
                Item old = CompanionBridge.SetArmor(m, s, acquired[s]);
                if (old != null && !old.IsAir)
                    MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                if (bestPlans[s] != null && !bestPlans[s].IsDirectNpcBuy)
                    craftedCount++;
            }

            MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
            if (rec != null)
            {
                rec.ItemsCrafted += craftedCount;
                rec.GearUpgrades += (3 - craftedCount);
            }

            if (cfg == null || cfg.ShowGuildChatUpdates)
                Main.NewText("[Guild] " + m.Name + " (" + cls + ") upgraded full armor set -> " + bestSetKey + " Armor (3/3 Set Bonus)!", GearChatColor);

            return 3;
        }

        private static int GetSetSynergyBonus(int itemType, string otherSet1, string otherSet2)
        {
            if (itemType <= 0 || (string.IsNullOrEmpty(otherSet1) && string.IsNullOrEmpty(otherSet2)))
                return 0;
            string nm = Lang.GetItemNameValue(itemType);
            if (string.IsNullOrWhiteSpace(nm))
                return 0;
            int sp = nm.IndexOf(' ');
            string pref = sp > 2 ? nm.Substring(0, sp) : "";
            if (string.IsNullOrEmpty(pref))
                return 0;
            int bonus = 0;
            if (!string.IsNullOrEmpty(otherSet1) && pref.Equals(otherSet1, StringComparison.OrdinalIgnoreCase)) bonus += 3;
            if (!string.IsNullOrEmpty(otherSet2) && pref.Equals(otherSet2, StringComparison.OrdinalIgnoreCase)) bonus += 3;
            return bonus;
        }

        private static string FormatAcquireMessage(string memberName, string clsTag, Item acquired, CraftPlan plan, string replacedName)
        {
            string tag = string.IsNullOrEmpty(clsTag) ? "" : (" (" + clsTag + ")");
            if (plan == null)
                return "[Guild] " + memberName + tag + " grabbed " + acquired.Name + " from Magic Storage!";

            int shopItems = 0;
            foreach (var kv in plan.ShopToBuy) shopItems += kv.Value;

            if (plan.IsDirectNpcBuy)
            {
                string vend = !string.IsNullOrEmpty(plan.DirectNpcName) ? plan.DirectNpcName : "Town NPC";
                return "[Guild] " + memberName + tag + " bought " + acquired.Name + " from " + vend + " (" + ReforgeManager.FormatCopper(plan.TotalShopCopper) + ")!";
            }
            if (plan.UsesEquippedItem && !string.IsNullOrEmpty(replacedName))
            {
                string costTail = plan.TotalShopCopper > 0
                    ? (" (bought " + shopItems + " NPC " + (shopItems == 1 ? "item" : "items") + " for " + ReforgeManager.FormatCopper(plan.TotalShopCopper) + ")")
                    : " via Magic Storage";
                return "[Guild] " + memberName + tag + " upgraded " + replacedName + " -> " + acquired.Name + costTail + "!";
            }
            if (plan.TotalShopCopper > 0)
            {
                return "[Guild] " + memberName + tag + " crafted " + acquired.Name + " (bought " + shopItems + " NPC " + (shopItems == 1 ? "item" : "items") + " for " + ReforgeManager.FormatCopper(plan.TotalShopCopper) + ")!";
            }
            return "[Guild] " + memberName + tag + " crafted " + acquired.Name + " from Magic Storage!";
        }

        // v4.0 Character Archetype Sub-Build Preference Bonus (+18 for signature Wiki weapon style!)
        private static int GetArchetypeWeaponBonus(GuildArchetype arch, int itemType)
        {
            if (arch == GuildArchetype.Balanced || itemType <= 0)
                return 0;
            if (!ContentSamples.ItemsByType.TryGetValue(itemType, out Item sample) || sample == null || sample.IsAir)
                return 0;

            string nm = (Lang.GetItemNameValue(itemType) ?? "").ToLowerInvariant();
            switch (arch)
            {
                case GuildArchetype.BurstCaster: // Asuna: Spellbooks / burst tomes
                    if (nm.Contains("tome") || nm.Contains("book") || nm.Contains("bolt") || nm.Contains("scythe") || nm.Contains("shower") || nm.Contains("storm") || nm.Contains("flare") || nm.Contains("typhoon"))
                        return 18;
                    return 0;

                case GuildArchetype.BattleMage: // Eugeo: Staves / magic guns / beams / frost
                    if ((itemType < Item.staff.Length && Item.staff[itemType]) || nm.Contains("staff") || nm.Contains("scepter") || nm.Contains("wand") || nm.Contains("gun") || nm.Contains("pistol") || nm.Contains("frost") || nm.Contains("ice") || nm.Contains("anurian") || nm.Contains("rod"))
                        return 18;
                    return 0;

                case GuildArchetype.BowKnight: // Alice: Bows / repeaters
                    if (sample.useAmmo == AmmoID.Arrow || nm.Contains("bow") || nm.Contains("repeater"))
                        return 22;
                    return 0;

                case GuildArchetype.GunSniper: // Sinon: Guns / blasters / snipers / launchers
                    if (sample.useAmmo == AmmoID.Bullet || sample.useAmmo == AmmoID.Rocket || sample.useAmmo == AmmoID.Gel || sample.useAmmo == AmmoID.FallenStar || nm.Contains("gun") || nm.Contains("blaster") || nm.Contains("rifle") || nm.Contains("sniper") || nm.Contains("cannon") || nm.Contains("shot") || nm.Contains("shark"))
                        return 22;
                    return 0;

                case GuildArchetype.SpeedRogue: // Yuuki: Fast darts / blades / daggers / disks
                    if (sample.useTime <= 18 || nm.Contains("dart") || nm.Contains("blade") || nm.Contains("dagger") || nm.Contains("knife") || nm.Contains("disk") || nm.Contains("star") || nm.Contains("shuriken"))
                        return 18;
                    return 0;

                case GuildArchetype.StealthRogue: // Argo: Javelins / spears / bombs / boomerangs / stealth strikes
                    if (sample.useTime > 18 || nm.Contains("javelin") || nm.Contains("spear") || nm.Contains("bomb") || nm.Contains("glaive") || nm.Contains("scourge") || nm.Contains("lionfish") || nm.Contains("boomerang") || nm.Contains("mycoroot") || nm.Contains("kris"))
                        return 18;
                    return 0;

                case GuildArchetype.SwarmSummoner: // Silica: Fast whips
                    if (sample.useTime <= 28)
                        return 12;
                    return 0;

                case GuildArchetype.TacticalSummoner: // Yui: High-reach / tactical whips
                    if (sample.useTime > 28 || nm.Contains("onyx") || nm.Contains("snap") || nm.Contains("dark") || nm.Contains("kaleidoscope"))
                        return 12;
                    return 0;

                case GuildArchetype.SylphBruiser: // Leafa: Fast swords / yoyos / boomerangs
                    if (nm.Contains("blade") || nm.Contains("sword") || nm.Contains("ark") || nm.Contains("edge") || nm.Contains("yoyo") || nm.Contains("cascade") || nm.Contains("boomerang"))
                        return 16;
                    return 0;
            }
            return 0;
        }

        private bool TryUpgradeSlot(
            GuildMember m, GuildClass cls, TileEntity heart, Dictionary<int, int> counts, CraftingContext stations, TownShopSnapshot shops,
            ref long availCopper, long reserveCopper, bool allowCraft, GuildStage stage, List<TieredItem> catalog,
            Func<Item> getSlotFn, Func<Item, Item> equipFn, GuildAIConfig cfg, string roleHint = "", string setHint1 = "", string setHint2 = "",
            GuildArchetype archetype = GuildArchetype.Balanced, HashSet<int> twinDislikedItems = null, int excludeItemType = 0)
        {
            Item current = getSlotFn();
            int curType = (current != null && !current.IsAir) ? current.type : 0;
            string curName = curType > 0 ? current.Name : "";
            int curTwinPen = (twinDislikedItems != null && curType > 0 && twinDislikedItems.Contains(curType)) ? 40 : 0;
            int curScore = GetEffectiveScore(cls, curType, roleHint) + GetSetSynergyBonus(curType, setHint1, setHint2)
                         + GetArchetypeWeaponBonus(archetype, curType) - curTwinPen;

            HashSet<int> inPlaceTargets = (curType > 0 && current != null && !current.favorited)
                ? MagicStorageBridge.GetInPlaceUpgradeTargets(curType, 4)
                : null;
            long budget = ComputeUpgradeBudget(availCopper, reserveCopper, cfg);

            TieredItem bestDirect = null;
            int bestDirectScore = curScore;
            CraftPlan bestPlan = null;
            int bestPlanScore = curScore;

            foreach (TieredItem cand in catalog)
            {
                if (cand.ItemType == curType || (excludeItemType > 0 && cand.ItemType == excludeItemType))
                    continue;
                int twinPen = (twinDislikedItems != null && twinDislikedItems.Contains(cand.ItemType)) ? 45 : 0;
                int sc = cand.Score + (!string.IsNullOrEmpty(roleHint) && cand.RoleHint == roleHint ? 4 : 0)
                                    + GetSetSynergyBonus(cand.ItemType, setHint1, setHint2)
                                    + GetArchetypeWeaponBonus(archetype, cand.ItemType)
                                    - twinPen;
                if (sc <= curScore)
                    continue;

                if (counts.TryGetValue(cand.ItemType, out int avail) && avail > 0)
                {
                    if (sc > bestDirectScore)
                    {
                        bestDirectScore = sc;
                        bestDirect = cand;
                    }
                }
                else if (cand.MinStage <= stage && sc >= bestDirectScore && sc >= bestPlanScore && (allowCraft || shops != null))
                {
                    Item eqCandidate = (inPlaceTargets != null && inPlaceTargets.Contains(cand.ItemType)) ? current : null;
                    CraftPlan plan = MagicStorageBridge.TryPlanAcquire(
                        cand.ItemType, counts, stations, shops, budget, eqCandidate, 3, allowCraft, shops != null);
                    if (plan != null && (sc > bestPlanScore || (sc == bestPlanScore && (bestPlan == null || plan.TotalShopCopper < bestPlan.TotalShopCopper))))
                    {
                        bestPlanScore = sc;
                        bestPlan = plan;
                    }
                }
            }

            Item acquired = null;
            CraftPlan executedPlan = null;

            // Free Magic Storage item wins on tie against craft/NPC purchase!
            if (bestDirect != null && (bestPlan == null || bestDirectScore >= bestPlanScore))
            {
                acquired = MagicStorageBridge.WithdrawExact(heart, bestDirect.ItemType, 1);
                if (acquired != null && counts.ContainsKey(bestDirect.ItemType))
                    counts[bestDirect.ItemType] = Math.Max(0, counts[bestDirect.ItemType] - 1);
            }

            if (acquired == null && bestPlan != null)
            {
                acquired = MagicStorageBridge.TryExecuteCraftPlan(heart, bestPlan, counts, reserveCopper, m.Owner);
                if (acquired != null)
                {
                    executedPlan = bestPlan;
                    if (bestPlan.TotalShopCopper > 0 || bestPlan.CoinIngredientCopper > 0)
                        availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                }
            }

            if (acquired == null && bestDirect != null)
            {
                acquired = MagicStorageBridge.WithdrawExact(heart, bestDirect.ItemType, 1);
                if (acquired != null && counts.ContainsKey(bestDirect.ItemType))
                    counts[bestDirect.ItemType] = Math.Max(0, counts[bestDirect.ItemType] - 1);
            }

            if (acquired == null || acquired.IsAir)
                return false;

            Item old = equipFn(acquired);
            Item verified = getSlotFn();
            if (verified == null || verified.IsAir || verified.type != acquired.type)
            {
                MagicStorageBridge.DepositOrDrop(heart, acquired, m.Owner);
                return false;
            }

            // Anti-dupe invariant: if equipped item was consumed in-place to craft acquired, do NOT deposit old back!
            bool consumedOld = executedPlan != null && executedPlan.UsesEquippedItem && old != null && !old.IsAir && old.type == executedPlan.EquippedItemType;
            if (!consumedOld)
                MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);

            MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
            if (rec != null)
            {
                if (executedPlan != null && !executedPlan.IsDirectNpcBuy) rec.ItemsCrafted++;
                else rec.GearUpgrades++;
            }

            if (cfg == null || cfg.ShowGuildChatUpdates)
                Main.NewText(FormatAcquireMessage(m.Name, cls.ToString(), acquired, executedPlan, curName), GearChatColor);
            return true;
        }

        private bool TryUpgradePickaxe(GuildMember m, TileEntity heart, Dictionary<int, int> counts, CraftingContext stations, TownShopSnapshot shops,
            ref long availCopper, long reserveCopper, bool allowCraft, GuildStage stage, GuildAIConfig cfg)
        {
            Item curItem = CompanionBridge.GetPickaxe(m);
            int curType = (curItem != null && !curItem.IsAir) ? curItem.type : 0;
            string curName = curType > 0 ? curItem.Name : "";
            int curPick = CompanionBridge.GetPickaxePower(m);

            HashSet<int> inPlaceTargets = (curType > 0 && curItem != null && !curItem.favorited)
                ? MagicStorageBridge.GetInPlaceUpgradeTargets(curType, 4)
                : null;
            long budget = ComputeUpgradeBudget(availCopper, reserveCopper, cfg);

            TieredItem bestDirect = null;
            CraftPlan bestPlan = null;
            int bestPlanScore = curPick;

            foreach (TieredItem cand in CalamityProgressionDB.Pickaxes)
            {
                if (cand.Score <= curPick)
                    continue;
                if (counts.TryGetValue(cand.ItemType, out int avail) && avail > 0)
                {
                    if (bestDirect == null || cand.Score > bestDirect.Score)
                        bestDirect = cand;
                }
                else if (cand.MinStage <= stage && (bestDirect == null || cand.Score >= bestDirect.Score) && cand.Score >= bestPlanScore && (allowCraft || shops != null))
                {
                    Item eqCand = (inPlaceTargets != null && inPlaceTargets.Contains(cand.ItemType)) ? curItem : null;
                    CraftPlan plan = MagicStorageBridge.TryPlanAcquire(
                        cand.ItemType, counts, stations, shops, budget, eqCand, 3, allowCraft, shops != null);
                    if (plan != null && (cand.Score > bestPlanScore || (cand.Score == bestPlanScore && (bestPlan == null || plan.TotalShopCopper < bestPlan.TotalShopCopper))))
                    {
                        bestPlanScore = cand.Score;
                        bestPlan = plan;
                    }
                }
            }

            Item acquired = null;
            CraftPlan executedPlan = null;

            if (bestDirect != null && (bestPlan == null || bestDirect.Score >= bestPlanScore))
            {
                acquired = MagicStorageBridge.WithdrawExact(heart, bestDirect.ItemType, 1);
                if (acquired != null && counts.ContainsKey(bestDirect.ItemType))
                    counts[bestDirect.ItemType] = Math.Max(0, counts[bestDirect.ItemType] - 1);
            }
            if (acquired == null && bestPlan != null)
            {
                acquired = MagicStorageBridge.TryExecuteCraftPlan(heart, bestPlan, counts, reserveCopper, m.Owner);
                if (acquired != null)
                {
                    executedPlan = bestPlan;
                    if (bestPlan.TotalShopCopper > 0 || bestPlan.CoinIngredientCopper > 0)
                        availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                }
            }
            if (acquired == null && bestDirect != null)
            {
                acquired = MagicStorageBridge.WithdrawExact(heart, bestDirect.ItemType, 1);
                if (acquired != null && counts.ContainsKey(bestDirect.ItemType))
                    counts[bestDirect.ItemType] = Math.Max(0, counts[bestDirect.ItemType] - 1);
            }

            if (acquired == null || acquired.IsAir)
                return false;

            Item old = CompanionBridge.SetPickaxe(m, acquired);
            Item verified = CompanionBridge.GetPickaxe(m);
            if (verified == null || verified.IsAir || verified.type != acquired.type)
            {
                MagicStorageBridge.DepositOrDrop(heart, acquired, m.Owner);
                return false;
            }

            bool consumedOld = executedPlan != null && executedPlan.UsesEquippedItem && old != null && !old.IsAir && old.type == executedPlan.EquippedItemType;
            if (!consumedOld)
                MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);

            MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
            if (rec != null)
            {
                if (executedPlan != null && !executedPlan.IsDirectNpcBuy) rec.ItemsCrafted++;
                else rec.GearUpgrades++;
            }

            if (cfg == null || cfg.ShowGuildChatUpdates)
                Main.NewText(FormatAcquireMessage(m.Name, "", acquired, executedPlan, curName) + " (Pick " + acquired.pick + "%)", GearChatColor);
            return true;
        }

        private bool TryUpgradeAccessory(GuildMember m, GuildClass cls, ClassCatalog cat, TileEntity heart, Dictionary<int, int> counts,
            CraftingContext stations, TownShopSnapshot shops, ref long availCopper, long reserveCopper, bool allowCraft, GuildStage stage, GuildAIConfig cfg, HashSet<int> twinAccs = null)
        {
            var equipped = CompanionBridge.GetUnlockedAccessories(m, out List<int> slotIndices);
            if (equipped.Count == 0)
                return false;

            int seraphId = CalamityProgressionDB.ResolveItemType("CalamityMod:SeraphTracers");
            int featherCrownId = CalamityProgressionDB.ResolveItemType("CalamityMod:FeatherCrown");
            int maxDefenseAccs = (cls == GuildClass.Summoner) ? 1 : 2;
            bool wearingSeraph = false;

            var equippedTypes = new HashSet<int>();
            int[] slotScore = new int[equipped.Count];
            bool[] isDefenseSlot = new bool[equipped.Count];
            int emptySlotPos = -1;
            int worstPos = -1;
            int worstScore = int.MaxValue;
            int wingsPos = -1, wingsScore = 0;
            int bootsPos = -1, bootsScore = 0;
            int gripPos = -1, gripScore = 0;
            int defCount = 0, worstDefPos = -1, worstDefScore = int.MaxValue;

            for (int i = 0; i < equipped.Count; i++)
            {
                Item it = equipped[i];
                if (it == null || it.IsAir)
                {
                    if (emptySlotPos == -1) emptySlotPos = i;
                    continue;
                }
                equippedTypes.Add(it.type);
                if (seraphId > 0 && it.type == seraphId)
                    wearingSeraph = true;

                if (m.IsTerramate && featherCrownId > 0 && it.type == featherCrownId)
                {
                    // FeatherCrown passive projectiles trigger Non-finite state errors on Terramate fake players -> swap it out ASAP!
                    slotScore[i] = 1;
                    if (1 < worstScore) { worstScore = 1; worstPos = i; }
                }
                else if (CalamityProgressionDB.IsItemForClass(cls, it.type) && CalamityProgressionDB.TryGetTierInfo(cls, it.type, out TieredItem info))
                {
                    slotScore[i] = info.Score;
                    if (CalamityProgressionDB.IsCswaGrip(it.type)) { gripPos = i; gripScore = info.Score; }
                    else if (info.AccCat == AccCategory.Wings) { wingsPos = i; wingsScore = info.Score; }
                    else if (info.AccCat == AccCategory.Boots) { bootsPos = i; bootsScore = info.Score; }
                    else if (info.AccCat == AccCategory.Defense)
                    {
                        isDefenseSlot[i] = true;
                        defCount++;
                        if (info.Score < worstDefScore) { worstDefScore = info.Score; worstDefPos = i; }
                    }
                    else if (info.Score < worstScore)
                    {
                        worstScore = info.Score;
                        worstPos = i;
                    }
                }
                else
                {
                    slotScore[i] = 12;
                    if (12 < worstScore)
                    {
                        worstScore = 12;
                        worstPos = i;
                    }
                }
            }

            // If wearing more Defense accessories than class cap (e.g. Summoner capped at 1 so Pygmy Necklace + Spirit Glyph stack!), free the weaker Defense slot!
            if (defCount > maxDefenseAccs && worstDefPos >= 0 && worstScore > 2)
            {
                worstPos = worstDefPos;
                worstScore = 2;
            }

            // Build Path B map: for EVERY equipped non-favorited accessory, find all craftable in-place upgrades within 4 recipe hops!
            var inPlaceSlotByTarget = new Dictionary<int, int>();
            for (int k = 0; k < equipped.Count; k++)
            {
                Item eq = equipped[k];
                if (eq == null || eq.IsAir || eq.favorited)
                    continue;
                HashSet<int> targets = MagicStorageBridge.GetInPlaceUpgradeTargets(eq.type, 4);
                foreach (int t in targets)
                {
                    if (!inPlaceSlotByTarget.TryGetValue(t, out int prevK) || slotScore[k] < slotScore[prevK])
                        inPlaceSlotByTarget[t] = k;
                }
            }

            long budget = ComputeUpgradeBudget(availCopper, reserveCopper, cfg);

            TieredItem chosen = null;
            int targetPos = -1;
            bool isDirect = false;
            CraftPlan chosenPlan = null;
            int bestGain = 0;
            long bestCost = long.MaxValue;

            foreach (TieredItem cand in cat.Accessories)
            {
                if (equippedTypes.Contains(cand.ItemType))
                    continue;
                if (m.IsTerramate && featherCrownId > 0 && cand.ItemType == featherCrownId)
                    continue;
                if (cand.AccCat == AccCategory.Boots && wearingSeraph)
                    continue;

                // v4.0 Anti-Clone Accessory Diversity: Wings & Mobility Boots remain shared staples; other accs take -35 if class twin already wears them!
                bool isSharedStaple = cand.AccCat == AccCategory.Wings || cand.AccCat == AccCategory.Boots;
                int candEffScore = cand.Score - (!isSharedStaple && twinAccs != null && twinAccs.Contains(cand.ItemType) ? 35 : 0);

                // Path A: Standard category slot selection (including CSWA 1-Grip mutual exclusivity!)
                bool candIsGrip = CalamityProgressionDB.IsCswaGrip(cand.ItemType);
                int stdSlotPos = -1;
                int stdBaseScore = 0;
                if (candIsGrip)
                {
                    if (gripPos >= 0 && candEffScore > gripScore) { stdSlotPos = gripPos; stdBaseScore = gripScore; }
                    else if (gripPos == -1 && emptySlotPos >= 0) { stdSlotPos = emptySlotPos; stdBaseScore = 0; }
                    else if (gripPos == -1 && worstPos >= 0 && candEffScore > worstScore) { stdSlotPos = worstPos; stdBaseScore = worstScore; }
                }
                else if (cand.AccCat == AccCategory.Wings)
                {
                    if (wingsPos >= 0 && candEffScore > wingsScore) { stdSlotPos = wingsPos; stdBaseScore = wingsScore; }
                    else if (wingsPos == -1 && emptySlotPos >= 0) { stdSlotPos = emptySlotPos; stdBaseScore = 0; }
                    else if (wingsPos == -1 && worstPos >= 0 && candEffScore > worstScore) { stdSlotPos = worstPos; stdBaseScore = worstScore; }
                }
                else if (cand.AccCat == AccCategory.Boots)
                {
                    if (bootsPos >= 0 && candEffScore > bootsScore) { stdSlotPos = bootsPos; stdBaseScore = bootsScore; }
                    else if (bootsPos == -1 && emptySlotPos >= 0) { stdSlotPos = emptySlotPos; stdBaseScore = 0; }
                    else if (bootsPos == -1 && worstPos >= 0 && candEffScore > worstScore) { stdSlotPos = worstPos; stdBaseScore = worstScore; }
                }
                else if (cand.AccCat == AccCategory.Defense)
                {
                    if (defCount >= maxDefenseAccs && worstDefPos >= 0 && candEffScore > worstDefScore) { stdSlotPos = worstDefPos; stdBaseScore = worstDefScore; }
                    else if (defCount < maxDefenseAccs && emptySlotPos >= 0) { stdSlotPos = emptySlotPos; stdBaseScore = 0; }
                    else if (defCount < maxDefenseAccs && worstPos >= 0 && candEffScore > worstScore) { stdSlotPos = worstPos; stdBaseScore = worstScore; }
                }
                else
                {
                    if (emptySlotPos >= 0) { stdSlotPos = emptySlotPos; stdBaseScore = 0; }
                    else if (worstPos >= 0 && candEffScore > worstScore) { stdSlotPos = worstPos; stdBaseScore = worstScore; }
                }

                // Path B: In-Place upgrade of an equipped accessory (even if an empty slot exists!)
                int inPlacePos = -1;
                int inPlaceBaseScore = 0;
                if (inPlaceSlotByTarget.TryGetValue(cand.ItemType, out int k))
                {
                    bool catOk = true;
                    if (candIsGrip && gripPos >= 0 && gripPos != k) catOk = false;
                    if (cand.AccCat == AccCategory.Boots && bootsPos >= 0 && bootsPos != k) catOk = false;
                    if (cand.AccCat == AccCategory.Wings && wingsPos >= 0 && wingsPos != k) catOk = false;
                    if (cand.AccCat == AccCategory.Defense && defCount >= maxDefenseAccs && !isDefenseSlot[k]) catOk = false;
                    if (catOk && candEffScore > slotScore[k])
                    {
                        inPlacePos = k;
                        inPlaceBaseScore = slotScore[k];
                    }
                }

                if (stdSlotPos < 0 && inPlacePos < 0)
                    continue;

                bool directAvail = counts.TryGetValue(cand.ItemType, out int avail) && avail > 0;

                // Option 1: Direct free withdraw from Magic Storage
                if (stdSlotPos >= 0 && directAvail)
                {
                    int gain = candEffScore - stdBaseScore + 5;
                    if (gain > bestGain || (gain == bestGain && 0L < bestCost))
                    {
                        bestGain = gain;
                        bestCost = 0L;
                        chosen = cand;
                        targetPos = stdSlotPos;
                        isDirect = true;
                        chosenPlan = null;
                    }
                    continue;
                }

                if (cand.MinStage > stage)
                    continue;

                // Option 2: Path B In-Place Equipped Upgrade (e.g. Spectre Boots -> Lightning -> Frostspark -> Terraspark Boots!)
                if (inPlacePos >= 0 && allowCraft && (candEffScore - inPlaceBaseScore + 2) >= bestGain)
                {
                    CraftPlan plan = MagicStorageBridge.TryPlanAcquire(
                        cand.ItemType, counts, stations, shops, budget, equipped[inPlacePos], 3, true, false);
                    if (plan != null)
                    {
                        int gain = candEffScore - inPlaceBaseScore + (plan.UsesEquippedItem ? 2 : 0);
                        if (gain > bestGain || (gain == bestGain && plan.TotalShopCopper < bestCost))
                        {
                            bestGain = gain;
                            bestCost = plan.TotalShopCopper;
                            chosen = cand;
                            targetPos = inPlacePos;
                            isDirect = false;
                            chosenPlan = plan;
                        }
                    }
                }

                // Option 3: Path A Pure Storage/Shop Craft or Direct Town NPC Buy (e.g. Pygmy Necklace from Witch Doctor!)
                if (stdSlotPos >= 0 && (allowCraft || shops != null) && (candEffScore - stdBaseScore) >= bestGain)
                {
                    CraftPlan plan = MagicStorageBridge.TryPlanAcquire(
                        cand.ItemType, counts, stations, shops, budget, null, 3, allowCraft, shops != null);
                    if (plan != null)
                    {
                        int gain = candEffScore - stdBaseScore;
                        if (gain > bestGain || (gain == bestGain && plan.TotalShopCopper < bestCost))
                        {
                            bestGain = gain;
                            bestCost = plan.TotalShopCopper;
                            chosen = cand;
                            targetPos = stdSlotPos;
                            isDirect = false;
                            chosenPlan = plan;
                        }
                    }
                }
            }

            if (chosen == null || targetPos < 0)
                return false;

            string replacedName = (equipped[targetPos] != null && !equipped[targetPos].IsAir) ? equipped[targetPos].Name : "";
            Item acquired;
            if (isDirect)
            {
                acquired = MagicStorageBridge.WithdrawExact(heart, chosen.ItemType, 1);
                if (acquired != null && counts.ContainsKey(chosen.ItemType))
                    counts[chosen.ItemType] = Math.Max(0, counts[chosen.ItemType] - 1);
            }
            else
            {
                acquired = MagicStorageBridge.TryExecuteCraftPlan(heart, chosenPlan, counts, reserveCopper, m.Owner);
                if (acquired != null && (chosenPlan.TotalShopCopper > 0 || chosenPlan.CoinIngredientCopper > 0))
                    availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
            }

            if (acquired == null || acquired.IsAir)
                return false;

            Item old = CompanionBridge.SetAccessory(m, slotIndices[targetPos], acquired);
            bool consumedOld = !isDirect && chosenPlan != null && chosenPlan.UsesEquippedItem &&
                               old != null && !old.IsAir && old.type == chosenPlan.EquippedItemType;
            if (!consumedOld)
                MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);

            MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
            if (rec != null)
            {
                if (isDirect || (chosenPlan != null && chosenPlan.IsDirectNpcBuy)) rec.GearUpgrades++;
                else rec.ItemsCrafted++;
            }

            if (cfg == null || cfg.ShowGuildChatUpdates)
                Main.NewText(FormatAcquireMessage(m.Name, cls.ToString(), acquired, isDirect ? null : chosenPlan, replacedName), GearChatColor);
            return true;
        }

        private int TryConsumeTerramateCrystals(GuildMember m, TileEntity heart, Dictionary<int, int> counts, GuildAIConfig cfg)
        {
            int used = CompanionBridge.TryConsumeBackpackCrystals(m, cfg);

            if (!CompanionBridge.GetTerramateVitals(m, out int lc, out int lf, out int mc, out bool extraAcc))
                return used;

            bool guard = cfg == null || cfg.KiritoFirstCrystalGuard;
            Player owner = m.Owner;
            MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);

            // 1. Life Crystal (up to 15 = 400 HP)
            if (lc < 15 && counts.TryGetValue(ItemID.LifeCrystal, out int lcAvail))
            {
                bool kiritoMaxed = owner != null && owner.ConsumedLifeCrystals >= 15;
                if (lcAvail >= (guard && !kiritoMaxed ? 2 : 1))
                {
                    Item taken = MagicStorageBridge.WithdrawExact(heart, ItemID.LifeCrystal, 1);
                    if (taken != null && CompanionBridge.TryIncrementTerramateVital(m, "LifeCrystal", out int nv))
                    {
                        counts[ItemID.LifeCrystal] = Math.Max(0, lcAvail - 1);
                        if (rec != null) rec.CrystalsUsed++;
                        used++;
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " used a Life Crystal from Magic Storage (" + nv + "/15 -> " + (100 + nv * 20) + " HP)!", GearChatColor);
                    }
                    else if (taken != null) MagicStorageBridge.DepositOrDrop(heart, taken, owner);
                }
            }

            // 2. Life Fruit (up to 20 = 500 HP, after 15 Life Crystals)
            if (lc >= 15 && lf < 20 && counts.TryGetValue(ItemID.LifeFruit, out int lfAvail))
            {
                bool kiritoMaxed = owner != null && owner.ConsumedLifeFruit >= 20;
                if (lfAvail >= (guard && !kiritoMaxed ? 2 : 1))
                {
                    Item taken = MagicStorageBridge.WithdrawExact(heart, ItemID.LifeFruit, 1);
                    if (taken != null && CompanionBridge.TryIncrementTerramateVital(m, "LifeFruit", out int nv))
                    {
                        counts[ItemID.LifeFruit] = Math.Max(0, lfAvail - 1);
                        if (rec != null) rec.CrystalsUsed++;
                        used++;
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " ate a Life Fruit from Magic Storage (" + nv + "/20 -> " + (400 + nv * 5) + " HP)!", GearChatColor);
                    }
                    else if (taken != null) MagicStorageBridge.DepositOrDrop(heart, taken, owner);
                }
            }

            // 3. Mana Crystal (up to 9 = 200 Mana) — either direct from Magic Storage OR auto-crafted from 5x unfavorited Fallen Stars!
            if (mc < 9)
            {
                bool kiritoMaxed = owner != null && owner.ConsumedManaCrystals >= 9;
                if (counts.TryGetValue(ItemID.ManaCrystal, out int mcAvail) && mcAvail >= (guard && !kiritoMaxed ? 2 : 1))
                {
                    Item taken = MagicStorageBridge.WithdrawExact(heart, ItemID.ManaCrystal, 1);
                    if (taken != null && CompanionBridge.TryIncrementTerramateVital(m, "ManaCrystal", out int nv))
                    {
                        mc = nv;
                        counts[ItemID.ManaCrystal] = Math.Max(0, mcAvail - 1);
                        if (rec != null) rec.CrystalsUsed++;
                        used++;
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " used a Mana Crystal from Magic Storage (" + nv + "/9 -> " + (20 + nv * 20) + " Mana)!", GearChatColor);
                    }
                    else if (taken != null) MagicStorageBridge.DepositOrDrop(heart, taken, owner);
                }
                else if (counts.TryGetValue(ItemID.FallenStar, out int starAvail))
                {
                    int minStars = (guard && !kiritoMaxed) ? 10 : 5;
                    while (mc < 9 && starAvail >= minStars)
                    {
                        Item stars = MagicStorageBridge.WithdrawExact(heart, ItemID.FallenStar, 5);
                        if (stars == null || stars.IsAir || stars.stack < 5)
                            break;
                        if (CompanionBridge.TryIncrementTerramateVital(m, "ManaCrystal", out int nv))
                        {
                            mc = nv;
                            starAvail -= 5;
                            counts[ItemID.FallenStar] = starAvail;
                            if (rec != null) { rec.CrystalsUsed++; rec.ItemsCrafted++; }
                            used++;
                            if (cfg == null || cfg.ShowGuildChatUpdates)
                                Main.NewText("[Guild] " + m.Name + " crafted & used a Mana Crystal from 5x Fallen Stars (" + nv + "/9 -> " + (20 + nv * 20) + " Mana)!", GearChatColor);
                        }
                        else
                        {
                            MagicStorageBridge.DepositOrDrop(heart, stars, owner);
                            break;
                        }
                    }
                }
            }

            // 4. Demon Heart (6th accessory slot in Expert/Master — ONLY after Kirito already has his!)
            if (!extraAcc && Main.expertMode && owner != null && owner.extraAccessory &&
                counts.TryGetValue(ItemID.DemonHeart, out int dhAvail) && dhAvail >= 1)
            {
                Item taken = MagicStorageBridge.WithdrawExact(heart, ItemID.DemonHeart, 1);
                if (taken != null && CompanionBridge.TryIncrementTerramateVital(m, "DemonHeart", out _))
                {
                    counts[ItemID.DemonHeart] = Math.Max(0, dhAvail - 1);
                    if (rec != null) rec.CrystalsUsed++;
                    used++;
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] " + m.Name + " consumed a Demon Heart from Magic Storage (6th accessory slot unlocked)!", GearChatColor);
                }
                else if (taken != null) MagicStorageBridge.DepositOrDrop(heart, taken, owner);
            }

            return used;
        }

        // Provisions Asuna & Eugeo's Terramate bags with AlchemistNPCLite UltimaCake & Class/Universal/Calamity Buff Combinations!
        // (Phantoms automatically mirror Kirito's buffs every tick via MoreAIPlayer's MirrorOwnerBeneficialBuffs!)
        private static void TryStockTerramateAlchemistBuffs(GuildMember m, GuildClass cls, TileEntity heart, Dictionary<int, int> counts,
            TownShopSnapshot shops, ref long availCopper, long reserveCopper, GuildAIConfig cfg)
        {
            if (!ModLoader.HasMod("AlchemistNPCLite"))
                return;

            // 1. Infinite UltimaCake (1 item = permanent 30-min arena stations on every boss!)
            int cakeId = CalamityProgressionDB.ResolveItemType("AlchemistNPCLite:UltimaCake");
            if (cakeId > 0)
                TryProvisionSingleBuff(m, cakeId, 1, 1, heart, counts, shops, ref availCopper, reserveCopper, cfg);

            // 2. UniversalCombination (Post-ML) OR BattleCombination + Class Combination
            int univId = CalamityProgressionDB.ResolveItemType("AlchemistNPCLite:UniversalCombination");
            bool hasUniv = univId > 0 && TryProvisionSingleBuff(m, univId, 2, 1, heart, counts, shops, ref availCopper, reserveCopper, cfg);

            if (!hasUniv)
            {
                int battleId = CalamityProgressionDB.ResolveItemType("AlchemistNPCLite:BattleCombination");
                if (battleId > 0)
                    TryProvisionSingleBuff(m, battleId, 2, 1, heart, counts, shops, ref availCopper, reserveCopper, cfg);

                string clsComboKey = cls == GuildClass.Mage ? "AlchemistNPCLite:MageCombination"
                                   : cls == GuildClass.Ranger ? "AlchemistNPCLite:RangerCombination"
                                   : cls == GuildClass.Summoner ? "AlchemistNPCLite:SummonerCombination"
                                   : "AlchemistNPCLite:TankCombination";
                int clsComboId = CalamityProgressionDB.ResolveItemType(clsComboKey);
                if (clsComboId > 0)
                    TryProvisionSingleBuff(m, clsComboId, 2, 1, heart, counts, shops, ref availCopper, reserveCopper, cfg);
            }

            // 3. CalamityCombination (stacks with UniversalCombination!)
            int calComboId = CalamityProgressionDB.ResolveItemType("AlchemistNPCLite:CalamityCombination");
            if (calComboId > 0)
                TryProvisionSingleBuff(m, calComboId, 2, 1, heart, counts, shops, ref availCopper, reserveCopper, cfg);
        }

        private static bool TryProvisionSingleBuff(GuildMember m, int itemType, int targetStack, int kiritoReserve,
            TileEntity heart, Dictionary<int, int> counts, TownShopSnapshot shops, ref long availCopper, long reserveCopper, GuildAIConfig cfg)
        {
            if (CompanionBridge.HasTerramateBackpackItem(m, itemType, targetStack))
                return true;

            // Prefer free spare from Magic Storage first (keeping kiritoReserve for Kirito!)
            if (counts.TryGetValue(itemType, out int avail) && avail > kiritoReserve)
            {
                int take = Math.Min(targetStack, avail - kiritoReserve);
                Item w = MagicStorageBridge.WithdrawExact(heart, itemType, take);
                if (w != null && !w.IsAir)
                {
                    counts[itemType] = Math.Max(0, avail - w.stack);
                    if (CompanionBridge.TryAddTerramateBackpackItem(m, w))
                        return true;
                    MagicStorageBridge.DepositOrDrop(heart, w, m.Owner);
                }
            }

            // Otherwise buy from alive AlchemistNPCLite vendor if comfortably within budget!
            if (shops != null && shops.CheapestByItem.TryGetValue(itemType, out ShopOffer offer))
            {
                long totalCost = offer.CopperPrice * targetStack;
                long budget = ComputeUpgradeBudget(availCopper, reserveCopper, cfg);
                if (totalCost > 0 && totalCost <= budget && MagicStorageBridge.TrySpendUnfavoritedCoins(heart, totalCost, reserveCopper, m.Owner))
                {
                    availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                    Item bought = new Item();
                    bought.SetDefaults(itemType);
                    bought.stack = targetStack;
                    if (!bought.IsAir && CompanionBridge.TryAddTerramateBackpackItem(m, bought))
                    {
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " bought " + targetStack + "x " + bought.Name + " from " + offer.NpcName + " (" + ReforgeManager.FormatCopper(totalCost) + ")!", GearChatColor);
                        return true;
                    }
                    MagicStorageBridge.DepositOrDrop(heart, bought, m.Owner);
                }
            }

            return false;
        }

        private void TryStockPotionsAndAmmo(GuildMember m, GuildClass cls, TileEntity heart, Dictionary<int, int> counts, CraftingContext stations, bool allowCraft, GuildAIConfig cfg)
        {
            // 1. Healing Potions (all 6 teammates, keep 10 reserve for Kirito!)
            TopUpConsumableSlot(m, 0, CalamityProgressionDB.HealingPotionOrder, 15, 10, heart, counts);

            // 2. Mana Potions (Mage guildmates or any Terramate with mana weapon, keep 10 reserve)
            Item primaryWep = CompanionBridge.GetPrimaryWeapon(m);
            bool usesMana = cls == GuildClass.Mage || (primaryWep != null && !primaryWep.IsAir && primaryWep.mana > 0);
            if (usesMana)
                TopUpConsumableSlot(m, 1, CalamityProgressionDB.ManaPotionOrder, 20, 10, heart, counts);

            // 3. Ranger Endless Ammo / Tiered Ammo (Ranger guildmates only!)
            if (cls == GuildClass.Ranger && primaryWep != null && !primaryWep.IsAir && primaryWep.useAmmo > 0)
            {
                bool isArrow = primaryWep.useAmmo == AmmoID.Arrow;
                bool isBullet = primaryWep.useAmmo == AmmoID.Bullet;
                if (isArrow || isBullet)
                {
                    int endlessId = isArrow ? ItemID.EndlessQuiver : ItemID.EndlessMusketPouch;
                    Item curAmmo = CompanionBridge.GetPotionOrAmmo(m, 2);

                    // Prefer Endless Quiver / Musket Pouch if in storage or craftable!
                    if (curAmmo == null || curAmmo.IsAir || curAmmo.type != endlessId)
                    {
                        Item endless = null;
                        if (counts.TryGetValue(endlessId, out int eAvail) && eAvail > 0)
                        {
                            endless = MagicStorageBridge.WithdrawExact(heart, endlessId, 1);
                            if (endless != null) counts[endlessId] = Math.Max(0, eAvail - 1);
                        }
                        else if (allowCraft && MagicStorageBridge.CanCraftFromStorage(endlessId, counts, stations))
                        {
                            endless = MagicStorageBridge.TryCraftFromStorage(heart, endlessId, counts, stations);
                        }

                        if (endless != null && !endless.IsAir)
                        {
                            Item old = CompanionBridge.SetPotionOrAmmo(m, 2, endless);
                            MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                            if (cfg == null || cfg.ShowGuildChatUpdates)
                                Main.NewText("[Guild] " + m.Name + " equipped " + endless.Name + " (infinite ammo)!", GearChatColor);
                            return;
                        }
                    }
                    else
                    {
                        return; // Already has Endless ammo!
                    }

                    // Otherwise top up tiered arrows/bullets (target 400, reserve 200 for Kirito)
                    var ammoOrder = isArrow ? CalamityProgressionDB.ArrowOrder : CalamityProgressionDB.BulletOrder;
                    TopUpConsumableSlot(m, 2, ammoOrder, 400, 200, heart, counts);
                }
            }
        }

        private static void TopUpConsumableSlot(GuildMember m, int kind, List<int> priorityOrder, int targetStack, int reserveForKirito, TileEntity heart, Dictionary<int, int> counts)
        {
            Item cur = CompanionBridge.GetPotionOrAmmo(m, kind);
            int curRank = int.MaxValue;
            if (cur != null && !cur.IsAir)
            {
                int idx = priorityOrder.IndexOf(cur.type);
                if (idx >= 0) curRank = idx;
            }

            // Pick highest-priority consumable with spare stock above Kirito's reserve
            for (int r = 0; r < priorityOrder.Count; r++)
            {
                int id = priorityOrder[r];
                if (id == ItemID.EndlessQuiver || id == ItemID.EndlessMusketPouch)
                    continue;
                if (!counts.TryGetValue(id, out int avail))
                    continue;

                int spare = avail - reserveForKirito;
                if (spare <= 0)
                    continue;

                if (cur != null && !cur.IsAir && cur.type == id)
                {
                    int need = targetStack - cur.stack;
                    if (need <= 4)
                        return; // Already well stocked
                    int take = Math.Min(need, spare);
                    Item added = MagicStorageBridge.WithdrawExact(heart, id, take);
                    if (added != null && !added.IsAir)
                    {
                        cur.stack += added.stack;
                        counts[id] = Math.Max(0, avail - added.stack);
                        CompanionBridge.SetPotionOrAmmo(m, kind, cur);
                    }
                    return;
                }

                if (r < curRank)
                {
                    int take = Math.Min(targetStack, spare);
                    Item fresh = MagicStorageBridge.WithdrawExact(heart, id, take);
                    if (fresh != null && !fresh.IsAir)
                    {
                        counts[id] = Math.Max(0, avail - fresh.stack);
                        Item old = CompanionBridge.SetPotionOrAmmo(m, kind, fresh);
                        MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    }
                    return;
                }
            }
        }

        private static int GetEffectiveScore(GuildClass cls, int itemType, string roleHint)
        {
            if (itemType <= 0)
                return 0;
            if (!CalamityProgressionDB.IsItemForClass(cls, itemType))
                return 0; // Off-class item (e.g. Bee Armor when switched to Melee) -> gladly swap to on-class gear!
            if (CalamityProgressionDB.TryGetTierInfo(cls, itemType, out TieredItem info))
                return info.Score + (!string.IsNullOrEmpty(roleHint) && info.RoleHint == roleHint ? 4 : 0);
            return 5;
        }

        public void PrintStatusToChat(Player owner)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            GuildStage st = CalamityProgressionDB.GetCurrentStage();
            TileEntity heart = MagicStorageBridge.FindStorageHeart();

            long goldCopper = heart != null ? MagicStorageBridge.GetTotalUnfavoritedCopper(heart) : 0L;
            string bridgeInfo = AntigravityBridge.Instance != null ? AntigravityBridge.Instance.LastBridgeStatus : "Offline";
            Main.NewText("=== Calamity Guild AI v4.0 — Living SAO World (" + st + ") ===", GuildChatColor);
            var msCap = heart != null ? MagicStorageBridge.GetStorageCapacity(heart) : null;
            string capStr = (msCap != null && msCap.TotalCapacity > 0) ? (" | Slots " + msCap.UsedSlots + "/" + msCap.TotalCapacity + " (" + msCap.FillPercent.ToString("0") + "%)") : "";
            Main.NewText("Brain: " + lastBrainStatus + " | " + bridgeInfo + " | Storage: " + (heart != null ? (ReforgeManager.FormatCopper(goldCopper) + capStr) : "No Heart"), Color.LightGray);
            if (AntigravityBridge.Instance != null && !string.IsNullOrWhiteSpace(AntigravityBridge.Instance.CurrentPriorityNote))
                Main.NewText("Priority: " + AntigravityBridge.Instance.CurrentPriorityNote, new Color(110, 245, 255));

            foreach (GuildMember m in members)
            {
                GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
                Item helm = CompanionBridge.GetArmor(m, 0);
                Item wep = CompanionBridge.GetPrimaryWeapon(m);
                Item staff = cls == GuildClass.Summoner ? CompanionBridge.GetMinionStaff(m) : null;
                int pick = CompanionBridge.GetPickaxePower(m);
                string gName = GetGoalDisplayName(m.StableId, m.Name);
                int feet = m.Body != null ? (int)(Vector2.Distance(owner.Center, m.Body.Center) / 8f) : 0;
                bool arrived = FastBrainRoamAndRally.Instance != null && FastBrainRoamAndRally.Instance.IsMemberAtBiome(m.SlotIndex);
                string locTag = arrived ? ("IN BIOME · " + feet + " ft") : (feet + " ft");
                string weaponStr = (wep != null && !wep.IsAir ? wep.Name : "No Wep") + (staff != null && !staff.IsAir ? (" + " + staff.Name) : "");

                Main.NewText(
                    "- " + m.Name + " [" + cls + " | " + gName + " · " + locTag + "] | " +
                    (helm != null && !helm.IsAir ? helm.Name : "No Armor") + " | " +
                    weaponStr + " | Pick " + pick + "%",
                    new Color(235, 240, 255));
            }
        }

        public void PrintStatsToChat(Player owner)
        {
            var data = GuildWorldData.Instance;
            if (data == null)
                return;

            Main.NewText("=== SAO Guild Lifetime Stats (Boss Kills: " + data.BossKills + ") ===", VictoryChatColor);
            var members = CompanionBridge.GetAllActiveMembers(owner);
            foreach (GuildMember m in members)
            {
                MemberRecord r = data.GetOrCreate(m);
                Main.NewText(
                    "- " + m.Name + " [" + r.Class + "] | Mats: " + r.MatsGathered +
                    " | Upgrades: " + r.GearUpgrades + " | Crafted: " + r.ItemsCrafted +
                    (r.ItemsReforged > 0 ? (" | Reforged: " + r.ItemsReforged) : "") +
                    (r.CrystalsUsed > 0 ? (" | Crystals: " + r.CrystalsUsed) : ""),
                    new Color(230, 245, 255));
            }
        }
    }

    public class GuildChatCommand : ModCommand
    {
        public override CommandType Type => CommandType.Chat;
        public override string Command => "guild";
        public override string Usage => "/guild [status|sao|auto|follow|rally|autofarm|cancel|spectate|build <biome|hellbridge|arena>|fish <biome>|shimmer|storage|gear|deposit|reforge|shops|dps|tp <name>|class <name> <class>|rename <old> <new>|stats|rescan]";
        public override string Description => "Command your 10-Player Living SAO Calamity AI Guild";

        private static string NormalizeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string formD = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (char ch in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        private static GuildMember FindMemberByQuery(Player owner, string query)
        {
            string q = NormalizeName(query);
            var members = CompanionBridge.GetAllActiveMembers(owner);
            foreach (GuildMember m in members)
            {
                string nm = NormalizeName(m.Name);
                if (nm == q || nm.StartsWith(q) || nm.Contains(q))
                    return m;
            }
            return null;
        }

        public override void Action(CommandCaller caller, string input, string[] args)
        {
            Player me = Main.LocalPlayer;
            if (me == null || !me.active)
                return;

            string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";

            if (sub == "sao")
            {
                bool applyAsunaVanity = args.Length > 1 && args[1].Equals("vanity", StringComparison.OrdinalIgnoreCase);
                FastBrainRoamAndRally.Instance?.RepairTerramateExploreGambits(me);
                string result = SaoPresetManager.ApplyFullSaoPreset(me, applyAsunaVanity);
                Main.NewText("[Guild] SAO Raid Squad Activated! " + result, new Color(255, 225, 130));
                int upgrades = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunAutoGearAll(me) : 0;
                if (upgrades > 0)
                    Main.NewText("[Guild] Equipped " + upgrades + " class upgrades from Magic Storage!", new Color(145, 245, 175));
                SlowBrainDirector.Instance?.TriggerSlowBrainCycle(me, "Kirito just formed the full SAO Multi-Class Raid Guild (Asuna Melee, Eugeo Mage, Alice Melee, Sinon Ranger, Yuuki Rogue, Silica Summoner)!", false);
            }
            else if (sub == "auto" || sub == "explore" || sub == "roam" || sub == "go")
            {
                int n = FastBrainRoamAndRally.Instance != null ? FastBrainRoamAndRally.Instance.SetAllExploring(me) : 0;
                Main.NewText("[Guild] Auto Mode ON — " + n + " guildmates exploring, building towns, fishing, scouting Shimmer & gearing passively!", new Color(135, 225, 255));
                if (AntigravityBridge.Instance == null || !AntigravityBridge.Instance.IsAntigravityOverrideActive)
                    SlowBrainDirector.Instance?.TriggerSlowBrainCycle(me, "Kirito activated Living World Auto Mode!", false);
            }
            else if (sub == "spectate" || sub == "cam" || sub == "watch")
            {
                BossSpectateSystem.ToggleSpectate();
            }
            else if (sub == "autofarm" || sub == "farm")
            {
                if (args.Length >= 2 && args[1].Equals("now", StringComparison.OrdinalIgnoreCase))
                {
                    string explicitBoss = args.Length >= 3 ? string.Join(" ", args, 2, args.Length - 2) : "";
                    if (GuildEconomySystem.Instance == null || !GuildEconomySystem.Instance.ScheduleFarmBoss(me, "Yuuki", explicitBoss))
                        Main.NewText("[AutoFarm] Cannot schedule farm boss right now (boss active, cooldown, or no safe beaten boss available).", new Color(255, 165, 120));
                }
                else if (GuildEconomySystem.Instance != null)
                {
                    bool on = GuildEconomySystem.Instance.ToggleAutoFarm();
                    Main.NewText("[AutoFarm] Smart Gold-Farm Boss Summons: " + (on ? "ON" : "OFF (Paused)"), new Color(255, 215, 100));
                }
            }
            else if (sub == "cancel" || sub == "abort")
            {
                bool cFarm = GuildEconomySystem.Instance != null && GuildEconomySystem.Instance.CancelPendingFarm();
                GuildLifeSkillController.Instance?.CancelAllProjects();
                Main.NewText(cFarm ? "[Guild] Cancelled pending farm boss & active life-skill projects." : "[Guild] Cancelled active life-skill projects.", new Color(255, 185, 130));
            }
            else if (sub == "build")
            {
                string what = args.Length >= 2 ? args[1].Trim().ToLowerInvariant() : "auto";
                string who = args.Length >= 3 ? args[2] : "";
                bool ok = false;
                if (GuildArchitectSystem.Instance != null)
                {
                    if (what == "hellbridge" || what == "hell" || what == "wof")
                        ok = GuildArchitectSystem.Instance.QueueBuildHellbridge(me, who, 1400);
                    else if (what == "arena" || what == "boss")
                        ok = GuildArchitectSystem.Instance.QueueBuildArena(me, who);
                    else if (what == "auto" || what == "next")
                        ok = GuildArchitectSystem.Instance.TryStartNextAutoBuild(me);
                    else
                        ok = GuildArchitectSystem.Instance.QueueBuildTown(me, what, who, 3, true);
                }
                Main.NewText(ok ? ("[Architect] Queued build: " + GuildArchitectSystem.Instance.ActiveProjectSummary) : "[Architect] Could not start build (no safe site or missing materials).", new Color(165, 235, 255));
            }
            else if (sub == "fish")
            {
                string biome = args.Length >= 2 ? args[1].Trim() : "Jungle";
                string who = args.Length >= 3 ? args[2] : "Eugeo";
                bool ok = GuildFishingSystem.Instance != null && GuildFishingSystem.Instance.AssignFishing(me, who, biome, 6, true);
                Main.NewText(ok ? ("[Fishing] Dispatched " + who + " to fish " + biome + " pond!") : ("[Fishing] Could not find a valid >=75-tile pond in " + biome + "."), new Color(135, 225, 255));
            }
            else if (sub == "shimmer" || sub == "aether")
            {
                if (GuildShimmerSystem.Instance != null)
                {
                    if (GuildWorldData.Instance != null && !GuildWorldData.Instance.AetherScouted)
                    {
                        bool ok = GuildShimmerSystem.Instance.QueueScoutShimmer(args.Length >= 2 ? args[1] : "Argo");
                        Main.NewText(ok ? "[Shimmer] Dispatched scout to locate & mark the Aether pool!" : "[Shimmer] Still scanning world for Aether pool — try again in a second!", new Color(210, 165, 255));
                    }
                    else
                    {
                        int n = GuildShimmerSystem.Instance.RunShimmerUpgradePass(me, true);
                        Main.NewText("[Shimmer] Aether at " + GuildShimmerSystem.Instance.GetCompassString() + " (" + n + " Kirito-first shimmer upgrades completed).", new Color(210, 165, 255));
                    }
                }
            }
            else if (sub == "speed")
            {
                if (args.Length >= 2 && int.TryParse(args[1], out int spd))
                {
                    int clamped = Math.Clamp(spd, 8, 80);
                    FastBrainRoamAndRally.LiveSpeedOverride = clamped;
                    if (GuildAIConfig.Instance != null)
                        GuildAIConfig.Instance.ExpeditionSpeed = clamped;
                    Main.NewText("[Guild] World travel speed set to " + clamped + " tiles/sec (LifeSkill transit: " + (int)(clamped * 1.4f) + " tiles/sec)!", new Color(135, 235, 255));
                }
                else
                {
                    int cur = FastBrainRoamAndRally.LiveSpeedOverride > 0 ? FastBrainRoamAndRally.LiveSpeedOverride : (GuildAIConfig.Instance != null ? GuildAIConfig.Instance.ExpeditionSpeed : 30);
                    Main.NewText("[Guild] Current travel speed: " + cur + " tiles/sec. Usage: /guild speed <8-80>", new Color(135, 235, 255));
                }
            }
            else if (sub == "sell")
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                {
                    Main.NewText("[Economy] No Magic Storage Heart found.", new Color(255, 140, 140));
                }
                else if (args.Length >= 2 && (args[1].Equals("preview", StringComparison.OrdinalIgnoreCase) || args[1].Equals("list", StringComparison.OrdinalIgnoreCase)))
                {
                    var preview = GuildEconomySystem.Instance != null ? GuildEconomySystem.Instance.GetSellPreview(me, heart, 10) : new List<ItemValuationResult>();
                    if (preview.Count == 0)
                    {
                        Main.NewText("[Economy] Storage is clean — 0 obsolete or excess items queued to sell!", new Color(160, 240, 180));
                    }
                    else
                    {
                        long totalEst = 0L;
                        Main.NewText("=== Deterministic Sell Preview (Stage: " + CalamityProgressionDB.GetCurrentStage() + ") ===", new Color(255, 225, 120));
                        for (int i = 0; i < preview.Count; i++)
                        {
                            ItemValuationResult v = preview[i];
                            long payout = v.UnitSellCopper * v.SellCount;
                            totalEst += payout;
                            Main.NewText("  " + v.SellCount + "x " + v.ItemName + " [W=" + v.KeepWeight + ", " + v.Reason + "] -> +" + ReforgeManager.FormatCopper(payout), new Color(215, 235, 255));
                        }
                        Main.NewText("Total estimated payout: +" + ReforgeManager.FormatCopper(totalEst) + " (type /guild sell to execute now)", new Color(145, 245, 175));
                    }
                }
                else
                {
                    int sold = GuildEconomySystem.Instance != null ? GuildEconomySystem.Instance.RunAutoSellDuplicates(me, heart, true) : 0;
                    if (sold == 0)
                        Main.NewText("[Economy] Storage is already clean — nothing obsolete/excess to sell!", new Color(160, 240, 180));
                }
            }
            else if (sub == "storage")
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                {
                    Main.NewText("[Storage] No Magic Storage Heart found in world.", new Color(255, 150, 120));
                    return;
                }
                var cap = MagicStorageBridge.GetStorageCapacity(heart);
                Main.NewText("[Storage] Capacity: " + cap.UsedSlots + "/" + cap.TotalCapacity + " slots (" + cap.FillPercent.ToString("0.0") + "% across " + cap.UnitCount + " units, " + cap.UpgradeableUnitCount + " upgradeable).", new Color(155, 235, 255));
                long res = (GuildAIConfig.Instance != null ? GuildAIConfig.Instance.GoldReserveForKirito : 25) * 10000L;
                if (MagicStorageBridge.TryUpgradeLowestStorageUnitInPlace(heart, me, res, out string sum, out int missId))
                    Main.NewText("[Storage] Upgraded Storage Unit in-place -> " + sum + "!", new Color(145, 245, 175));
                else if (missId > 0)
                    Main.NewText("[Storage] Next tier needs materials for " + Lang.GetItemNameValue(missId) + ".", new Color(255, 210, 130));
            }
            else if (sub == "follow" || sub == "escort")
            {
                int n = FastBrainRoamAndRally.Instance != null ? FastBrainRoamAndRally.Instance.SetAllFollowing(me) : 0;
                Main.NewText("[Guild] Recalled " + n + " guildmates to combat-follow Kirito!", new Color(135, 225, 255));
            }
            else if (sub == "nav" || sub == "path" || sub == "dijkstra")
            {
                var members = CompanionBridge.GetAllActiveMembers(me);
                bool useDijk = GuildAIConfig.Instance != null && GuildAIConfig.Instance.EnableDijkstraTraversal && !GuildAIConfig.Instance.AllowLegacyGhostTraversal;
                Main.NewText("[Nav] Traversal Mode: " + (useDijk ? "HPA*/Dijkstra (Real Physics)" : "Fast Ghost + Real Pylon Hops (Zero-Stuck)"), new Color(135, 225, 255));
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    NavTelemetrySnapshot t = GuildPathScheduler.GetTelemetry(m.SlotIndex);
                    Main.NewText("  " + m.Name + ": " + t.Status + " | " + t.CurrentAction + " -> (" + t.TargetX + "," + t.TargetY + ") | M:" + t.MacroStepsRemaining + " m:" + t.MicroStepsRemaining + " | stuck:" + t.StuckTier + " pylons:" + t.PylonHops + " mined:" + t.TilesMined + " placed:" + t.AidsPlaced, new Color(195, 235, 255));
                }
            }
            else if (sub == "renovate" || sub == "guildhall" || sub == "base")
            {
                bool a = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueUpgradedSpawnArena(me, "Alice");
                bool b = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildSaoGuildHall(me, "Asuna");
                Main.NewText("[Architect] Base Overhaul queued! Spawn Arena=" + (a ? "Queued" : "Busy/Done") + ", SAO Guild Hall=" + (b ? "Queued" : "Busy/Done") + " (Magic Storage 12-tile shield active!).", new Color(165, 235, 195));
            }
            else if (sub == "demolish" || sub == "cleanboxes")
            {
                bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueDemolishStarterBoxes(me, "Asuna");
                Main.NewText("[Architect] Safe Starter Box Demolition: " + (ok ? "Queued (12-tile Magic Storage & Chest shield active!)" : "Skipped (busy or nothing to clear)."), new Color(165, 235, 195));
            }
            else if (sub == "sky" || sub == "skyhouse")
            {
                bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildSkyHouse(me, "");
                Main.NewText("[Architect] Floating Sky Sanctuary: " + (ok ? "Queued!" : "Skipped (busy or already built)."), new Color(165, 235, 195));
            }
            else if (sub == "junglearena")
            {
                bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildJungleArena(me, "");
                Main.NewText("[Architect] Underground Jungle Boss Arena: " + (ok ? "Queued!" : "Skipped (busy or already built)."), new Color(165, 235, 195));
            }
            else if (sub == "hellevator")
            {
                bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildBaseHellevator(me, "");
                Main.NewText("[Architect] Base Hellevator: " + (ok ? "Queued!" : "Skipped (busy or already built)."), new Color(165, 235, 195));
            }
            else if (sub == "photo" || sub == "snap" || sub == "album")
            {
                string cap = args.Length >= 2 ? string.Join(" ", args, 1, args.Length - 1) : "";
                bool ok = GuildPhotographerSystem.Instance != null && GuildPhotographerSystem.Instance.SnapAroundPlayerOrSpectated(me, cap);
                Main.NewText(ok ? "[Photo] Snapping high-res album shot -> CalamityGuildBridge\\Album\\..." : "[Photo] Camera busy, try again in a second!", new Color(255, 215, 245));
            }
            else if (sub == "trophyhall" || sub == "museum" || sub == "relics")
            {
                bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildTrophyHall(me, "");
                if (!ok && GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.TrophyHallBuilt)
                {
                    int m = GuildBaseRenovator.Instance.CurateTrophyHallFromStorage(me);
                    Main.NewText("[Museum] Grand Trophy Hall already built — mounted " + m + " new Boss Relics/Trophies from Magic Storage!", new Color(255, 225, 140));
                }
                else
                {
                    Main.NewText("[Museum] Grand Boss Relic & Trophy Hall: " + (ok ? "Queued!" : "Builders busy — will auto-queue next!"), new Color(165, 235, 195));
                }
            }
            else if (sub == "shimmertown" || sub == "aethertown")
            {
                bool ok = GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.QueueBuildShimmerCavernTown(me, "");
                Main.NewText("[Architect] Aether Shimmer Cavern Pylon Town: " + (ok ? "Queued right beside the Shimmer Pool!" : "Skipped (Aether not found or builders busy)."), new Color(175, 220, 255));
            }
            else if (sub == "greenhouse")
            {
                bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildHerbGreenhouse(me, "");
                Main.NewText("[Architect] Glass Herb Greenhouse: " + (ok ? "Queued!" : "Skipped (busy or already built)."), new Color(165, 235, 195));
            }
            else if (sub == "tp" || sub == "warp" || sub == "wormhole")
            {
                if (args.Length < 2)
                {
                    Main.NewText("Usage: /guild tp <name> — or Right-click any top portrait / Left-click on Map (M)!", new Color(135, 225, 255));
                    return;
                }
                GuildMember match = FindMemberByQuery(me, string.Join(" ", args, 1, args.Length - 1));
                if (match == null || match.Body == null)
                    Main.NewText("[Guild] No active guildmate matching '" + args[1] + "'.", new Color(255, 140, 140));
                else
                    GuildMapLayer.TryWormholeToCompanion(me, match.Body);
            }
            else if (sub == "class")
            {
                if (args.Length < 3 || !GuildWorldData.TryParseClass(args[args.Length - 1], out GuildClass newCls))
                {
                    Main.NewText("Usage: /guild class <name> <melee|ranger|mage|rogue|summoner>", new Color(135, 225, 255));
                    return;
                }
                string nameQuery = string.Join(" ", args, 1, args.Length - 2);
                GuildMember match = FindMemberByQuery(me, nameQuery);
                if (match == null)
                {
                    Main.NewText("[Guild] No active guildmate matching '" + nameQuery + "'.", new Color(255, 140, 140));
                    return;
                }
                GuildWorldData.Instance?.SetClass(match, newCls);
                CompanionBridge.ApplyClassCombatStyle(match, newCls);
                int upg = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunAutoGearSingle(match) : 0;
                Main.NewText("[Guild] " + match.Name + " is now a " + newCls + " (" + upg + " upgrades equipped from Magic Storage)!", new Color(255, 220, 120));
            }
            else if (sub == "rename")
            {
                if (args.Length < 3)
                {
                    Main.NewText("Usage: /guild rename <currentName> <newName>", new Color(135, 225, 255));
                    return;
                }
                GuildMember match = FindMemberByQuery(me, args[1]);
                if (match == null)
                {
                    Main.NewText("[Guild] No active guildmate matching '" + args[1] + "'.", new Color(255, 140, 140));
                    return;
                }
                string oldName = match.Name;
                string newName = string.Join(" ", args, 2, args.Length - 2);
                if (CompanionBridge.RenameMember(match, newName))
                    Main.NewText("[Guild] Renamed " + oldName + " -> " + match.Name + "!", new Color(145, 245, 175));
            }
            else if (sub == "rally" || sub == "recall")
            {
                FastBrainRoamAndRally.Instance?.RallySquadToOwner(me, false);
            }
            else if (sub == "gear")
            {
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunAutoGearAll(me) : 0;
                Main.NewText("[Guild] Magic Storage gear/smelt/crystal pass complete (" + n + " upgrades equipped).", new Color(255, 220, 120));
            }
            else if (sub == "deposit" || sub == "bag" || sub == "bags" || sub == "dump")
            {
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunDepositAllBags(me) : 0;
                Main.NewText("[Guild] Deposited & sorted " + n + " stacks from all 6 guildmates into Magic Storage!", new Color(195, 175, 255));
            }
            else if (sub == "reforge" || sub == "goblin")
            {
                if (!NPC.savedGoblin)
                {
                    Main.NewText("[Guild] Rescue the Goblin Tinkerer underground first before auto-reforging!", new Color(255, 165, 120));
                    return;
                }
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunReforgeAll(me) : 0;
                Main.NewText("[Guild] Goblin Tinkerer reforge pass complete (" + n + " pieces improved)!", new Color(255, 195, 95));
            }
            else if (sub == "think")
            {
                Main.NewText("[Guild] Consulting Slow Brain...", new Color(135, 225, 255));
                SlowBrainDirector.Instance?.TriggerSlowBrainCycle(me, "Kirito asked the SAO guild for a live plan update.", false);
            }
            else if (sub == "shops" || sub == "shop" || sub == "vendors")
            {
                TownShopSnapshot snap = TownShopBridge.GetSnapshot(me, true);
                Main.NewText("=== Live Town NPC Shops (" + snap.Vendors.Count + " vendors · " + snap.CheapestByItem.Count + " buyable items) ===", new Color(135, 225, 255));
                GuildStage st = CalamityProgressionDB.GetCurrentStage();
                GuildStage maxSt = (GuildStage)Math.Min((int)GuildStage.Endgame, (int)st + 1);
                int shownVendors = 0;
                foreach (AliveVendorInfo v in snap.Vendors)
                {
                    var picks = new List<string>();
                    foreach (ShopOffer o in v.Offers)
                    {
                        if (CalamityProgressionDB.TryGetGlobalTierInfo(o.ItemType, out TieredItem ti) && ti.MinStage <= maxSt)
                            picks.Add(Lang.GetItemNameValue(o.ItemType) + " (" + ReforgeManager.FormatCopper(o.CopperPrice) + ")");
                        else if (picks.Count < 4 && MagicStorageBridge.TryFindHighestStageUsage(o.ItemType, maxSt, out string usedFor, out _))
                            picks.Add(Lang.GetItemNameValue(o.ItemType) + "->" + usedFor + " (" + ReforgeManager.FormatCopper(o.CopperPrice) + ")");
                        if (picks.Count >= 4) break;
                    }
                    if (picks.Count > 0)
                    {
                        Main.NewText("- " + v.NpcName + " (x" + v.PriceMult.ToString("0.00") + "): " + string.Join(", ", picks), new Color(230, 240, 255));
                        if (++shownVendors >= 8) break;
                    }
                }
            }
            else if (sub == "dps" || sub == "parse" || sub == "meters")
            {
                RaidDpsTracker.PrintParseToChat(RaidDpsTracker.LastParse);
            }
            else if (sub == "stats")
            {
                SlowBrainDirector.Instance?.PrintStatsToChat(me);
            }
            else if (sub == "rescan")
            {
                WorldBiomeLocator.ForceRescan();
                Main.NewText("[Guild] Re-scanned all biomes across the entire world map!", new Color(135, 225, 255));
            }
            else
            {
                SlowBrainDirector.Instance?.PrintStatusToChat(me);
            }
        }
    }
}
