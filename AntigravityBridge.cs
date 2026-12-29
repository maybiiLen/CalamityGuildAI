using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI5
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
        private DateTime lastOrdersWriteUtc = DateTime.MinValue;
        private string lastAppliedOrderId = "";
        private int antigravityOverrideTicks;
        public string CurrentPriorityNote { get; private set; } = "";
        public bool IsAntigravityOverrideActive => antigravityOverrideTicks > 0;
        public string LastBridgeStatus { get; private set; } = "Bridge Ready";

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
            exportTick = 540; // Export shortly after world entry (~1s)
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

                    // 1. Optional class overrides
                    if (root.TryGetProperty("classes", out JsonElement clsArr) && clsArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement el in clsArr.EnumerateArray())
                        {
                            string nm = el.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                            string cs = el.TryGetProperty("class", out JsonElement cEl) ? cEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(nm) && !string.IsNullOrWhiteSpace(cs) &&
                                byName.TryGetValue(nm, out GuildMember m) &&
                                GuildWorldData.TryParseClass(cs, out GuildClass parsed))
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
                            if (!string.IsNullOrWhiteSpace(nm) && !string.IsNullOrWhiteSpace(gl) && byName.TryGetValue(nm, out GuildMember m))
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

                    // 3. Priority note (shown in /guild status and fed into local Ollama context)
                    if (root.TryGetProperty("priorityNote", out JsonElement pnEl) && pnEl.ValueKind == JsonValueKind.String)
                    {
                        CurrentPriorityNote = (pnEl.GetString() ?? "").Trim();
                    }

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
                        antigravityOverrideTicks = 18000; // Hold Antigravity's custom biome plan for 5 mins

                    LastBridgeStatus = "Antigravity LIVE (order " + orderId + ")";
                    RequestImmediateExport();
                }
            }
            catch { }
        }

        private static void ExecuteBridgeAction(Player owner, string act)
        {
            if (string.IsNullOrEmpty(act))
                return;

            if (act == "explore" || act == "roam")
            {
                int n = FastBrainRoamAndRally.Instance != null ? FastBrainRoamAndRally.Instance.SetAllExploring(owner) : 0;
                Main.NewText("[Antigravity] Unleashed " + n + " guildmates on Whole-World Expeditions!", BridgeChatColor);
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
                Main.NewText("[Antigravity] SAO Preset applied: " + summary, BridgeChatColor);
            }
        }

        private void ExportStateAsync(Player owner)
        {
            if (exportInFlight || string.IsNullOrEmpty(statePath))
                return;

            try
            {
                // Snapshot all game state safely on the Main Thread first!
                GuildStage stage = CalamityProgressionDB.GetCurrentStage();
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                var counts = heart != null ? MagicStorageBridge.GetUnfavoritedItemCounts(heart) : new Dictionary<int, int>();
                long totalCopper = heart != null ? MagicStorageBridge.GetTotalUnfavoritedCopper(heart) : 0L;

                var members = CompanionBridge.GetAllActiveMembers(owner);
                var memberDtos = new List<object>();

                foreach (GuildMember m in members)
                {
                    GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
                    Item h = CompanionBridge.GetArmor(m, 0);
                    Item b = CompanionBridge.GetArmor(m, 1);
                    Item l = CompanionBridge.GetArmor(m, 2);
                    Item w = CompanionBridge.GetPrimaryWeapon(m);
                    Item mn = CompanionBridge.GetMinionStaff(m);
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
                        isTerramate = m.IsTerramate,
                        guildClass = cls.ToString(),
                        goalId = gid,
                        goalName = gName,
                        atBiome = atBiome,
                        distFeet = distFt,
                        hp = m.Body != null ? m.Body.statLife : 0,
                        maxHp = m.Body != null ? m.Body.statLifeMax2 : 0,
                        mana = m.Body != null ? m.Body.statMana : 0,
                        maxMana = m.Body != null ? m.Body.statManaMax2 : 0,
                        dead = m.Body == null || m.Body.dead,
                        helmet = FormatItemWithPrefix(h),
                        chest = FormatItemWithPrefix(b),
                        legs = FormatItemWithPrefix(l),
                        weapon = FormatItemWithPrefix(w),
                        minion = FormatItemWithPrefix(mn),
                        pickPower = CompanionBridge.GetPickaxePower(m),
                        accessories = accNames,
                        matsGathered = rec != null ? rec.MatsGathered : 0,
                        upgrades = rec != null ? rec.GearUpgrades : 0,
                        crafted = rec != null ? rec.ItemsCrafted : 0
                    });
                }

                // Summarize key storage materials (crystals, stars, coins, top stack mats)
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

                var payload = new
                {
                    timestampUtc = DateTime.UtcNow.ToString("o"),
                    modVersion = "3.2.0",
                    worldName = Main.worldName,
                    stage = stage.ToString(),
                    stageSummary = CalamityProgressionDB.GetStageSummary(),
                    bossAlive = FastBrainRoamAndRally.IsAnyBossAlive(),
                    lastKilledBoss = GuildBossTracker.LastKilledBossName ?? "",
                    bossKills = GuildWorldData.Instance != null ? GuildWorldData.Instance.BossKills : 0,
                    goblinSaved = NPC.savedGoblin,
                    hardmode = Main.hardMode,
                    expert = Main.expertMode,
                    master = Main.masterMode,
                    priorityNote = CurrentPriorityNote,
                    lastAppliedOrderId = lastAppliedOrderId,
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
                        heldItem = FormatItemWithPrefix(owner.HeldItem)
                    },
                    magicStorage = new
                    {
                        connected = heart != null,
                        unfavoritedGold = Math.Round(totalCopper / 10000.0, 2),
                        highlights = storageHighlights
                    },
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

        private static string FormatItemWithPrefix(Item it)
        {
            if (it == null || it.IsAir)
                return "None";
            return it.AffixName();
        }
    }
}
