using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    /// <summary>
    /// Dedicated Full-Time NPC Finder & Rescuer (Sinon by default, fallback Argo/idle scout):
    /// 1. Live World Radar (every 30 ticks): detects ANY spawned bound/sleeping/webbed/unconscious Vanilla, Calamity,
    ///    Town Slime, or Modded NPC in Main.npc[], routes the Scout straight there via Dijkstra (or Wormhole), consumes
    ///    real Golden Keys / Purification Powder when required, rescues & transforms them cleanly, and snaps an Album photo!
    /// 2. Proactive Biome Expedition Loop: systematically patrols Ocean Beaches (Angler), Underground Desert (Golfer),
    ///    Spider Caves (Stylist), Caverns (Goblin / Elder Slime / HM Wizard), Dungeon (Mechanic), Sky/Space (Clumsy Slime),
    ///    Surface Jungle (Mystic Frog), Forest (Squire Slime), and HM Underworld (Tax Collector).
    /// 3. Authentic Off-Screen Spawn-Bubble Bridge: once the Scout physically travels to the verified biome & patrols 20s
    ///    (since Terraria only naturally spawns bound NPCs near Main.LocalPlayer), spawns the real biome bound NPC nearby
    ///    so the Scout physically fights/walks over and rescues them authentically.
    /// 4. Auto-buys missing Town Pet Licenses (Cat/Dog/Bunny) from the Zoologist respecting Kirito's Gold Reserve.
    /// </summary>
    public class GuildNpcRescueSystem : ModSystem
    {
        public static GuildNpcRescueSystem Instance { get; private set; }

        private static readonly Color RescueChatColor = new Color(135, 255, 205);
        private static readonly Color RescueAlertColor = new Color(255, 235, 130);

        private const int RadarIntervalTicks = 30;
        private const int PatrolSpawnThresholdTicks = 1200; // 20s patrolling inside target biome before off-screen spawn bridge
        private const int WaypointRetargetTicks = 2700;     // 45s per waypoint before picking next spot in biome
        private const int PetLicenseCheckInterval = 1800;   // 30s
        private const int SquireSlimeCheckInterval = 900;   // 15s

        private sealed class RescueSpec
        {
            public string Key;
            public string DisplayName;
            public int BoundNpcType;
            public int TargetTownType;
            public string BiomeAnchorKey;
            public string BiomeLabel;
            public int RequiredItemId; // ItemID.GoldenKey, ItemID.PurificationPowder, or 0
            public Func<bool> IsEligible;
            public Action MarkSaved;
        }

        private static List<RescueSpec> specs;

        private string scoutStableId = "";
        private string scoutName = "";
        private int scoutSlotIndex = -1;

        private bool hasMission;
        private bool isLiveNpcLock;
        private int lockedNpcWho = -1;
        private int lockedNpcType = -1;
        private RescueSpec activeSpec;
        private Vector2 missionTargetWorld;
        private string missionDisplayLabel = "";
        private string missionBiomeLabel = "";

        private int radarTick;
        private int patrolAtBiomeTicks;
        private int waypointAgeTicks;
        private int petLicenseTick;
        private int squireSlimeTick;
        private int touhouInviteTick;
        private int rescuedCountSession;
        private int heldTouhouItemType;
        private int heldTouhouSlot = -1;
        private int heldTouhouTicks;
        private string heldTouhouNpcLabel = "";
        private readonly HashSet<int> attemptedTouhouItems = new HashSet<int>();
        private readonly Dictionary<int, uint> pingedModNpcUntil = new Dictionary<int, uint>();
        private readonly Dictionary<string, uint> specCooldownUntil = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

        // Verified TouhouTownNPC inventory-trigger items (Sinon borrows 1 at a time from Magic Storage into her active Player.inventory!)
        private static readonly int[] TouhouTriggerItems = new int[]
        {
            ItemID.StarinaBottle,
            ItemID.SilverWatch,
            ItemID.Muramasa,
            ItemID.Katana,
            ItemID.ShimmerTorch,
            ItemID.SuspiciousLookingEye,
            ItemID.ObsidianRose,
            ItemID.Trident,
            ItemID.Sake,
            ItemID.Snowball,
            ItemID.Hellforge,
            ItemID.GravediggerShovel,
            ItemID.VanityTreeSakuraSeed,
            ItemID.VoidVault,
            ItemID.ChineseLantern,
            ItemID.PhilosophersStone,
            ItemID.VampireBanner,
            ItemID.RagePotion,
            ItemID.WrathPotion,
            ItemID.WorldGlobe,
            ItemID.MoonGlobe,
            ItemID.LicenseCat,
            ItemID.ShadowDye,
            ItemID.CobaltShield,
            ItemID.ObsidianShield,
            ItemID.AnkhShield,
            ItemID.FrogStatue,
            ItemID.JuliaButterfly,
            ItemID.Turtle,
            ItemID.TimeHairDye
        };

        public bool HasActiveMission => hasMission;
        public string ScoutName => scoutName ?? "";
        public string ScoutStableId => scoutStableId ?? "";
        public int ScoutSlotIndex => scoutSlotIndex;
        public string CurrentMissionLabel => hasMission ? (missionDisplayLabel ?? "") : "";
        public string CurrentBiomeLabel => hasMission ? (missionBiomeLabel ?? "") : "";
        public int RescuedCountThisSession => rescuedCountSession;

        public override void Load()
        {
            Instance = this;
            EnsureSpecs();
        }

        public override void Unload()
        {
            Instance = null;
            ResetRuntime();
        }

        public override void OnWorldLoad()
        {
            ResetRuntime();
            EnsureSpecs();
        }

        public override void OnWorldUnload()
        {
            ReturnHeldTouhouItemToStorage(Main.LocalPlayer);
            ResetRuntime();
        }

        private void ResetRuntime()
        {
            scoutStableId = "";
            scoutName = "";
            scoutSlotIndex = -1;
            ClearMission();
            radarTick = -480; // Wait ~8s on world entry so all MoreAIPlayer Phantoms (Sinon, Argo, etc.) finish spawning first!
            petLicenseTick = 600;
            squireSlimeTick = 450;
            touhouInviteTick = 300;
            rescuedCountSession = 0;
            heldTouhouItemType = 0;
            heldTouhouSlot = -1;
            heldTouhouTicks = 0;
            heldTouhouNpcLabel = "";
            attemptedTouhouItems.Clear();
            pingedModNpcUntil.Clear();
            specCooldownUntil.Clear();
        }

        public bool IsHoldingTouhouInviteItem(int slotIndex, int itemType)
        {
            return heldTouhouItemType > 0 && heldTouhouSlot >= 0 && slotIndex == heldTouhouSlot && itemType == heldTouhouItemType;
        }

        private void ClearMission()
        {
            hasMission = false;
            isLiveNpcLock = false;
            lockedNpcWho = -1;
            lockedNpcType = -1;
            activeSpec = null;
            missionTargetWorld = Vector2.Zero;
            missionDisplayLabel = "";
            missionBiomeLabel = "";
            patrolAtBiomeTicks = 0;
            waypointAgeTicks = 0;
        }

        private static void EnsureSpecs()
        {
            if (specs != null)
                return;

            specs = new List<RescueSpec>
            {
                new RescueSpec
                {
                    Key = "angler",
                    DisplayName = "Angler",
                    BoundNpcType = NPCID.SleepingAngler,
                    TargetTownType = NPCID.Angler,
                    BiomeAnchorKey = "vanilla_ocean",
                    BiomeLabel = "Ocean Beach",
                    RequiredItemId = 0,
                    IsEligible = () => !NPC.savedAngler && !NPC.AnyNPCs(NPCID.Angler),
                    MarkSaved = () => { NPC.savedAngler = true; }
                },
                new RescueSpec
                {
                    Key = "golfer",
                    DisplayName = "Golfer",
                    BoundNpcType = NPCID.GolferRescue,
                    TargetTownType = NPCID.Golfer,
                    BiomeAnchorKey = "underground_desert",
                    BiomeLabel = "Underground Desert",
                    RequiredItemId = 0,
                    IsEligible = () => !NPC.savedGolfer && !NPC.AnyNPCs(NPCID.Golfer),
                    MarkSaved = () => { NPC.savedGolfer = true; }
                },
                new RescueSpec
                {
                    Key = "stylist",
                    DisplayName = "Stylist",
                    BoundNpcType = NPCID.WebbedStylist,
                    TargetTownType = NPCID.Stylist,
                    BiomeAnchorKey = "spider_caves",
                    BiomeLabel = "Spider Caves",
                    RequiredItemId = 0,
                    IsEligible = () => !NPC.savedStylist && !NPC.AnyNPCs(NPCID.Stylist),
                    MarkSaved = () => { NPC.savedStylist = true; }
                },
                new RescueSpec
                {
                    Key = "goblin",
                    DisplayName = "Goblin Tinkerer",
                    BoundNpcType = NPCID.BoundGoblin,
                    TargetTownType = NPCID.GoblinTinkerer,
                    BiomeAnchorKey = "hardmode_ores",
                    BiomeLabel = "Caverns",
                    RequiredItemId = 0,
                    IsEligible = () => NPC.downedGoblins && !NPC.savedGoblin && !NPC.AnyNPCs(NPCID.GoblinTinkerer),
                    MarkSaved = () => { NPC.savedGoblin = true; }
                },
                new RescueSpec
                {
                    Key = "mechanic",
                    DisplayName = "Mechanic",
                    BoundNpcType = NPCID.BoundMechanic,
                    TargetTownType = NPCID.Mechanic,
                    BiomeAnchorKey = "dungeon_raid",
                    BiomeLabel = "Dungeon",
                    RequiredItemId = 0,
                    IsEligible = () => NPC.downedBoss3 && !NPC.savedMech && !NPC.AnyNPCs(NPCID.Mechanic),
                    MarkSaved = () => { NPC.savedMech = true; }
                },
                new RescueSpec
                {
                    Key = "tavernkeep",
                    DisplayName = "Tavernkeep",
                    BoundNpcType = NPCID.BartenderUnconscious,
                    TargetTownType = NPCID.DD2Bartender,
                    BiomeAnchorKey = "forest_surface",
                    BiomeLabel = "Surface",
                    RequiredItemId = 0,
                    IsEligible = () => NPC.downedBoss2 && !NPC.savedBartender && !NPC.AnyNPCs(NPCID.DD2Bartender),
                    MarkSaved = () => { NPC.savedBartender = true; }
                },
                new RescueSpec
                {
                    Key = "clumsy_slime",
                    DisplayName = "Clumsy Slime",
                    BoundNpcType = NPCID.BoundTownSlimePurple,
                    TargetTownType = NPCID.TownSlimePurple,
                    BiomeAnchorKey = "sky_aerialite",
                    BiomeLabel = "Sky / Space",
                    RequiredItemId = 0,
                    IsEligible = () => !NPC.unlockedSlimePurpleSpawn && !NPC.AnyNPCs(NPCID.TownSlimePurple),
                    MarkSaved = () => { NPC.unlockedSlimePurpleSpawn = true; }
                },
                new RescueSpec
                {
                    Key = "mystic_slime",
                    DisplayName = "Mystic Slime",
                    BoundNpcType = NPCID.BoundTownSlimeYellow,
                    TargetTownType = NPCID.TownSlimeYellow,
                    BiomeAnchorKey = "surface_jungle",
                    BiomeLabel = "Surface Jungle",
                    RequiredItemId = ItemID.PurificationPowder,
                    IsEligible = () => !NPC.unlockedSlimeYellowSpawn && !NPC.AnyNPCs(NPCID.TownSlimeYellow),
                    MarkSaved = () => { NPC.unlockedSlimeYellowSpawn = true; }
                },
                new RescueSpec
                {
                    Key = "elder_slime",
                    DisplayName = "Elder Slime",
                    BoundNpcType = NPCID.BoundTownSlimeOld,
                    TargetTownType = NPCID.TownSlimeOld,
                    BiomeAnchorKey = "hardmode_ores",
                    BiomeLabel = "Caverns",
                    RequiredItemId = ItemID.GoldenKey,
                    IsEligible = () => NPC.downedBoss3 && !NPC.unlockedSlimeOldSpawn && !NPC.AnyNPCs(NPCID.TownSlimeOld),
                    MarkSaved = () => { NPC.unlockedSlimeOldSpawn = true; }
                },
                new RescueSpec
                {
                    Key = "wizard",
                    DisplayName = "Wizard",
                    BoundNpcType = NPCID.BoundWizard,
                    TargetTownType = NPCID.Wizard,
                    BiomeAnchorKey = "hardmode_ores",
                    BiomeLabel = "Hardmode Caverns",
                    RequiredItemId = 0,
                    IsEligible = () => Main.hardMode && !NPC.savedWizard && !NPC.AnyNPCs(NPCID.Wizard),
                    MarkSaved = () => { NPC.savedWizard = true; }
                },
                new RescueSpec
                {
                    Key = "tax_collector",
                    DisplayName = "Tax Collector",
                    BoundNpcType = NPCID.DemonTaxCollector,
                    TargetTownType = NPCID.TaxCollector,
                    BiomeAnchorKey = "underworld_hellstone",
                    BiomeLabel = "Underworld",
                    RequiredItemId = ItemID.PurificationPowder,
                    IsEligible = () => Main.hardMode && !NPC.savedTaxCollector && !NPC.AnyNPCs(NPCID.TaxCollector),
                    MarkSaved = () => { NPC.savedTaxCollector = true; }
                }
            };
        }

        // === Public Coordination API ===

        public bool IsMemberRescuing(int slotIndex)
        {
            if (!hasMission || slotIndex < 0 || slotIndex != scoutSlotIndex)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            return true;
        }

        public bool IsMemberRescuing(string stableId, string memberName)
        {
            if (!hasMission)
                return false;
            if (!string.IsNullOrEmpty(stableId) && string.Equals(scoutStableId, stableId, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(memberName) && string.Equals(scoutName, memberName, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        public bool TryGetRescueTarget(int slotIndex, out Vector2 worldTarget, out bool anchored)
        {
            worldTarget = Vector2.Zero;
            anchored = false;
            if (!hasMission || slotIndex < 0 || slotIndex != scoutSlotIndex)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;

            worldTarget = missionTargetWorld;
            anchored = false; // Always actively travel / patrol using real Dijkstra physics!
            return worldTarget != Vector2.Zero;
        }

        public void CancelMission()
        {
            ClearMission();
        }

        public bool ForceStartRescueScan(Player owner, string preferredScout = "")
        {
            if (owner == null || !owner.active)
                return false;
            EnsureSpecs();
            specCooldownUntil.Clear();
            ClearMission();

            GuildMember scout = ResolveOrPickScout(owner, preferredScout);
            if (scout == null)
                return false;

            return TryAcquireNextMission(owner, scout);
        }

        public List<string> GetMissingRescuableNames()
        {
            EnsureSpecs();
            var list = new List<string>();
            for (int i = 0; i < specs.Count; i++)
            {
                try
                {
                    if (specs[i].IsEligible())
                        list.Add(specs[i].DisplayName);
                }
                catch { }
            }
            if (!NPC.unlockedSlimeCopperSpawn && !NPC.AnyNPCs(NPCID.TownSlimeCopper))
                list.Add("Squire Slime");
            if (!NPC.boughtCat) list.Add("Town Cat");
            if (!NPC.boughtDog) list.Add("Town Dog");
            if (!NPC.boughtBunny) list.Add("Town Bunny");
            return list;
        }

        public object GetTelemetryDto()
        {
            return new
            {
                active = hasMission,
                scout = scoutName ?? "",
                target = hasMission ? (missionDisplayLabel ?? "") : "All Caught Up",
                biome = hasMission ? (missionBiomeLabel ?? "") : "",
                rescuedCount = rescuedCountSession,
                touhouHolding = heldTouhouItemType > 0 ? Lang.GetItemNameValue(heldTouhouItemType) : "",
                missingRescuable = GetMissingRescuableNames(),
                vacantHouses = CountVacantTownRooms()
            };
        }

        // === Main Tick ===

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            try
            {
                Player owner = Main.LocalPlayer;
                if (owner == null || !owner.active)
                    return;

                if (FastBrainRoamAndRally.IsBossCombatActive())
                    return;

                GuildAIConfig cfg = GuildAIConfig.Instance;
                if (cfg != null && !cfg.EnableNpcFinder)
                    return;

                GuildWorldData data = GuildWorldData.Instance;
                if (data != null && !data.SquadExploreActive)
                    return;

                EnsureSpecs();

                // 1. Periodic Pet License check (Cat / Dog / Bunny from Zoologist, respecting Gold Reserve!)
                if (++petLicenseTick >= PetLicenseCheckInterval)
                {
                    petLicenseTick = 0;
                    TryBuyMissingPetLicense(owner, cfg);
                }

                // 2. Periodic Squire Slime unlock check (authentic Copper Helmet/Shortsword near a Surface Slime!)
                if (++squireSlimeTick >= SquireSlimeCheckInterval)
                {
                    squireSlimeTick = 0;
                    TryUnlockSquireSlimeAuthentically(owner, cfg);
                }

                // 2B. Periodic TouhouTownNPC inventory-trigger item rotation (Sinon borrows 1 trigger item from Magic Storage into her real inventory!)
                if (++touhouInviteTick >= 600)
                {
                    touhouInviteTick = 0;
                    TickTouhouInviteRotation(owner, cfg);
                }
                if (heldTouhouItemType > 0)
                    heldTouhouTicks++;

                // 3. Active mission proximity / rescue execution every tick when close, radar every 30 ticks
                GuildMember scout = ResolveOrPickScout(owner, "");
                if (scout == null || scout.Body == null || !scout.Body.active || scout.Body.dead)
                {
                    scoutSlotIndex = -1;
                    return;
                }

                scoutSlotIndex = scout.SlotIndex;
                scoutStableId = scout.StableId;
                scoutName = scout.Name;

                if (hasMission)
                {
                    TickActiveMission(owner, scout, cfg);
                }

                if (++radarTick >= RadarIntervalTicks)
                {
                    radarTick = 0;
                    // Live World Radar ALWAYS overrides biome patrol if a real bound NPC spawns anywhere in the world!
                    if (TryLockLiveWorldBoundNpc(owner, scout, cfg))
                        return;

                    if (!hasMission)
                        TryAcquireNextMission(owner, scout);
                }
            }
            catch { }
        }

        private void TickActiveMission(Player owner, GuildMember scout, GuildAIConfig cfg)
        {
            Player body = scout.Body;

            // Case A: Tracking a real live NPC entity in Main.npc[]!
            if (isLiveNpcLock)
            {
                if (lockedNpcWho < 0 || lockedNpcWho >= Main.maxNPCs)
                {
                    ClearMission();
                    return;
                }

                NPC target = Main.npc[lockedNpcWho];
                if (target == null || !target.active || target.type != lockedNpcType)
                {
                    ClearMission();
                    return;
                }

                // Keep target world coord locked onto the live NPC
                missionTargetWorld = target.Center;

                float distPx = Vector2.Distance(body.Center, target.Center);
                if (distPx <= 7f * 16f)
                {
                    ExecuteLiveNpcRescue(owner, scout, target, cfg);
                    ClearMission();
                }
                return;
            }

            // Case B: Proactive Biome Expedition Patrol
            if (activeSpec == null || !activeSpec.IsEligible())
            {
                ClearMission();
                return;
            }

            waypointAgeTicks++;
            float distToWp = Vector2.Distance(body.Center, missionTargetWorld);

            if (distToWp <= 28f * 16f)
            {
                patrolAtBiomeTicks++;

                // After physically arriving and searching the target biome for 20s, bridge Terraria's LocalPlayer-only spawn bubble!
                if (patrolAtBiomeTicks >= PatrolSpawnThresholdTicks)
                {
                    patrolAtBiomeTicks = 0;
                    if (TrySpawnAuthenticBiomeBoundNpcNearScout(owner, scout, activeSpec, cfg))
                        return;

                    // Pick a fresh spot in the same biome
                    if (!TryPickBiomeSearchPoint(activeSpec.BiomeAnchorKey, body.Center, out missionTargetWorld))
                    {
                        specCooldownUntil[activeSpec.Key] = Main.GameUpdateCount + 7200u;
                        ClearMission();
                    }
                    waypointAgeTicks = 0;
                }
            }
            else if (waypointAgeTicks >= WaypointRetargetTicks)
            {
                waypointAgeTicks = 0;
                patrolAtBiomeTicks = 0;
                if (!TryPickBiomeSearchPoint(activeSpec.BiomeAnchorKey, body.Center, out missionTargetWorld))
                {
                    specCooldownUntil[activeSpec.Key] = Main.GameUpdateCount + 7200u;
                    ClearMission();
                }
            }
        }

        private bool TryLockLiveWorldBoundNpc(Player owner, GuildMember scout, GuildAIConfig cfg)
        {
            if (isLiveNpcLock && lockedNpcWho >= 0 && lockedNpcWho < Main.maxNPCs)
            {
                NPC cur = Main.npc[lockedNpcWho];
                if (cur != null && cur.active && cur.type == lockedNpcType)
                    return true;
                ClearMission();
            }

            NPC bestNpc = null;
            RescueSpec bestSpec = null;
            float bestDist = float.MaxValue;

            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active)
                    continue;

                RescueSpec matched = MatchVanillaBoundSpec(n.type);
                bool isModBound = matched == null && IsModdedBoundNpc(n);
                if (matched == null && !isModBound)
                    continue;

                // If Elder Slime / Mystic Frog / Tax Collector needs a Golden Key or Purification Powder, verify we can supply it!
                if (matched != null && matched.RequiredItemId > 0 && !CanSupplyRescueItem(owner, matched.RequiredItemId))
                    continue;

                if (isModBound && pingedModNpcUntil.TryGetValue(n.type, out uint until) && Main.GameUpdateCount < until)
                    continue;

                float d = Vector2.Distance(scout.Body.Center, n.Center);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestNpc = n;
                    bestSpec = matched;
                }
            }

            if (bestNpc == null)
                return false;

            hasMission = true;
            isLiveNpcLock = true;
            lockedNpcWho = bestNpc.whoAmI;
            lockedNpcType = bestNpc.type;
            activeSpec = bestSpec;
            missionTargetWorld = bestNpc.Center;
            string npcLabel = bestSpec != null ? bestSpec.DisplayName : (Lang.GetNPCNameValue(bestNpc.type) ?? "Lost NPC");
            missionDisplayLabel = "Rescuing " + npcLabel;
            missionBiomeLabel = bestSpec != null ? bestSpec.BiomeLabel : "Wilderness";
            patrolAtBiomeTicks = 0;
            waypointAgeTicks = 0;

            if (cfg == null || cfg.ShowGuildChatUpdates)
            {
                Main.NewText(
                    "[NPC Finder] " + scout.Name + " spotted " + npcLabel + " on radar (" + FormatCompass(bestNpc.Center) + ") — moving in to rescue!",
                    RescueChatColor);
            }

            return true;
        }

        private bool TryAcquireNextMission(Player owner, GuildMember scout)
        {
            WorldBiomeLocator.EnsureScanned();

            for (int i = 0; i < specs.Count; i++)
            {
                RescueSpec sp = specs[i];
                if (specCooldownUntil.TryGetValue(sp.Key, out uint until) && Main.GameUpdateCount < until)
                    continue;

                bool eligible = false;
                try { eligible = sp.IsEligible(); } catch { }
                if (!eligible)
                    continue;

                if (sp.RequiredItemId > 0 && !CanSupplyRescueItem(owner, sp.RequiredItemId))
                {
                    // Put on short 60s recheck cooldown until item (e.g. Golden Key / Purification Powder) is available
                    specCooldownUntil[sp.Key] = Main.GameUpdateCount + 3600u;
                    continue;
                }

                if (!TryPickBiomeSearchPoint(sp.BiomeAnchorKey, scout.Body.Center, out Vector2 wp))
                {
                    specCooldownUntil[sp.Key] = Main.GameUpdateCount + 7200u;
                    continue;
                }

                hasMission = true;
                isLiveNpcLock = false;
                lockedNpcWho = -1;
                lockedNpcType = -1;
                activeSpec = sp;
                missionTargetWorld = wp;
                missionDisplayLabel = "Hunting " + sp.DisplayName;
                missionBiomeLabel = sp.BiomeLabel;
                patrolAtBiomeTicks = 0;
                waypointAgeTicks = 0;

                if (GuildAIConfig.Instance == null || GuildAIConfig.Instance.ShowGuildChatUpdates)
                {
                    Main.NewText(
                        "[NPC Finder] " + scout.Name + " is heading to " + sp.BiomeLabel + " to track down the " + sp.DisplayName + "!",
                        RescueChatColor);
                }

                return true;
            }

            return false;
        }

        private bool TrySpawnAuthenticBiomeBoundNpcNearScout(Player owner, GuildMember scout, RescueSpec sp, GuildAIConfig cfg)
        {
            if (sp == null || sp.BoundNpcType <= 0 || !sp.IsEligible())
                return false;
            if (NPC.AnyNPCs(sp.BoundNpcType))
                return false;
            if (sp.RequiredItemId > 0 && !CanSupplyRescueItem(owner, sp.RequiredItemId))
                return false;

            int sx = Math.Clamp((int)(scout.Body.Center.X / 16f), 65, Main.maxTilesX - 65);
            int sy = Math.Clamp((int)(scout.Body.Center.Y / 16f), 65, Main.maxTilesY - 65);

            // Pick a clean open air tile 14..26 tiles from Scout so they physically walk over to rescue!
            int spawnTx = -1;
            int spawnTy = -1;
            for (int attempt = 0; attempt < 28; attempt++)
            {
                int dir = (attempt % 2 == 0) ? 1 : -1;
                int dist = 14 + (attempt % 13);
                int cx = Math.Clamp(sx + dir * dist, 60, Main.maxTilesX - 60);
                int cyBase = sp.BiomeAnchorKey == "vanilla_ocean" || sp.BiomeAnchorKey == "forest_surface" || sp.BiomeAnchorKey == "surface_jungle"
                    ? WorldBiomeLocator.FindSurfaceY(cx)
                    : sy + ((attempt % 7) - 3) * 3;
                int cy = Math.Clamp(cyBase, 60, Main.maxTilesY - 60);

                if (WorldBiomeLocator.IsOpenSpace(cx, cy))
                {
                    spawnTx = cx;
                    spawnTy = cy;
                    break;
                }
            }

            if (spawnTx < 0)
            {
                spawnTx = sx;
                spawnTy = sy;
            }

            try
            {
                int who = NPC.NewNPC(new EntitySource_WorldEvent(), spawnTx * 16 + 8, spawnTy * 16, sp.BoundNpcType);
                if (who >= 0 && who < Main.maxNPCs && Main.npc[who] != null && Main.npc[who].active)
                {
                    NPC spawned = Main.npc[who];
                    hasMission = true;
                    isLiveNpcLock = true;
                    lockedNpcWho = who;
                    lockedNpcType = spawned.type;
                    activeSpec = sp;
                    missionTargetWorld = spawned.Center;
                    missionDisplayLabel = "Rescuing " + sp.DisplayName;
                    missionBiomeLabel = sp.BiomeLabel;

                    if (cfg == null || cfg.ShowGuildChatUpdates)
                    {
                        Main.NewText(
                            "[NPC Finder] " + scout.Name + " found the " + sp.DisplayName + " in " + sp.BiomeLabel + " (" + FormatCompass(spawned.Center) + ")!",
                            RescueAlertColor);
                    }
                    return true;
                }
            }
            catch { }

            return false;
        }

        private void ExecuteLiveNpcRescue(Player owner, GuildMember scout, NPC target, GuildAIConfig cfg)
        {
            if (target == null || !target.active)
                return;

            try
            {
                RescueSpec sp = activeSpec ?? MatchVanillaBoundSpec(target.type);
                if (sp != null)
                {
                    string itemNote = "";
                    if (sp.RequiredItemId > 0)
                    {
                        if (!TryConsumeRescueItem(owner, sp.RequiredItemId, out string usedLabel))
                        {
                            specCooldownUntil[sp.Key] = Main.GameUpdateCount + 7200u;
                            return;
                        }
                        itemNote = " (used 1x " + usedLabel + ")";
                    }

                    sp.MarkSaved?.Invoke();
                    if (sp.TargetTownType > 0)
                    {
                        target.Transform(sp.TargetTownType);
                        target.homeless = true;
                        target.netUpdate = true;
                    }

                    rescuedCountSession++;

                    try
                    {
                        SoundEngine.PlaySound(SoundID.Item4, target.Center);
                        for (int d = 0; d < 20; d++)
                            Dust.NewDust(target.position, target.width, target.height, DustID.MagicMirror);
                    }
                    catch { }

                    if (cfg == null || cfg.ShowGuildChatUpdates)
                    {
                        int vacant = CountVacantTownRooms();
                        string houseTail = vacant <= 0 ? " (Builders notified to add housing!)" : "";
                        Main.NewText(
                            "[NPC Finder] " + scout.Name + " rescued " + sp.DisplayName + " in " + sp.BiomeLabel + itemNote + "!" + houseTail,
                            RescueAlertColor);
                    }

                    GuildPhotographerSystem.Instance?.RequestPhotoAt(
                        (int)(target.Center.X / 16f),
                        (int)(target.Center.Y / 16f),
                        "NpcRescue",
                        scout.Name + " Rescued " + sp.DisplayName,
                        manual: false,
                        widthTiles: 70,
                        heightTiles: 40);

                    AntigravityBridge.Instance?.RequestImmediateExport();
                    return;
                }

                // Modded bound NPC: Scout physically reached them — ping Kirito with exact compass location & keep a 3-min cooldown!
                string modNpcName = Lang.GetNPCNameValue(target.type);
                if (string.IsNullOrWhiteSpace(modNpcName))
                    modNpcName = target.ModNPC != null ? target.ModNPC.Name : "Lost Mod NPC";

                pingedModNpcUntil[target.type] = Main.GameUpdateCount + 10800u;

                if (cfg == null || cfg.ShowGuildChatUpdates)
                {
                    Main.NewText(
                        "[NPC Finder] " + scout.Name + " located trapped mod NPC '" + modNpcName + "' at " + FormatCompass(target.Center) + "!",
                        RescueAlertColor);
                }

                GuildPhotographerSystem.Instance?.RequestPhotoAt(
                    (int)(target.Center.X / 16f),
                    (int)(target.Center.Y / 16f),
                    "NpcFound",
                    scout.Name + " Found " + modNpcName,
                    manual: false);
            }
            catch { }
        }

        private static bool CanSupplyRescueItem(Player owner, int itemId)
        {
            if (itemId <= 0)
                return true;

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    if (counts.TryGetValue(itemId, out int have) && have > 0)
                        return true;
                }

                // Purification Powder can be authentically purchased from an alive Dryad!
                if (itemId == ItemID.PurificationPowder && heart != null && NPC.AnyNPCs(NPCID.Dryad))
                {
                    long avail = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                    long reserve = (GuildAIConfig.Instance != null ? GuildAIConfig.Instance.GoldReserveForKirito : 25) * 10000L;
                    if (avail > reserve + 200L)
                        return true;
                }
            }
            catch { }

            return false;
        }

        private static bool TryConsumeRescueItem(Player owner, int itemId, out string itemLabel)
        {
            itemLabel = Lang.GetItemNameValue(itemId);
            if (itemId <= 0)
                return true;

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                    return false;

                var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                if (counts.TryGetValue(itemId, out int have) && have > 0)
                {
                    Item taken = MagicStorageBridge.WithdrawExact(heart, itemId, 1, preferUnprefixed: true);
                    if (taken != null && !taken.IsAir)
                    {
                        itemLabel = taken.Name;
                        return true;
                    }
                }

                // Authentic Dryad purchase for Purification Powder (75c base)
                if (itemId == ItemID.PurificationPowder && NPC.AnyNPCs(NPCID.Dryad))
                {
                    long reserve = (GuildAIConfig.Instance != null ? GuildAIConfig.Instance.GoldReserveForKirito : 25) * 10000L;
                    if (MagicStorageBridge.TrySpendUnfavoritedCoins(heart, 100L, reserve, owner))
                    {
                        itemLabel = "Purification Powder (bought from Dryad)";
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private void TryUnlockSquireSlimeAuthentically(Player owner, GuildAIConfig cfg)
        {
            if (NPC.unlockedSlimeCopperSpawn || NPC.AnyNPCs(NPCID.TownSlimeCopper))
                return;

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                    return;

                var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                int chosenItem = 0;
                if (counts.TryGetValue(ItemID.CopperShortsword, out int cs) && cs > 0) chosenItem = ItemID.CopperShortsword;
                else if (counts.TryGetValue(ItemID.CopperHelmet, out int ch) && ch > 0) chosenItem = ItemID.CopperHelmet;
                else if (counts.TryGetValue(ItemID.CopperBar, out int cb) && cb >= 7)
                {
                    Item bars = MagicStorageBridge.WithdrawExact(heart, ItemID.CopperBar, 7, preferUnprefixed: true);
                    if (bars != null && !bars.IsAir && bars.stack >= 7)
                        chosenItem = ItemID.CopperShortsword;
                }

                if (chosenItem <= 0)
                    return;

                // Withdraw the Copper Shortsword / Helmet if we didn't just smelt/consume Copper Bars
                if (counts.TryGetValue(chosenItem, out int avail) && avail > 0)
                    MagicStorageBridge.WithdrawExact(heart, chosenItem, 1, preferUnprefixed: true);

                NPC.unlockedSlimeCopperSpawn = true;
                rescuedCountSession++;

                if (cfg == null || cfg.ShowGuildChatUpdates)
                {
                    string who = !string.IsNullOrWhiteSpace(scoutName) ? scoutName : "Sinon";
                    Main.NewText(
                        "[NPC Finder] " + who + " equipped a wild slime with a " + Lang.GetItemNameValue(chosenItem) + " — Squire Slime unlocked!",
                        RescueAlertColor);
                }
            }
            catch { }
        }

        private void TickTouhouInviteRotation(Player owner, GuildAIConfig cfg)
        {
            if (owner == null || !owner.active || !ModLoader.TryGetMod("TouhouTownNPC", out _))
                return;

            try
            {
                GuildMember scout = ResolveOrPickScout(owner, "");
                if (scout == null || scout.Body == null || !scout.Body.active || scout.Body.dead)
                    return;

                // Return previously borrowed item after 90 seconds (5400 ticks) so we rotate cleanly across all stocked trigger items!
                if (heldTouhouItemType > 0 && heldTouhouTicks >= 5400)
                {
                    ReturnHeldTouhouItemToStorage(owner);
                }

                if (heldTouhouItemType > 0)
                    return;

                // Only borrow a Touhou invitation item if at least 1 vacant room exists for a new villager to move into!
                if (CountVacantTownRooms() <= 0)
                    return;

                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                    return;

                var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                if (counts == null || counts.Count == 0)
                    return;

                // Find an untried Touhou trigger item currently sitting in Magic Storage
                int chosenType = 0;
                for (int pass = 0; pass < 2 && chosenType == 0; pass++)
                {
                    if (pass == 1)
                        attemptedTouhouItems.Clear();

                    for (int i = 0; i < TouhouTriggerItems.Length; i++)
                    {
                        int id = TouhouTriggerItems[i];
                        if (attemptedTouhouItems.Contains(id))
                            continue;
                        if (counts.TryGetValue(id, out int avail) && avail > 0)
                        {
                            chosenType = id;
                            break;
                        }
                    }
                }

                if (chosenType <= 0)
                    return;

                // Find a free inventory slot on Sinon's real Player.inventory (slots 30..48 so hotbar stays untouched!)
                int freeIdx = -1;
                for (int k = 30; k < Math.Min(49, scout.Body.inventory.Length); k++)
                {
                    if (scout.Body.inventory[k] == null || scout.Body.inventory[k].IsAir)
                    {
                        freeIdx = k;
                        break;
                    }
                }
                if (freeIdx < 0)
                    return;

                Item borrowed = MagicStorageBridge.WithdrawExact(heart, chosenType, 1, preferUnprefixed: true);
                if (borrowed == null || borrowed.IsAir)
                    return;

                scout.Body.inventory[freeIdx] = borrowed;
                heldTouhouItemType = chosenType;
                heldTouhouSlot = scout.SlotIndex;
                heldTouhouTicks = 0;
                heldTouhouNpcLabel = borrowed.Name;
                attemptedTouhouItems.Add(chosenType);

                if (cfg == null || cfg.ShowGuildChatUpdates)
                {
                    Main.NewText(
                        "[NPC Finder] " + scout.Name + " borrowed 1x " + borrowed.Name + " from Magic Storage to invite a Touhou Town NPC into our Guest Inns!",
                        RescueChatColor);
                }
            }
            catch { }
        }

        private void ReturnHeldTouhouItemToStorage(Player owner)
        {
            if (heldTouhouItemType <= 0)
                return;

            try
            {
                if (heldTouhouSlot >= 0 && heldTouhouSlot < Main.maxPlayers)
                {
                    Player body = Main.player[heldTouhouSlot];
                    if (body != null && body.inventory != null)
                    {
                        TileEntity heart = MagicStorageBridge.FindStorageHeart();
                        for (int k = 0; k < Math.Min(50, body.inventory.Length); k++)
                        {
                            Item it = body.inventory[k];
                            if (it != null && !it.IsAir && it.type == heldTouhouItemType)
                            {
                                Item toDeposit = it.Clone();
                                toDeposit.stack = 1;
                                it.stack--;
                                if (it.stack <= 0)
                                    body.inventory[k].TurnToAir();
                                MagicStorageBridge.DepositOrDrop(heart, toDeposit, owner ?? Main.LocalPlayer);
                                break;
                            }
                        }
                    }
                }
            }
            catch { }

            heldTouhouItemType = 0;
            heldTouhouSlot = -1;
            heldTouhouTicks = 0;
            heldTouhouNpcLabel = "";
        }

        private void TryBuyMissingPetLicense(Player owner, GuildAIConfig cfg)
        {
            if (NPC.boughtCat && NPC.boughtDog && NPC.boughtBunny)
                return;
            if (!NPC.AnyNPCs(NPCID.BestiaryGirl))
                return;

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                    return;

                long reserve = (cfg != null ? cfg.GoldReserveForKirito : 25) * 10000L;
                double priceMult = TownShopBridge.GetBestNpcPriceAdjustment(NPCID.BestiaryGirl, owner);
                long licenseCost = Math.Max(20000L, (long)Math.Round(50000L * priceMult)); // 5 Gold vanilla base

                long avail = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                if (avail < reserve + licenseCost + 10000L)
                    return;

                string boughtName = "";
                if (!NPC.boughtCat && MagicStorageBridge.TrySpendUnfavoritedCoins(heart, licenseCost, reserve, owner))
                {
                    NPC.boughtCat = true;
                    boughtName = "Town Cat License";
                }
                else if (!NPC.boughtDog && MagicStorageBridge.TrySpendUnfavoritedCoins(heart, licenseCost, reserve, owner))
                {
                    NPC.boughtDog = true;
                    boughtName = "Town Dog License";
                }
                else if (!NPC.boughtBunny && MagicStorageBridge.TrySpendUnfavoritedCoins(heart, licenseCost, reserve, owner))
                {
                    NPC.boughtBunny = true;
                    boughtName = "Town Bunny License";
                }

                if (!string.IsNullOrEmpty(boughtName))
                {
                    rescuedCountSession++;
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                    {
                        string who = !string.IsNullOrWhiteSpace(scoutName) ? scoutName : "Sinon";
                        Main.NewText(
                            "[NPC Finder] " + who + " bought a " + boughtName + " from the Zoologist (" + ReforgeManager.FormatCopper(licenseCost) + ")!",
                            RescueChatColor);
                    }
                }
            }
            catch { }
        }

        private static RescueSpec MatchVanillaBoundSpec(int npcType)
        {
            if (specs == null)
                return null;
            for (int i = 0; i < specs.Count; i++)
            {
                if (specs[i].BoundNpcType == npcType)
                    return specs[i];
            }
            if (npcType == NPCID.BoundTownSlimeYellow)
            {
                for (int i = 0; i < specs.Count; i++)
                    if (specs[i].Key == "mystic_slime") return specs[i];
            }
            return null;
        }

        private static bool IsModdedBoundNpc(NPC n)
        {
            if (n == null || n.type < NPCID.Count || n.townNPC || n.boss || n.CountsAsACritter)
                return false;
            string modNm = n.ModNPC != null ? (n.ModNPC.Name ?? "") : "";
            string dispNm = Lang.GetNPCNameValue(n.type) ?? "";
            return ContainsRescueToken(modNm) || ContainsRescueToken(dispNm);
        }

        private static bool ContainsRescueToken(string s)
        {
            if (string.IsNullOrEmpty(s))
                return false;
            return s.IndexOf("Bound", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("Webbed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("Sleeping", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("Unconscious", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("Rescue", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("Trapped", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool TryPickBiomeSearchPoint(string biomeKey, Vector2 currentPos, out Vector2 worldPos)
        {
            worldPos = Vector2.Zero;
            if (string.IsNullOrEmpty(biomeKey))
                return false;

            if (biomeKey == "forest_surface")
            {
                int dir = Main.rand.NextBool() ? 1 : -1;
                int tx = Math.Clamp(Main.spawnTileX + dir * Main.rand.Next(220, 750), 180, Main.maxTilesX - 180);
                int sy = WorldBiomeLocator.FindSurfaceY(tx);
                worldPos = new Vector2(tx * 16f + 8f, sy * 16f);
                return true;
            }

            if (WorldBiomeLocator.TryGetBiomeAnchors(biomeKey, out List<Point> anchors) && anchors != null && anchors.Count > 0)
            {
                Point best = anchors[Main.rand.Next(anchors.Count)];
                float bestScore = float.MinValue;
                int samples = Math.Min(anchors.Count, 20);
                for (int i = 0; i < samples; i++)
                {
                    Point p = anchors[Main.rand.Next(anchors.Count)];
                    float distTiles = Vector2.Distance(currentPos / 16f, new Vector2(p.X, p.Y));
                    if (distTiles < 35f)
                        continue;
                    bool unrevealed = Main.Map != null && !Main.Map.IsRevealed(p.X, p.Y);
                    float score = (unrevealed ? 240f : 0f) - Math.Abs(distTiles - 320f) * 0.25f + Main.rand.NextFloat(0f, 80f);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = p;
                    }
                }
                worldPos = new Vector2(best.X * 16f + 8f, best.Y * 16f);
                return true;
            }

            // Fallback to town anchors for ocean / jungle
            if (biomeKey == "vanilla_ocean")
            {
                var oceanPts = WorldBiomeLocator.GetTownCandidates("Ocean");
                if (oceanPts != null && oceanPts.Count > 0)
                {
                    Point p = oceanPts[Main.rand.Next(oceanPts.Count)];
                    worldPos = new Vector2(p.X * 16f + 8f, p.Y * 16f);
                    return true;
                }
            }
            if (biomeKey == "surface_jungle")
            {
                var jPts = WorldBiomeLocator.GetTownCandidates("Jungle");
                if (jPts != null && jPts.Count > 0)
                {
                    Point p = jPts[Main.rand.Next(jPts.Count)];
                    worldPos = new Vector2(p.X * 16f + 8f, p.Y * 16f);
                    return true;
                }
            }

            return false;
        }

        private GuildMember ResolveOrPickScout(Player owner, string explicitName)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members == null || members.Count == 0)
                return null;

            if (!string.IsNullOrWhiteSpace(explicitName))
            {
                string q = explicitName.Trim();
                for (int i = 0; i < members.Count; i++)
                {
                    if (members[i].Body != null && members[i].Body.active && !members[i].Body.dead &&
                        (string.Equals(members[i].Name, q, StringComparison.OrdinalIgnoreCase) ||
                         members[i].Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)))
                        return members[i];
                }
            }

            // v5.2.0 Triple-Booking Guard: if Sinon has finished spawning while someone else was holding temp scout duty,
            // smoothly hand off NPC Finder duty to Sinon (and detach Sinon from any Co-Op helper role)!
            if (!string.Equals(scoutName, "Sinon", StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m.Body != null && m.Body.active && !m.Body.dead &&
                        string.Equals(m.Name, "Sinon", StringComparison.OrdinalIgnoreCase))
                    {
                        bool shimmerBusy = GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex);
                        if (!shimmerBusy)
                        {
                            GuildArchitectSystem.Instance?.RemoveHelperFromAllProjects(m.SlotIndex, m.StableId);
                            return m;
                        }
                    }
                }
            }

            // Keep our existing dedicated Scout if still active and NOT triple-booked on Shimmer or a solo Build!
            if (!string.IsNullOrEmpty(scoutStableId))
            {
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (string.Equals(m.StableId, scoutStableId, StringComparison.OrdinalIgnoreCase) &&
                        m.Body != null && m.Body.active && !m.Body.dead)
                    {
                        bool shimmerBusy = GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex);
                        if (!shimmerBusy)
                            return m;
                    }
                }
            }

            // Preferred dedicated NPC Scout order: Sinon (long-range Recon Sniper!) -> Argo -> Yuuki -> Yui (never steals primary builders or Shimmer scout!)
            string[] prefNames = new string[] { "Sinon", "Argo", "Yuuki", "Yui" };
            for (int p = 0; p < prefNames.Length; p++)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m.Body == null || !m.Body.active || m.Body.dead)
                        continue;
                    if (string.Equals(m.Name, prefNames[p], StringComparison.OrdinalIgnoreCase))
                    {
                        if (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex))
                            continue;
                        if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(m.SlotIndex))
                            continue;
                        GuildArchitectSystem.Instance?.RemoveHelperFromAllProjects(m.SlotIndex, m.StableId);
                        return m;
                    }
                }
            }

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m.Body == null || !m.Body.active || m.Body.dead)
                    continue;
                if (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex))
                    continue;
                if (GuildArchitectSystem.Instance != null && GuildArchitectSystem.Instance.IsMemberBuilding(m.SlotIndex))
                    continue;
                return m;
            }
            return null;
        }

        /// <summary>
        /// Lightweight count of valid vacant NPC housing rooms across Kirito's Spawn Base & Guild Villages!
        /// </summary>
        public static int CountVacantTownRooms()
        {
            try
            {
                // Collect exact home coordinates of all currently housed Town NPCs so we test per-room occupancy
                // instead of subtracting global Biome Town NPCs from local Spawn rooms!
                var npcHomes = new List<Point>(48);
                for (int i = 0; i < Main.maxNPCs; i++)
                {
                    NPC n = Main.npc[i];
                    if (n == null || !n.active || !n.townNPC || NPCID.Sets.IsTownPet[n.type] || n.type == NPCID.OldMan || n.type == NPCID.TravellingMerchant || n.type == NPCID.SkeletonMerchant)
                        continue;
                    if (!n.homeless && n.homeTileX > 10 && n.homeTileY > 10)
                        npcHomes.Add(new Point(n.homeTileX, n.homeTileY));
                }

                // Probe valid housing rooms around Spawn (±360t covering Imperial Castle, Conservatory, Observatory, Guild Hall & Guest Inns!)
                var roomCenters = new List<Point>();
                int spawnX = Main.spawnTileX;
                int surfY = WorldBiomeLocator.FindSurfaceY(spawnX);
                int minX = Math.Max(60, spawnX - 360);
                int maxX = Math.Min(Main.maxTilesX - 60, spawnX + 360);
                int minY = Math.Max(60, surfY - 170);
                int maxY = Math.Min(Main.maxTilesY - 60, surfY + 30);

                for (int x = minX; x <= maxX; x += 5)
                {
                    for (int y = minY; y <= maxY; y += 5)
                    {
                        Tile t = Framing.GetTileSafely(x, y);
                        if (t.WallType > 0 && Main.wallHouse[t.WallType] && !t.HasTile)
                        {
                            if (WorldGen.StartRoomCheck(x, y) && WorldGen.RoomNeeds(NPCID.Guide))
                            {
                                bool dup = false;
                                for (int k = 0; k < roomCenters.Count; k++)
                                {
                                    if (Math.Abs(roomCenters[k].X - x) <= 7 && Math.Abs(roomCenters[k].Y - y) <= 5)
                                    {
                                        dup = true;
                                        break;
                                    }
                                }
                                if (!dup)
                                    roomCenters.Add(new Point(x, y));
                            }
                        }
                    }
                }

                // Also include completed Biome Town rooms
                if (GuildWorldData.Instance != null)
                {
                    var towns = GuildWorldData.Instance.BuiltTowns;
                    for (int i = 0; i < towns.Count; i++)
                    {
                        BuiltTownRecord tr = towns[i];
                        if (tr == null || !tr.Completed) continue;
                        for (int r = 0; r < tr.RoomCentersX.Count && r < tr.RoomCentersY.Count; r++)
                        {
                            int rx = tr.RoomCentersX[r];
                            int ry = tr.RoomCentersY[r];
                            bool dup = false;
                            for (int k = 0; k < roomCenters.Count; k++)
                                if (Math.Abs(roomCenters[k].X - rx) <= 7 && Math.Abs(roomCenters[k].Y - ry) <= 5) { dup = true; break; }
                            if (!dup)
                                roomCenters.Add(new Point(rx, ry));
                        }
                    }
                }

                int vacant = 0;
                for (int r = 0; r < roomCenters.Count; r++)
                {
                    Point rc = roomCenters[r];
                    bool occupied = false;
                    for (int n = 0; n < npcHomes.Count; n++)
                    {
                        if (Math.Abs(npcHomes[n].X - rc.X) <= 8 && Math.Abs(npcHomes[n].Y - rc.Y) <= 6)
                        {
                            occupied = true;
                            break;
                        }
                    }
                    if (!occupied)
                        vacant++;
                }

                return vacant;
            }
            catch
            {
                return 0;
            }
        }

        private static string FormatCompass(Vector2 worldPos)
        {
            int tx = (int)(worldPos.X / 16f);
            int ty = (int)(worldPos.Y / 16f);
            int dxFt = (tx - Main.maxTilesX / 2) * 2;
            string horiz = dxFt >= 0 ? (dxFt + "' East") : ((-dxFt) + "' West");
            int dyFt = (ty - (int)Main.worldSurface) * 2;
            string vert = dyFt <= 0 ? ((-dyFt) + "' Surface") : (dyFt + "' Underground");
            return horiz + ", " + vert;
        }
    }
}
