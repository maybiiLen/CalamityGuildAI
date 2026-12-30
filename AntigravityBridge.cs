using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    public class AntigravityBridge : ModSystem
    {
        public static AntigravityBridge Instance { get; private set; }

        private static readonly Color BridgeChatColor = new Color(110, 245, 255);
        private static readonly Color BridgeSpeakerColor = new Color(175, 240, 255);

        private string bridgeDir;
        private string statePath;
        private string ordersPath;
        private string lastOrderMarkerPath;

        private int exportTick;
        private int pollTick;
        private volatile bool exportInFlight;
        private DateTime lastExportUtc = DateTime.MinValue;
        private double lastMeasuredTps = 60.0;
        private DateTime lastOrdersWriteUtc = DateTime.MinValue;
        private string lastAppliedOrderId = "";
        private int antigravityOverrideTicks;
        public string CurrentPriorityNote { get; private set; } = "";
        public bool IsAntigravityOverrideActive => antigravityOverrideTicks > 0;
        public string LastBridgeStatus { get; private set; } = "Bridge v4.0 Ready";

        public override void Load()
        {
            Instance = this;
            try
            {
                bridgeDir = Path.Combine(Main.SavePath, "CalamityGuildBridge");
                Directory.CreateDirectory(bridgeDir);
                statePath = Path.Combine(bridgeDir, "state.json");
                ordersPath = Path.Combine(bridgeDir, "orders.json");
                lastOrderMarkerPath = Path.Combine(bridgeDir, "last_order.txt");
                if (File.Exists(lastOrderMarkerPath))
                    lastAppliedOrderId = File.ReadAllText(lastOrderMarkerPath, Encoding.UTF8).Trim();
            }
            catch { }
        }

        public override void Unload()
        {
            Instance = null;
        }

        public override void OnWorldLoad()
        {
            exportTick = 540;
            pollTick = 0;
            lastOrdersWriteUtc = DateTime.MinValue;
            antigravityOverrideTicks = 0;
        }

        public override void OnWorldUnload()
        {
            exportTick = 0;
            pollTick = 0;
            antigravityOverrideTicks = 0;
        }

        public void RequestImmediateExport()
        {
            exportTick = 590;
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            var cfg = GuildAIConfig.Instance;
            if (cfg != null && !cfg.EnableAntigravityBridge)
                return;

            try
            {
                Player me = Main.LocalPlayer;
                if (me == null || !me.active)
                    return;

                if (antigravityOverrideTicks > 0)
                    antigravityOverrideTicks--;

                if (++pollTick >= 60)
                {
                    pollTick = 0;
                    PollOrders(me, cfg);
                }

                if (++exportTick >= 600)
                {
                    exportTick = 0;
                    ExportStateAsync(me);
                }
            }
            catch { }
        }

        private static GuildMember ResolveMember(List<GuildMember> members, Dictionary<string, GuildMember> byName, string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return null;
            if (byName.TryGetValue(query, out GuildMember exact))
                return exact;
            string q = query.Trim();
            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (string.Equals(m.StableId, q, StringComparison.OrdinalIgnoreCase) ||
                    m.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                    return m;
            }
            return null;
        }

        private void PollOrders(Player owner, GuildAIConfig cfg)
        {
            if (string.IsNullOrEmpty(ordersPath) || !File.Exists(ordersPath))
                return;

            try
            {
                DateTime writeUtc = File.GetLastWriteTimeUtc(ordersPath);
                if (writeUtc <= lastOrdersWriteUtc)
                    return;
                lastOrdersWriteUtc = writeUtc;

                string raw = File.ReadAllText(ordersPath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw))
                    return;

                using (JsonDocument doc = JsonDocument.Parse(raw))
                {
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                        return;

                    string orderId = root.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : writeUtc.Ticks.ToString();

                    if (string.IsNullOrWhiteSpace(orderId) || string.Equals(orderId, lastAppliedOrderId, StringComparison.Ordinal))
                        return;

                    lastAppliedOrderId = orderId;
                    try { File.WriteAllText(lastOrderMarkerPath, orderId, Encoding.UTF8); } catch { }

                    var members = CompanionBridge.GetAllActiveMembers(owner);
                    var byName = new Dictionary<string, GuildMember>(StringComparer.OrdinalIgnoreCase);
                    foreach (GuildMember m in members)
                        byName[m.Name] = m;

                    bool touchedAssignments = false;
                    int holdMinutes = 8;
                    if (root.TryGetProperty("holdMinutes", out JsonElement hmEl) && hmEl.ValueKind == JsonValueKind.Number)
                        holdMinutes = Math.Clamp(hmEl.GetInt32(), 2, 30);

                    // 0. v4.0 Live Renames (e.g. fixing "Asuna ddddd" -> "Asuna", "Bew" -> "Leafa", "Petra" -> "Argo")
                    if (root.TryGetProperty("renames", out JsonElement renArr) && renArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement el in renArr.EnumerateArray())
                        {
                            string from = el.TryGetProperty("from", out JsonElement fEl) ? fEl.GetString() : (el.TryGetProperty("stableId", out JsonElement sEl) ? sEl.GetString() : null);
                            string to = el.TryGetProperty("to", out JsonElement tEl) ? tEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to))
                            {
                                GuildMember target = ResolveMember(members, byName, from);
                                if (target != null && CompanionBridge.RenameMember(target, to))
                                {
                                    byName[target.Name] = target;
                                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, "rename", "completed", "Renamed -> " + target.Name);
                                }
                            }
                        }
                    }

                    // 1. Optional class overrides
                    if (root.TryGetProperty("classes", out JsonElement clsArr) && clsArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement el in clsArr.EnumerateArray())
                        {
                            string nm = el.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                            string cs = el.TryGetProperty("class", out JsonElement cEl) ? cEl.GetString() : null;
                            GuildMember m = ResolveMember(members, byName, nm);
                            if (m != null && !string.IsNullOrWhiteSpace(cs) && GuildWorldData.TryParseClass(cs, out GuildClass parsed))
                            {
                                GuildWorldData.Instance?.SetClass(m, parsed);
                                CompanionBridge.ApplyClassCombatStyle(m, parsed);
                            }
                        }
                    }

                    // 2. Biome / goal assignments
                    if (root.TryGetProperty("assignments", out JsonElement assignArr) && assignArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement el in assignArr.EnumerateArray())
                        {
                            string nm = el.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                            string gl = el.TryGetProperty("goal", out JsonElement gEl) ? gEl.GetString() : null;
                            GuildMember m = ResolveMember(members, byName, nm);
                            if (m != null && !string.IsNullOrWhiteSpace(gl))
                            {
                                GuildGoalDef def = CalamityProgressionDB.GetGoalById(gl);
                                if (def != null)
                                {
                                    SlowBrainDirector.Instance?.AssignDirectGoal(m, def.Id);
                                    touchedAssignments = true;
                                }
                            }
                        }
                    }

                    // 2B. v4.0 Rich Living World Directives Queue!
                    if (root.TryGetProperty("directives", out JsonElement dirArr) && dirArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement dir in dirArr.EnumerateArray())
                        {
                            if (ExecuteDirective(owner, orderId, dir, members, byName, cfg))
                                touchedAssignments = true;
                        }
                    }

                    // 3. Priority note
                    if (root.TryGetProperty("priorityNote", out JsonElement pnEl) && pnEl.ValueKind == JsonValueKind.String)
                        CurrentPriorityNote = (pnEl.GetString() ?? "").Trim();

                    // 4. Direct command action
                    if (root.TryGetProperty("action", out JsonElement actEl) && actEl.ValueKind == JsonValueKind.String)
                    {
                        string act = (actEl.GetString() ?? "").Trim().ToLowerInvariant();
                        ExecuteBridgeAction(owner, act);
                    }

                    // 5. Chat lines
                    if (root.TryGetProperty("chat", out JsonElement chatEl) && (cfg == null || cfg.ShowGuildChatUpdates))
                    {
                        if (chatEl.ValueKind == JsonValueKind.String)
                        {
                            string line = (chatEl.GetString() ?? "").Trim();
                            if (!string.IsNullOrEmpty(line))
                                Main.NewText("[Antigravity] " + line, BridgeChatColor);
                        }
                        else if (chatEl.ValueKind == JsonValueKind.Array)
                        {
                            int shown = 0;
                            foreach (JsonElement lnEl in chatEl.EnumerateArray())
                            {
                                if (lnEl.ValueKind != JsonValueKind.String) continue;
                                string line = (lnEl.GetString() ?? "").Trim();
                                if (string.IsNullOrEmpty(line)) continue;
                                if (line.Length > 170) line = line.Substring(0, 167) + "...";
                                Color col = shown == 0 ? BridgeChatColor : BridgeSpeakerColor;
                                Main.NewText(line, col);
                                if (++shown >= 4) break;
                            }
                        }
                    }

                    if (touchedAssignments)
                        antigravityOverrideTicks = holdMinutes * 3600;

                    LastBridgeStatus = "Antigravity LIVE v4.0 (order " + orderId + ")";
                    RequestImmediateExport();
                }
            }
            catch { }
        }

        private static bool ExecuteDirective(Player owner, string orderId, JsonElement dir, List<GuildMember> members, Dictionary<string, GuildMember> byName, GuildAIConfig cfg)
        {
            if (dir.ValueKind != JsonValueKind.Object)
                return false;
            string type = dir.TryGetProperty("type", out JsonElement tEl) ? (tEl.GetString() ?? "").Trim().ToLowerInvariant() : "";
            string assignee = dir.TryGetProperty("assignee", out JsonElement aEl) ? (aEl.GetString() ?? "").Trim() : "";
            if (string.IsNullOrEmpty(type))
                return false;

            try
            {
                if (type == "build_town")
                {
                    string biome = dir.TryGetProperty("biome", out JsonElement bEl) ? (bEl.GetString() ?? "Cavern") : "Cavern";
                    int rooms = dir.TryGetProperty("houses", out JsonElement hEl) && hEl.ValueKind == JsonValueKind.Number ? hEl.GetInt32() : 3;
                    bool pylon = !dir.TryGetProperty("placePylon", out JsonElement pEl) || pEl.ValueKind != JsonValueKind.False;
                    bool ok = GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.QueueBuildTown(owner, biome, assignee, rooms, pylon);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Build " + biome + " town (" + rooms + " rooms)");
                    return ok;
                }
                if (type == "move_npcs")
                {
                    string biome = dir.TryGetProperty("biome", out JsonElement bEl) ? (bEl.GetString() ?? "") : "";
                    var npcs = new List<string>();
                    if (dir.TryGetProperty("npcs", out JsonElement nArr) && nArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement ne in nArr.EnumerateArray())
                            if (ne.ValueKind == JsonValueKind.String) npcs.Add(ne.GetString());
                    }
                    int moved = GuildArchitectSystem.Instance != null ? GuildArchitectSystem.Instance.RelocateHappyNpcsToTown(owner, biome, npcs.Count > 0 ? npcs : null) : 0;
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, moved > 0 ? "completed" : "noop", "Moved " + moved + " NPCs to " + biome);
                    return moved > 0;
                }
                if (type == "place_pylon")
                {
                    string biome = dir.TryGetProperty("biome", out JsonElement bEl) ? (bEl.GetString() ?? "") : "";
                    bool ok = GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.TryInstallTownPylon(owner, biome);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "completed" : "failed", "Install " + biome + " Pylon");
                    return ok;
                }
                if (type == "build_hellbridge")
                {
                    int len = dir.TryGetProperty("lengthTiles", out JsonElement lEl) && lEl.ValueKind == JsonValueKind.Number ? lEl.GetInt32() : 1400;
                    bool ok = GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.QueueBuildHellbridge(owner, assignee, len);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Hellbridge " + len + " tiles");
                    return ok;
                }
                if (type == "build_arena")
                {
                    bool ok = (GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueUpgradedSpawnArena(owner, assignee))
                              || (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.QueueBuildArena(owner, assignee));
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Upgraded 220-tile 4-tier Spawn Boss Arena");
                    return ok;
                }
                if (type == "renovate_base" || type == "guild_hall")
                {
                    bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildSaoGuildHall(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "SAO Guild Hall");
                    return ok;
                }
                if (type == "demolish_boxes")
                {
                    bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueDemolishStarterBoxes(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Safe Starter Box Demolition");
                    return ok;
                }
                if (type == "build_hellevator")
                {
                    bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildBaseHellevator(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Base-to-Hell Hellevator");
                    return ok;
                }
                if (type == "build_greenhouse")
                {
                    bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildHerbGreenhouse(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Glass Herb Greenhouse");
                    return ok;
                }
                if (type == "build_skyhouse")
                {
                    bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildSkyHouse(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Floating Sky Sanctuary");
                    return ok;
                }
                if (type == "build_jungle_arena")
                {
                    bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildJungleArena(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Underground Jungle Boss Arena");
                    return ok;
                }
                if (type == "build_trophy_hall")
                {
                    bool ok = GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.QueueBuildTrophyHall(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Boss Relic & Trophy Hall");
                    return ok;
                }
                if (type == "build_mega_castle")
                {
                    bool ok = GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.QueueImperialCastle(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Aincrad Imperial Castle (144x62)");
                    return ok;
                }
                if (type == "build_colosseum")
                {
                    bool ok = GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.QueueRomanColosseumArena(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Imperial Roman Colosseum Boss Arena (184x54)");
                    return ok;
                }
                if (type == "build_observatory")
                {
                    bool ok = GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.QueueCelestialObservatory(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Celestial Astronomy Observatory (92x66)");
                    return ok;
                }
                if (type == "build_conservatory")
                {
                    bool ok = GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.QueueCrystalConservatory(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Crystal Botanical Conservatory (104x36)");
                    return ok;
                }
                if (type == "build_tree_hotel")
                {
                    bool ok = GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.QueueYggdrasilTreeHotel(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Yggdrasil World-Tree House Hotel (112x86)");
                    return ok;
                }
                if (type == "repair_castle_entry")
                {
                    bool ok = GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.QueueRepairCastleTerrainBlend(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Imperial Castle Terrain-Blended Entryways");
                    return ok;
                }
                if (type == "polish_observatory")
                {
                    bool ok = GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.QueueObservatoryPolishAndSkyRail(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Observatory Bright Lighting & 45-Deg Sky-Rail Express");
                    return ok;
                }
                if (type == "clean_legacy_boxes")
                {
                    bool ok = GuildMegaBuilder.Instance != null && GuildMegaBuilder.Instance.QueueCleanOutOfPlaceBoxes(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Retiring Out-of-Place Legacy Boxes");
                    return ok;
                }
                if (type == "build_ocean_capital")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueOceanHarborCapital(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Aincrad Coastal Harbor & Lighthouse");
                    return ok;
                }
                if (type == "build_jungle_capital")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueJungleCanopyCapital(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Aincrad Emerald Canopy Palace");
                    return ok;
                }
                if (type == "build_snow_capital")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueSnowFrostspireCapital(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Aincrad Frostspire Alpine Citadel");
                    return ok;
                }
                if (type == "build_desert_capital")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueDesertOasisCapital(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Aincrad Sunstone Oasis Palace");
                    return ok;
                }
                if (type == "build_shimmer_sanctuary")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueShimmerCrystalSanctuary(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Grand Aether Shimmer Crystal Sanctuary");
                    return ok;
                }
                if (type == "build_mushroom_capital")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueMushroomSanctuary(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Luminous Mycelium Grotto Village");
                    return ok;
                }
                if (type == "build_hidden_grotto")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueHiddenGrottoVillage(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Hidden Waterfall Fishing Grotto & Surface Gazebo");
                    return ok;
                }
                if (type == "build_skull_hellevator")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueSkullHellevatorEntrance(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Giant Carved Stone Skull Hellevator Entrance");
                    return ok;
                }
                if (type == "upgrade_hellbridge")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueGothicHellbridgeUpgrade(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Gothic Arched Hellbridge Upgrade");
                    return ok;
                }
                if (type == "build_sakura_pagoda")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueSakuraPagodaBridge(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Sakura Blossom Tree, Crimson Pagoda & Twin-Arched Bridge");
                    return ok;
                }
                if (type == "build_royal_highway")
                {
                    bool ok = GuildBiomeCapitals.Instance != null && GuildBiomeCapitals.Instance.QueueImperialRoyalHighway(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Imperial Paved Royal Highway");
                    return ok;
                }
                if (type == "build_shimmer_town")
                {
                    bool ok = GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.QueueBuildShimmerCavernTown(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Aether Shimmer Cavern Pylon Town");
                    return ok;
                }
                if (type == "take_photo")
                {
                    string cap = dir.TryGetProperty("caption", out JsonElement cEl) ? (cEl.GetString() ?? "") : "";
                    bool ok = GuildPhotographerSystem.Instance != null && GuildPhotographerSystem.Instance.SnapAroundPlayerOrSpectated(owner, cap);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "completed" : "busy", "Album Photo: " + cap);
                    return ok;
                }
                if (type == "scout_shimmer")
                {
                    bool ok = GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.QueueScoutShimmer(assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", "Scout Aether pool");
                    return ok;
                }
                if (type == "shimmer_upgrade")
                {
                    int n = GuildShimmerSystem.Instance != null ? GuildShimmerSystem.Instance.RunShimmerUpgradePass(owner, true) : 0;
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, n > 0 ? "completed" : "noop", "Shimmered " + n + " permanent upgrades");
                    return n > 0;
                }
                if (type == "shimmer_item")
                {
                    string inp = dir.TryGetProperty("inputItem", out JsonElement iEl) ? (iEl.GetString() ?? "") : "";
                    int cnt = dir.TryGetProperty("count", out JsonElement cEl) && cEl.ValueKind == JsonValueKind.Number ? cEl.GetInt32() : 1;
                    bool ok = GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.QueueShimmerItem(inp, cnt);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "completed" : "failed", "Shimmer " + cnt + "x " + inp);
                    return ok;
                }
                if (type == "fish_biome")
                {
                    string biome = dir.TryGetProperty("biome", out JsonElement bEl) ? (bEl.GetString() ?? "Jungle") : "Jungle";
                    int mins = dir.TryGetProperty("durationMinutes", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.Number ? dEl.GetInt32() : 6;
                    bool brew = !dir.TryGetProperty("autoBrew", out JsonElement abEl) || abEl.ValueKind != JsonValueKind.False;
                    bool ok = GuildFishingSystem.Instance != null && GuildFishingSystem.Instance.AssignFishing(owner, assignee, biome, mins, brew);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "failed", assignee + " fishing " + biome);
                    return ok;
                }
                if (type == "upgrade_storage")
                {
                    TileEntity heart = MagicStorageBridge.FindStorageHeart();
                    long res = (cfg != null ? cfg.GoldReserveForKirito : 25) * 10000L;
                    string sum = "";
                    bool ok = heart != null && MagicStorageBridge.TryUpgradeLowestStorageUnitInPlace(heart, owner, res, out sum, out _);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "completed" : "noop", ok ? sum : "No upgradeable unit/mats");
                    return ok;
                }
                if (type == "farm_boss")
                {
                    string boss = dir.TryGetProperty("boss", out JsonElement bEl) ? (bEl.GetString() ?? "") : "";
                    bool ok = GuildEconomySystem.Instance != null && GuildEconomySystem.Instance.ScheduleFarmBoss(owner, assignee, boss);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "scheduled" : "skipped", "Farm boss " + boss);
                    return ok;
                }
                if (type == "set_hobby")
                {
                    string hobby = dir.TryGetProperty("hobby", out JsonElement hEl) ? (hEl.GetString() ?? "") : "";
                    GuildMember m = ResolveMember(members, byName, assignee);
                    if (m != null && !string.IsNullOrWhiteSpace(hobby))
                    {
                        MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                        if (rec != null) rec.HobbyId = hobby;
                        GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, "completed", m.Name + " hobby -> " + hobby);
                        return true;
                    }
                    return false;
                }
                if (type == "companion_chat")
                {
                    string speaker = dir.TryGetProperty("speaker", out JsonElement sEl) ? (sEl.GetString() ?? "Guild") : "Guild";
                    string text = dir.TryGetProperty("text", out JsonElement txtEl) ? (txtEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(text) && (cfg == null || cfg.ShowGuildChatUpdates))
                        Main.NewText(speaker + ": " + text, BridgeSpeakerColor);
                    return true;
                }
                if (type == "rescue_npcs")
                {
                    bool ok = GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.ForceStartRescueScan(owner, assignee);
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, ok ? "queued" : "noop", "Dedicated NPC Rescue Scan");
                    return ok;
                }
                if (type == "all_hands_build")
                {
                    GuildFishingSystem.Instance?.CancelFishing(null);
                    int n = GuildArchitectSystem.Instance != null ? GuildArchitectSystem.Instance.AssignIdleHelpersToActiveProjects(owner) : 0;
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, "completed", "All-Hands Build Crew (" + n + " helpers assigned)");
                    return true;
                }
                if (type == "cancel_project")
                {
                    GuildLifeSkillController.Instance?.CancelAllProjects();
                    GuildEconomySystem.Instance?.CancelPendingFarm();
                    GuildLifeSkillController.Instance?.RecordOrderResult(orderId, type, "completed", "Cancelled active projects");
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static void ExecuteBridgeAction(Player owner, string act)
        {
            if (string.IsNullOrEmpty(act))
                return;

            if (act == "auto" || act == "explore" || act == "roam")
            {
                int n = FastBrainRoamAndRally.Instance != null ? FastBrainRoamAndRally.Instance.SetAllExploring(owner) : 0;
                Main.NewText("[Antigravity] Auto Mode ON — unleashed " + n + " guildmates across the Living World!", BridgeChatColor);
            }
            else if (act == "follow")
            {
                int n = FastBrainRoamAndRally.Instance != null ? FastBrainRoamAndRally.Instance.SetAllFollowing(owner) : 0;
                Main.NewText("[Antigravity] Recalled " + n + " guildmates to follow " + owner.name + "!", BridgeChatColor);
            }
            else if (act == "rally")
            {
                FastBrainRoamAndRally.Instance?.RallySquadToOwner(owner, false);
            }
            else if (act == "gear")
            {
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunAutoGearAll(owner) : 0;
                Main.NewText("[Antigravity] Guild gear pass complete (" + n + " upgrades equipped).", BridgeChatColor);
            }
            else if (act == "deposit")
            {
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunDepositAllBags(owner) : 0;
                Main.NewText("[Antigravity] Offloaded " + n + " stacks from guild bags into Magic Storage.", BridgeChatColor);
            }
            else if (act == "reforge")
            {
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunReforgeAll(owner) : 0;
                Main.NewText("[Antigravity] Goblin Tinkerer reforging pass complete (" + n + " pieces improved).", BridgeChatColor);
            }
            else if (act == "sao")
            {
                string summary = SaoPresetManager.ApplyFullSaoPreset(owner, false);
                Main.NewText("[Antigravity] 10-Player SAO Preset applied: " + summary, BridgeChatColor);
            }
            else if (act == "autofarm_off" || act == "autofarm_pause")
            {
                if (GuildWorldData.Instance != null)
                    GuildWorldData.Instance.AutoFarmEnabled = false;
                GuildEconomySystem.Instance?.CancelPendingFarm();
                Main.NewText("[Antigravity] AutoFarm Boss summons PAUSED.", BridgeChatColor);
            }
            else if (act == "autofarm_on")
            {
                if (GuildWorldData.Instance != null)
                    GuildWorldData.Instance.AutoFarmEnabled = true;
                Main.NewText("[Antigravity] AutoFarm Boss summons ENABLED.", BridgeChatColor);
            }
        }

        private void ExportStateAsync(Player owner)
        {
            if (exportInFlight || string.IsNullOrEmpty(statePath))
                return;

            try
            {
                GuildStage stage = CalamityProgressionDB.GetCurrentStage();
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                var counts = heart != null ? MagicStorageBridge.GetUnfavoritedItemCounts(heart) : new Dictionary<int, int>();
                long totalCopper = heart != null ? MagicStorageBridge.GetTotalUnfavoritedCopper(heart) : 0L;
                var msCap = heart != null ? MagicStorageBridge.GetStorageCapacity(heart) : new MagicStorageBridge.StorageCapacityInfo();

                var members = CompanionBridge.GetAllActiveMembers(owner);
                var memberDtos = new List<object>();

                foreach (GuildMember m in members)
                {
                    GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
                    Item h = CompanionBridge.GetArmor(m, 0);
                    Item b = CompanionBridge.GetArmor(m, 1);
                    Item l = CompanionBridge.GetArmor(m, 2);
                    Item w = CompanionBridge.GetPrimaryWeapon(m);
                    Item w2 = CompanionBridge.GetSecondaryWeapon(m);
                    Item mn = CompanionBridge.GetMinionStaff(m);
                    Item pet = CompanionBridge.GetMiscEquip(m, 0);
                    Item lpet = CompanionBridge.GetMiscEquip(m, 1);
                    Item mnt = CompanionBridge.GetMiscEquip(m, 3);
                    Item hook = CompanionBridge.GetMiscEquip(m, 4);

                    var accs = CompanionBridge.GetUnlockedAccessories(m, out _);
                    var accNames = new List<string>();
                    foreach (Item a in accs)
                        if (a != null && !a.IsAir) accNames.Add(FormatItemWithPrefix(a));

                    int distFt = m.Body != null ? (int)(Vector2.Distance(owner.Center, m.Body.Center) / 8f) : 0;
                    bool atBiome = FastBrainRoamAndRally.Instance != null && FastBrainRoamAndRally.Instance.IsMemberAtBiome(m.SlotIndex);
                    string gid = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.GetGoalId(m) : "";
                    string gName = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.GetGoalDisplayName(m.StableId, m.Name) : "";
                    MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);

                    memberDtos.Add(new
                    {
                        name = m.Name,
                        stableId = m.StableId,
                        slotIndex = m.SlotIndex,
                        isTerramate = m.IsTerramate,
                        guildClass = cls.ToString(),
                        archetype = rec != null ? rec.Archetype.ToString() : "Balanced",
                        reforgeStyle = rec != null ? rec.ReforgeStyle.ToString() : "Balanced",
                        hobby = rec != null ? (rec.HobbyId ?? "") : "",
                        goalId = gid,
                        goalName = gName,
                        atBiome = atBiome,
                        distFeet = distFt,
                        tileX = m.Body != null ? (int)(m.Body.Center.X / 16f) : 0,
                        tileY = m.Body != null ? (int)(m.Body.Center.Y / 16f) : 0,
                        hp = m.Body != null ? m.Body.statLife : 0,
                        maxHp = m.Body != null ? m.Body.statLifeMax2 : 0,
                        mana = m.Body != null ? m.Body.statMana : 0,
                        maxMana = m.Body != null ? m.Body.statManaMax2 : 0,
                        dead = m.Body == null || m.Body.dead,
                        helmet = FormatItemWithPrefix(h),
                        chest = FormatItemWithPrefix(b),
                        legs = FormatItemWithPrefix(l),
                        weapon = FormatItemWithPrefix(w),
                        secondaryWeapon = FormatItemWithPrefix(w2),
                        minion = FormatItemWithPrefix(mn),
                        pickPower = CompanionBridge.GetPickaxePower(m),
                        accessories = accNames,
                        pet = FormatItemWithPrefix(pet),
                        lightPet = FormatItemWithPrefix(lpet),
                        mount = FormatItemWithPrefix(mnt),
                        hook = FormatItemWithPrefix(hook),
                        shimmerUpgrades = GuildShimmerSystem.GetMemberShimmerNames(rec != null ? rec.ShimmerUpgradesMask : (byte)0),
                        matsGathered = rec != null ? rec.MatsGathered : 0,
                        upgrades = rec != null ? rec.GearUpgrades : 0,
                        crafted = rec != null ? rec.ItemsCrafted : 0,
                        fishCaught = rec != null ? rec.FishCaught : 0,
                        cratesCaught = rec != null ? rec.CratesCaught : 0,
                        tilesBuilt = rec != null ? rec.TilesBuilt : 0,
                        nav = BuildMemberNavDto(m.SlotIndex)
                    });
                }

                var storageHighlights = new Dictionary<string, int>();
                if (counts.Count > 0)
                {
                    var keyList = new List<KeyValuePair<int, int>>(counts);
                    keyList.Sort((a, b) => b.Value.CompareTo(a.Value));
                    int added = 0;
                    foreach (var kv in keyList)
                    {
                        if (kv.Key <= 0 || kv.Value <= 0) continue;
                        string nm = Lang.GetItemNameValue(kv.Key);
                        if (string.IsNullOrWhiteSpace(nm)) continue;
                        if (kv.Key == ItemID.LifeCrystal || kv.Key == ItemID.ManaCrystal || kv.Key == ItemID.FallenStar ||
                            kv.Key == ItemID.LifeFruit || kv.Key == ItemID.DemonHeart || added < 30)
                        {
                            storageHighlights[nm] = kv.Value;
                            added++;
                        }
                    }
                }

                var parse = RaidDpsTracker.LastParse;
                object lastParseDto = null;
                if (parse != null && parse.Rows.Count > 0)
                {
                    var rowDtos = new List<object>();
                    foreach (RaidParseRow r in parse.Rows)
                        rowDtos.Add(new { name = r.Name, classTag = r.ClassTag, damage = r.Damage, percent = Math.Round(r.Percent, 1), dps = r.Dps });
                    lastParseDto = new { bossName = parse.BossName, victory = parse.Victory, durationSeconds = parse.DurationSeconds, totalDamage = parse.TotalDamage, rows = rowDtos };
                }

                TownShopSnapshot shopSnap = TownShopBridge.GetSnapshot(owner);
                object aliveTownShopsDto = BuildTownShopsDto(shopSnap, stage);
                int goldReserveCfg = GuildAIConfig.Instance != null ? GuildAIConfig.Instance.GoldReserveForKirito : 25;

                // v4.0 World Intelligence (Aether, Pylons, Built Towns, Housing, Active Projects)
                var pylonsActive = new List<string>();
                var pylonsMissing = new List<string>();
                var pylonCheckList = new KeyValuePair<string, TeleportPylonType>[]
                {
                    new KeyValuePair<string, TeleportPylonType>("Forest", TeleportPylonType.SurfacePurity),
                    new KeyValuePair<string, TeleportPylonType>("Cavern", TeleportPylonType.Underground),
                    new KeyValuePair<string, TeleportPylonType>("Snow", TeleportPylonType.Snow),
                    new KeyValuePair<string, TeleportPylonType>("Jungle", TeleportPylonType.Jungle),
                    new KeyValuePair<string, TeleportPylonType>("Desert", TeleportPylonType.Desert),
                    new KeyValuePair<string, TeleportPylonType>("Ocean", TeleportPylonType.Beach),
                    new KeyValuePair<string, TeleportPylonType>("Mushroom", TeleportPylonType.GlowingMushroom),
                    new KeyValuePair<string, TeleportPylonType>("Hallow", TeleportPylonType.Hallow)
                };
                for (int pi = 0; pi < pylonCheckList.Length; pi++)
                {
                    bool hasP = Main.PylonSystem != null && Main.PylonSystem.HasPylonOfType(pylonCheckList[pi].Value);
                    if (hasP) pylonsActive.Add(pylonCheckList[pi].Key);
                    else pylonsMissing.Add(pylonCheckList[pi].Key);
                }

                var homelessNpcs = new List<string>();
                for (int ni = 0; ni < Main.maxNPCs; ni++)
                {
                    NPC n = Main.npc[ni];
                    if (n != null && n.active && n.townNPC && !NPCID.Sets.IsTownPet[n.type] && n.homeless)
                        homelessNpcs.Add(Lang.GetNPCNameValue(n.type));
                }

                var builtTownDtos = new List<object>();
                var wd = GuildWorldData.Instance;
                if (wd != null)
                {
                    for (int ti = 0; ti < wd.BuiltTowns.Count; ti++)
                    {
                        BuiltTownRecord t = wd.BuiltTowns[ti];
                        builtTownDtos.Add(new
                        {
                            biome = t.BiomeKey,
                            tileX = t.OriginX,
                            tileY = t.OriginY,
                            completed = t.Completed,
                            pylonPlaced = t.PylonPlaced,
                            npcCount = t.AssignedNpcTypes.Count
                        });
                    }
                }

                DateTime nowUtc = DateTime.UtcNow;
                if (lastExportUtc != DateTime.MinValue)
                {
                    double dtSec = (nowUtc - lastExportUtc).TotalSeconds;
                    if (dtSec > 0.5 && dtSec < 120.0)
                        lastMeasuredTps = Math.Round(Math.Clamp(600.0 / dtSec, 1.0, 60.0), 1);
                }
                lastExportUtc = nowUtc;

                var graphPylonList = new List<object>();
                WorldMacroGraph wmg = WorldMacroGraph.Instance;
                if (wmg != null && wmg.ActivePylons != null)
                {
                    int pc = Math.Min(wmg.ActivePylonCount, wmg.ActivePylons.Length);
                    for (int pi2 = 0; pi2 < pc; pi2++)
                    {
                        if (wmg.ActivePylons[pi2].Valid)
                            graphPylonList.Add(new { x = wmg.ActivePylons[pi2].TileX, y = wmg.ActivePylons[pi2].TileY, type = wmg.ActivePylons[pi2].PylonTypeInt });
                    }
                }

                var payload = new
                {
                    schemaVersion = 5,
                    timestampUtc = nowUtc.ToString("o"),
                    modVersion = (Mod != null && Mod.Version != null) ? Mod.Version.ToString() : "4.0.0",
                    perf = new
                    {
                        tpsEst = lastMeasuredTps,
                        navMs = GuildPathScheduler.AvgNavMsPerTick,
                        execMs = GuildPathScheduler.AvgExecMsPerTick,
                        macroMs = GuildPathScheduler.AvgMacroMsPerTick,
                        microMs = GuildPathScheduler.AvgMicroMsPerTick,
                        graphPylons = graphPylonList.Count,
                        pylonCoords = graphPylonList
                    },
                    worldName = Main.worldName,
                    stage = stage.ToString(),
                    stageSummary = CalamityProgressionDB.GetStageSummary(),
                    bossAlive = FastBrainRoamAndRally.IsAnyBossAlive(),
                    autoModeActive = wd != null && wd.SquadExploreActive,
                    autoFarmEnabled = wd == null || wd.AutoFarmEnabled,
                    farmBossPending = GuildEconomySystem.Instance != null && GuildEconomySystem.Instance.IsFarmBossPending,
                    lastKilledBoss = GuildBossTracker.LastKilledBossName ?? "",
                    bossKills = wd != null ? wd.BossKills : 0,
                    goblinSaved = NPC.savedGoblin,
                    hardmode = Main.hardMode,
                    expert = Main.expertMode,
                    master = Main.masterMode,
                    priorityNote = CurrentPriorityNote,
                    lastAppliedOrderId = lastAppliedOrderId,
                    worldSize = new
                    {
                        maxTilesX = Main.maxTilesX,
                        maxTilesY = Main.maxTilesY,
                        worldSurface = (int)Main.worldSurface,
                        rockLayer = (int)Main.rockLayer,
                        dungeonSide = Main.dungeonX < Main.maxTilesX / 2 ? "West" : "East",
                        sulphurousSide = WorldBiomeLocator.SulphurousSideDetected ? (WorldBiomeLocator.SulphurousSideIsEast ? "East" : "West") : "Unknown"
                    },
                    worldIntel = new
                    {
                        aether = new
                        {
                            found = wd != null && wd.AetherFound,
                            scouted = wd != null && wd.AetherScouted,
                            tileX = wd != null ? wd.AetherX : 0,
                            tileY = wd != null ? wd.AetherY : 0,
                            compass = GuildShimmerSystem.Instance != null ? GuildShimmerSystem.Instance.GetCompassString() : ""
                        },
                        housing = new
                        {
                            totalTownNpcs = shopSnap != null ? shopSnap.AllAliveTownNpcNames.Count : 0,
                            homelessNpcs = homelessNpcs,
                            pylonsActive = pylonsActive,
                            pylonsMissing = pylonsMissing
                        },
                        builtTowns = builtTownDtos,
                        hellbridgeDone = wd != null && wd.HellbridgeDone,
                        arenaBuilt = wd != null && wd.ArenaBuilt,
                        npcScout = GuildNpcRescueSystem.Instance != null ? GuildNpcRescueSystem.Instance.GetTelemetryDto() : null,
                        activeProjects = GuildLifeSkillController.Instance != null ? GuildLifeSkillController.Instance.GetActiveProjectsDto() : new List<object>(),
                        recentOrderResults = GuildLifeSkillController.Instance != null ? GuildLifeSkillController.Instance.GetRecentOrderResultsDto() : new List<object>()
                    },
                    lastBossParse = lastParseDto,
                    kirito = new
                    {
                        name = owner.name,
                        hp = owner.statLife,
                        maxHp = owner.statLifeMax2,
                        mana = owner.statMana,
                        maxMana = owner.statManaMax2,
                        dead = owner.dead,
                        tileX = (int)(owner.Center.X / 16f),
                        tileY = (int)(owner.Center.Y / 16f),
                        helmet = FormatItemWithPrefix(owner.armor.Length > 0 ? owner.armor[0] : null),
                        chest = FormatItemWithPrefix(owner.armor.Length > 1 ? owner.armor[1] : null),
                        legs = FormatItemWithPrefix(owner.armor.Length > 2 ? owner.armor[2] : null),
                        heldItem = FormatItemWithPrefix(owner.HeldItem),
                        shimmerUsed = new
                        {
                            aegisCrystal = owner.usedAegisCrystal,
                            arcaneCrystal = owner.usedArcaneCrystal,
                            aegisFruit = owner.usedAegisFruit,
                            ambrosia = owner.usedAmbrosia,
                            gummyWorm = owner.usedGummyWorm,
                            galaxyPearl = owner.usedGalaxyPearl,
                            peddlersSatchel = NPC.peddlersSatchelWasUsed
                        }
                    },
                    magicStorage = new
                    {
                        connected = heart != null,
                        unfavoritedGold = Math.Round(totalCopper / 10000.0, 2),
                        goldReserve = goldReserveCfg,
                        usedSlots = msCap.UsedSlots,
                        totalCapacity = msCap.TotalCapacity,
                        fillPercent = msCap.FillPercent,
                        unitCount = msCap.UnitCount,
                        upgradeableUnits = msCap.UpgradeableUnitCount,
                        lowestTier = msCap.LowestTierName,
                        highlights = storageHighlights
                    },
                    aliveTownShops = aliveTownShopsDto,
                    members = memberDtos
                };

                exportInFlight = true;
                string outPath = statePath;
                Task.Run(() =>
                {
                    try
                    {
                        string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                        string tmp = outPath + ".tmp";
                        File.WriteAllText(tmp, json, Encoding.UTF8);
                        File.Move(tmp, outPath, true);
                    }
                    catch { }
                    finally
                    {
                        exportInFlight = false;
                    }
                });
            }
            catch
            {
                exportInFlight = false;
            }
        }

        private static object BuildMemberNavDto(int slotIndex)
        {
            NavTelemetrySnapshot t = GuildPathScheduler.GetTelemetry(slotIndex);
            return new
            {
                status = t.Status.ToString(),
                action = t.CurrentAction.ToString(),
                targetX = t.TargetX,
                targetY = t.TargetY,
                macroRem = t.MacroStepsRemaining,
                microRem = t.MicroStepsRemaining,
                stuckTier = t.StuckTier,
                pylonHops = t.PylonHops,
                recalls = t.MirrorRecalls,
                tilesMined = t.TilesMined,
                aidsPlaced = t.AidsPlaced
            };
        }

        private static string FormatItemWithPrefix(Item it)
        {
            if (it == null || it.IsAir)
                return "None";
            return it.AffixName();
        }

        private static readonly HashSet<int> KeyStationTiles = new HashSet<int>
        {
            TileID.TinkerersWorkbench, TileID.CrystalBall, TileID.ImbuingStation, TileID.Autohammer,
            TileID.Blendomatic, TileID.HeavyWorkBench, TileID.SteampunkBoiler, TileID.MythrilAnvil,
            TileID.AdamantiteForge, TileID.BewitchingTable, TileID.SharpeningStation, TileID.AmmoBox
        };

        private static readonly HashSet<int> KeyStackableIngredients = new HashSet<int>
        {
            ItemID.IllegalGunParts, ItemID.SpellTome, ItemID.DarkShard, ItemID.LightShard,
            ItemID.SoulofLight, ItemID.SoulofNight, ItemID.SoulofFlight, ItemID.LifeCrystal, ItemID.LifeFruit
        };

        private sealed class NotableOfferRow
        {
            public int Priority;
            public int Score;
            public long Copper;
            public object Dto;
        }

        private static object BuildTownShopsDto(TownShopSnapshot snap, GuildStage stage)
        {
            if (snap == null)
                return new { npcCount = 0, allAliveNpcs = new List<string>(), vendors = new List<object>() };

            GuildStage maxStage = (GuildStage)Math.Min((int)GuildStage.Endgame, (int)stage + 1);
            var vendorDtos = new List<object>();
            int globalCount = 0;

            for (int v = 0; v < snap.Vendors.Count && globalCount < 60; v++)
            {
                AliveVendorInfo vend = snap.Vendors[v];
                var rows = new List<NotableOfferRow>();

                for (int i = 0; i < vend.Offers.Count; i++)
                {
                    ShopOffer off = vend.Offers[i];
                    if (off.ItemType <= 0 || !ContentSamples.ItemsByType.TryGetValue(off.ItemType, out Item sample) || sample == null)
                        continue;

                    string nm = Lang.GetItemNameValue(off.ItemType);
                    if (string.IsNullOrWhiteSpace(nm))
                        continue;

                    double gold = Math.Round(off.CopperPrice / 10000.0, 2);

                    if (CalamityProgressionDB.TryGetGlobalTierInfo(off.ItemType, out TieredItem ti) && ti.MinStage <= maxStage)
                    {
                        rows.Add(new NotableOfferRow { Priority = 3, Score = ti.Score, Copper = off.CopperPrice, Dto = new { item = nm, gold = gold, kind = "gear" } });
                        continue;
                    }

                    if (sample.createTile >= 0 && KeyStationTiles.Contains(sample.createTile))
                    {
                        rows.Add(new NotableOfferRow { Priority = 2, Score = 100, Copper = off.CopperPrice, Dto = new { item = nm, gold = gold, kind = "station" } });
                        continue;
                    }

                    bool nonJunk = sample.accessory || sample.damage > 0 || KeyStackableIngredients.Contains(off.ItemType);
                    if (nonJunk && MagicStorageBridge.TryFindHighestStageUsage(off.ItemType, maxStage, out string usedFor, out int targetScore))
                    {
                        rows.Add(new NotableOfferRow { Priority = 1, Score = targetScore, Copper = off.CopperPrice, Dto = new { item = nm, gold = gold, kind = "ingredient", usedFor = usedFor } });
                    }
                }

                if (rows.Count == 0)
                    continue;

                rows.Sort((a, b) =>
                {
                    if (a.Priority != b.Priority) return b.Priority.CompareTo(a.Priority);
                    if (a.Score != b.Score) return b.Score.CompareTo(a.Score);
                    return a.Copper.CompareTo(b.Copper);
                });

                var notable = new List<object>();
                int cap = Math.Min(12, Math.Min(rows.Count, 60 - globalCount));
                for (int r = 0; r < cap; r++)
                {
                    notable.Add(rows[r].Dto);
                    globalCount++;
                }

                vendorDtos.Add(new
                {
                    npc = vend.NpcName,
                    priceMult = vend.PriceMult,
                    notable = notable
                });
            }

            return new
            {
                npcCount = snap.AllAliveTownNpcNames.Count,
                allAliveNpcs = snap.AllAliveTownNpcNames,
                vendors = vendorDtos
            };
        }
    }
}
