using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.GameContent.Tile_Entities;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;

namespace CalamityGuildAI19
{
    public class GuildArchitectSystem : ModSystem
    {
        public static GuildArchitectSystem Instance { get; private set; }

        private const int CottageWidth = 29;          // 1 (wall) + 10 (Room1) + 1 (divider) + 10 (Room2) + 1 (wall) + 6 (Pylon Porch)
        private const int CottageHeight3Room = 22;    // dy = -21 .. 0 (tall Nordic A-Frame & Pagoda peaks fit inside safety box!)
        private const int CottageHeight2Room = 15;    // dy = -14 .. 0
        public const int MaxConcurrentProjects = 10;
        private const int MinDistFromBaseTiles = 125;
        private const int MinDistFromPlayerTiles = 45;
        private const int SafetyPaddingTiles = 6;
        private const int BuilderReachTiles = 32;
        private const int TicksPerBuildAction = 8;    // ~7.5 tiles/sec crisp brick-by-brick pace for detailed architecture
        private const int TicksPerUtilityAction = 3;  // ~20 tiles/sec crisp pace for long arenas, hellbridges & hellevators
        private const int TransitStallMaxTicks = 3600; // 60s anti-stuck watchdog so builders never hang at 0%
        private const int ArenaWidth = 150;
        private const int ArenaTierSpacing = 14;
        private const uint FailedAutoCooldownTicks = 18000u; // ~5 minutes

        private static readonly Color BuildChatColor = new Color(165, 235, 195);
        private static readonly Color PylonChatColor = new Color(130, 225, 255);

        private static readonly string[] AutoTownOrder = new string[]
        {
            "Cavern", "Snow", "Jungle", "Desert", "Forest", "Ocean", "Hallow", "Mushroom"
        };

        internal enum BuildOp
        {
            ClearTile = 0,
            PlaceTile = 1,
            PlaceWall = 2,
            PlaceObject = 3,
            PlaceTorch = 4,
            SlopeTile = 5,
            PlaceBuffItem = 6,
            ClearWall = 7,
            PlaceHoneyLiquid = 8,
            PaintTile = 9,
            PaintWall = 10,
            ActuateTile = 11,
            PlaceWaterLiquid = 12
        }

        internal struct BuildAction
        {
            public BuildOp Op;
            public string PhaseName;
            public int X;
            public int Y;
            public int TypeId;
            public int Style;
            public int Direction; // Chair facing (-1 / 1), Slope value (1..4), or Buff ItemID
        }

        private sealed class BiomePalette
        {
            public string BiomeKey;
            public int BlockTile;
            public int Wall1;
            public int Wall2;
            public int WindowWall;
            public int DoorStyle;
            public int TableTile;
            public int TableStyle;
            public int ChairStyle;
            public int PlatformStyle;
            public int TorchStyle;
            public int LanternStyle;
            public int BeamTile;
            public int PylonItemId;
            public int PylonStyle;
            public TeleportPylonType PylonType;
            public int[] PreferredMatItemIds;
            public bool PreferStoneFallback;
        }

        private sealed class ActiveBuildProject
        {
            public string Id = "";
            public string Kind = ""; // "biome_town", "hellbridge", "surface_arena", "base_renovation", "base_demolish", "spawn_arena", "hellevator", "greenhouse", "sky_house", "jungle_arena"
            public string BiomeKey = "";
            public string Title = "";
            public string AssigneeStableId = "";
            public string AssigneeName = "";
            public int AssigneeSlotIndex = -1;
            public List<string> HelperStableIds = new List<string>();
            public List<string> HelperNames = new List<string>();
            public List<int> HelperSlotIndices = new List<int>();
            public int OriginX;
            public int OriginY;
            public int BoundsMinX;
            public int BoundsMaxX;
            public int BoundsMinY;
            public int BoundsMaxY;
            public int Rooms;
            public bool PlacePylon;
            public bool AllowNearSpawn;
            public int HellbridgeTargetEndX;
            public List<BuildAction> Actions = new List<BuildAction>();
            public int ActionIndex;
            public int ExecutedActions;
            public int ActionTickCounter;
            public int TransitStallTicks;
            public Dictionary<int, int> ReservedBuffItems = new Dictionary<int, int>();
            public Dictionary<int, int> ReclaimedItems = new Dictionary<int, int>();
            public Action<Player, string> OnComplete;
        }

        private sealed class NpcPrefSpec
        {
            public int VanillaType;
            public string ModName;
            public string ModNpcName;
            public string FallbackDisplayName;

            public static NpcPrefSpec Vanilla(int npcType)
            {
                return new NpcPrefSpec { VanillaType = npcType };
            }

            public static NpcPrefSpec Modded(string modName, string npcName)
            {
                return new NpcPrefSpec
                {
                    VanillaType = -1,
                    ModName = modName,
                    ModNpcName = npcName,
                    FallbackDisplayName = npcName
                };
            }
        }

        private readonly List<ActiveBuildProject> activeProjects = new List<ActiveBuildProject>();
        private int pylonBackfillTick;
        private readonly Dictionary<string, uint> autoFailCooldownUntil = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

        public bool HasActiveProject => activeProjects.Count > 0;
        public bool CanAcceptMoreProjects => activeProjects.Count < MaxConcurrentProjects;
        public int ActiveProjectCount => activeProjects.Count;
        public string ActiveProjectId => activeProjects.Count > 0 ? activeProjects[0].Id : "";
        public string ActiveProjectKind => activeProjects.Count > 0 ? activeProjects[0].Kind : "";
        public string ActiveAssigneeName => activeProjects.Count > 0 ? (activeProjects[0].AssigneeName ?? "") : "";

        public float ActiveProgressPercent
        {
            get
            {
                if (activeProjects.Count == 0)
                    return 0f;
                return GetProjectProgressPercent(activeProjects[0]);
            }
        }

        public string ActiveProjectSummary
        {
            get
            {
                if (activeProjects.Count == 0)
                    return "";
                if (activeProjects.Count == 1)
                    return FormatProjectSummary(activeProjects[0], includeAssignee: false);

                var parts = new List<string>(activeProjects.Count);
                for (int i = 0; i < activeProjects.Count; i++)
                    parts.Add(FormatProjectSummary(activeProjects[i], includeAssignee: true));
                return string.Join(" | ", parts);
            }
        }

        private static float GetProjectProgressPercent(ActiveBuildProject proj)
        {
            if (proj == null || proj.Actions == null || proj.Actions.Count <= 0)
                return 0f;
            float pct = (proj.ActionIndex * 100f) / proj.Actions.Count;
            return (float)Math.Round(MathHelper.Clamp(pct, 0f, 100f), 1);
        }

        private static string FormatProjectSummary(ActiveBuildProject proj, bool includeAssignee)
        {
            if (proj == null)
                return "";
            string phase = (proj.ActionIndex >= 0 && proj.ActionIndex < proj.Actions.Count)
                ? proj.Actions[proj.ActionIndex].PhaseName
                : "Finalizing";
            string core = proj.Title + " (" + phase + ", " + GetProjectProgressPercent(proj).ToString("0.#") + "%)";
            if (includeAssignee && !string.IsNullOrWhiteSpace(proj.AssigneeName))
                return proj.AssigneeName + ": " + core;
            return core;
        }

        public bool IsMemberNameBuilding(string memberName)
        {
            if (string.IsNullOrWhiteSpace(memberName) || activeProjects.Count == 0)
                return false;
            for (int i = 0; i < activeProjects.Count; i++)
            {
                ActiveBuildProject p = activeProjects[i];
                if (string.Equals(p.AssigneeName, memberName, StringComparison.OrdinalIgnoreCase))
                    return true;
                for (int h = 0; h < p.HelperNames.Count; h++)
                {
                    if (string.Equals(p.HelperNames[h], memberName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        public bool TryGetMemberProjectSummary(string memberName, out string summary, out int percent)
        {
            summary = "";
            percent = 0;
            if (string.IsNullOrWhiteSpace(memberName) || activeProjects.Count == 0)
                return false;
            for (int i = 0; i < activeProjects.Count; i++)
            {
                ActiveBuildProject p = activeProjects[i];
                if (string.Equals(p.AssigneeName, memberName, StringComparison.OrdinalIgnoreCase))
                {
                    summary = FormatProjectSummary(p, includeAssignee: false);
                    percent = Convert.ToInt32(GetProjectProgressPercent(p));
                    return true;
                }
                for (int h = 0; h < p.HelperNames.Count; h++)
                {
                    if (string.Equals(p.HelperNames[h], memberName, StringComparison.OrdinalIgnoreCase))
                    {
                        summary = "Co-op " + FormatProjectSummary(p, includeAssignee: false);
                        percent = Convert.ToInt32(GetProjectProgressPercent(p));
                        return true;
                    }
                }
            }
            return false;
        }

        public List<object> GetActiveProjectsDto()
        {
            var list = new List<object>(activeProjects.Count);
            for (int i = 0; i < activeProjects.Count; i++)
            {
                ActiveBuildProject p = activeProjects[i];
                string crew = p.AssigneeName ?? "";
                if (p.HelperNames.Count > 0)
                    crew = crew + " + " + string.Join(", ", p.HelperNames);
                list.Add(new
                {
                    id = p.Id ?? "build",
                    kind = p.Kind ?? "build",
                    summary = FormatProjectSummary(p, includeAssignee: false),
                    assignee = crew,
                    progressPercent = Convert.ToInt32(GetProjectProgressPercent(p))
                });
            }
            return list;
        }

        public int AssignIdleHelpersToActiveProjects(Player owner)
        {
            if (owner == null || !owner.active || activeProjects.Count == 0)
                return 0;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return 0;

            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members == null || members.Count == 0)
                return 0;

            // Prune disconnected/dead helpers first
            var activeSlots = new HashSet<int>();
            for (int i = 0; i < members.Count; i++)
                if (members[i].Body != null && members[i].Body.active && !members[i].Body.dead)
                    activeSlots.Add(members[i].SlotIndex);

            for (int pIdx = 0; pIdx < activeProjects.Count; pIdx++)
            {
                ActiveBuildProject p = activeProjects[pIdx];
                for (int h = p.HelperSlotIndices.Count - 1; h >= 0; h--)
                {
                    int hs = p.HelperSlotIndices[h];
                    bool busyScout = GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(hs);
                    bool busyShimmer = GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(hs);
                    if (!activeSlots.Contains(hs) || hs == p.AssigneeSlotIndex || busyScout || busyShimmer)
                    {
                        p.HelperSlotIndices.RemoveAt(h);
                        if (h < p.HelperStableIds.Count) p.HelperStableIds.RemoveAt(h);
                        if (h < p.HelperNames.Count) p.HelperNames.RemoveAt(h);
                    }
                }
            }

            int assigned = 0;
            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m == null || m.Body == null || !m.Body.active || m.Body.dead)
                    continue;
                if (IsSlotAssignedToAnyProject(m.SlotIndex))
                    continue;
                if (GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(m.SlotIndex))
                    continue;
                if (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex))
                    continue;
                if (GuildEconomySystem.Instance != null && GuildEconomySystem.Instance.IsMemberSummoningFarmBoss(m.StableId, m.Name))
                    continue;

                // Pick active project with highest remaining work per builder (preferring Demolish / Spawn Arena / Guild Hall / Inns!)
                ActiveBuildProject bestProj = null;
                float bestScore = -1f;
                for (int pIdx = 0; pIdx < activeProjects.Count; pIdx++)
                {
                    ActiveBuildProject cand = activeProjects[pIdx];
                    int rem = Math.Max(0, cand.Actions.Count - cand.ActionIndex);
                    if (rem < 20)
                        continue;
                    int crewSize = 1 + cand.HelperSlotIndices.Count;
                    int maxCrew = cand.Kind == "megabuild" ? 6 : 4;
                    if (crewSize >= maxCrew)
                        continue;
                    float priorityBoost = cand.Kind == "megabuild"
                        ? 2.4f
                        : ((cand.Kind == "base_demolish" || cand.Kind == "spawn_arena" || cand.Kind == "base_renovation") ? 1.5f : 1.0f);
                    float sc = (rem * priorityBoost) / crewSize;
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestProj = cand;
                    }
                }

                if (bestProj != null)
                {
                    bestProj.HelperSlotIndices.Add(m.SlotIndex);
                    bestProj.HelperStableIds.Add(m.StableId);
                    bestProj.HelperNames.Add(m.Name);
                    assigned++;
                }
            }

            return assigned;
        }

        public void RemoveHelperFromAllProjects(int slotIndex, string stableId)
        {
            for (int pIdx = 0; pIdx < activeProjects.Count; pIdx++)
            {
                ActiveBuildProject p = activeProjects[pIdx];
                for (int h = p.HelperSlotIndices.Count - 1; h >= 0; h--)
                {
                    bool match = p.HelperSlotIndices[h] == slotIndex ||
                                 (h < p.HelperStableIds.Count && !string.IsNullOrEmpty(stableId) &&
                                  string.Equals(p.HelperStableIds[h], stableId, StringComparison.OrdinalIgnoreCase));
                    if (match)
                    {
                        p.HelperSlotIndices.RemoveAt(h);
                        if (h < p.HelperStableIds.Count) p.HelperStableIds.RemoveAt(h);
                        if (h < p.HelperNames.Count) p.HelperNames.RemoveAt(h);
                    }
                }
            }
        }

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            Instance = null;
            ResetState();
        }

        public override void OnWorldLoad()
        {
            ResetState();
        }

        public override void OnWorldUnload()
        {
            ResetState();
        }

        private void ResetState()
        {
            activeProjects.Clear();
            pylonBackfillTick = 300;
            autoFailCooldownUntil.Clear();
        }

        private bool IsSlotAssignedToAnyProject(int slotIndex)
        {
            if (slotIndex < 0)
                return false;
            for (int i = 0; i < activeProjects.Count; i++)
            {
                if (activeProjects[i].AssigneeSlotIndex == slotIndex)
                    return true;
                if (activeProjects[i].HelperSlotIndices.Contains(slotIndex))
                    return true;
            }
            return false;
        }

        private bool IsMemberAssignedToOtherProject(GuildMember m, ActiveBuildProject excludeProj)
        {
            if (m == null)
                return false;
            for (int i = 0; i < activeProjects.Count; i++)
            {
                ActiveBuildProject p = activeProjects[i];
                if (p == excludeProj)
                    continue;
                if (p.AssigneeSlotIndex >= 0 && p.AssigneeSlotIndex == m.SlotIndex)
                    return true;
                if (!string.IsNullOrEmpty(p.AssigneeStableId) && !string.IsNullOrEmpty(m.StableId) &&
                    string.Equals(p.AssigneeStableId, m.StableId, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrEmpty(p.AssigneeName) && !string.IsNullOrEmpty(m.Name) &&
                    string.Equals(p.AssigneeName, m.Name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public bool HasActiveProjectWithId(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return false;
            for (int i = 0; i < activeProjects.Count; i++)
            {
                if (string.Equals(activeProjects[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        internal bool OverlapsAnyActiveProject(int minX, int maxX, int minY, int maxY, int pad = 6)
        {
            for (int i = 0; i < activeProjects.Count; i++)
            {
                ActiveBuildProject p = activeProjects[i];
                if (p.Kind == "surface_landscaping" || p.Kind == "base_demolish")
                    continue;
                if (minX <= p.BoundsMaxX + pad && maxX >= p.BoundsMinX - pad &&
                    minY <= p.BoundsMaxY + pad && maxY >= p.BoundsMinY - pad)
                {
                    return true;
                }
            }
            return false;
        }

        private static void ComputeActionsBounds(List<BuildAction> actions, int fallbackX, int fallbackY, out int minX, out int maxX, out int minY, out int maxY)
        {
            if (actions == null || actions.Count == 0)
            {
                minX = fallbackX; maxX = fallbackX;
                minY = fallbackY; maxY = fallbackY;
                return;
            }
            minX = int.MaxValue; maxX = int.MinValue;
            minY = int.MaxValue; maxY = int.MinValue;
            for (int i = 0; i < actions.Count; i++)
            {
                BuildAction a = actions[i];
                if (a.X < minX) minX = a.X;
                if (a.X > maxX) maxX = a.X;
                if (a.Y < minY) minY = a.Y;
                if (a.Y > maxY) maxY = a.Y;
            }
        }

        public bool IsMemberBuilding(int slotIndex)
        {
            if (activeProjects.Count == 0 || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            Player p = Main.player[slotIndex];
            if (p == null || !p.active || p.dead)
                return false;
            return IsSlotAssignedToAnyProject(slotIndex);
        }

        public bool TryGetBuildTarget(int slotIndex, out Vector2 worldPos, out bool anchored)
        {
            worldPos = Vector2.Zero;
            anchored = false;
            if (activeProjects.Count == 0 || slotIndex < 0 || slotIndex >= Main.maxPlayers)
                return false;
            if (FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            Player body = Main.player[slotIndex];
            if (body == null || !body.active || body.dead)
                return false;

            ActiveBuildProject proj = null;
            int helperOrdinal = -1;
            for (int i = 0; i < activeProjects.Count; i++)
            {
                if (activeProjects[i].AssigneeSlotIndex == slotIndex)
                {
                    proj = activeProjects[i];
                    break;
                }
                int hIdx = activeProjects[i].HelperSlotIndices.IndexOf(slotIndex);
                if (hIdx >= 0)
                {
                    proj = activeProjects[i];
                    helperOrdinal = hIdx;
                    break;
                }
            }
            if (proj == null)
                return false;

            if (proj.ActionIndex >= proj.Actions.Count)
            {
                worldPos = new Vector2((proj.OriginX + 12) * 16f, (proj.OriginY - 3) * 16f);
                anchored = true;
                return true;
            }

            BuildAction act = proj.Actions[proj.ActionIndex];
            int sideOffset = helperOrdinal >= 0 ? ((helperOrdinal % 2 == 0 ? 1 : -1) * (3 + helperOrdinal * 2)) : 0;
            int standX = Math.Clamp(act.X + sideOffset, 55, Main.maxTilesX - 55);
            int standY = Math.Clamp(act.Y - 2, 55, Main.maxTilesY - 58);

            // v5.1.0 FIX: For aerial builds (Spawn Boss Arena tiers, Surface Arena, Sky House),
            // anchor the builder on the highest solid/platform floor within 26 tiles BELOW act.Y!
            // With BuilderReachTiles = 32, Klein walks smoothly along ground / Tier 1 / Tier 2 instead of WingFly-bouncing into empty sky!
            if (proj.Kind == "spawn_arena" || proj.Kind == "surface_arena" || proj.Kind == "sky_house")
            {
                for (int dy = 1; dy <= 26; dy++)
                {
                    int checkY = Math.Clamp(act.Y + dy, 55, Main.maxTilesY - 55);
                    Tile ft = Framing.GetTileSafely(standX, checkY);
                    if (ft.HasTile && (Main.tileSolid[ft.TileType] || Main.tileSolidTop[ft.TileType]))
                    {
                        standY = Math.Max(55, checkY - 2);
                        break;
                    }
                }
            }

            // Keep hover target cleanly above lava for Hellbridge/Hellevator builders
            Tile atStand = Framing.GetTileSafely(standX, standY);
            if (atStand.LiquidAmount > 40 && atStand.LiquidType == LiquidID.Lava)
                standY = Math.Max(55, standY - 4);

            // v5.0.4 Shimmer Anti-Phase Stand-Spot Guard: NEVER ask a builder to stand over or adjacent to LiquidID.Shimmer!
            if (HasShimmerWithin(standX, standY, 5))
            {
                for (int shift = 6; shift <= 24; shift += 3)
                {
                    int leftX = Math.Clamp(standX - shift, 55, Main.maxTilesX - 55);
                    if (!HasShimmerWithin(leftX, standY, 4))
                    {
                        standX = leftX;
                        break;
                    }
                    int rightX = Math.Clamp(standX + shift, 55, Main.maxTilesX - 55);
                    if (!HasShimmerWithin(rightX, standY, 4))
                    {
                        standX = rightX;
                        break;
                    }
                }
            }

            Vector2 actionWorld = new Vector2(act.X * 16f + 8f, act.Y * 16f + 8f);
            worldPos = new Vector2(standX * 16f + 8f, standY * 16f);

            anchored = Vector2.Distance(body.Center, actionWorld) <= BuilderReachTiles * 16f && !HasShimmerWithin((int)(body.Center.X / 16f), (int)(body.Bottom.Y / 16f), 2);
            return true;
        }

        private static bool HasShimmerWithin(int cx, int cy, int radius)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dy = -2; dy <= radius; dy++)
                {
                    int tx = cx + dx;
                    int ty = cy + dy;
                    if (!WorldGen.InWorld(tx, ty, 20))
                        continue;
                    Tile t = Framing.GetTileSafely(tx, ty);
                    if (t.LiquidAmount > 16 && t.LiquidType == LiquidID.Shimmer)
                        return true;
                }
            }
            return false;
        }

        public void CancelActiveProject()
        {
            if (activeProjects.Count == 0)
                return;

            Player owner = Main.LocalPlayer;
            for (int i = activeProjects.Count - 1; i >= 0; i--)
                CancelSingleProject(activeProjects[i], owner);
            activeProjects.Clear();
        }

        public bool CancelProjectById(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return false;
            Player owner = Main.LocalPlayer;
            for (int i = activeProjects.Count - 1; i >= 0; i--)
            {
                if (string.Equals(activeProjects[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    ActiveBuildProject proj = activeProjects[i];
                    activeProjects.RemoveAt(i);
                    CancelSingleProject(proj, owner);
                    return true;
                }
            }
            return false;
        }

        private static void CancelSingleProject(ActiveBuildProject proj, Player owner)
        {
            if (proj == null)
                return;
            try
            {
                RefundUnusedBuffItems(proj, owner);
                DepositReclaimedItems(proj, owner);

                if (proj.Kind == "biome_town" && GuildWorldData.Instance != null && proj.ExecutedActions < 25)
                {
                    BuiltTownRecord stub = GuildWorldData.Instance.FindTown(proj.BiomeKey);
                    if (stub != null && !stub.Completed)
                        GuildWorldData.Instance.BuiltTowns.Remove(stub);
                }

                if (ShowChatUpdates())
                    Main.NewText("[Architect] Cancelled project: " + proj.Title + ".", BuildChatColor);
            }
            catch { }
        }

        public override void PostDrawTiles()
        {
            if (Main.dedServ || Main.gameMenu || Main.netMode != 0 || activeProjects.Count == 0)
                return;

            try
            {
                Texture2D px = TextureAssets.MagicPixel.Value;
                if (px == null)
                    return;

                Vector2 camCenter = Main.screenPosition + new Vector2(Main.screenWidth * 0.5f, Main.screenHeight * 0.5f);
                bool began = false;

                for (int pIdx = 0; pIdx < activeProjects.Count; pIdx++)
                {
                    ActiveBuildProject proj = activeProjects[pIdx];
                    if (proj == null || proj.Actions == null || proj.Actions.Count == 0)
                        continue;

                    int start = Math.Max(0, proj.ActionIndex);
                    int end = Math.Min(proj.Actions.Count, start + 140);
                    if (start >= end)
                        continue;

                    Vector2 projCenter = new Vector2((proj.OriginX + 14) * 16f, (proj.OriginY - 8) * 16f);
                    BuildAction curAct = proj.Actions[start];
                    Vector2 curCenter = new Vector2(curAct.X * 16f, curAct.Y * 16f);
                    if (Vector2.DistanceSquared(camCenter, projCenter) > 1900f * 1900f &&
                        Vector2.DistanceSquared(camCenter, curCenter) > 1900f * 1900f)
                    {
                        continue;
                    }

                    if (!began)
                    {
                        Main.spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, Main.Rasterizer, null, Main.GameViewMatrix.TransformationMatrix);
                        began = true;
                    }

                    for (int i = start; i < end; i++)
                    {
                        BuildAction a = proj.Actions[i];
                        if (a.Op == BuildOp.PlaceWall || a.Op == BuildOp.SlopeTile)
                            continue;

                        Vector2 screenPos = new Vector2(a.X * 16f, a.Y * 16f) - Main.screenPosition;
                        if (screenPos.X < -32 || screenPos.Y < -32 || screenPos.X > Main.screenWidth + 32 || screenPos.Y > Main.screenHeight + 32)
                            continue;

                        bool isNext = i == start;
                        Color fill = (a.Op == BuildOp.ClearTile || a.Op == BuildOp.ClearWall)
                            ? new Color(255, 120, 95, isNext ? 115 : 42)
                            : (a.Op == BuildOp.PlaceObject || a.Op == BuildOp.PlaceTorch || a.Op == BuildOp.PlaceBuffItem
                                ? new Color(255, 225, 115, isNext ? 130 : 52)
                                : new Color(105, 225, 255, isNext ? 135 : 55));

                        Main.spriteBatch.Draw(px, new Rectangle((int)screenPos.X + 1, (int)screenPos.Y + 1, 14, 14), fill);
                    }
                }

                if (began)
                    Main.spriteBatch.End();
            }
            catch { }
        }

        public override void PostUpdateEverything()
        {
            if (Main.gameMenu || Main.dedServ || Main.netMode != 0)
                return;

            // v4.0.4 Periodic Pylon backfill for already-completed Biome Towns once the guild bank can afford them!
            if (++pylonBackfillTick >= 900)
            {
                pylonBackfillTick = 0;
                TryBackfillCompletedTownPylons();
            }

            if (activeProjects.Count == 0)
                return;

            try
            {
                if (FastBrainRoamAndRally.IsBossCombatActive())
                    return;

                Player owner = Main.LocalPlayer;
                if (owner == null || !owner.active)
                    return;

                for (int pIdx = activeProjects.Count - 1; pIdx >= 0; pIdx--)
                {
                    ActiveBuildProject proj = activeProjects[pIdx];
                    if (proj == null)
                    {
                        activeProjects.RemoveAt(pIdx);
                        continue;
                    }

                    GuildMember builder = ResolveAssignedBuilder(owner, proj);
                    if (builder == null || builder.Body == null || !builder.Body.active || builder.Body.dead)
                    {
                        proj.AssigneeSlotIndex = -1;
                        continue;
                    }

                    proj.AssigneeSlotIndex = builder.SlotIndex;
                    proj.AssigneeName = builder.Name;

                    // Skip up to 12 already-satisfied/no-op actions per tick so builder never stalls on empty air
                    int skipped = 0;
                    while (proj.ActionIndex < proj.Actions.Count && skipped < 12)
                    {
                        BuildAction peek = proj.Actions[proj.ActionIndex];
                        if (IsActionNoOp(peek))
                        {
                            proj.ActionIndex++;
                            skipped++;
                        }
                        else
                        {
                            break;
                        }
                    }

                    if (proj.ActionIndex >= proj.Actions.Count)
                    {
                        FinalizeActiveProject(proj, owner, builder);
                        continue;
                    }

                    BuildAction cur = proj.Actions[proj.ActionIndex];
                    Vector2 targetWorld = new Vector2(cur.X * 16f + 8f, cur.Y * 16f + 8f);
                    float distPx = Vector2.Distance(builder.Body.Center, targetWorld);

                    // Count how many crew members (primary builder + Co-Op Helpers!) are currently in build reach!
                    int crewInRange = distPx <= BuilderReachTiles * 16f ? 1 : 0;
                    GuildMember actingHelper = null;
                    if (proj.HelperSlotIndices.Count > 0)
                    {
                        var allMembers = CompanionBridge.GetAllActiveMembers(owner);
                        for (int h = 0; h < proj.HelperSlotIndices.Count; h++)
                        {
                            int hs = proj.HelperSlotIndices[h];
                            if (hs < 0 || hs >= Main.maxPlayers) continue;
                            Player hb = Main.player[hs];
                            if (hb == null || !hb.active || hb.dead) continue;
                            if (Vector2.Distance(hb.Center, targetWorld) <= BuilderReachTiles * 16f)
                            {
                                crewInRange++;
                                if (actingHelper == null)
                                {
                                    for (int mi = 0; mi < allMembers.Count; mi++)
                                    {
                                        if (allMembers[mi].SlotIndex == hs)
                                        {
                                            actingHelper = allMembers[mi];
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    // Pause execution while ALL crew members travel to the tile (with 60s anti-stuck recovery onto dry air!)
                    if (crewInRange == 0)
                    {
                        if (++proj.TransitStallTicks >= TransitStallMaxTicks)
                        {
                            proj.TransitStallTicks = 0;
                            int safeX = Math.Clamp(cur.X, 55, Main.maxTilesX - 55);
                            int safeY = Math.Max(60, cur.Y - 3);
                            if (HasShimmerWithin(safeX, safeY, 5))
                            {
                                for (int sh = 6; sh <= 24; sh += 3)
                                {
                                    if (!HasShimmerWithin(safeX - sh, safeY, 4)) { safeX -= sh; break; }
                                    if (!HasShimmerWithin(safeX + sh, safeY, 4)) { safeX += sh; break; }
                                }
                            }
                            Vector2 safePos = new Vector2(safeX * 16f, safeY * 16f);
                            builder.Body.position = safePos;
                            builder.Body.velocity = Vector2.Zero;
                            builder.Body.fallStart = safeY;
                        }
                        continue;
                    }
                    proj.TransitStallTicks = 0;

                    bool isMega = proj.Kind == "megabuild";
                    bool fastUtility = isMega || proj.Kind == "hellbridge" || proj.Kind == "hellevator" || proj.Kind == "spawn_arena" || proj.Kind == "jungle_arena" || proj.Kind == "base_demolish" || proj.Kind == "surface_landscaping";
                    int ticksNeeded = isMega ? 2 : (fastUtility ? TicksPerUtilityAction : TicksPerBuildAction);
                    proj.ActionTickCounter += crewInRange; // Co-op crew scales build speed 2x-6x!
                    if (proj.ActionTickCounter < ticksNeeded)
                        continue;
                    proj.ActionTickCounter = 0;

                    int batchCount = isMega ? Math.Clamp(1 + crewInRange / 2, 1, 4) : 1;
                    for (int b = 0; b < batchCount && proj.ActionIndex < proj.Actions.Count; b++)
                    {
                        BuildAction stepAct = proj.Actions[proj.ActionIndex];
                        if (b > 0 && IsActionNoOp(stepAct))
                        {
                            proj.ActionIndex++;
                            continue;
                        }
                        bool didModify = ExecuteBuildAction(stepAct, owner, proj);
                        proj.ActionIndex++;

                        if (didModify)
                        {
                            proj.ExecutedActions++;
                            if (b == 0)
                            {
                                GuildMember swinger = (distPx <= BuilderReachTiles * 16f) ? builder : (actingHelper ?? builder);
                                AnimateBuilderSwing(swinger, targetWorld, stepAct.Op);
                                if (actingHelper != null && actingHelper != swinger)
                                    AnimateBuilderSwing(actingHelper, targetWorld, stepAct.Op);
                            }

                            MemberRecord rec = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(actingHelper ?? builder) : null;
                            if (rec != null)
                                rec.TilesBuilt++;
                        }

                        if (proj.Kind == "hellbridge" && GuildWorldData.Instance != null)
                        {
                            if (stepAct.X > GuildWorldData.Instance.HellbridgeLastX)
                                GuildWorldData.Instance.HellbridgeLastX = stepAct.X;
                        }
                    }

                    if (proj.ActionIndex >= proj.Actions.Count)
                        FinalizeActiveProject(proj, owner, builder);
                }
            }
            catch { }
        }

        private void TryBackfillCompletedTownPylons()
        {
            try
            {
                if (FastBrainRoamAndRally.IsBossCombatActive())
                    return;
                GuildWorldData data = GuildWorldData.Instance;
                Player owner = Main.LocalPlayer;
                if (data == null || owner == null || !owner.active || data.BuiltTowns.Count == 0)
                    return;

                for (int i = 0; i < data.BuiltTowns.Count; i++)
                {
                    BuiltTownRecord t = data.BuiltTowns[i];
                    if (t == null || !t.Completed || t.PylonPlaced || string.IsNullOrEmpty(t.BiomeKey))
                        continue;
                    if (TryInstallTownPylon(owner, t.BiomeKey))
                        return; // Install 1 per cycle cleanly
                }
            }
            catch { }
        }

        // =========================================================================
        // 1. IRONCLAD SITE SAFETY VALIDATOR
        // =========================================================================

        public static bool IsSiteSafeForBuild(int x0, int y0, int w, int h, bool allowOceanWater)
        {
            return IsSiteSafeInternal(x0, y0, w, h, allowOceanWater, 7, "");
        }

        private static bool IsSiteSafeInternal(int x0, int y0, int w, int h, bool allowOceanWater, int maxSurfaceDelta, string ignoreTownBiomeKey)
        {
            try
            {
                if (w <= 0 || h <= 0)
                    return false;

                int x1 = x0 + w;
                int y1 = y0 + h;

                if (y0 < 60 || y1 > Main.maxTilesY - 55)
                    return false;
                if (!WorldGen.InWorld(x0 - SafetyPaddingTiles, y0 - SafetyPaddingTiles, 48))
                    return false;
                if (!WorldGen.InWorld(x1 + SafetyPaddingTiles, y1 + SafetyPaddingTiles, 48))
                    return false;

                // Distance >= 125 tiles from Spawn
                if (BoxDistanceToPoint(x0, y0, x1, y1, Main.spawnTileX, Main.spawnTileY) < MinDistFromBaseTiles)
                    return false;

                // Distance >= 125 tiles from Kirito's Magic Storage Heart
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null && BoxDistanceToPoint(x0, y0, x1, y1, heart.Position.X, heart.Position.Y) < MinDistFromBaseTiles)
                    return false;

                // Distance >= 125 tiles from any existing BuiltTownRecord
                if (GuildWorldData.Instance != null)
                {
                    var towns = GuildWorldData.Instance.BuiltTowns;
                    for (int i = 0; i < towns.Count; i++)
                    {
                        BuiltTownRecord tr = towns[i];
                        if (tr == null) continue;
                        if (!string.IsNullOrEmpty(ignoreTownBiomeKey) &&
                            !tr.Completed &&
                            string.Equals(tr.BiomeKey, ignoreTownBiomeKey, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (BoxDistanceToPoint(x0, y0, x1, y1, tr.OriginX, tr.OriginY) < MinDistFromBaseTiles)
                            return false;
                    }
                }

                // Distance >= 45 tiles from Kirito's current tile position
                Player local = Main.LocalPlayer;
                if (local != null && local.active)
                {
                    int px = (int)(local.Center.X / 16f);
                    int py = (int)(local.Center.Y / 16f);
                    if (BoxDistanceToPoint(x0, y0, x1, y1, px, py) < MinDistFromPlayerTiles)
                        return false;
                }

                // Ocean Sulphurous Sea guard
                int centerX = x0 + w / 2;
                if ((allowOceanWater || centerX < 400 || centerX > Main.maxTilesX - 400) &&
                    WorldBiomeLocator.IsSulphurousOceanCoord(centerX))
                {
                    return false;
                }

                // Surface terrain flatness check (max delta <= maxSurfaceDelta via WorldBiomeLocator.FindSurfaceY)
                if (y0 < (int)Main.worldSurface && maxSurfaceDelta >= 0)
                {
                    int minSy = int.MaxValue;
                    int maxSy = int.MinValue;
                    int step = w > 40 ? 4 : 1;
                    for (int x = x0; x <= x1; x += step)
                    {
                        int sy = WorldBiomeLocator.FindSurfaceY(x);
                        if (sy < minSy) minSy = sy;
                        if (sy > maxSy) maxSy = sy;
                        if (maxSy - minSy > maxSurfaceDelta)
                            return false;
                    }
                    int endSy = WorldBiomeLocator.FindSurfaceY(x1);
                    if (endSy < minSy) minSy = endSy;
                    if (endSy > maxSy) maxSy = endSy;
                    if (maxSy - minSy > maxSurfaceDelta)
                        return false;
                }

                // Padded bounding box scan [x0 - 6 .. x0 + w + 6, y0 - 6 .. y0 + h + 6]
                int scanMinX = x0 - SafetyPaddingTiles;
                int scanMaxX = x1 + SafetyPaddingTiles;
                int scanMinY = y0 - SafetyPaddingTiles;
                int scanMaxY = y1 + SafetyPaddingTiles;

                for (int x = scanMinX; x <= scanMaxX; x++)
                {
                    for (int y = scanMinY; y <= scanMaxY; y++)
                    {
                        if (TileEntity.ByPosition.ContainsKey(new Point16(x, y)))
                            return false;

                        Tile t = Framing.GetTileSafely(x, y);

                        if (t.WallType > 0 && (Main.wallHouse[t.WallType] || Main.wallDungeon[t.WallType]))
                            return false;

                        if (t.LiquidAmount > 40 && t.LiquidType == LiquidID.Lava)
                            return false;
                        if (t.LiquidAmount > 16 && t.LiquidType == LiquidID.Shimmer)
                            return false;

                        if (t.HasTile)
                        {
                            int tt = t.TileType;
                            if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t))
                                return false;

                            if (IsProtectedStructureTile(tt))
                                return false;

                            if (TileID.Sets.Corrupt[tt] || TileID.Sets.Crimson[tt] || WorldBiomeLocator.IsSulphurousTile(tt))
                                return false;

                            if (x >= x0 && x <= x1 && y >= y0 && y <= y1 && WorldGen.CheckTileBreakability(x, y) != 0)
                                return false;
                        }

                        // Avoid drowning non-ocean interiors
                        if (!allowOceanWater && x >= x0 && x <= x1 && y >= y0 && y <= y1 - 2 &&
                            t.LiquidAmount > 128 && t.LiquidType == LiquidID.Water)
                        {
                            return false;
                        }
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double BoxDistanceToPoint(int x0, int y0, int x1, int y1, int px, int py)
        {
            int cx = Math.Clamp(px, x0, x1);
            int cy = Math.Clamp(py, y0, y1);
            double dx = px - cx;
            double dy = py - cy;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool IsProtectedStructureTile(int tt)
        {
            return tt == TileID.TeleportationPylon ||
                   tt == TileID.Tombstones ||
                   tt == TileID.ClosedDoor ||
                   tt == TileID.OpenDoor ||
                   tt == TileID.Tables ||
                   tt == TileID.Tables2 ||
                   tt == TileID.Chairs ||
                   tt == TileID.Beds ||
                   tt == TileID.WorkBenches ||
                   tt == TileID.Furnaces ||
                   tt == TileID.Anvils ||
                   tt == TileID.Hellforge ||
                   tt == TileID.BlueDungeonBrick ||
                   tt == TileID.GreenDungeonBrick ||
                   tt == TileID.PinkDungeonBrick ||
                   tt == TileID.LihzahrdBrick ||
                   tt == TileID.LihzahrdAltar;
        }

        private static bool IsProtectedCraftingStation(int tt)
        {
            return tt == TileID.Furnaces ||
                   tt == TileID.Anvils ||
                   tt == TileID.MythrilAnvil ||
                   tt == TileID.TinkerersWorkbench ||
                   tt == TileID.HeavyWorkBench ||
                   tt == TileID.AlchemyTable ||
                   tt == TileID.ImbuingStation ||
                   tt == TileID.Sawmill ||
                   tt == TileID.Loom ||
                   tt == TileID.Hellforge ||
                   tt == TileID.AdamantiteForge ||
                   tt == TileID.Kegs ||
                   tt == TileID.CrystalBall ||
                   tt == TileID.DyeVat ||
                   tt == TileID.DemonAltar ||
                   tt == TileID.TeleportationPylon ||
                   tt == TileID.Beds ||
                   tt == TileID.CookingPots ||
                   tt == TileID.BewitchingTable ||
                   tt == TileID.SharpeningStation ||
                   tt == TileID.AmmoBox ||
                   tt == TileID.WarTable ||
                   tt == TileID.SliceOfCake ||
                   tt == TileID.Extractinator ||
                   tt == TileID.ChlorophyteExtractinator ||
                   tt == TileID.Autohammer ||
                   tt == TileID.Blendomatic ||
                   tt == TileID.Solidifier ||
                   tt == TileID.MeatGrinder ||
                   tt == TileID.BoneWelder ||
                   tt == TileID.GlassKiln ||
                   tt == TileID.HoneyDispenser ||
                   tt == TileID.IceMachine ||
                   tt == TileID.LivingLoom ||
                   tt == TileID.SkyMill ||
                   tt == TileID.SteampunkBoiler ||
                   tt == TileID.LihzahrdFurnace ||
                   tt == TileID.LunarCraftingStation;
        }

        private static bool IsMagicStorageShieldedHard(int x, int y, int radiusTiles)
        {
            try
            {
                if (GuildTileSafety.IsMagicStorageShielded(x, y, radiusTiles))
                    return true;
            }
            catch { }

            // Direct belt-and-suspenders check on TileEntity.ByPosition for ANY MagicStorage entity within radius
            try
            {
                foreach (var kv in TileEntity.ByPosition)
                {
                    Point16 pos = kv.Key;
                    if (Math.Abs(pos.X - x) <= radiusTiles && Math.Abs(pos.Y - y) <= radiusTiles)
                    {
                        TileEntity te = kv.Value;
                        if (te != null)
                        {
                            string fn = te.GetType().FullName ?? "";
                            if (fn.IndexOf("MagicStorage", StringComparison.OrdinalIgnoreCase) >= 0)
                                return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool IsNearChestOrStationHard(int x, int y, int radius)
        {
            int x0 = Math.Max(10, x - radius);
            int x1 = Math.Min(Main.maxTilesX - 10, x + radius);
            int y0 = Math.Max(10, y - radius);
            int y1 = Math.Min(Main.maxTilesY - 10, y + radius);

            for (int cx = x0; cx <= x1; cx++)
            {
                for (int cy = y0; cy <= y1; cy++)
                {
                    if (TileEntity.ByPosition.ContainsKey(new Point16(cx, cy)))
                        return true;
                    Tile ct = Framing.GetTileSafely(cx, cy);
                    if (!ct.HasTile)
                        continue;
                    int tt = ct.TileType;
                    if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(ct))
                        return true;
                    if (IsProtectedCraftingStation(tt))
                        return true;
                    try
                    {
                        if (GuildTileSafety.IsChestOrContainer(cx, cy))
                            return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        private static bool IsSupportingMagicStorageTile(int x, int y)
        {
            try
            {
                foreach (var kv in TileEntity.ByPosition)
                {
                    Point16 pos = kv.Key;
                    TileEntity te = kv.Value;
                    if (te == null) continue;
                    string fn = te.GetType().FullName ?? "";
                    if (fn.IndexOf("MagicStorage", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    // Protect the entire Magic Storage block + 3-tile support shelf directly underneath it!
                    if (Math.Abs(pos.X - x) <= 3 && y >= pos.Y - 1 && y <= pos.Y + 4)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsTileProtectedAtRuntime(int x, int y, bool allowOurOwnBlueprintTile, bool enforceStationShield = false, bool enforceBossTriggerShield = false, int magicStorageShieldRadius = 12)
        {
            if (!WorldGen.InWorld(x, y, 40))
                return true;

            // IRONCLAD Magic Storage Shield on EVERY tile edit!
            if (IsMagicStorageShieldedHard(x, y, magicStorageShieldRadius))
                return true;
            if (magicStorageShieldRadius < 12 && IsSupportingMagicStorageTile(x, y))
                return true;

            try
            {
                if (GuildTileSafety.IsOccupiedOrSupportingTileEntity(x, y))
                    return true;
                if (GuildTileSafety.IsChestOrContainer(x, y))
                    return true;
            }
            catch { }

            if (TileEntity.ByPosition.ContainsKey(new Point16(x, y)))
                return true;

            if (enforceStationShield && IsNearChestOrStationHard(x, y, 6))
                return true;

            if (enforceBossTriggerShield)
            {
                try
                {
                    if (GuildTileSafety.IsNearBossTriggerOrAltar(x, y))
                        return true;
                }
                catch { }

                // Direct belt-and-suspenders 7x7 Larva & 5x5 PlanteraBulb / Altar shield
                for (int bx = x - 7; bx <= x + 7; bx++)
                {
                    for (int by = y - 7; by <= y + 7; by++)
                    {
                        if (!WorldGen.InWorld(bx, by, 20))
                            continue;
                        Tile bt = Framing.GetTileSafely(bx, by);
                        if (!bt.HasTile)
                            continue;
                        int btt = bt.TileType;
                        if (btt == TileID.Larva || btt == TileID.LihzahrdAltar || btt == TileID.DemonAltar)
                            return true;
                        if (btt == TileID.PlanteraBulb && Math.Abs(bx - x) <= 5 && Math.Abs(by - y) <= 5)
                            return true;
                    }
                }
            }

            Tile t = Framing.GetTileSafely(x, y);
            if (t.WallType > 0 && Main.wallDungeon[t.WallType])
                return true;

            if (t.HasTile)
            {
                int tt = t.TileType;
                if (TileID.Sets.BasicChest[tt] || Main.tileContainer[tt] || WorldGen.IsAContainer(t))
                    return true;
                if (WorldGen.CheckTileBreakability(x, y) != 0)
                    return true;
                if (!allowOurOwnBlueprintTile && IsProtectedStructureTile(tt))
                    return true;
                if (tt == TileID.TeleportationPylon || tt == TileID.Tombstones || tt == TileID.Hellforge ||
                    tt == TileID.BlueDungeonBrick || tt == TileID.GreenDungeonBrick || tt == TileID.PinkDungeonBrick ||
                    tt == TileID.LihzahrdBrick || tt == TileID.LihzahrdAltar || tt == TileID.DemonAltar ||
                    tt == TileID.Larva || tt == TileID.PlanteraBulb)
                {
                    return true;
                }
            }

            // Never undermine a chest, container, or TileEntity resting directly on top of (x, y)
            if (y > 41)
            {
                if (TileEntity.ByPosition.ContainsKey(new Point16(x, y - 1)))
                    return true;
                Tile above = Framing.GetTileSafely(x, y - 1);
                if (above.HasTile && (TileID.Sets.BasicChest[above.TileType] || Main.tileContainer[above.TileType] || WorldGen.IsAContainer(above)))
                    return true;
                try
                {
                    if (GuildTileSafety.IsChestOrContainer(x, y - 1) || GuildTileSafety.IsOccupiedOrSupportingTileEntity(x, y - 1))
                        return true;
                }
                catch { }
            }

            return false;
        }

        // =========================================================================
        // 2. THEMED BIOME PALETTES (ALL 8 BIOMES + WOOD/STONE FALLBACK)
        // =========================================================================

        private static string NormalizeBiomeKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Cavern";
            string s = raw.Trim().ToLowerInvariant();
            if (s == "cavern" || s == "underground" || s == "cave" || s == "caverns") return "Cavern";
            if (s == "snow" || s == "tundra" || s == "ice") return "Snow";
            if (s == "jungle") return "Jungle";
            if (s == "desert" || s == "oasis") return "Desert";
            if (s == "forest" || s == "purity" || s == "surface") return "Forest";
            if (s == "ocean" || s == "beach" || s == "sea") return "Ocean";
            if (s == "hallow" || s == "hallowed") return "Hallow";
            if (s == "mushroom" || s == "glowing_mushroom" || s == "glowshroom" || s == "shroom") return "Mushroom";
            return "";
        }

        private static BiomePalette CreateBasePalette(string biomeKey)
        {
            string key = NormalizeBiomeKey(biomeKey);
            if (key == "Cavern")
            {
                return new BiomePalette
                {
                    BiomeKey = "Cavern",
                    BlockTile = TileID.GrayBrick,
                    Wall1 = WallID.GrayBrick,
                    Wall2 = WallID.Planked,
                    WindowWall = WallID.Glass,
                    DoorStyle = 0,
                    TableTile = TileID.Tables,
                    TableStyle = 0,
                    ChairStyle = 0,
                    PlatformStyle = 43,
                    TorchStyle = 0,
                    LanternStyle = 2,
                    BeamTile = TileID.WoodenBeam,
                    PylonItemId = ItemID.TeleportationPylonUnderground,
                    PylonStyle = 3,
                    PylonType = TeleportPylonType.Underground,
                    PreferredMatItemIds = new int[] { ItemID.GrayBrick, ItemID.StoneBlock, ItemID.Wood },
                    PreferStoneFallback = true
                };
            }
            if (key == "Snow")
            {
                return new BiomePalette
                {
                    BiomeKey = "Snow",
                    BlockTile = TileID.BorealWood,
                    Wall1 = WallID.BorealWood,
                    Wall2 = WallID.SnowBrick,
                    WindowWall = WallID.Glass,
                    DoorStyle = 30,
                    TableTile = TileID.Tables,
                    TableStyle = 28,
                    ChairStyle = 30,
                    PlatformStyle = 19,
                    TorchStyle = 9,
                    LanternStyle = 29,
                    BeamTile = TileID.BorealBeam,
                    PylonItemId = ItemID.TeleportationPylonSnow,
                    PylonStyle = 6,
                    PylonType = TeleportPylonType.Snow,
                    PreferredMatItemIds = new int[] { ItemID.BorealWood },
                    PreferStoneFallback = false
                };
            }
            if (key == "Jungle")
            {
                return new BiomePalette
                {
                    BiomeKey = "Jungle",
                    BlockTile = TileID.RichMahogany,
                    Wall1 = WallID.RichMaogany, // Vanilla Terraria spelling for WallID 42
                    Wall2 = WallID.MudstoneBrick,
                    WindowWall = WallID.Glass,
                    DoorStyle = 2,
                    TableTile = TileID.Tables,
                    TableStyle = 2,
                    ChairStyle = 3,
                    PlatformStyle = 2,
                    TorchStyle = 21,
                    LanternStyle = 16,
                    BeamTile = TileID.RichMahoganyBeam,
                    PylonItemId = ItemID.TeleportationPylonJungle,
                    PylonStyle = 1,
                    PylonType = TeleportPylonType.Jungle,
                    PreferredMatItemIds = new int[] { ItemID.RichMahogany },
                    PreferStoneFallback = false
                };
            }
            if (key == "Desert")
            {
                return new BiomePalette
                {
                    BiomeKey = "Desert",
                    BlockTile = TileID.SmoothSandstone,
                    Wall1 = WallID.SmoothSandstone,
                    Wall2 = WallID.SandstoneBrick,
                    WindowWall = WallID.Glass,
                    DoorStyle = 43,
                    TableTile = TileID.Tables2,
                    TableStyle = 7,
                    ChairStyle = 43,
                    PlatformStyle = 17,
                    TorchStyle = 16,
                    LanternStyle = 44,
                    BeamTile = TileID.SandstoneColumn,
                    PylonItemId = ItemID.TeleportationPylonDesert,
                    PylonStyle = 5,
                    PylonType = TeleportPylonType.Desert,
                    PreferredMatItemIds = new int[] { ItemID.SmoothSandstone, ItemID.Sandstone },
                    PreferStoneFallback = true
                };
            }
            if (key == "Ocean")
            {
                return new BiomePalette
                {
                    BiomeKey = "Ocean",
                    BlockTile = TileID.PalmWood,
                    Wall1 = WallID.PalmWood,
                    Wall2 = WallID.Planked,
                    WindowWall = WallID.Glass,
                    DoorStyle = 29,
                    TableTile = TileID.Tables,
                    TableStyle = 26,
                    ChairStyle = 29,
                    PlatformStyle = 17,
                    TorchStyle = 17,
                    LanternStyle = 27,
                    BeamTile = TileID.WoodenBeam,
                    PylonItemId = ItemID.TeleportationPylonOcean,
                    PylonStyle = 4,
                    PylonType = TeleportPylonType.Beach,
                    PreferredMatItemIds = new int[] { ItemID.PalmWood },
                    PreferStoneFallback = false
                };
            }
            if (key == "Hallow")
            {
                return new BiomePalette
                {
                    BiomeKey = "Hallow",
                    BlockTile = TileID.Pearlwood,
                    Wall1 = WallID.Pearlwood,
                    Wall2 = WallID.PearlstoneBrick,
                    WindowWall = WallID.Glass,
                    DoorStyle = 3,
                    TableTile = TileID.Tables,
                    TableStyle = 3,
                    ChairStyle = 4,
                    PlatformStyle = 3,
                    TorchStyle = 20,
                    LanternStyle = 17,
                    BeamTile = TileID.WoodenBeam,
                    PylonItemId = ItemID.TeleportationPylonHallow,
                    PylonStyle = 2,
                    PylonType = TeleportPylonType.Hallow,
                    PreferredMatItemIds = new int[] { ItemID.Pearlwood },
                    PreferStoneFallback = false
                };
            }
            if (key == "Mushroom")
            {
                return new BiomePalette
                {
                    BiomeKey = "Mushroom",
                    BlockTile = TileID.MushroomBlock,
                    Wall1 = WallID.Mushroom,
                    Wall2 = WallID.Mushroom,
                    WindowWall = WallID.Glass,
                    DoorStyle = 6,
                    TableTile = TileID.Tables,
                    TableStyle = 27,
                    ChairStyle = 9,
                    PlatformStyle = 18,
                    TorchStyle = 22,
                    LanternStyle = 28,
                    BeamTile = TileID.MushroomBeam,
                    PylonItemId = ItemID.TeleportationPylonMushroom,
                    PylonStyle = 7,
                    PylonType = TeleportPylonType.GlowingMushroom,
                    PreferredMatItemIds = new int[] { ItemID.GlowingMushroom },
                    PreferStoneFallback = false
                };
            }

            // Default: Forest
            return new BiomePalette
            {
                BiomeKey = "Forest",
                BlockTile = TileID.WoodBlock,
                Wall1 = WallID.Wood,
                Wall2 = WallID.Planked,
                WindowWall = WallID.Glass,
                DoorStyle = 0,
                TableTile = TileID.Tables,
                TableStyle = 0,
                ChairStyle = 0,
                PlatformStyle = 0,
                TorchStyle = 0,
                LanternStyle = 0,
                BeamTile = TileID.WoodenBeam,
                PylonItemId = ItemID.TeleportationPylonPurity,
                PylonStyle = 0,
                PylonType = TeleportPylonType.SurfacePurity,
                PreferredMatItemIds = new int[] { ItemID.Wood },
                PreferStoneFallback = false
            };
        }

        private static BiomePalette ConsumeMaterialsAndResolvePalette(BiomePalette themed, out string matSummary)
        {
            matSummary = "local timber";
            if (themed == null)
                return CreateBasePalette("Forest");

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart == null)
                    return themed;

                var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                int needBlocks = 120;
                int themedTaken = 0;

                if (themed.PreferredMatItemIds != null)
                {
                    for (int i = 0; i < themed.PreferredMatItemIds.Length && themedTaken < needBlocks; i++)
                    {
                        int id = themed.PreferredMatItemIds[i];
                        if (counts.TryGetValue(id, out int avail) && avail > 0)
                        {
                            int take = Math.Min(avail, needBlocks - themedTaken);
                            Item w = MagicStorageBridge.WithdrawExact(heart, id, take, preferUnprefixed: true);
                            if (w != null && !w.IsAir)
                                themedTaken += w.stack;
                        }
                    }
                }

                // Consume up to 6 real torches if available
                int torchesTaken = 0;
                if (counts.TryGetValue(ItemID.Torch, out int tAvail) && tAvail > 0)
                {
                    int takeT = Math.Min(tAvail, 6);
                    Item wt = MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, takeT, preferUnprefixed: true);
                    if (wt != null && !wt.IsAir)
                        torchesTaken = wt.stack;
                }

                if (themedTaken >= 60 || themed.BiomeKey == "Forest" || themed.BiomeKey == "Cavern")
                {
                    if (themedTaken < needBlocks)
                    {
                        int rem = needBlocks - themedTaken;
                        int fallbackId = themed.PreferStoneFallback ? ItemID.StoneBlock : ItemID.Wood;
                        if (counts.TryGetValue(fallbackId, out int fbAvail) && fbAvail > 0)
                        {
                            int takeFb = Math.Min(fbAvail, rem);
                            Item wfb = MagicStorageBridge.WithdrawExact(heart, fallbackId, takeFb, preferUnprefixed: true);
                            if (wfb != null && !wfb.IsAir)
                                themedTaken += wfb.stack;
                        }
                    }
                    matSummary = themedTaken > 0
                        ? (themedTaken + " " + themed.BiomeKey + " mats" + (torchesTaken > 0 ? (" + " + torchesTaken + " Torches") : ""))
                        : "local " + themed.BiomeKey + " mats";
                    return themed;
                }

                // Biome-specific wood wasn't stocked -> withdraw regular Wood / StoneBlock & gracefully fall back to clean Wood/Stone tiles!
                int fallbackTaken = 0;
                int stoneTaken = 0;
                int woodTaken = 0;

                int[] fbIds = themed.PreferStoneFallback
                    ? new int[] { ItemID.StoneBlock, ItemID.Wood }
                    : new int[] { ItemID.Wood, ItemID.StoneBlock };

                for (int i = 0; i < fbIds.Length && fallbackTaken < needBlocks - themedTaken; i++)
                {
                    int id = fbIds[i];
                    if (counts.TryGetValue(id, out int avail) && avail > 0)
                    {
                        int take = Math.Min(avail, needBlocks - themedTaken - fallbackTaken);
                        Item w = MagicStorageBridge.WithdrawExact(heart, id, take, preferUnprefixed: true);
                        if (w != null && !w.IsAir)
                        {
                            fallbackTaken += w.stack;
                            if (id == ItemID.StoneBlock) stoneTaken += w.stack;
                            else woodTaken += w.stack;
                        }
                    }
                }

                bool useStoneLook = themed.PreferStoneFallback || (stoneTaken > woodTaken && stoneTaken > 0);
                var fallback = new BiomePalette
                {
                    BiomeKey = themed.BiomeKey,
                    BlockTile = useStoneLook ? TileID.GrayBrick : TileID.WoodBlock,
                    Wall1 = useStoneLook ? WallID.GrayBrick : WallID.Wood,
                    Wall2 = WallID.Planked,
                    WindowWall = WallID.Glass,
                    DoorStyle = 0,
                    TableTile = TileID.Tables,
                    TableStyle = 0,
                    ChairStyle = 0,
                    PlatformStyle = useStoneLook ? 43 : 0,
                    TorchStyle = themed.TorchStyle,
                    LanternStyle = useStoneLook ? 2 : 0,
                    BeamTile = TileID.WoodenBeam,
                    PylonItemId = themed.PylonItemId,
                    PylonStyle = themed.PylonStyle,
                    PylonType = themed.PylonType,
                    PreferredMatItemIds = themed.PreferredMatItemIds,
                    PreferStoneFallback = themed.PreferStoneFallback
                };

                int totalTaken = themedTaken + fallbackTaken;
                matSummary = totalTaken > 0
                    ? (totalTaken + (useStoneLook ? " Stone" : " Wood") + (torchesTaken > 0 ? (" + " + torchesTaken + " Torches") : ""))
                    : (useStoneLook ? "Stone fallback" : "Wood fallback");
                return fallback;
            }
            catch
            {
                return themed;
            }
        }

        // =========================================================================
        // 3. COZY 2- & 3-ROOM BIOME COTTAGE + PYLON PORCH BLUEPRINT
        // =========================================================================

        public bool QueueBuildShimmerCavernTown(Player owner, string assigneeName = "")
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            GuildWorldData data = GuildWorldData.Instance;
            if (data == null || !data.AetherFound)
                return false;

            // Remove old Cavern town record so the new Cavern Pylon Hub builds right on the dry bank of the Aether Shimmer Pool!
            BuiltTownRecord oldCav = data.FindTown("Cavern");
            if (oldCav != null)
                data.BuiltTowns.Remove(oldCav);

            return QueueBuildTown(owner, "Cavern", assigneeName, 3, true);
        }

        public bool QueueBuildTown(Player owner, string biomeKey, string assigneeName = "", int rooms = 3, bool placePylon = true)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (!CanAcceptMoreProjects)
                return false;

            string key = NormalizeBiomeKey(biomeKey);
            if (string.IsNullOrEmpty(key))
                return false;
            if (key == "Hallow" && !Main.hardMode)
                return false;

            string projId = "town_" + key.ToLowerInvariant();
            if (HasActiveProjectWithId(projId))
                return false;

            if (GuildWorldData.Instance != null && GuildWorldData.Instance.HasCompletedTown(key))
                return false;

            int clampedRooms = rooms >= 3 ? 3 : 2;
            int roofH = clampedRooms >= 3 ? (CottageHeight3Room - 1) : (CottageHeight2Room - 1);

            GuildMember builder = PickBuilderMember(owner, assigneeName, preferFortifier: false);
            if (builder == null)
                return false;

            WorldBiomeLocator.EnsureScanned();

            if (!TryFindSafeTownOrigin(key, roofH, out int ox, out int oy))
                return false;

            if (OverlapsAnyActiveProject(ox - 2, ox + CottageWidth + 6, oy - roofH, oy + 4, 8))
                return false;

            BiomePalette basePal = CreateBasePalette(key);
            BiomePalette pal = ConsumeMaterialsAndResolvePalette(basePal, out string matSummary);

            bool isOcean = key == "Ocean";
            var actions = GenerateBiomeArchitectureBlueprint(key, ox, oy, clampedRooms, pal, isOcean);
            if (actions.Count == 0)
                return false;

            ComputeActionsBounds(actions, ox, oy, out int bMinX, out int bMaxX, out int bMinY, out int bMaxY);
            string archTitle = GetArchitectureStyleTitle(key, clampedRooms);

            var proj = new ActiveBuildProject
            {
                Id = projId,
                Kind = "biome_town",
                BiomeKey = key,
                Title = archTitle,
                AssigneeStableId = builder.StableId,
                AssigneeName = builder.Name,
                AssigneeSlotIndex = builder.SlotIndex,
                OriginX = ox,
                OriginY = oy,
                BoundsMinX = bMinX,
                BoundsMaxX = bMaxX,
                BoundsMinY = bMinY,
                BoundsMaxY = bMaxY,
                Rooms = clampedRooms,
                PlacePylon = placePylon,
                Actions = actions,
                ActionIndex = 0,
                ExecutedActions = 0
            };

            // Register or replace uncompleted town record so no other build overlaps this footprint
            if (GuildWorldData.Instance != null)
            {
                BuiltTownRecord existing = GuildWorldData.Instance.FindTown(key);
                if (existing != null && !existing.Completed)
                    GuildWorldData.Instance.BuiltTowns.Remove(existing);

                var rec = new BuiltTownRecord
                {
                    BiomeKey = key,
                    OriginX = ox,
                    OriginY = oy,
                    PylonX = ox + 24,
                    PylonY = oy - 4,
                    Completed = false,
                    PylonPlaced = false
                };
                rec.RoomCentersX.Add(ox + 5);
                rec.RoomCentersY.Add(oy - 4);
                rec.RoomCentersX.Add(ox + 16);
                rec.RoomCentersY.Add(oy - 4);
                if (clampedRooms >= 3)
                {
                    rec.RoomCentersX.Add(ox + 11);
                    rec.RoomCentersY.Add(oy - 11);
                }
                GuildWorldData.Instance.BuiltTowns.Add(rec);
            }

            activeProjects.Add(proj);

            if (ShowChatUpdates())
            {
                Main.NewText(
                    "[Architect] " + builder.Name + " is heading out to build the " + archTitle +
                    " (" + matSummary + ", " + actions.Count + " build steps)!",
                    BuildChatColor);
            }

            return true;
        }

        private static string GetArchitectureStyleTitle(string biomeKey, int rooms)
        {
            if (biomeKey == "Forest") return "Forest Medieval Guild Hall (" + rooms + "R)";
            if (biomeKey == "Jungle") return "Jungle Rich Mahogany Pagoda (" + rooms + "R)";
            if (biomeKey == "Snow") return "Snow Nordic A-Frame Lodge (" + rooms + "R)";
            if (biomeKey == "Desert") return "Desert Sandstone Oasis Villa (" + rooms + "R)";
            if (biomeKey == "Cavern") return "Cavern Dwarven Stone Keep (" + rooms + "R)";
            if (biomeKey == "Ocean") return "Ocean Stilt Pier Bungalow (" + rooms + "R)";
            if (biomeKey == "Mushroom") return "Mushroom Glowing Cap Dome (" + rooms + "R)";
            if (biomeKey == "Hallow") return "Hallow Crystal Spire Hall (" + rooms + "R)";
            return biomeKey + " " + rooms + "-Room Outpost";
        }

        private bool TryFindSafeTownOrigin(string biomeKey, int roofH, out int originX, out int originY)
        {
            originX = 0;
            originY = 0;

            bool isUndergroundTarget = biomeKey == "Cavern";
            bool isOcean = biomeKey == "Ocean";
            bool isMushroom = biomeKey == "Mushroom";

            var candidates = new List<Point>(WorldBiomeLocator.GetTownCandidates(biomeKey));

            // Add fallback seeds for Forest if TownAnchors was tight
            if (candidates.Count == 0 && biomeKey == "Forest")
            {
                for (int x = 440; x < Main.maxTilesX - 440; x += 64)
                    candidates.Add(new Point(x, WorldBiomeLocator.FindSurfaceY(x)));
            }

            if (candidates.Count == 0)
                return false;

            // Sort candidates to prefer reasonably accessible distances (not edge-cramped, outside 125-tile base bubble)
            int spawnX = Main.spawnTileX;
            candidates.Sort((a, b) => Math.Abs(a.X - spawnX).CompareTo(Math.Abs(b.X - spawnX)));

            // v5.0 SHIMMER-BANK CAVERN PYLON HUB: prioritize building the Cavern Pylon Town right beside the Aether Shimmer Pool!
            if (isUndergroundTarget && GuildWorldData.Instance != null && GuildWorldData.Instance.AetherFound)
            {
                int ax = GuildWorldData.Instance.AetherX;
                int ay = GuildWorldData.Instance.AetherY;
                if (ax > 120 && ax < Main.maxTilesX - 120 && ay > (int)Main.worldSurface + 30)
                {
                    var shimmerBanks = new List<Point>(16);
                    int[] bankOffsets = new int[] { -52, 52, -64, 64, -76, 76, -42, 42 };
                    for (int bi = 0; bi < bankOffsets.Length; bi++)
                    {
                        int bx = Math.Clamp(ax + bankOffsets[bi], 95, Main.maxTilesX - 95);
                        shimmerBanks.Add(new Point(bx, ay));
                        shimmerBanks.Add(new Point(bx, Math.Max((int)Main.rockLayer + 10, ay - 12)));
                    }
                    candidates.InsertRange(0, shimmerBanks);
                }
            }

            int[] xOffsets = new int[] { 0, -10, 10, -20, 20 };
            int maxSamples = Math.Min(candidates.Count, 80);

            for (int pass = 0; pass < 2; pass++)
            {
                bool requireStrictBiomeCounts = (pass == 0);

                for (int i = 0; i < maxSamples; i++)
                {
                    Point cand = candidates[(i * candidates.Count) / maxSamples];
                    for (int oi = 0; oi < xOffsets.Length; oi++)
                    {
                        int cx = Math.Clamp(cand.X + xOffsets[oi], 90, Main.maxTilesX - 90);
                        int ox = cx - (CottageWidth / 2);
                        int oy;

                        bool treatAsSurface = !isUndergroundTarget && (!isMushroom || cand.Y < (int)Main.worldSurface);
                        if (treatAsSurface)
                        {
                            if (isOcean)
                            {
                                if (WorldBiomeLocator.IsSulphurousOceanCoord(cx))
                                    continue;
                                oy = ComputeOceanCottageFloorY(ox, CottageWidth);
                            }
                            else
                            {
                                oy = ComputeSurfaceCottageFloorY(ox, CottageWidth);
                            }
                        }
                        else
                        {
                            oy = FindUndergroundFloorY(cx, cand.Y);
                        }

                        int boxY0 = oy - roofH;
                        if (!IsSiteSafeInternal(ox, boxY0, CottageWidth, roofH + 1, isOcean, 7, biomeKey))
                            continue;

                        if (requireStrictBiomeCounts && !DoesSiteMatchBiome(biomeKey, ox + CottageWidth / 2, oy - 3))
                            continue;

                        originX = ox;
                        originY = oy;
                        return true;
                    }
                }
            }

            return false;
        }

        private static int ComputeSurfaceCottageFloorY(int ox, int width)
        {
            int highestGroundY = int.MaxValue;
            for (int dx = 0; dx < width; dx++)
            {
                int sy = WorldBiomeLocator.FindSurfaceY(ox + dx) + 3;
                if (sy < highestGroundY)
                    highestGroundY = sy;
            }
            if (highestGroundY == int.MaxValue)
                highestGroundY = (int)(Main.worldSurface * 0.72f);
            return Math.Clamp(highestGroundY, 85, Main.maxTilesY - 80);
        }

        private static int ComputeOceanCottageFloorY(int ox, int width)
        {
            int highestGroundY = int.MaxValue;
            int waterTopY = int.MaxValue;
            int startScan = Math.Max(55, (int)(Main.worldSurface * 0.35f));
            int endScan = Math.Min(Main.maxTilesY - 200, (int)(Main.worldSurface + 100));

            for (int dx = 0; dx < width; dx += 2)
            {
                int tx = Math.Clamp(ox + dx, 60, Main.maxTilesX - 60);
                for (int y = startScan; y < endScan; y++)
                {
                    Tile t = Framing.GetTileSafely(tx, y);
                    if (t.LiquidAmount >= 64 && t.LiquidType == LiquidID.Water && y < waterTopY)
                        waterTopY = y;
                    if (t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType] &&
                        t.TileType != TileID.Cloud && t.TileType != TileID.RainCloud && t.TileType != TileID.Sunplate)
                    {
                        if (y < highestGroundY)
                            highestGroundY = y;
                        break;
                    }
                }
            }

            int floorY = highestGroundY != int.MaxValue ? highestGroundY : (int)(Main.worldSurface * 0.72f);
            if (waterTopY != int.MaxValue)
                floorY = Math.Min(floorY, waterTopY - 2);
            return Math.Clamp(floorY, 85, Main.maxTilesY - 80);
        }

        private static int FindUndergroundFloorY(int cx, int seedY)
        {
            int baseY = Math.Clamp(seedY, (int)Main.worldSurface + 30, Main.maxTilesY - 240);
            for (int dy = 0; dy <= 16; dy++)
            {
                Tile t = Framing.GetTileSafely(cx, baseY + dy);
                if (t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                    return baseY + dy;
            }
            return baseY + 4;
        }

        private static bool DoesSiteMatchBiome(string biomeKey, int cx, int cy)
        {
            int snow = 0, desert = 0, jungle = 0, hallow = 0, shroom = 0, evil = 0, dungeon = 0;
            int x0 = Math.Max(10, cx - 84);
            int x1 = Math.Min(Main.maxTilesX - 10, cx + 84);
            int y0 = Math.Max(10, cy - 62);
            int y1 = Math.Min(Main.maxTilesY - 10, cy + 62);

            for (int x = x0; x <= x1; x += 2)
            {
                for (int y = y0; y <= y1; y += 2)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    if (t.WallType > 0 && Main.wallDungeon[t.WallType])
                        dungeon += 4;
                    if (!t.HasTile)
                        continue;
                    int tt = t.TileType;
                    if (tt == TileID.SnowBlock || tt == TileID.IceBlock || tt == TileID.SnowBrick)
                        snow += 4;
                    else if (tt == TileID.Sand || tt == TileID.HardenedSand || tt == TileID.Sandstone)
                        desert += 4;
                    else if (tt == TileID.JungleGrass || tt == TileID.LihzahrdBrick)
                        jungle += 4;
                    else if (tt == TileID.HallowedGrass || tt == TileID.Pearlstone || tt == TileID.Pearlsand || tt == TileID.HallowedIce || tt == TileID.HallowSandstone)
                        hallow += 4;
                    else if (tt == TileID.MushroomGrass || tt == TileID.MushroomPlants || tt == TileID.MushroomTrees)
                        shroom += 4;
                    else if (TileID.Sets.Corrupt[tt] || TileID.Sets.Crimson[tt] || WorldBiomeLocator.IsSulphurousTile(tt))
                        evil += 4;
                }
            }

            if (evil >= 200 || dungeon >= 150)
                return false;

            bool aboveSurface = cy < (int)Main.worldSurface;
            bool isOceanX = cx < 380 || cx > Main.maxTilesX - 380;

            if (biomeKey == "Cavern")
                return cy >= (int)Main.rockLayer && cy < Main.maxTilesY - 220 && snow < 1200 && desert < 1200 && jungle < 120 && hallow < 100 && shroom < 80;
            if (biomeKey == "Snow")
                return snow >= 1500;
            if (biomeKey == "Jungle")
                return jungle >= 140;
            if (biomeKey == "Desert")
                return desert >= 1500 && !isOceanX;
            if (biomeKey == "Ocean")
                return aboveSurface && isOceanX && !WorldBiomeLocator.IsSulphurousOceanCoord(cx);
            if (biomeKey == "Hallow")
                return hallow >= 125;
            if (biomeKey == "Mushroom")
                return shroom >= 100;

            // Forest
            return aboveSurface && !isOceanX && snow < 1500 && desert < 1500 && jungle < 140 && hallow < 125 && shroom < 100;
        }

        private static List<BuildAction> GenerateCottageBlueprint(int ox, int oy, int rooms, BiomePalette pal, bool isOcean)
        {
            string key = pal != null && !string.IsNullOrEmpty(pal.BiomeKey) ? pal.BiomeKey : (isOcean ? "Ocean" : "Forest");
            return GenerateBiomeArchitectureBlueprint(key, ox, oy, rooms, pal, isOcean);
        }

        private static List<BuildAction> GenerateBiomeArchitectureBlueprint(string biomeKey, int ox, int oy, int rooms, BiomePalette pal, bool isOcean)
        {
            string key = NormalizeBiomeKey(biomeKey);
            if (isOcean || key == "Ocean")
                return BuildOceanStiltBungalowBlueprint(ox, oy, rooms, pal);
            if (key == "Jungle")
                return BuildJunglePagodaBlueprint(ox, oy, rooms, pal);
            if (key == "Snow")
                return BuildSnowNordicLodgeBlueprint(ox, oy, rooms, pal);
            if (key == "Desert")
                return BuildDesertOasisVillaBlueprint(ox, oy, rooms, pal);
            if (key == "Cavern")
                return BuildCavernDwarvenKeepBlueprint(ox, oy, rooms, pal);
            if (key == "Mushroom")
                return BuildMushroomCapDomeBlueprint(ox, oy, rooms, pal);

            // Forest (Medieval SAO Guild Hall) & Hallow (Crystal Spire Hall variant)
            return BuildForestGuildHallBlueprint(ox, oy, rooms, pal, key == "Hallow");
        }

        private static void AddClearBoxAndApproaches(List<BuildAction> list, int ox, int oy, int minDx, int maxDx, int roofTopDy)
        {
            for (int dy = roofTopDy; dy <= 0; dy++)
            {
                for (int dx = minDx; dx <= maxDx; dx++)
                {
                    Tile t = Framing.GetTileSafely(ox + dx, oy + dy);
                    if (t.HasTile)
                        list.Add(MakeAction(BuildOp.ClearTile, "Clearing", ox + dx, oy + dy, 0, 0, 0));
                }
            }
            for (int dy = -3; dy <= -1; dy++)
            {
                Tile tl = Framing.GetTileSafely(ox - 1, oy + dy);
                if (tl.HasTile)
                    list.Add(MakeAction(BuildOp.ClearTile, "Clearing", ox - 1, oy + dy, 0, 0, 0));
                Tile tr = Framing.GetTileSafely(ox + CottageWidth, oy + dy);
                if (tr.HasTile)
                    list.Add(MakeAction(BuildOp.ClearTile, "Clearing", ox + CottageWidth, oy + dy, 0, 0, 0));
            }
        }

        private static void AddFoundationStilts(List<BuildAction> list, int ox, int oy, int minDx, int maxDx, int maxDepth, int loadTile, int beamTile, int beamSpacing)
        {
            for (int dx = minDx; dx <= maxDx; dx++)
            {
                bool isLoadBearing = (dx == 0 || dx == 11 || dx == 22 || dx == CottageWidth - 1 || dx == maxDx);
                bool isBeamStilt = !isLoadBearing && beamSpacing > 0 && ((dx - minDx) % beamSpacing == 0);
                if (!isLoadBearing && !isBeamStilt)
                    continue;

                int tileToUse = isLoadBearing ? loadTile : beamTile;
                for (int d = 1; d <= maxDepth; d++)
                {
                    int fy = oy + d;
                    if (fy >= Main.maxTilesY - 50)
                        break;
                    Tile ft = Framing.GetTileSafely(ox + dx, fy);
                    if (ft.HasTile && Main.tileSolid[ft.TileType] && !Main.tileSolidTop[ft.TileType])
                        break;
                    list.Add(MakeAction(BuildOp.PlaceTile, "Foundation", ox + dx, fy, tileToUse, 0, 0));
                }
            }
        }

        private static void AddStandardHousingStructureFrame(List<BuildAction> list, int ox, int oy, bool hasAttic, int floorTile, int wallTile, int ceilingTile, int porchPillarTile, int platformStyle)
        {
            // Ground floor slab (dy = 0, full width 0..28 including Pylon porch!)
            for (int dx = 0; dx < CottageWidth; dx++)
                list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + dx, oy, floorTile, 0, 0));

            // Ground-floor vertical walls (dx = 0, 11, 22): solid at dy = -6..-4, leaving dy = -3..-1 open for 3-tile doors!
            int[] wallCols = new int[] { 0, 11, 22 };
            for (int w = 0; w < wallCols.Length; w++)
            {
                int wx = wallCols[w];
                for (int dy = -4; dy >= -6; dy--)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + wx, oy + dy, wallTile, 0, 0));
            }

            // Porch outer pillar (dx = 28, dy = -1..-6)
            for (int dy = -1; dy >= -6; dy--)
                list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 28, oy + dy, porchPillarTile, 0, 0));

            // Ground ceiling / 2nd-floor slab (dy = -7, dx = 0..28; platform hatch at dx = 12..14 if 3-room)
            for (int dx = 0; dx < CottageWidth; dx++)
            {
                if (hasAttic && dx >= 12 && dx <= 14)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + dx, oy - 7, TileID.Platforms, platformStyle, 0));
                else
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + dx, oy - 7, ceilingTile, 0, 0));
            }

            if (hasAttic)
            {
                // Attic side walls (dx = 5 and dx = 18, dy = -8..-13)
                for (int dy = -8; dy >= -13; dy--)
                {
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 5, oy + dy, wallTile, 0, 0));
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 18, oy + dy, wallTile, 0, 0));
                }

                // Attic ceiling (dy = -14, dx = 5..18)
                for (int dx = 5; dx <= 18; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + dx, oy - 14, ceilingTile, 0, 0));
            }
        }

        private static void AddStandardHousingFurniture(List<BuildAction> list, int ox, int oy, bool hasAttic, BiomePalette pal, bool withFireplaceInRoom1, bool withBanners)
        {
            // 3 Doors (left exterior, center room divider, right porch exit) -> top-left at dy = -3
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 0, oy - 3, TileID.ClosedDoor, pal.DoorStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 11, oy - 3, TileID.ClosedDoor, pal.DoorStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 22, oy - 3, TileID.ClosedDoor, pal.DoorStyle, 1));

            // Room 1: Table + Chair + Optional Fireplace + Hanging Lantern + Torches
            if (withFireplaceInRoom1)
            {
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 3, oy - 2, pal.TableTile, pal.TableStyle, 1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 2, oy - 2, TileID.Chairs, pal.ChairStyle, 1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 7, oy - 2, TileID.Fireplace, 0, 1));
            }
            else
            {
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 4, oy - 2, pal.TableTile, pal.TableStyle, 1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 3, oy - 2, TileID.Chairs, pal.ChairStyle, 1));
            }
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 5, oy - 6, TileID.HangingLanterns, pal.LanternStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 2, oy - 5, TileID.Torches, pal.TorchStyle, 0));
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 9, oy - 5, TileID.Torches, pal.TorchStyle, 0));

            // Room 2: WorkBench + Table + Chair + Lantern + Torches
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 13, oy - 1, TileID.WorkBenches, 0, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 15, oy - 2, pal.TableTile, pal.TableStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 18, oy - 2, TileID.Chairs, pal.ChairStyle, -1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 16, oy - 6, TileID.HangingLanterns, pal.LanternStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 19, oy - 5, TileID.Torches, pal.TorchStyle, 0));
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 13, oy - 5, TileID.Torches, pal.TorchStyle, 0));

            // Porch Hanging Lantern (dx=27, dy=-6..-5, completely clear of Pylon footprint at dx=24..26, dy=-4..-1!)
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 27, oy - 6, TileID.HangingLanterns, pal.LanternStyle, 1));

            if (withBanners)
            {
                list.Add(MakeAction(BuildOp.PlaceObject, "Decor", ox + 3, oy - 6, TileID.Banners, 0, 1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Decor", ox + 20, oy - 6, TileID.Banners, 1, 1));
            }

            // Attic Room 3
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 7, oy - 9, pal.TableTile, pal.TableStyle, 1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Furniture", ox + 10, oy - 9, TileID.Chairs, pal.ChairStyle, -1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 11, oy - 13, TileID.HangingLanterns, pal.LanternStyle, 1));
                list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 7, oy - 12, TileID.Torches, pal.TorchStyle, 0));
                list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 16, oy - 12, TileID.Torches, pal.TorchStyle, 0));
                if (withBanners)
                {
                    list.Add(MakeAction(BuildOp.PlaceObject, "Decor", ox + 8, oy - 13, TileID.Banners, 2, 1));
                    list.Add(MakeAction(BuildOp.PlaceObject, "Decor", ox + 15, oy - 13, TileID.Banners, 0, 1));
                }
            }
        }

        // -------------------------------------------------------------------------
        // STYLE 1: FOREST (Medieval SAO Guild Hall) & HALLOW (Crystal Spire Hall)
        // -------------------------------------------------------------------------
        private static List<BuildAction> BuildForestGuildHallBlueprint(int ox, int oy, int rooms, BiomePalette pal, bool isHallow)
        {
            var list = new List<BuildAction>(760);
            bool hasAttic = rooms >= 3;
            int roofTopDy = hasAttic ? -21 : -14;

            int stoneTrim = isHallow ? TileID.PearlstoneBrick : TileID.GrayBrick;
            int timberTile = pal.BlockTile;
            int shingleTile = isHallow ? TileID.BlueDynastyShingles : TileID.RedDynastyShingles;
            int masonryWall = isHallow ? WallID.PearlstoneBrick : WallID.GrayBrick;
            int wainscotWall = isHallow ? WallID.Pearlwood : WallID.Planked;

            AddClearBoxAndApproaches(list, ox, oy, -1, CottageWidth, roofTopDy);
            AddFoundationStilts(list, ox, oy, 0, CottageWidth - 1, 10, stoneTrim, pal.BeamTile, 4);

            // Stone-trimmed floor + Stone/Timber framing
            AddStandardHousingStructureFrame(list, ox, oy, hasAttic, stoneTrim, timberTile, timberTile, pal.BeamTile, pal.PlatformStyle);

            // Stone corner pilasters at dy = -4 on exterior walls for medieval half-timber look
            list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 0, oy - 4, stoneTrim, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 22, oy - 4, stoneTrim, 0, 0));

            // Sloped shingled overhang roof + Brick Chimney stack
            if (hasAttic)
            {
                // Lower left overhanging shingled eave (dx = -1..4, dy = -8..-10)
                for (int dx = -1; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, shingleTile, 0, 0));
                for (int dx = 0; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, shingleTile, 0, 0));
                for (int dx = 1; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 10, shingleTile, 0, 0));

                // Lower right porch shingled roof overhang (dx = 19..29, dy = -8..-10)
                for (int dx = 19; dx <= 29; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, shingleTile, 0, 0));
                for (int dx = 19; dx <= 28; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, shingleTile, 0, 0));
                for (int dx = 19; dx <= 27; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 10, shingleTile, 0, 0));

                // Upper pitched shingled gable roof (dx = 3..20 overhang at dy = -14, climbing to dy = -19)
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 3, oy - 14, shingleTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 4, oy - 14, shingleTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 19, oy - 14, shingleTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 20, oy - 14, shingleTile, 0, 0));

                for (int step = 0; step < 5; step++)
                {
                    int dy = -15 - step;
                    int xMin = 4 + step;
                    int xMax = 19 - step;
                    for (int dx = xMin; dx <= xMax; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, shingleTile, 0, 0));
                }

                // Stone brick chimney hearth base perched cleanly on left roof ridge (dx = 7..9, dy = -18)
                for (int dx = 7; dx <= 9; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 18, stoneTrim, 0, 0));
            }
            else
            {
                for (int step = 0; step < 5; step++)
                {
                    int dy = -8 - step;
                    int xMin = -1 + step;
                    int xMax = CottageWidth - step;
                    for (int dx = xMin; dx <= xMax; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, shingleTile, 0, 0));
                }
                for (int dx = 7; dx <= 9; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 11, stoneTrim, 0, 0));
            }

            // Walls: Planked wainscoting + Timber/Stone + Arched Glass Windows + Chimney Flue!
            for (int dy = -1; dy >= -6; dy--)
            {
                for (int dx = 1; dx <= 10; dx++)
                {
                    bool isArchWin = (dx >= 4 && dx <= 6 && (dy == -4 || dy == -3)) || (dx == 5 && dy == -5);
                    bool isFlue = (dx == 8);
                    int wType = isArchWin ? pal.WindowWall : (isFlue ? masonryWall : (dy >= -2 ? wainscotWall : pal.Wall1));
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }
            // Divider doorway backing
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 1, wainscotWall, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 2, wainscotWall, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 3, pal.Wall1, 0, 0));

            for (int dy = -1; dy >= -6; dy--)
            {
                for (int dx = 12; dx <= 21; dx++)
                {
                    bool isArchWin = (dx >= 15 && dx <= 18 && (dy == -4 || dy == -3)) || ((dx == 16 || dx == 17) && dy == -5);
                    int wType = isArchWin ? pal.WindowWall : (dy >= -2 ? wainscotWall : pal.Wall1);
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }
            if (hasAttic)
            {
                for (int dy = -8; dy >= -13; dy--)
                {
                    for (int dx = 6; dx <= 17; dx++)
                    {
                        bool isArchWin = ((dy == -11 || dy == -10) && ((dx >= 10 && dx <= 13))) || (dy == -12 && (dx == 11 || dx == 12));
                        bool isFlue = (dx == 8);
                        int wType = isArchWin ? pal.WindowWall : (isFlue ? masonryWall : (dy >= -9 ? wainscotWall : pal.Wall1));
                        list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                    }
                }
            }

            // Furniture + Fireplace + Banners + Rooftop Chimney
            AddStandardHousingFurniture(list, ox, oy, hasAttic, pal, withFireplaceInRoom1: true, withBanners: true);
            list.Add(MakeAction(BuildOp.PlaceObject, "Roof Trim", ox + 7, oy + (hasAttic ? -21 : -14), TileID.Chimney, 0, 1));

            // Hammered roof slopes
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 1, oy - 8, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 0, oy - 9, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 1, oy - 10, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 29, oy - 8, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 28, oy - 9, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 27, oy - 10, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 3, oy - 14, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 20, oy - 14, 0, 0, 1));
                for (int step = 0; step < 5; step++)
                {
                    if (4 + step < 7 || 4 + step > 9 || (-15 - step) != -18)
                        list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 4 + step, oy - 15 - step, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 19 - step, oy - 15 - step, 0, 0, 1));
                }
            }
            else
            {
                for (int step = 0; step < 5; step++)
                {
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 1 + step, oy - 8 - step, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + CottageWidth - step, oy - 8 - step, 0, 0, 1));
                }
            }

            return list;
        }

        // -------------------------------------------------------------------------
        // STYLE 2: JUNGLE (Multi-Tiered Rich Mahogany Pagoda)
        // -------------------------------------------------------------------------
        private static List<BuildAction> BuildJunglePagodaBlueprint(int ox, int oy, int rooms, BiomePalette pal)
        {
            var list = new List<BuildAction>(780);
            bool hasAttic = rooms >= 3;
            int roofTopDy = hasAttic ? -20 : -14;

            int bodyTile = pal.BlockTile; // RichMahogany (or fallback)
            int roofTile = TileID.RedDynastyShingles;
            int corniceTile = TileID.BambooBlock;
            int bambooWall = WallID.BambooBlockWall;

            AddClearBoxAndApproaches(list, ox, oy, -2, CottageWidth + 1, roofTopDy);
            AddFoundationStilts(list, ox, oy, 0, CottageWidth - 1, 12, bodyTile, pal.BeamTile, 4);
            AddStandardHousingStructureFrame(list, ox, oy, hasAttic, bodyTile, bodyTile, bodyTile, pal.BeamTile, pal.PlatformStyle);

            // Lower Pagoda Tier Wide Curved Upturned Eaves (flaring out to dx = -2 .. 30!)
            list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox - 2, oy - 7, corniceTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox - 1, oy - 7, corniceTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 29, oy - 7, corniceTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 30, oy - 7, corniceTile, 0, 0));

            if (hasAttic)
            {
                // Left lower upturned curved wing (dx = -2..4, solid deck at dy = -8 + upturned tip at dx = -2, dy = -9)
                for (int dx = -2; dx <= 4; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, roofTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox - 2, oy - 9, roofTile, 0, 0));

                // Right lower upturned curved wing (dx = 19..30, solid deck at dy = -8 + upturned tip at dx = 30, dy = -9)
                for (int dx = 19; dx <= 30; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, roofTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 30, oy - 9, roofTile, 0, 0));

                // Upper open-air lantern balcony railings flanking the attic (dx = 2..4 and dx = 19..22 at dy = -9)
                for (int dx = 2; dx <= 4; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Decor", ox + dx, oy - 9, TileID.Platforms, pal.PlatformStyle, 0));
                for (int dx = 19; dx <= 22; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Decor", ox + dx, oy - 9, TileID.Platforms, pal.PlatformStyle, 0));

                // Upper Pagoda Tier Curved Upturned Eaves (dx = 2..21, dy = -14..-19)
                for (int dx = 2; dx <= 21; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 14, corniceTile, 0, 0));
                for (int dx = 2; dx <= 21; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 15, roofTile, 0, 0));
                for (int dx = 4; dx <= 19; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 16, roofTile, 0, 0));
                for (int dx = 6; dx <= 17; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 17, roofTile, 0, 0));
                for (int dx = 8; dx <= 15; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 18, roofTile, 0, 0));
                for (int dx = 10; dx <= 13; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 19, corniceTile, 0, 0));
                // Upturned upper pagoda wing tips!
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 2, oy - 16, roofTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 21, oy - 16, roofTile, 0, 0));
            }
            else
            {
                for (int dx = -2; dx <= 30; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, roofTile, 0, 0));
                for (int dx = 1; dx <= 27; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, roofTile, 0, 0));
                for (int dx = 4; dx <= 24; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 10, roofTile, 0, 0));
                for (int dx = 7; dx <= 21; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 11, corniceTile, 0, 0));
                for (int dx = 10; dx <= 18; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 12, roofTile, 0, 0));
                for (int dx = 12; dx <= 16; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 13, corniceTile, 0, 0));
                // Upturned pagoda wing tips!
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox - 2, oy - 9, roofTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 30, oy - 9, roofTile, 0, 0));
            }

            // Alternating Rich Mahogany + Bamboo Accent Walls with Mudstone base & wide windows
            for (int dy = -1; dy >= -6; dy--)
            {
                for (int dx = 1; dx <= 10; dx++)
                {
                    bool isWin = dx >= 4 && dx <= 7 && (dy == -4 || dy == -3);
                    int wType = isWin ? pal.WindowWall : (dy == -1 ? pal.Wall2 : ((dx % 2 == 0) ? bambooWall : pal.Wall1));
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
                for (int dx = 12; dx <= 21; dx++)
                {
                    bool isWin = dx >= 15 && dx <= 18 && (dy == -4 || dy == -3);
                    int wType = isWin ? pal.WindowWall : (dy == -1 ? pal.Wall2 : ((dx % 2 == 0) ? bambooWall : pal.Wall1));
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 1, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 2, bambooWall, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 3, pal.Wall1, 0, 0));

            if (hasAttic)
            {
                for (int dy = -8; dy >= -13; dy--)
                {
                    for (int dx = 6; dx <= 17; dx++)
                    {
                        bool isWin = (dy == -11 || dy == -10) && ((dx >= 8 && dx <= 10) || (dx >= 13 && dx <= 15));
                        int wType = isWin ? pal.WindowWall : (dy == -8 ? pal.Wall2 : ((dx % 2 == 0) ? bambooWall : pal.Wall1));
                        list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                    }
                }
            }

            AddStandardHousingFurniture(list, ox, oy, hasAttic, pal, withFireplaceInRoom1: false, withBanners: false);

            // Signature Pagoda Hanging Eave Lanterns on both tiers!
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox - 1, oy - 6, TileID.HangingLanterns, pal.LanternStyle, 1));
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 29, oy - 6, TileID.HangingLanterns, pal.LanternStyle, 1));
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 3, oy - 13, TileID.HangingLanterns, pal.LanternStyle, 1));
                list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + 20, oy - 13, TileID.HangingLanterns, pal.LanternStyle, 1));
            }

            // Curved Upturned Hammered Eaves! (Bottom-slopes 4/3 underneath tips + top-slopes 2/1 on curves!)
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 2, oy - 7, 0, 0, 4));
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 30, oy - 7, 0, 0, 3));
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 2, oy - 9, 0, 0, 1)); // upturned wing hook!
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 30, oy - 9, 0, 0, 2)); // upturned wing hook!

                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 2, oy - 14, 0, 0, 4));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 21, oy - 14, 0, 0, 3));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 2, oy - 16, 0, 0, 1)); // upper upturned hook!
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 21, oy - 16, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 4, oy - 16, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 19, oy - 16, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 6, oy - 17, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 17, oy - 17, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 8, oy - 18, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 15, oy - 18, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 10, oy - 19, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 13, oy - 19, 0, 0, 1));
            }
            else
            {
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 2, oy - 9, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 30, oy - 9, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 1, oy - 9, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 27, oy - 9, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 4, oy - 10, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 24, oy - 10, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 7, oy - 11, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 21, oy - 11, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 10, oy - 12, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 18, oy - 12, 0, 0, 1));
            }

            return list;
        }

        // -------------------------------------------------------------------------
        // STYLE 3: SNOW (Steep Nordic A-Frame Boreal Lodge)
        // -------------------------------------------------------------------------
        private static List<BuildAction> BuildSnowNordicLodgeBlueprint(int ox, int oy, int rooms, BiomePalette pal)
        {
            var list = new List<BuildAction>(780);
            bool hasAttic = rooms >= 3;
            int roofTopDy = hasAttic ? -21 : -14;

            int timberTile = pal.BlockTile; // BorealWood
            int snowCapTile = TileID.SnowBrick;
            int hearthStone = TileID.GrayBrick;

            AddClearBoxAndApproaches(list, ox, oy, -1, CottageWidth, roofTopDy);
            // Insulated stone hearth foundation
            AddFoundationStilts(list, ox, oy, 0, CottageWidth - 1, 10, hearthStone, pal.BeamTile, 4);
            AddStandardHousingStructureFrame(list, ox, oy, hasAttic, hearthStone, timberTile, timberTile, pal.BeamTile, pal.PlatformStyle);

            // Steep Tall Triangular A-Frame Pitched Roof with Snow Brick Trim!
            if (hasAttic)
            {
                // Left lower A-frame wing sweeping steeply up from dx = -1, dy = -7 to attic wall dx = 5, dy = -13
                for (int step = 0; step <= 5; step++)
                {
                    int dy = -8 - step;
                    int xLeft = -1 + step;
                    for (int dx = xLeft; dx <= 4; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, (dx == xLeft) ? snowCapTile : timberTile, 0, 0));
                }
                // Right lower A-frame wing sweeping over porch from dx = 29, dy = -8 to attic wall dx = 19, dy = -13
                for (int step = 0; step <= 5; step++)
                {
                    int dy = -8 - step;
                    int xRight = 29 - step * 2;
                    if (xRight < 19) xRight = 19;
                    for (int dx = 19; dx <= xRight; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, (dx >= xRight - 1) ? snowCapTile : timberTile, 0, 0));
                }

                // Tall pointed Nordic A-frame upper triangle climbing sharply from dy = -14 (dx = 4..19) up to ridge dy = -21 (dx = 11..12)!
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 4, oy - 14, snowCapTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 19, oy - 14, snowCapTile, 0, 0));
                for (int step = 0; step < 7; step++)
                {
                    int dy = -15 - step;
                    int xMin = 5 + step;
                    int xMax = 18 - step;
                    for (int dx = xMin; dx <= xMax; dx++)
                    {
                        bool isOuterSnow = (dx == xMin || dx == xMax || step >= 5);
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, isOuterSnow ? snowCapTile : timberTile, 0, 0));
                    }
                }
            }
            else
            {
                // 2-room tall A-frame rising from dy = -8 to pointed peak dy = -14
                for (int step = 0; step < 7; step++)
                {
                    int dy = -8 - step;
                    int xMin = -1 + step * 2;
                    int xMax = CottageWidth - step * 2;
                    if (xMin > xMax) break;
                    for (int dx = xMin; dx <= xMax; dx++)
                    {
                        bool isOuterSnow = (dx <= xMin + 1 || dx >= xMax - 1 || step >= 5);
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, isOuterSnow ? snowCapTile : timberTile, 0, 0));
                    }
                }
            }

            // Wide Glass Snow-View Windows + Boreal Wood & Snow Brick hearth walls
            for (int dy = -1; dy >= -6; dy--)
            {
                for (int dx = 1; dx <= 10; dx++)
                {
                    bool isWin = dx >= 3 && dx <= 6 && dy >= -5 && dy <= -3;
                    int wType = isWin ? pal.WindowWall : (dx >= 7 && dx <= 9 ? WallID.SnowBrick : (dy >= -2 ? pal.Wall2 : pal.Wall1));
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
                for (int dx = 12; dx <= 21; dx++)
                {
                    bool isWin = dx >= 15 && dx <= 18 && dy >= -5 && dy <= -3;
                    int wType = isWin ? pal.WindowWall : (dy >= -2 ? pal.Wall2 : pal.Wall1);
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 1, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 2, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 3, pal.Wall1, 0, 0));

            if (hasAttic)
            {
                for (int dy = -8; dy >= -13; dy--)
                {
                    for (int dx = 6; dx <= 17; dx++)
                    {
                        bool isPanoramicWin = (dy >= -12 && dy <= -10 && dx >= 9 && dx <= 14);
                        int wType = isPanoramicWin ? pal.WindowWall : (dy >= -9 ? pal.Wall2 : pal.Wall1);
                        list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                    }
                }
            }

            // Cozy indoor stone Fireplace + Boreal furniture & lighting
            AddStandardHousingFurniture(list, ox, oy, hasAttic, pal, withFireplaceInRoom1: true, withBanners: false);

            // Crisp hammered A-frame snow slopes!
            if (hasAttic)
            {
                for (int step = 0; step <= 5; step++)
                {
                    int dy = -8 - step;
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 1 + step, oy + dy, 0, 0, 2));
                    int xRight = 29 - step * 2;
                    if (xRight >= 19)
                        list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + xRight, oy + dy, 0, 0, 1));
                }
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 4, oy - 14, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 19, oy - 14, 0, 0, 1));
                for (int step = 0; step < 7; step++)
                {
                    int dy = -15 - step;
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 5 + step, oy + dy, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 18 - step, oy + dy, 0, 0, 1));
                }
            }
            else
            {
                for (int step = 0; step < 7; step++)
                {
                    int dy = -8 - step;
                    int xMin = -1 + step * 2;
                    int xMax = CottageWidth - step * 2;
                    if (xMin > xMax) break;
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + xMin, oy + dy, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + xMax, oy + dy, 0, 0, 1));
                }
            }

            return list;
        }

        // -------------------------------------------------------------------------
        // STYLE 4: DESERT (Sandstone Oasis Villa — Flat Stepped Terrace + Parapets)
        // -------------------------------------------------------------------------
        private static List<BuildAction> BuildDesertOasisVillaBlueprint(int ox, int oy, int rooms, BiomePalette pal)
        {
            var list = new List<BuildAction>(740);
            bool hasAttic = rooms >= 3;
            int roofTopDy = hasAttic ? -18 : -13;

            int sandstone = pal.BlockTile; // SmoothSandstone (or fallback)
            int brickAccent = TileID.SandstoneBrick;
            int palmTrim = TileID.PalmWood;

            AddClearBoxAndApproaches(list, ox, oy, 0, CottageWidth - 1, roofTopDy);
            AddFoundationStilts(list, ox, oy, 0, CottageWidth - 1, 10, brickAccent, pal.BeamTile, 4);
            AddStandardHousingStructureFrame(list, ox, oy, hasAttic, brickAccent, sandstone, sandstone, pal.BeamTile, pal.PlatformStyle);

            // Tall decorative Sandstone Column archway flanking Pylon porch (dx = 23 & dx = 28) + sloped arch spandrels!
            for (int dy = -1; dy >= -6; dy--)
                list.Add(MakeAction(BuildOp.PlaceTile, "Decor", ox + 23, oy + dy, pal.BeamTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Decor", ox + 24, oy - 6, sandstone, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Decor", ox + 26, oy - 6, sandstone, 0, 0));

            // Flat Stepped Middle-Eastern Terrace Roof with Palm Wood Trim & Crenellated Parapet Blocks!
            if (hasAttic)
            {
                // Lower wing flat terrace trim (dx = 0..4 and dx = 19..28)
                for (int dx = 0; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, palmTrim, 0, 0));
                for (int dx = 19; dx <= 28; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, palmTrim, 0, 0));
                // Lower terrace crenellated parapet merlons
                for (int dx = 0; dx <= 4; dx += 2) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, sandstone, 0, 0));
                for (int dx = 20; dx <= 28; dx += 2) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, sandstone, 0, 0));

                // Upper flat villa roof slab + Palm Wood frieze + crenellated parapet + small stepped cupola
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 4, oy - 14, sandstone, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 19, oy - 14, sandstone, 0, 0));
                for (int dx = 5; dx <= 18; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 15, palmTrim, 0, 0));
                for (int dx = 5; dx <= 17; dx += 2)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 16, sandstone, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 18, oy - 16, sandstone, 0, 0));
                // Stepped oasis cupola cap in center
                for (int dx = 9; dx <= 14; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 16, brickAccent, 0, 0));
                for (int dx = 10; dx <= 13; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 17, sandstone, 0, 0));
            }
            else
            {
                // 2-room flat stepped oasis terrace roof with raised central clerestory & crenellated parapets!
                for (int dx = 0; dx < CottageWidth; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, palmTrim, 0, 0));
                // Outer terrace parapets
                for (int dx = 0; dx <= 4; dx += 2) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, sandstone, 0, 0));
                for (int dx = 22; dx <= 28; dx += 2) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, sandstone, 0, 0));
                // Raised central stepped terrace block (dx = 5..21)
                for (int dx = 5; dx <= 21; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, sandstone, 0, 0));
                for (int dx = 6; dx <= 20; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 10, brickAccent, 0, 0));
                for (int dx = 6; dx <= 20; dx += 2)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 11, sandstone, 0, 0));
            }

            // Smooth Sandstone + Palm Wood pilaster trim + recessed arched windows
            for (int dy = -1; dy >= -6; dy--)
            {
                for (int dx = 1; dx <= 10; dx++)
                {
                    bool isWin = (dx >= 5 && dx <= 6 && dy >= -5 && dy <= -3);
                    bool isPilaster = (dx == 4 || dx == 7);
                    int wType = isWin ? pal.WindowWall : (isPilaster ? WallID.PalmWood : (dy >= -2 ? pal.Wall2 : pal.Wall1));
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
                for (int dx = 12; dx <= 21; dx++)
                {
                    bool isWin = (dx >= 16 && dx <= 17 && dy >= -5 && dy <= -3);
                    bool isPilaster = (dx == 15 || dx == 18);
                    int wType = isWin ? pal.WindowWall : (isPilaster ? WallID.PalmWood : (dy >= -2 ? pal.Wall2 : pal.Wall1));
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 1, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 2, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 3, pal.Wall1, 0, 0));

            if (hasAttic)
            {
                for (int dy = -8; dy >= -13; dy--)
                {
                    for (int dx = 6; dx <= 17; dx++)
                    {
                        bool isWin = (dy >= -12 && dy <= -10) && ((dx >= 8 && dx <= 9) || (dx >= 14 && dx <= 15));
                        bool isPilaster = (dx == 7 || dx == 10 || dx == 13 || dx == 16);
                        int wType = isWin ? pal.WindowWall : (isPilaster ? WallID.PalmWood : (dy >= -9 ? pal.Wall2 : pal.Wall1));
                        list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                    }
                }
            }

            AddStandardHousingFurniture(list, ox, oy, hasAttic, pal, withFireplaceInRoom1: false, withBanners: false);

            // Warm rooftop desert parapet torches!
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 1, oy - 9, TileID.Torches, pal.TorchStyle, 0));
            list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 27, oy - 9, TileID.Torches, pal.TorchStyle, 0));

            // Sculpted archway spandrels on Pylon porch (bottom slopes 3 & 4) + cupola bevels
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 24, oy - 6, 0, 0, 4));
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 26, oy - 6, 0, 0, 3));
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 10, oy - 17, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 13, oy - 17, 0, 0, 1));
            }

            return list;
        }

        // -------------------------------------------------------------------------
        // STYLE 5: CAVERN (Dwarven Stone Brick Keep — Battlements + Vaulted Corbels)
        // -------------------------------------------------------------------------
        private static List<BuildAction> BuildCavernDwarvenKeepBlueprint(int ox, int oy, int rooms, BiomePalette pal)
        {
            var list = new List<BuildAction>(760);
            bool hasAttic = rooms >= 3;
            int roofTopDy = hasAttic ? -18 : -12;

            int brickTile = pal.BlockTile; // GrayBrick
            int slabTile = TileID.StoneSlab;

            AddClearBoxAndApproaches(list, ox, oy, 0, CottageWidth - 1, roofTopDy);
            AddFoundationStilts(list, ox, oy, 0, CottageWidth - 1, 10, slabTile, brickTile, 4);
            AddStandardHousingStructureFrame(list, ox, oy, hasAttic, slabTile, brickTile, slabTile, brickTile, pal.PlatformStyle);

            // Fortified stone arch header on porch
            list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 23, oy - 6, slabTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 27, oy - 6, slabTile, 0, 0));

            // Recessed Vaulted Ceiling Corners inside EVERY chamber!
            list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 1, oy - 6, brickTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 10, oy - 6, brickTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 12, oy - 6, brickTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 21, oy - 6, brickTile, 0, 0));
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 6, oy - 13, brickTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Frame", ox + 17, oy - 13, brickTile, 0, 0));
            }

            // Heavy Crenellated Castle Battlements across the top!
            if (hasAttic)
            {
                // Lower left & right fortified bastion parapets with raised corner watchtowers
                for (int dx = 0; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, brickTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 0, oy - 9, slabTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 1, oy - 9, slabTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 3, oy - 9, slabTile, 0, 0));

                for (int dx = 19; dx <= 28; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, brickTile, 0, 0));
                for (int dx = 20; dx <= 28; dx += 2) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, slabTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 27, oy - 9, slabTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 28, oy - 10, slabTile, 0, 0));

                // Upper Keep Rampart + Heavy Double-High Crenellated Battlements (dx = 4..19, dy = -15..-17)
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 4, oy - 14, slabTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 19, oy - 14, slabTile, 0, 0));
                for (int dx = 4; dx <= 19; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 15, brickTile, 0, 0));
                // Alternating merlons (2 wide, 1 embrasure gap)
                int[] merlons = new int[] { 4, 5, 7, 8, 11, 12, 15, 16, 18, 19 };
                for (int m = 0; m < merlons.Length; m++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + merlons[m], oy - 16, slabTile, 0, 0));
                // Corner keep turret crowns
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 4, oy - 17, slabTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 19, oy - 17, slabTile, 0, 0));
            }
            else
            {
                for (int dx = 0; dx < CottageWidth; dx++)
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, brickTile, 0, 0));
                for (int dx = 0; dx < CottageWidth; dx += 3)
                {
                    list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, slabTile, 0, 0));
                    if (dx + 1 < CottageWidth)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx + 1, oy - 9, slabTile, 0, 0));
                }
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 0, oy - 10, slabTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 28, oy - 10, slabTile, 0, 0));
            }

            // Stone Slab + Gray Brick Keep Masonry & Fortress Arrow-Slit Windows
            for (int dy = -1; dy >= -6; dy--)
            {
                for (int dx = 1; dx <= 10; dx++)
                {
                    bool isSlit = (dx == 5 && dy >= -5 && dy <= -3);
                    bool isHearthBack = (dx >= 7 && dx <= 9);
                    int wType = isSlit ? pal.WindowWall : (isHearthBack ? WallID.StoneSlab : (dy >= -2 ? WallID.StoneSlab : pal.Wall1));
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
                for (int dx = 12; dx <= 21; dx++)
                {
                    bool isSlit = ((dx == 15 || dx == 18) && dy >= -5 && dy <= -3);
                    int wType = isSlit ? pal.WindowWall : (dy >= -2 ? WallID.StoneSlab : pal.Wall1);
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                }
            }
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 1, WallID.StoneSlab, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 2, WallID.StoneSlab, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 3, pal.Wall1, 0, 0));

            if (hasAttic)
            {
                for (int dy = -8; dy >= -13; dy--)
                {
                    for (int dx = 6; dx <= 17; dx++)
                    {
                        bool isSlit = ((dx == 9 || dx == 14) && dy >= -12 && dy <= -10);
                        int wType = isSlit ? pal.WindowWall : (dy >= -9 ? WallID.StoneSlab : pal.Wall1);
                        list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wType, 0, 0));
                    }
                }
            }

            // Dwarven Forge Hearth + Keep Banners + Furniture
            AddStandardHousingFurniture(list, ox, oy, hasAttic, pal, withFireplaceInRoom1: true, withBanners: true);

            // Battlement watchfire torches in embrasures
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 6, oy - 16, TileID.Torches, pal.TorchStyle, 0));
                list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 17, oy - 16, TileID.Torches, pal.TorchStyle, 0));
            }
            else
            {
                list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 2, oy - 9, TileID.Torches, pal.TorchStyle, 0));
                list.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", ox + 26, oy - 9, TileID.Torches, pal.TorchStyle, 0));
            }

            // Hammer vaulted ceiling corbels inside rooms & porch arch!
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 1, oy - 6, 0, 0, 4));
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 10, oy - 6, 0, 0, 3));
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 12, oy - 6, 0, 0, 4));
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 21, oy - 6, 0, 0, 3));
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 23, oy - 6, 0, 0, 4));
            list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 27, oy - 6, 0, 0, 3));
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 6, oy - 13, 0, 0, 4));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 17, oy - 13, 0, 0, 3));
            }

            return list;
        }

        // -------------------------------------------------------------------------
        // STYLE 6A: OCEAN (Elevated Stilt Pier Bungalow + Extended Fishing Pier Deck)
        // -------------------------------------------------------------------------
        private static List<BuildAction> BuildOceanStiltBungalowBlueprint(int ox, int oy, int rooms, BiomePalette pal)
        {
            var list = new List<BuildAction>(780);
            bool hasAttic = rooms >= 3;
            int roofTopDy = hasAttic ? -19 : -12;

            int palmTile = pal.BlockTile; // PalmWood
            int pierMaxDx = CottageWidth + 5; // Extended 6-tile wooden fishing pier deck (dx = 29..34, inside 6-tile safety pad!)

            AddClearBoxAndApproaches(list, ox, oy, -1, CottageWidth, roofTopDy);
            // Clear above extended fishing pier deck
            for (int dx = CottageWidth; dx <= pierMaxDx; dx++)
            {
                for (int dy = -5; dy <= 0; dy++)
                {
                    Tile t = Framing.GetTileSafely(ox + dx, oy + dy);
                    if (t.HasTile)
                        list.Add(MakeAction(BuildOp.ClearTile, "Clearing", ox + dx, oy + dy, 0, 0, 0));
                }
            }

            // Tall timber pier stilts extending cleanly into water (depth up to 26 tiles!)
            AddFoundationStilts(list, ox, oy, 0, pierMaxDx, 26, palmTile, pal.BeamTile, 3);

            // Standard 2/3-room bungalow frame + extended fishing pier deck!
            AddStandardHousingStructureFrame(list, ox, oy, hasAttic, palmTile, palmTile, palmTile, pal.BeamTile, pal.PlatformStyle);

            // Extended wooden fishing pier deck (dx = 29..34, dy = 0) + mooring bollard + fishing lantern post
            for (int dx = CottageWidth; dx <= pierMaxDx; dx++)
                list.Add(MakeAction(BuildOp.PlaceTile, "Pier Deck", ox + dx, oy, palmTile, 0, 0));
            // Pier railing & lantern post at far end
            for (int dy = -1; dy >= -4; dy--)
                list.Add(MakeAction(BuildOp.PlaceTile, "Pier Deck", ox + pierMaxDx, oy + dy, pal.BeamTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Pier Deck", ox + pierMaxDx, oy - 5, palmTile, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceTile, "Pier Deck", ox + pierMaxDx - 1, oy - 5, palmTile, 0, 0));

            // Breezy low-slope tropical veranda roof with wide overhangs
            if (hasAttic)
            {
                for (int dx = -1; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, palmTile, 0, 0));
                for (int dx = 1; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, palmTile, 0, 0));
                for (int dx = 19; dx <= 29; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, palmTile, 0, 0));
                for (int dx = 19; dx <= 27; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, palmTile, 0, 0));

                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 3, oy - 14, palmTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 4, oy - 14, palmTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 19, oy - 14, palmTile, 0, 0));
                list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + 20, oy - 14, palmTile, 0, 0));
                for (int step = 0; step < 4; step++)
                {
                    int dy = -15 - step;
                    for (int dx = 4 + step * 2; dx <= 19 - step * 2; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, palmTile, 0, 0));
                }
            }
            else
            {
                for (int step = 0; step < 4; step++)
                {
                    int dy = -8 - step;
                    for (int dx = -1 + step * 2; dx <= CottageWidth - step * 2; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, palmTile, 0, 0));
                }
            }

            // Wide breezy ocean-view glass windows + Palm Wood siding
            AddRoomWalls(list, ox, oy, 1, 10, -6, -1, 3, 8, -5, -3, pal);
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 1, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 2, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 3, pal.Wall1, 0, 0));
            AddRoomWalls(list, ox, oy, 12, 21, -6, -1, 14, 19, -5, -3, pal);
            if (hasAttic)
                AddRoomWalls(list, ox, oy, 6, 17, -13, -8, 8, 15, -12, -10, pal);

            AddStandardHousingFurniture(list, ox, oy, hasAttic, pal, withFireplaceInRoom1: false, withBanners: false);
            // Pier hanging lantern over the fishing dock!
            list.Add(MakeAction(BuildOp.PlaceObject, "Lighting", ox + pierMaxDx - 1, oy - 4, TileID.HangingLanterns, pal.LanternStyle, 1));

            // Sloped tropical veranda trim
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 1, oy - 8, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 1, oy - 9, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 29, oy - 8, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 27, oy - 9, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 3, oy - 14, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 20, oy - 14, 0, 0, 1));
                for (int step = 0; step < 4; step++)
                {
                    int xL = 4 + step * 2;
                    int xR = 19 - step * 2;
                    if (xL < xR)
                    {
                        list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + xL, oy - 15 - step, 0, 0, 2));
                        list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + xR, oy - 15 - step, 0, 0, 1));
                    }
                }
            }
            else
            {
                for (int step = 0; step < 4; step++)
                {
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 1 + step * 2, oy - 8 - step, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + CottageWidth - step * 2, oy - 8 - step, 0, 0, 1));
                }
            }

            return list;
        }

        // -------------------------------------------------------------------------
        // STYLE 6B: MUSHROOM (Curved Glowing Mushroom Cap Dome)
        // -------------------------------------------------------------------------
        private static List<BuildAction> BuildMushroomCapDomeBlueprint(int ox, int oy, int rooms, BiomePalette pal)
        {
            var list = new List<BuildAction>(740);
            bool hasAttic = rooms >= 3;
            int roofTopDy = hasAttic ? -20 : -14;

            int capTile = pal.BlockTile; // MushroomBlock

            AddClearBoxAndApproaches(list, ox, oy, -2, CottageWidth + 1, roofTopDy);
            AddFoundationStilts(list, ox, oy, 0, CottageWidth - 1, 10, capTile, pal.BeamTile, 4);
            AddStandardHousingStructureFrame(list, ox, oy, hasAttic, capTile, capTile, capTile, pal.BeamTile, pal.PlatformStyle);

            // Curved Stepped/Sloped Glowing Mushroom Cap Dome Roof!
            if (hasAttic)
            {
                // Lower fungal shelf caps flanking attic
                for (int dx = -2; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, capTile, 0, 0));
                for (int dx = -1; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, capTile, 0, 0));
                for (int dx = 1; dx <= 4; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 10, capTile, 0, 0));

                for (int dx = 19; dx <= 30; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 8, capTile, 0, 0));
                for (int dx = 19; dx <= 29; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 9, capTile, 0, 0));
                for (int dx = 19; dx <= 26; dx++) list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy - 10, capTile, 0, 0));

                // Upper rounded Mushroom Cap Dome arching smoothly from dx = 2..21 up to crown dx = 8..15!
                int[] domeL = new int[] { 2, 2, 3, 5, 7, 9 };
                int[] domeR = new int[] { 21, 21, 20, 18, 16, 14 };
                for (int s = 0; s < domeL.Length; s++)
                {
                    int dy = -14 - s;
                    for (int dx = domeL[s]; dx <= domeR[s]; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, capTile, 0, 0));
                }
            }
            else
            {
                // Iconic wide Glowing Mushroom Cap Dome across full cottage width (dy = -8..-14)
                int[] domeL = new int[] { -2, -2, -1, 1, 4, 8, 11 };
                int[] domeR = new int[] { 30, 30, 29, 27, 24, 20, 17 };
                for (int s = 0; s < domeL.Length; s++)
                {
                    int dy = -8 - s;
                    for (int dx = domeL[s]; dx <= domeR[s]; dx++)
                        list.Add(MakeAction(BuildOp.PlaceTile, "Roof", ox + dx, oy + dy, capTile, 0, 0));
                }
            }

            // Glowing Mushroom Walls + Porthole Glass Windows
            AddRoomWalls(list, ox, oy, 1, 10, -6, -1, 5, 6, -4, -3, pal);
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 1, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 2, pal.Wall2, 0, 0));
            list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + 11, oy - 3, pal.Wall1, 0, 0));
            AddRoomWalls(list, ox, oy, 12, 21, -6, -1, 16, 17, -4, -3, pal);
            if (hasAttic)
                AddRoomWalls(list, ox, oy, 6, 17, -13, -8, 10, 13, -11, -10, pal);

            AddStandardHousingFurniture(list, ox, oy, hasAttic, pal, withFireplaceInRoom1: false, withBanners: false);

            // Sculpt smooth dome curvature with hammered top & underside cap-gill slopes!
            if (hasAttic)
            {
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 2, oy - 8, 0, 0, 4));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 1, oy - 9, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 1, oy - 10, 0, 0, 2));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 30, oy - 8, 0, 0, 3));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 29, oy - 9, 0, 0, 1));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 26, oy - 10, 0, 0, 1));

                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 2, oy - 14, 0, 0, 4));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 21, oy - 14, 0, 0, 3));
                int[] domeL = new int[] { 2, 3, 5, 7, 9 };
                int[] domeR = new int[] { 21, 20, 18, 16, 14 };
                for (int s = 0; s < domeL.Length; s++)
                {
                    int dy = -15 - s;
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + domeL[s], oy + dy, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + domeR[s], oy + dy, 0, 0, 1));
                }
            }
            else
            {
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox - 2, oy - 8, 0, 0, 4));
                list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + 30, oy - 8, 0, 0, 3));
                int[] domeL = new int[] { -2, -1, 1, 4, 8, 11 };
                int[] domeR = new int[] { 30, 29, 27, 24, 20, 17 };
                for (int s = 0; s < domeL.Length; s++)
                {
                    int dy = -9 - s;
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + domeL[s], oy + dy, 0, 0, 2));
                    list.Add(MakeAction(BuildOp.SlopeTile, "Roof Trim", ox + domeR[s], oy + dy, 0, 0, 1));
                }
            }

            return list;
        }

        private static void AddRoomWalls(List<BuildAction> list, int ox, int oy, int minDx, int maxDx, int minDy, int maxDy, int winX0, int winX1, int winY0, int winY1, BiomePalette pal)
        {
            for (int dy = maxDy; dy >= minDy; dy--)
            {
                for (int dx = minDx; dx <= maxDx; dx++)
                {
                    bool isWin = dx >= winX0 && dx <= winX1 && dy >= winY0 && dy <= winY1;
                    int wallType = isWin ? pal.WindowWall : (dy >= maxDy - 1 ? pal.Wall2 : pal.Wall1);
                    list.Add(MakeAction(BuildOp.PlaceWall, "Walls", ox + dx, oy + dy, wallType, 0, 0));
                }
            }
        }

        // =========================================================================
        // 4. OPTIMAL 31-NPC HAPPINESS PAIRING, RELOCATION & PYLON PLACEMENT
        // =========================================================================

        public int RelocateHappyNpcsToTown(Player owner, string biomeKey, List<string> explicitNpcNames = null)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return 0;

            string key = NormalizeBiomeKey(biomeKey);
            if (string.IsNullOrEmpty(key) || GuildWorldData.Instance == null)
                return 0;

            BuiltTownRecord town = GuildWorldData.Instance.FindTown(key);
            if (town == null || town.RoomCentersX.Count == 0 || town.RoomCentersY.Count == 0)
                return 0;

            int roomCount = Math.Min(town.RoomCentersX.Count, town.RoomCentersY.Count);
            int maxResidents = Math.Min(roomCount, 3);
            if (key == "Desert" && (explicitNpcNames == null || explicitNpcNames.Count == 0))
                maxResidents = Math.Min(roomCount, 2);

            var candidates = ResolveCandidateNpcsForTown(key, explicitNpcNames, maxResidents);
            if (candidates.Count == 0)
                return 0;

            int moved = 0;
            var usedRoomIndices = new HashSet<int>();
            var usedNpcTypes = new HashSet<int>();
            var newlyMovedTypes = new HashSet<int>();

            // Preserve any optimal resident already housed inside one of this cottage's rooms
            if (explicitNpcNames == null || explicitNpcNames.Count == 0)
            {
                for (int r = 0; r < roomCount; r++)
                {
                    int rx = town.RoomCentersX[r];
                    int ry = town.RoomCentersY[r];
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        NPC n = candidates[c];
                        if (n == null || !n.active || n.homeless || usedNpcTypes.Contains(n.type))
                            continue;
                        if (Math.Abs(n.homeTileX - rx) <= 5 && Math.Abs(n.homeTileY - (ry + 4)) <= 4)
                        {
                            usedRoomIndices.Add(r);
                            usedNpcTypes.Add(n.type);
                            if (!town.AssignedNpcTypes.Contains(n.type))
                                town.AssignedNpcTypes.Add(n.type);
                            break;
                        }
                    }
                }
            }

            for (int c = 0; c < candidates.Count && usedNpcTypes.Count < maxResidents; c++)
            {
                NPC npc = candidates[c];
                if (npc == null || !npc.active || usedNpcTypes.Contains(npc.type))
                    continue;

                // Try every open room center in this cottage
                for (int r = 0; r < roomCount; r++)
                {
                    if (usedRoomIndices.Contains(r))
                        continue;

                    int rx = town.RoomCentersX[r];
                    int ry = town.RoomCentersY[r];
                    if (!WorldGen.InWorld(rx, ry, 30))
                        continue;

                    try
                    {
                        if (!WorldGen.StartRoomCheck(rx, ry))
                            continue;
                        if (!WorldGen.RoomNeeds(npc.type))
                            continue;

                        WorldGen.ScoreRoom(-1, npc.type);
                        if (WorldGen.hiScore <= 0)
                            continue;

                        WorldGen.moveRoom(rx, ry, npc.whoAmI);
                        int hx = (npc.homeTileX > 20 && npc.homeTileX < Main.maxTilesX - 20) ? npc.homeTileX : rx;
                        int hy = (npc.homeTileY > 20 && npc.homeTileY < Main.maxTilesY - 20) ? npc.homeTileY : (ry + 3);
                        npc.position = new Vector2(hx * 16f, (hy - 3) * 16f);
                        npc.velocity = Vector2.Zero;
                        npc.homeless = false;

                        usedRoomIndices.Add(r);
                        usedNpcTypes.Add(npc.type);
                        newlyMovedTypes.Add(npc.type);
                        if (!town.AssignedNpcTypes.Contains(npc.type))
                            town.AssignedNpcTypes.Add(npc.type);
                        moved++;
                        break;
                    }
                    catch { }
                }
            }

            if (moved > 0)
            {
                TownShopBridge.ClearCache();
                if (ShowChatUpdates())
                {
                    var names = new List<string>();
                    foreach (int nt in newlyMovedTypes)
                    {
                        string nm = Lang.GetNPCNameValue(nt);
                        if (!string.IsNullOrWhiteSpace(nm)) names.Add(nm);
                    }
                    Main.NewText(
                        "[Architect] Moved " + string.Join(", ", names) + " into the " + key + " cottage for happy shop discounts!",
                        BuildChatColor);
                }
            }

            return moved;
        }

        private static List<NPC> ResolveCandidateNpcsForTown(string biomeKey, List<string> explicitNpcNames, int maxNeeded)
        {
            var result = new List<NPC>();
            var addedTypes = new HashSet<int>();

            // Collect all alive town NPCs
            var aliveByType = new Dictionary<int, NPC>();
            var allAlive = new List<NPC>();
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active || !n.isLikeATownNPC || NPCID.Sets.IsTownPet[n.type])
                    continue;
                if (!aliveByType.ContainsKey(n.type))
                {
                    aliveByType[n.type] = n;
                    allAlive.Add(n);
                }
            }

            // 1. Explicit user/LLM requested NPC names take top priority
            if (explicitNpcNames != null && explicitNpcNames.Count > 0)
            {
                for (int i = 0; i < explicitNpcNames.Count; i++)
                {
                    string q = (explicitNpcNames[i] ?? "").Trim();
                    if (string.IsNullOrEmpty(q)) continue;
                    NPC matched = FindNpcByNameQuery(allAlive, q);
                    if (matched != null && addedTypes.Add(matched.type))
                        result.Add(matched);
                }
                return result;
            }

            // 2. Curated optimal happiness roster for this biome
            GetOptimalNpcSpecs(biomeKey, out NpcPrefSpec[] primary, out NpcPrefSpec[] fallback);

            for (int i = 0; i < primary.Length && result.Count < maxNeeded; i++)
            {
                NPC n = ResolveNpcSpec(primary[i], aliveByType, allAlive);
                if (n != null && !IsNpcLockedToOtherCompletedTown(n.type, biomeKey) && addedTypes.Add(n.type))
                    result.Add(n);
            }

            // 3. Fallback happy neighbors if < maxNeeded (and never steal from another completed town!)
            for (int i = 0; i < fallback.Length && result.Count < maxNeeded; i++)
            {
                NPC n = ResolveNpcSpec(fallback[i], aliveByType, allAlive);
                if (n != null && !IsNpcLockedToOtherCompletedTown(n.type, biomeKey) && addedTypes.Add(n.type))
                    result.Add(n);
            }

            // 4. If still fewer than 2 residents (needed for Pylon), bring in any unassigned alive town NPC (preferring vendors!)
            if (result.Count < Math.Min(2, maxNeeded))
            {
                for (int i = 0; i < allAlive.Count && result.Count < Math.Min(2, maxNeeded); i++)
                {
                    NPC n = allAlive[i];
                    if (addedTypes.Contains(n.type) || IsNpcLockedToOtherCompletedTown(n.type, biomeKey))
                        continue;
                    if (!IsTownShopkeeper(n))
                        continue;
                    if (addedTypes.Add(n.type))
                        result.Add(n);
                }
                for (int i = 0; i < allAlive.Count && result.Count < Math.Min(2, maxNeeded); i++)
                {
                    NPC n = allAlive[i];
                    if (addedTypes.Contains(n.type) || IsNpcLockedToOtherCompletedTown(n.type, biomeKey))
                        continue;
                    if (addedTypes.Add(n.type))
                        result.Add(n);
                }
            }

            return result;
        }

        private static void GetOptimalNpcSpecs(string biomeKey, out NpcPrefSpec[] primary, out NpcPrefSpec[] fallback)
        {
            if (biomeKey == "Cavern")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.GoblinTinkerer),
                    NpcPrefSpec.Vanilla(NPCID.Mechanic),
                    NpcPrefSpec.Vanilla(NPCID.DyeTrader)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Demolitionist),
                    NpcPrefSpec.Vanilla(NPCID.DD2Bartender),
                    NpcPrefSpec.Vanilla(NPCID.Clothier)
                };
                return;
            }
            if (biomeKey == "Snow")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Modded("AlchemistNPCLite", "Tinkerer"),
                    NpcPrefSpec.Modded("AlchemistNPCLite", "Operator")
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Mechanic),
                    NpcPrefSpec.Vanilla(NPCID.GoblinTinkerer),
                    NpcPrefSpec.Vanilla(NPCID.Cyborg),
                    NpcPrefSpec.Vanilla(NPCID.Steampunker),
                    NpcPrefSpec.Vanilla(NPCID.TaxCollector)
                };
                return;
            }
            if (biomeKey == "Jungle")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Dryad),
                    NpcPrefSpec.Vanilla(NPCID.WitchDoctor),
                    NpcPrefSpec.Vanilla(NPCID.Painter)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Guide),
                    NpcPrefSpec.Vanilla(NPCID.BestiaryGirl)
                };
                return;
            }
            if (biomeKey == "Desert")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.ArmsDealer),
                    NpcPrefSpec.Vanilla(NPCID.Nurse)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.DyeTrader),
                    NpcPrefSpec.Vanilla(NPCID.Steampunker)
                };
                return;
            }
            if (biomeKey == "Forest")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Modded("AlchemistNPCLite", "Jeweler"),
                    NpcPrefSpec.Vanilla(NPCID.Merchant),
                    NpcPrefSpec.Vanilla(NPCID.BestiaryGirl)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Golfer),
                    NpcPrefSpec.Vanilla(NPCID.Guide)
                };
                return;
            }
            if (biomeKey == "Ocean")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Modded("Fargowiltas", "Abominationn"),
                    NpcPrefSpec.Modded("Fargowiltas", "Mutant"),
                    NpcPrefSpec.Modded("Fargowiltas", "Deviantt")
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Angler),
                    NpcPrefSpec.Vanilla(NPCID.Stylist),
                    NpcPrefSpec.Vanilla(NPCID.Pirate),
                    NpcPrefSpec.Vanilla(NPCID.PartyGirl),
                    NpcPrefSpec.Vanilla(NPCID.BestiaryGirl)
                };
                return;
            }
            if (biomeKey == "Hallow")
            {
                primary = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.PartyGirl),
                    NpcPrefSpec.Modded("AlchemistNPCLite", "Musician"),
                    NpcPrefSpec.Vanilla(NPCID.Wizard)
                };
                fallback = new NpcPrefSpec[]
                {
                    NpcPrefSpec.Vanilla(NPCID.Nurse),
                    NpcPrefSpec.Vanilla(NPCID.DD2Bartender)
                };
                return;
            }

            // Mushroom
            primary = new NpcPrefSpec[]
            {
                NpcPrefSpec.Vanilla(NPCID.Truffle),
                NpcPrefSpec.Vanilla(NPCID.Guide)
            };
            fallback = new NpcPrefSpec[]
            {
                NpcPrefSpec.Vanilla(NPCID.Demolitionist),
                NpcPrefSpec.Vanilla(NPCID.DD2Bartender),
                NpcPrefSpec.Vanilla(NPCID.Dryad)
            };
        }

        private static NPC ResolveNpcSpec(NpcPrefSpec spec, Dictionary<int, NPC> aliveByType, List<NPC> allAlive)
        {
            if (spec == null)
                return null;

            if (spec.VanillaType > 0)
                return aliveByType.TryGetValue(spec.VanillaType, out NPC v) ? v : null;

            try
            {
                if (!string.IsNullOrEmpty(spec.ModName) && !string.IsNullOrEmpty(spec.ModNpcName) &&
                    ModLoader.TryGetMod(spec.ModName, out Mod mod) &&
                    mod.TryFind<ModNPC>(spec.ModNpcName, out ModNPC modNpc))
                {
                    if (aliveByType.TryGetValue(modNpc.Type, out NPC mn))
                        return mn;
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(spec.FallbackDisplayName))
                return FindNpcByNameQuery(allAlive, spec.FallbackDisplayName);

            return null;
        }

        private static NPC FindNpcByNameQuery(List<NPC> allAlive, string query)
        {
            string q = query.Trim();
            NPC partial = null;
            for (int i = 0; i < allAlive.Count; i++)
            {
                NPC n = allAlive[i];
                string typeName = Lang.GetNPCNameValue(n.type) ?? "";
                string modName = n.ModNPC != null ? (n.ModNPC.Name ?? "") : "";
                string given = n.GivenName ?? "";

                if (string.Equals(typeName, q, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(modName, q, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(given, q, StringComparison.OrdinalIgnoreCase))
                {
                    return n;
                }
                if (partial == null &&
                    (typeName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     modName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    partial = n;
                }
            }
            return partial;
        }

        private static bool IsNpcLockedToOtherCompletedTown(int npcType, string currentBiomeKey)
        {
            if (GuildWorldData.Instance == null)
                return false;
            var towns = GuildWorldData.Instance.BuiltTowns;
            for (int i = 0; i < towns.Count; i++)
            {
                BuiltTownRecord t = towns[i];
                if (t == null || !t.Completed)
                    continue;
                if (string.Equals(t.BiomeKey, currentBiomeKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (t.AssignedNpcTypes.Contains(npcType))
                    return true;
            }
            return false;
        }

        private static bool IsTownShopkeeper(NPC npc)
        {
            if (npc == null || !npc.active || !npc.isLikeATownNPC || NPCID.Sets.IsTownPet[npc.type])
                return false;
            if (npc.type == NPCID.Guide || npc.type == NPCID.Angler || npc.type == NPCID.Nurse ||
                npc.type == NPCID.TaxCollector || npc.type == NPCID.OldMan)
            {
                return false;
            }
            return true;
        }

        public bool TryInstallTownPylon(Player owner, string biomeKey)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;

            string key = NormalizeBiomeKey(biomeKey);
            if (string.IsNullOrEmpty(key) || GuildWorldData.Instance == null)
                return false;

            BuiltTownRecord town = GuildWorldData.Instance.FindTown(key);
            if (town == null || !town.Completed)
                return false;

            BiomePalette pal = CreateBasePalette(key);
            int topLeftX = town.PylonX;
            int topLeftY = town.PylonY;
            if (!WorldGen.InWorld(topLeftX, topLeftY, 20))
                return false;

            // Already placed at this exact town porch?
            Tile existing = Framing.GetTileSafely(topLeftX, topLeftY);
            if (existing.HasTile && existing.TileType == TileID.TeleportationPylon)
            {
                if (TETeleportationPylon.Find(topLeftX, topLeftY) < 0)
                    TETeleportationPylon.Place(topLeftX, topLeftY);
                if (Main.PylonSystem != null)
                    Main.PylonSystem.RequestImmediateUpdate();
                town.PylonPlaced = true;
                return true;
            }

            // Terraria only allows 1 pylon per biome type across the world
            if (Main.PylonSystem != null && Main.PylonSystem.HasPylonOfType(pal.PylonType))
                return false;

            Point16 pylonPos = new Point16(topLeftX + 1, topLeftY + 2);

            // Ensure at least 2 NPCs live & stand at this town so DoesPositionHaveEnoughNPCs(2, pylonPos) passes!
            EnsureTownResidentsPresent(town);
            if (!TeleportPylonsSystem.DoesPositionHaveEnoughNPCs(2, pylonPos))
            {
                RelocateHappyNpcsToTown(owner, key, null);
                EnsureTownResidentsPresent(town);
            }
            if (!TeleportPylonsSystem.DoesPositionHaveEnoughNPCs(2, pylonPos))
                return false;

            TileEntity heart = MagicStorageBridge.FindStorageHeart();
            if (heart == null)
                return false;

            // Pick the happiest alive shopkeeper living in/near this town
            NPC happiestVendor = FindHappiestTownVendor(owner, town);
            if (happiestVendor == null)
                return false;

            // Option A: Already have an unfavorited pylon of this biome in Magic Storage
            Item withdrawnPylon = null;
            bool boughtFromNpc = false;
            long spentCopper = 0L;

            var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
            if (counts.TryGetValue(pal.PylonItemId, out int havePylon) && havePylon > 0)
            {
                withdrawnPylon = MagicStorageBridge.WithdrawExact(heart, pal.PylonItemId, 1, preferUnprefixed: true);
            }

            // Option B: Authentically purchase from the happiest town vendor respecting Kirito's Gold Reserve!
            if (withdrawnPylon == null || withdrawnPylon.IsAir)
            {
                long reserveCopper = (GuildAIConfig.Instance != null ? GuildAIConfig.Instance.GoldReserveForKirito : 25) * 10000L;
                if (!TownShopBridge.TryBuyBiomePylon(owner, heart, happiestVendor, pylonPos, pal.PylonItemId, pal.PylonType, reserveCopper, out spentCopper))
                    return false;
                boughtFromNpc = true;
            }

            // Place the Pylon tile + register live TETeleportationPylon
            bool placed = PlacePylonTileAndEntity(topLeftX, topLeftY, pal);
            if (!placed)
            {
                // Rollback so ZERO gold or pylons are ever lost!
                if (withdrawnPylon != null && !withdrawnPylon.IsAir)
                    MagicStorageBridge.DepositOrDrop(heart, withdrawnPylon, owner);
                else if (boughtFromNpc && spentCopper > 0L)
                    MagicStorageBridge.DepositCopperCoins(heart, spentCopper, owner);
                return false;
            }

            town.PylonPlaced = true;

            try
            {
                Vector2 pWorld = new Vector2((topLeftX + 1.5f) * 16f, (topLeftY + 2f) * 16f);
                SoundEngine.PlaySound(SoundID.Item4, pWorld);
                for (int d = 0; d < 18; d++)
                    Dust.NewDust(new Vector2(topLeftX * 16f, topLeftY * 16f), 48, 64, DustID.MagicMirror);
            }
            catch { }

            if (ShowChatUpdates())
            {
                string src = boughtFromNpc
                    ? ("bought from " + happiestVendor.GivenOrTypeName + " for " + FormatCoins(spentCopper))
                    : "installed from Magic Storage";
                Main.NewText("[Architect] " + key + " Pylon " + src + " and linked to the Pylon Network!", PylonChatColor);
            }

            return true;
        }

        private static void EnsureTownResidentsPresent(BuiltTownRecord town)
        {
            if (town == null)
                return;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active || !n.isLikeATownNPC || NPCID.Sets.IsTownPet[n.type])
                    continue;
                if (n.homeless)
                    continue;

                bool belongs = town.AssignedNpcTypes.Contains(n.type) ||
                               (Math.Abs(n.homeTileX - (town.OriginX + 12)) <= 24 && Math.Abs(n.homeTileY - town.OriginY) <= 20);
                if (!belongs)
                    continue;

                Vector2 homeWorld = new Vector2(n.homeTileX * 16f, (n.homeTileY - 3) * 16f);
                if (Vector2.Distance(n.position, homeWorld) > 18f * 16f)
                {
                    n.position = homeWorld;
                    n.velocity = Vector2.Zero;
                }
            }
        }

        private static NPC FindHappiestTownVendor(Player owner, BuiltTownRecord town)
        {
            NPC best = null;
            double bestPrice = double.MaxValue;

            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (!IsTownShopkeeper(n))
                    continue;

                bool nearTown = town.AssignedNpcTypes.Contains(n.type) ||
                                (!n.homeless && Math.Abs(n.homeTileX - (town.OriginX + 12)) <= 32 && Math.Abs(n.homeTileY - town.OriginY) <= 24) ||
                                (Math.Abs((int)(n.Center.X / 16f) - (town.OriginX + 12)) <= 36 && Math.Abs((int)(n.Center.Y / 16f) - town.OriginY) <= 28);
                if (!nearTown)
                    continue;

                ShoppingSettings settings = TownShopBridge.EvaluateNpcHappinessAtHome(n, owner);
                if (settings.PriceAdjustment < bestPrice)
                {
                    bestPrice = settings.PriceAdjustment;
                    best = n;
                }
            }
            return best;
        }

        private static bool PlacePylonTileAndEntity(int topLeftX, int topLeftY, BiomePalette pal)
        {
            try
            {
                // Ensure 3 solid porch floor tiles underneath (y = topLeftY + 4)
                for (int dx = 0; dx < 3; dx++)
                {
                    int fx = topLeftX + dx;
                    int fy = topLeftY + 4;
                    Tile ft = Framing.GetTileSafely(fx, fy);
                    if (!ft.HasTile || !Main.tileSolid[ft.TileType] || Main.tileSolidTop[ft.TileType])
                    {
                        WorldGen.PlaceTile(fx, fy, pal.BlockTile, true, true, -1, 0);
                        WorldGen.SquareTileFrame(fx, fy, true);
                    }
                }

                // Clear any stray non-protected tiles inside the 3x4 Pylon area
                for (int dx = 0; dx < 3; dx++)
                {
                    for (int dy = 0; dy < 4; dy++)
                    {
                        int px = topLeftX + dx;
                        int py = topLeftY + dy;
                        if (TileEntity.ByPosition.ContainsKey(new Point16(px, py)))
                            return false;
                        Tile pt = Framing.GetTileSafely(px, py);
                        if (pt.HasTile)
                        {
                            if (TileID.Sets.BasicChest[pt.TileType] || Main.tileContainer[pt.TileType])
                                return false;
                            WorldGen.KillTile(px, py, false, false, true);
                        }
                    }
                }

                // Place 3x4 Teleportation Pylon via exact origin (topLeftX + 1, topLeftY + 3)
                WorldGen.PlaceObject(topLeftX + 1, topLeftY + 3, TileID.TeleportationPylon, false, pal.PylonStyle);

                Tile check = Framing.GetTileSafely(topLeftX, topLeftY);
                if (!check.HasTile || check.TileType != TileID.TeleportationPylon)
                    return false;

                // Register live TETeleportationPylon so Main.PylonSystem sees it immediately!
                if (TETeleportationPylon.Find(topLeftX, topLeftY) < 0)
                    TETeleportationPylon.Place(topLeftX, topLeftY);
                if (Main.PylonSystem != null)
                    Main.PylonSystem.RequestImmediateUpdate();

                return true;
            }
            catch
            {
                return false;
            }
        }

        // =========================================================================
        // 5. CONTINUOUS EXPERT LAVA-SLIME-PROOF WoF HELLBRIDGE & SURFACE ARENA
        // =========================================================================

        public bool QueueBuildHellbridge(Player owner, string assigneeName = "", int lengthTiles = 1400)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (!CanAcceptMoreProjects || HasActiveProjectWithId("hellbridge"))
                return false;

            GuildMember builder = PickBuilderMember(owner, assigneeName, preferFortifier: true);
            if (builder == null)
                return false;

            GuildWorldData data = GuildWorldData.Instance;
            int defaultStartX = Math.Max(120, Main.maxTilesX / 2 - 700);
            int startX = (data != null && data.HellbridgeLastX >= 110 && data.HellbridgeLastX < Main.maxTilesX - 130)
                ? data.HellbridgeLastX
                : defaultStartX;

            int clampedLen = Math.Clamp(lengthTiles, 50, 2400);
            int endX = Math.Min(Main.maxTilesX - 110, startX + clampedLen);
            if (endX - startX < 20)
            {
                if (data != null) data.HellbridgeDone = true;
                return false;
            }

            int bridgeY = (data != null && data.HellbridgeY >= Main.maxTilesY - 190 && data.HellbridgeY <= Main.maxTilesY - 75)
                ? data.HellbridgeY
                : PickSafeHellbridgeY(startX, Math.Min(endX, startX + 240));

            if (data != null)
            {
                data.HellbridgeY = bridgeY;
                if (data.HellbridgeLastX < startX)
                    data.HellbridgeLastX = startX;
            }

            // Consume real StoneBlock / AshBlock + Torches + optional Campfires from Magic Storage
            int bridgeTileType = TileID.Ash;
            int campfiresReserved = 0;
            int blocksConsumed = 0;
            int torchesConsumed = 0;
            var reservedBuffs = new Dictionary<int, int>();

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    int ashAvail = counts.TryGetValue(ItemID.AshBlock, out int av) ? av : 0;
                    int stoneAvail = counts.TryGetValue(ItemID.StoneBlock, out int sv) ? sv : 0;
                    int blockNeed = Math.Min(endX - startX, 500);

                    if (stoneAvail >= ashAvail && stoneAvail > 0)
                    {
                        bridgeTileType = TileID.Stone;
                        Item w = MagicStorageBridge.WithdrawExact(heart, ItemID.StoneBlock, Math.Min(stoneAvail, blockNeed), preferUnprefixed: true);
                        if (w != null && !w.IsAir) blocksConsumed = w.stack;
                    }
                    else if (ashAvail > 0)
                    {
                        bridgeTileType = TileID.Ash;
                        Item w = MagicStorageBridge.WithdrawExact(heart, ItemID.AshBlock, Math.Min(ashAvail, blockNeed), preferUnprefixed: true);
                        if (w != null && !w.IsAir) blocksConsumed = w.stack;
                    }

                    int torchNeed = Math.Max(1, (endX - startX) / 20);
                    if (counts.TryGetValue(ItemID.Torch, out int tv) && tv > 0)
                    {
                        Item wt = MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, Math.Min(tv, torchNeed), preferUnprefixed: true);
                        if (wt != null && !wt.IsAir) torchesConsumed = wt.stack;
                    }

                    int campNeed = Math.Max(1, (endX - startX) / 90);
                    if (counts.TryGetValue(ItemID.Campfire, out int cv) && cv > 0)
                    {
                        Item wc = MagicStorageBridge.WithdrawExact(heart, ItemID.Campfire, Math.Min(cv, campNeed), preferUnprefixed: true);
                        if (wc != null && !wc.IsAir)
                        {
                            campfiresReserved = wc.stack;
                            reservedBuffs[ItemID.Campfire] = wc.stack;
                        }
                    }
                }
            }
            catch { }

            var actions = new List<BuildAction>((endX - startX) * 3);
            int campfiresScheduled = 0;

            for (int x = startX; x <= endX; x++)
            {
                int rel = x - startX;
                bool isDrainGap = (rel % 24 == 23); // Expert Lava-Slime-proof 1-tile lava drain gap every 24 tiles!

                // Clear 6 tiles of headroom (skipping Hellforges, Shadow Chests, TileEntities, unbreakable tiles!)
                for (int dy = -6; dy <= -1; dy++)
                {
                    int cy = bridgeY + dy;
                    Tile t = Framing.GetTileSafely(x, cy);
                    if (t.HasTile && !IsTileProtectedAtRuntime(x, cy, false))
                        actions.Add(MakeAction(BuildOp.ClearTile, "Headroom", x, cy, 0, 0, 0));
                }

                // Floor line at bridgeY
                if (!IsTileProtectedAtRuntime(x, bridgeY, false))
                {
                    if (isDrainGap)
                    {
                        Tile ft = Framing.GetTileSafely(x, bridgeY);
                        if (ft.HasTile)
                            actions.Add(MakeAction(BuildOp.ClearTile, "Drain Gap", x, bridgeY, 0, 0, 0));
                    }
                    else
                    {
                        Tile ft = Framing.GetTileSafely(x, bridgeY);
                        if (!ft.HasTile || !Main.tileSolid[ft.TileType] || Main.tileSolidTop[ft.TileType])
                            actions.Add(MakeAction(BuildOp.PlaceTile, "Bridge", x, bridgeY, bridgeTileType, 0, 0));
                    }
                }

                // Torch every 20 tiles (on a safe solid segment)
                if (!isDrainGap && rel % 20 == 10 && !IsTileProtectedAtRuntime(x, bridgeY - 1, false))
                {
                    actions.Add(MakeAction(BuildOp.PlaceWall, "Lighting", x, bridgeY - 1, WallID.GrayBrick, 0, 0));
                    actions.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", x, bridgeY - 1, TileID.Torches, 0, 0));
                }

                // Campfire every 90 tiles if stocked in Magic Storage — placed at (x - 2) AFTER all 3 floor columns (x-2, x-1, x) are cleared & built!
                int campLeftX = x - 2;
                int campRel = campLeftX - startX;
                if (campfiresScheduled < campfiresReserved && campRel >= 45 && campRel % 90 == 45 &&
                    (campRel % 24) < 20 && campLeftX >= startX &&
                    !IsTileProtectedAtRuntime(campLeftX, bridgeY - 1, false) &&
                    !IsTileProtectedAtRuntime(campLeftX + 1, bridgeY - 1, false) &&
                    !IsTileProtectedAtRuntime(campLeftX + 2, bridgeY - 1, false))
                {
                    actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", campLeftX, bridgeY - 2, TileID.Campfire, 0, ItemID.Campfire));
                    campfiresScheduled++;
                }
            }

            if (actions.Count == 0)
            {
                if (data != null)
                {
                    data.HellbridgeLastX = endX;
                    if (endX >= Math.Min(Main.maxTilesX - 200, defaultStartX + 1380))
                        data.HellbridgeDone = true;
                }
                return false;
            }

            ComputeActionsBounds(actions, startX, bridgeY, out int bMinX, out int bMaxX, out int bMinY, out int bMaxY);
            if (OverlapsAnyActiveProject(bMinX, bMaxX, bMinY, bMaxY, 4))
                return false;

            activeProjects.Add(new ActiveBuildProject
            {
                Id = "hellbridge",
                Kind = "hellbridge",
                BiomeKey = "Underworld",
                Title = "WoF Hellbridge (" + (endX - startX) + "t East)",
                AssigneeStableId = builder.StableId,
                AssigneeName = builder.Name,
                AssigneeSlotIndex = builder.SlotIndex,
                OriginX = startX,
                OriginY = bridgeY,
                BoundsMinX = bMinX,
                BoundsMaxX = bMaxX,
                BoundsMinY = bMinY,
                BoundsMaxY = bMaxY,
                HellbridgeTargetEndX = endX,
                Actions = actions,
                ActionIndex = 0,
                ExecutedActions = 0,
                ReservedBuffItems = reservedBuffs
            });

            if (ShowChatUpdates())
            {
                string blockLabel = bridgeTileType == TileID.Stone ? "Stone" : "Ash";
                Main.NewText(
                    "[Architect] " + builder.Name + " is extending the lava-drain WoF Hellbridge (" +
                    (endX - startX) + " tiles East using " + (blocksConsumed > 0 ? (blocksConsumed + " " + blockLabel) : blockLabel) +
                    (torchesConsumed > 0 ? (" + " + torchesConsumed + " Torches") : "") + ")!",
                    BuildChatColor);
            }

            return true;
        }

        private static int PickSafeHellbridgeY(int startX, int sampleEndX)
        {
            int bestY = Main.maxTilesY - 125;
            int bestScore = int.MinValue;

            for (int y = Main.maxTilesY - 145; y <= Main.maxTilesY - 105; y += 4)
            {
                int score = 0;
                for (int x = startX; x <= sampleEndX; x += 8)
                {
                    Tile t = Framing.GetTileSafely(x, y);
                    Tile above = Framing.GetTileSafely(x, y - 3);
                    if (t.LiquidAmount > 40 && t.LiquidType == LiquidID.Lava) score -= 8;
                    if (above.LiquidAmount > 40 && above.LiquidType == LiquidID.Lava) score -= 12;
                    if (!t.HasTile && !above.HasTile) score += 3;
                    if (t.HasTile && (t.TileType == TileID.ObsidianBrick || t.TileType == TileID.HellstoneBrick)) score -= 4;
                }
                score -= Math.Abs(y - (Main.maxTilesY - 125));
                if (score > bestScore)
                {
                    bestScore = score;
                    bestY = y;
                }
            }
            return bestY;
        }

        public bool QueueBuildArena(Player owner, string assigneeName = "")
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (!CanAcceptMoreProjects || HasActiveProjectWithId("surface_arena"))
                return false;

            GuildMember builder = PickBuilderMember(owner, assigneeName, preferFortifier: true);
            if (builder == null)
                return false;

            WorldBiomeLocator.EnsureScanned();

            if (!TryFindSafeArenaOrigin(out int x0, out int tier0Y))
                return false;

            int tier1Y = tier0Y - ArenaTierSpacing;
            int tier2Y = tier0Y - ArenaTierSpacing * 2;
            int[] tiers = new int[] { tier0Y, tier1Y, tier2Y };

            // Withdraw real platforms/wood/torches + unfavorited buff stations from Magic Storage
            int platConsumed = 0;
            int torchConsumed = 0;
            var reservedBuffs = new Dictionary<int, int>();

            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                if (heart != null)
                {
                    var counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                    int needPlat = ArenaWidth * 3;
                    if (counts.TryGetValue(ItemID.WoodPlatform, out int pv) && pv > 0)
                    {
                        Item wp = MagicStorageBridge.WithdrawExact(heart, ItemID.WoodPlatform, Math.Min(pv, needPlat), preferUnprefixed: true);
                        if (wp != null && !wp.IsAir) platConsumed += wp.stack;
                    }
                    if (platConsumed < needPlat && counts.TryGetValue(ItemID.Wood, out int wv) && wv > 0)
                    {
                        int woodNeed = (needPlat - platConsumed + 1) / 2;
                        Item ww = MagicStorageBridge.WithdrawExact(heart, ItemID.Wood, Math.Min(wv, woodNeed), preferUnprefixed: true);
                        if (ww != null && !ww.IsAir) platConsumed += ww.stack * 2;
                    }
                    if (counts.TryGetValue(ItemID.Torch, out int tv) && tv > 0)
                    {
                        Item wt = MagicStorageBridge.WithdrawExact(heart, ItemID.Torch, Math.Min(tv, 24), preferUnprefixed: true);
                        if (wt != null && !wt.IsAir) torchConsumed = wt.stack;
                    }

                    WithdrawBuffStation(heart, counts, ItemID.Campfire, 3, reservedBuffs);
                    WithdrawBuffStation(heart, counts, ItemID.HeartLantern, 3, reservedBuffs);
                    WithdrawBuffStation(heart, counts, ItemID.StarinaBottle, 3, reservedBuffs);
                    WithdrawBuffStation(heart, counts, ItemID.Sunflower, 3, reservedBuffs);
                    WithdrawBuffStation(heart, counts, ItemID.CatBast, 2, reservedBuffs);
                }
            }
            catch { }

            var actions = new List<BuildAction>(640);

            // 3 horizontal platform tiers (150 tiles wide, spaced 14 tiles vertically)
            for (int ti = 0; ti < tiers.Length; ti++)
            {
                int ty = tiers[ti];
                string phase = "Tier " + (ti + 1);
                for (int dx = 0; dx < ArenaWidth; dx++)
                {
                    int tx = x0 + dx;
                    if (IsTileProtectedAtRuntime(tx, ty, false))
                        continue;

                    Tile existing = Framing.GetTileSafely(tx, ty);
                    if (existing.HasTile && existing.TileType != TileID.Platforms)
                        actions.Add(MakeAction(BuildOp.ClearTile, phase, tx, ty, 0, 0, 0));

                    actions.Add(MakeAction(BuildOp.PlaceTile, phase, tx, ty, TileID.Platforms, 0, 0));

                    // Torches every 20 tiles on tiers 1 and 2 (at 10,30,50,70,90,110,130 — cleanly clear of buff station offsets!)
                    if (ti < 2 && dx >= 10 && dx <= ArenaWidth - 10 && dx % 20 == 10 && !IsTileProtectedAtRuntime(tx, ty - 1, false))
                    {
                        actions.Add(MakeAction(BuildOp.PlaceWall, "Lighting", tx, ty - 1, WallID.Wood, 0, 0));
                        actions.Add(MakeAction(BuildOp.PlaceTorch, "Lighting", tx, ty - 1, TileID.Torches, 0, 0));
                    }
                }
            }

            // Place withdrawn Arena Buff Stations cleanly!
            int[] stationOffsets = new int[] { 75, 35, 115 };

            // Campfires (3x2 on solid 3-tile pads on Tier 1)
            int camps = reservedBuffs.TryGetValue(ItemID.Campfire, out int cc) ? cc : 0;
            for (int i = 0; i < camps && i < stationOffsets.Length; i++)
            {
                int sx = x0 + stationOffsets[i] - 1;
                for (int b = 0; b < 3; b++)
                    actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx + b, tier0Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", sx, tier0Y - 2, TileID.Campfire, 0, ItemID.Campfire));
            }

            // Heart Lanterns (1x2 hanging under solid WoodBlock on Tier 2)
            int hearts = reservedBuffs.TryGetValue(ItemID.HeartLantern, out int hc) ? hc : 0;
            for (int i = 0; i < hearts && i < stationOffsets.Length; i++)
            {
                int sx = x0 + stationOffsets[i] - 4;
                actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx, tier1Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", sx, tier1Y + 1, TileID.HangingLanterns, 9, ItemID.HeartLantern));
            }

            // Star in a Bottles (1x2 hanging under solid WoodBlock on Tier 2)
            int stars = reservedBuffs.TryGetValue(ItemID.StarinaBottle, out int sc) ? sc : 0;
            for (int i = 0; i < stars && i < stationOffsets.Length; i++)
            {
                int sx = x0 + stationOffsets[i] + 4;
                actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx, tier1Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", sx, tier1Y + 1, TileID.HangingLanterns, 7, ItemID.StarinaBottle));
            }

            // Bast Statues (2x3 on solid 2-tile pads on Tier 2)
            int basts = reservedBuffs.TryGetValue(ItemID.CatBast, out int bc) ? bc : 0;
            int[] bastOffsets = new int[] { 55, 95 };
            for (int i = 0; i < basts && i < bastOffsets.Length; i++)
            {
                int sx = x0 + bastOffsets[i];
                actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx, tier1Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceTile, "Buffs", sx + 1, tier1Y, TileID.WoodBlock, 0, 0));
                actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", sx, tier1Y - 3, TileID.CatBast, 0, ItemID.CatBast));
            }

            // Sunflowers (2x4 on natural grass beneath the arena!)
            int flowers = reservedBuffs.TryGetValue(ItemID.Sunflower, out int fc) ? fc : 0;
            for (int i = 0; i < flowers && i < stationOffsets.Length; i++)
            {
                if (TryFindGrassSpot(x0 + stationOffsets[i], 14, out int gx, out int gy))
                    actions.Add(MakeAction(BuildOp.PlaceBuffItem, "Buffs", gx, gy - 4, TileID.Sunflower, 0, ItemID.Sunflower));
            }

            ComputeActionsBounds(actions, x0 + ArenaWidth / 2, tier0Y, out int bMinX, out int bMaxX, out int bMinY, out int bMaxY);
            if (OverlapsAnyActiveProject(bMinX, bMaxX, bMinY, bMaxY, 6))
                return false;

            activeProjects.Add(new ActiveBuildProject
            {
                Id = "surface_arena",
                Kind = "surface_arena",
                BiomeKey = "Forest",
                Title = "Surface 3-Tier Boss Arena",
                AssigneeStableId = builder.StableId,
                AssigneeName = builder.Name,
                AssigneeSlotIndex = builder.SlotIndex,
                OriginX = x0 + ArenaWidth / 2,
                OriginY = tier0Y,
                BoundsMinX = bMinX,
                BoundsMaxX = bMaxX,
                BoundsMinY = bMinY,
                BoundsMaxY = bMaxY,
                Actions = actions,
                ActionIndex = 0,
                ExecutedActions = 0,
                ReservedBuffItems = reservedBuffs
            });

            if (ShowChatUpdates())
            {
                Main.NewText(
                    "[Architect] " + builder.Name + " is building the 150-tile 3-tier Surface Boss Arena (" +
                    (platConsumed > 0 ? (platConsumed + " Platforms") : "Wood Platforms") +
                    (torchConsumed > 0 ? (" + " + torchConsumed + " Torches") : "") + ")!",
                    BuildChatColor);
            }

            return true;
        }

        internal bool QueueExternalProject(
            Player owner,
            string id,
            string kind,
            string title,
            string assigneeName,
            int originX,
            int originY,
            List<BuildAction> actions,
            Dictionary<int, int> reservedBuffs,
            Action<Player, string> onComplete)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (!CanAcceptMoreProjects)
                return false;
            if (string.IsNullOrWhiteSpace(id) || HasActiveProjectWithId(id))
                return false;
            if (actions == null || actions.Count == 0)
                return false;

            ComputeActionsBounds(actions, originX, originY, out int bMinX, out int bMaxX, out int bMinY, out int bMaxY);
            if (OverlapsAnyActiveProject(bMinX, bMaxX, bMinY, bMaxY, 4))
                return false;

            string safeKind = kind ?? "external";
            bool preferFortifier = safeKind == "spawn_arena" || safeKind == "jungle_arena" || safeKind == "hellevator" || safeKind == "hellbridge";
            GuildMember builder = PickBuilderMember(owner, assigneeName, preferFortifier);
            if (builder == null)
                return false;

            bool allowNearSpawn = safeKind == "base_renovation" || safeKind == "base_demolish" || safeKind == "spawn_arena" || safeKind == "megabuild";

            var proj = new ActiveBuildProject
            {
                Id = id,
                Kind = safeKind,
                BiomeKey = "",
                Title = string.IsNullOrWhiteSpace(title) ? id : title,
                AssigneeStableId = builder.StableId,
                AssigneeName = builder.Name,
                AssigneeSlotIndex = builder.SlotIndex,
                OriginX = originX,
                OriginY = originY,
                BoundsMinX = bMinX,
                BoundsMaxX = bMaxX,
                BoundsMinY = bMinY,
                BoundsMaxY = bMaxY,
                AllowNearSpawn = allowNearSpawn,
                Actions = actions,
                ActionIndex = 0,
                ExecutedActions = 0,
                ReservedBuffItems = reservedBuffs != null ? new Dictionary<int, int>(reservedBuffs) : new Dictionary<int, int>(),
                OnComplete = onComplete
            };

            activeProjects.Add(proj);

            if (ShowChatUpdates())
            {
                Main.NewText(
                    "[Architect] " + builder.Name + " started project: " + proj.Title + " (" + actions.Count + " build steps)!",
                    BuildChatColor);
            }

            return true;
        }

        private bool TryFindSafeArenaOrigin(out int x0, out int tier0Y)
        {
            x0 = 0;
            tier0Y = 0;

            int spawnX = Main.spawnTileX;
            int minWorldX = 430;
            int maxWorldX = Main.maxTilesX - 430 - ArenaWidth;
            if (maxWorldX <= minWorldX)
                return false;

            // Search outward from spawn (outside 125-tile base bubble!), trying strict flatness <= 7 first, then <= 16
            int[] deltaPasses = new int[] { 7, 16 };
            for (int p = 0; p < deltaPasses.Length; p++)
            {
                int maxDelta = deltaPasses[p];
                for (int dist = 160; dist <= Main.maxTilesX / 2; dist += 40)
                {
                    for (int dir = -1; dir <= 1; dir += 2)
                    {
                        int candX0 = spawnX + dir * dist - (ArenaWidth / 2);
                        if (candX0 < minWorldX || candX0 > maxWorldX)
                            continue;

                        int minSurfY = int.MaxValue;
                        for (int x = candX0; x <= candX0 + ArenaWidth; x += 3)
                        {
                            int sy = WorldBiomeLocator.FindSurfaceY(x);
                            if (sy < minSurfY) minSurfY = sy;
                        }
                        int candTier0Y = Math.Max(95, minSurfY - 4);
                        int boxY0 = candTier0Y - ArenaTierSpacing * 2 - 4;
                        int boxH = ArenaTierSpacing * 2 + 8;

                        if (!IsSiteSafeInternal(candX0, boxY0, ArenaWidth, boxH, false, maxDelta, ""))
                            continue;

                        x0 = candX0;
                        tier0Y = candTier0Y;
                        return true;
                    }
                }
            }
            return false;
        }

        private static void WithdrawBuffStation(TileEntity heart, Dictionary<int, int> counts, int itemId, int maxQty, Dictionary<int, int> reserved)
        {
            if (counts.TryGetValue(itemId, out int avail) && avail > 0)
            {
                Item w = MagicStorageBridge.WithdrawExact(heart, itemId, Math.Min(avail, maxQty), preferUnprefixed: true);
                if (w != null && !w.IsAir && w.stack > 0)
                    reserved[itemId] = w.stack;
            }
        }

        private static bool TryFindGrassSpot(int centerX, int radius, out int grassX, out int grassY)
        {
            grassX = 0;
            grassY = 0;
            for (int dx = 0; dx <= radius; dx++)
            {
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int tx = Math.Clamp(centerX + dx * sign, 60, Main.maxTilesX - 62);
                    int sy = WorldBiomeLocator.FindSurfaceY(tx) + 3;
                    for (int dy = -2; dy <= 5; dy++)
                    {
                        int gy = sy + dy;
                        if (!WorldGen.InWorld(tx, gy, 45)) continue;
                        Tile t0 = Framing.GetTileSafely(tx, gy);
                        Tile t1 = Framing.GetTileSafely(tx + 1, gy);
                        if (t0.HasTile && t1.HasTile &&
                            (t0.TileType == TileID.Grass || t0.TileType == TileID.HallowedGrass) &&
                            (t1.TileType == TileID.Grass || t1.TileType == TileID.HallowedGrass))
                        {
                            bool clear = true;
                            for (int cx = tx; cx <= tx + 1 && clear; cx++)
                                for (int cy = gy - 4; cy <= gy - 1 && clear; cy++)
                                    if (Framing.GetTileSafely(cx, cy).HasTile) clear = false;
                            if (clear)
                            {
                                grassX = tx;
                                grassY = gy;
                                return true;
                            }
                        }
                    }
                    if (dx == 0) break;
                }
            }
            return false;
        }

        // =========================================================================
        // 6. CONTINUOUS AUTO-BUILD SELECTOR
        // =========================================================================

        public bool TryQueueNextAutoBuild(Player owner)
        {
            return TryQueueNextMissingTown(owner);
        }

        public bool TryQueueNextMissingTown(Player owner)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (!CanAcceptMoreProjects || FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            if (GuildAIConfig.Instance != null && !GuildAIConfig.Instance.EnableLivingWorldBuilder)
                return false;

            GuildWorldData data = GuildWorldData.Instance;
            if (data == null)
                return false;

            WorldBiomeLocator.EnsureScanned();

            // Priority 1: Missing priority Biome Towns (ONLY biomes that do NOT already have an active working Pylon!)
            for (int i = 0; i < AutoTownOrder.Length; i++)
            {
                string biome = AutoTownOrder[i];
                if (biome == "Hallow" && !Main.hardMode)
                    continue;

                // v5.0.4 FIX: Skip duplicate Biome Towns when the world ALREADY has a working Pylon for that biome!
                // Keeps existing Forest/Snow/Jungle/Desert/Ocean Pylons intact and prioritizes missing Pylon biomes + base builds!
                BiomePalette checkPal = CreateBasePalette(biome);
                if (Main.PylonSystem != null && Main.PylonSystem.HasPylonOfType(checkPal.PylonType))
                    continue;

                // Auto-clear any unfinished Cavern stub whose footprint accidentally touched Shimmer in v5.0.3!
                BuiltTownRecord existingRec = data.FindTown(biome);
                if (existingRec != null && !existingRec.Completed && biome == "Cavern" && HasShimmerWithin(existingRec.OriginX + CottageWidth / 2, existingRec.OriginY, CottageWidth / 2 + 8))
                {
                    data.BuiltTowns.Remove(existingRec);
                }

                if (data.HasCompletedTown(biome))
                    continue;
                if (HasActiveProjectWithId("town_" + biome.ToLowerInvariant()))
                    continue;
                string cdKey = "town:" + biome;
                if (IsOnCooldown(cdKey))
                    continue;

                int rooms = (biome == "Desert" || biome == "Mushroom") ? 2 : 3;
                if (QueueBuildTown(owner, biome, "", rooms, true))
                    return true;

                SetCooldown(cdKey);
            }

            return false;
        }

        public bool TryStartNextAutoBuild(Player owner)
        {
            if (owner == null || !owner.active || Main.dedServ || Main.netMode != 0)
                return false;
            if (!CanAcceptMoreProjects || FastBrainRoamAndRally.IsBossCombatActive())
                return false;
            if (GuildAIConfig.Instance != null && !GuildAIConfig.Instance.EnableLivingWorldBuilder)
                return false;

            GuildWorldData data = GuildWorldData.Instance;
            if (data == null)
                return false;

            WorldBiomeLocator.EnsureScanned();

            // 1. Prefer GuildBaseRenovator's full autonomous build queue (which checks missing Biome Towns first!)
            if (GuildBaseRenovator.Instance != null && GuildBaseRenovator.Instance.TryQueueNextIdleWorldBuild(owner))
                return true;

            // 2. Direct fallback: missing Biome Towns
            if (TryQueueNextMissingTown(owner))
                return true;

            // 3. Surface Boss Arena if not built
            if (!data.ArenaBuilt && !HasActiveProjectWithId("surface_arena") && !IsOnCooldown("arena"))
            {
                if (QueueBuildArena(owner, ""))
                    return true;
                SetCooldown("arena");
            }

            // 4. WoF Hellbridge (in 450-tile stretches)
            if (!Main.hardMode && !data.HellbridgeDone && !HasActiveProjectWithId("hellbridge") && !IsOnCooldown("hellbridge"))
            {
                if (QueueBuildHellbridge(owner, "", 450))
                    return true;
                SetCooldown("hellbridge");
            }

            // 5. Install missing Pylons on any already-completed town once gold & NPCs allow!
            for (int i = 0; i < data.BuiltTowns.Count; i++)
            {
                BuiltTownRecord town = data.BuiltTowns[i];
                if (town != null && town.Completed && !town.PylonPlaced)
                {
                    if (TryInstallTownPylon(owner, town.BiomeKey))
                        return true;
                }
            }

            return false;
        }

        private bool IsOnCooldown(string key)
        {
            return autoFailCooldownUntil.TryGetValue(key, out uint until) && Main.GameUpdateCount < until;
        }

        private void SetCooldown(string key)
        {
            autoFailCooldownUntil[key] = Main.GameUpdateCount + FailedAutoCooldownTicks;
        }

        // =========================================================================
        // 7. LIVE ACTION EXECUTION, ANIMATION & FINALIZATION
        // =========================================================================

        internal static BuildAction MakeAction(BuildOp op, string phase, int x, int y, int typeId, int style, int dir)
        {
            return new BuildAction
            {
                Op = op,
                PhaseName = phase,
                X = x,
                Y = y,
                TypeId = typeId,
                Style = style,
                Direction = dir
            };
        }

        private static bool IsActionNoOp(BuildAction act)
        {
            if (!WorldGen.InWorld(act.X, act.Y, 40))
                return true;

            Tile t = Framing.GetTileSafely(act.X, act.Y);
            if (act.Op == BuildOp.ClearTile)
                return !t.HasTile;
            if (act.Op == BuildOp.ClearWall)
                return t.WallType == 0;
            if (act.Op == BuildOp.PlaceTile)
                return t.HasTile && t.TileType == act.TypeId && act.TypeId != TileID.Platforms && act.TypeId != TileID.PlanterBox;
            if (act.Op == BuildOp.PlaceWall)
                return t.WallType == act.TypeId;
            if (act.Op == BuildOp.PlaceHoneyLiquid)
                return t.LiquidAmount >= 200 && t.LiquidType == LiquidID.Honey;
            if (act.Op == BuildOp.PlaceWaterLiquid)
                return t.LiquidAmount >= 200 && t.LiquidType == LiquidID.Water;
            if (act.Op == BuildOp.PaintTile)
                return !t.HasTile || t.TileColor == (byte)act.TypeId;
            if (act.Op == BuildOp.PaintWall)
                return t.WallType == 0 || t.WallColor == (byte)act.TypeId;
            if (act.Op == BuildOp.ActuateTile)
                return !t.HasTile || t.IsActuated;
            return false;
        }

        private static void RecordDemolishedTileReclaim(ActiveBuildProject proj, int tileType)
        {
            if (proj == null || proj.Kind != "base_demolish")
                return;
            int itemId = 0;
            if (tileType == TileID.WoodBlock) itemId = ItemID.Wood;
            else if (tileType == TileID.Platforms) itemId = ItemID.WoodPlatform;
            else if (tileType == TileID.Torches) itemId = ItemID.Torch;
            else if (tileType == TileID.WorkBenches) itemId = ItemID.Wood;
            else if (tileType == TileID.Tables) itemId = ItemID.Wood;
            else if (tileType == TileID.Chairs) itemId = ItemID.Wood;
            else if (tileType == TileID.ClosedDoor || tileType == TileID.OpenDoor) itemId = ItemID.Wood;

            if (itemId <= 0)
                return;

            int cur = proj.ReclaimedItems.TryGetValue(itemId, out int v) ? v : 0;
            proj.ReclaimedItems[itemId] = cur + 1;
        }

        private static bool ExecuteBuildAction(BuildAction act, Player owner, ActiveBuildProject proj)
        {
            bool isTown = proj.Kind == "biome_town";
            bool isRenovation = proj.Kind == "base_renovation" || proj.Kind == "megabuild" || proj.Kind == "greenhouse" || proj.Kind == "sky_house";
            bool isDemolish = proj.Kind == "base_demolish" || proj.Kind == "surface_landscaping";
            bool isSpawnArena = proj.Kind == "spawn_arena";
            bool isJungleArena = proj.Kind == "jungle_arena";

            bool allowBlueprintReplace = isTown || isRenovation || isDemolish;
            bool enforceStationShield = isSpawnArena || isRenovation; // Demolish enforces exact 1-tile container/station + MagicStorage support shield!
            bool enforceBossTriggerShield = isJungleArena;

            if (!WorldGen.InWorld(act.X, act.Y, 40))
                return false;

            // IRONCLAD Magic Storage Shield on EVERY single tile edit!
            // (12-tile perimeter for new builds; surgical 2-tile + support-floor shield for starter wooden hotel demolition!)
            int msShieldRad = isDemolish ? 2 : 12;
            if (IsMagicStorageShieldedHard(act.X, act.Y, msShieldRad))
                return false;
            if (isDemolish && (IsNearChestOrStationHard(act.X, act.Y, 1) || IsSupportingMagicStorageTile(act.X, act.Y)))
                return false;

            try
            {
                if (act.Op == BuildOp.ClearTile)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield, msShieldRad))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (!t.HasTile)
                        return false;

                    int oldType = t.TileType;

                    // Terramate-inspired Falling Sand/Silt/Slush stabilization: solidify ceiling tile above so sand never pours into cleared rooms!
                    if ((isTown || isRenovation || proj.Kind == "hellevator" || isJungleArena) && WorldGen.InWorld(act.X, act.Y - 1, 42))
                    {
                        Tile above = Framing.GetTileSafely(act.X, act.Y - 1);
                        if (above.HasTile && above.TileType < TileID.Sets.Falling.Length && TileID.Sets.Falling[above.TileType] &&
                            !IsTileProtectedAtRuntime(act.X, act.Y - 1, true, enforceStationShield, enforceBossTriggerShield, msShieldRad))
                        {
                            above.TileType = (above.TileType == TileID.Sand || above.TileType == TileID.HardenedSand)
                                ? TileID.Sandstone
                                : TileID.Stone;
                            WorldGen.SquareTileFrame(act.X, act.Y - 1, true);
                        }
                    }

                    WorldGen.KillTile(act.X, act.Y, false, false, true);
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    if (isDemolish)
                        RecordDemolishedTileReclaim(proj, oldType);
                    return true;
                }

                if (act.Op == BuildOp.ClearWall)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield, msShieldRad))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.WallType == 0 || Main.wallDungeon[t.WallType])
                        return false;
                    ushort oldWall = t.WallType;
                    WorldGen.KillWall(act.X, act.Y, false);
                    WorldGen.SquareWallFrame(act.X, act.Y, true);
                    if (isDemolish && oldWall == WallID.Wood)
                    {
                        int cur = proj.ReclaimedItems.TryGetValue(ItemID.WoodWall, out int v) ? v : 0;
                        proj.ReclaimedItems[ItemID.WoodWall] = cur + 1;
                    }
                    return true;
                }

                if (act.Op == BuildOp.PlaceTile)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield, msShieldRad))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.HasTile && t.TileType != act.TypeId)
                        WorldGen.KillTile(act.X, act.Y, false, false, true);

                    bool ok = WorldGen.PlaceTile(act.X, act.Y, act.TypeId, true, true, -1, act.Style);
                    if (!ok && act.Style != 0)
                        ok = WorldGen.PlaceTile(act.X, act.Y, act.TypeId, true, true, -1, 0);
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    return ok;
                }

                if (act.Op == BuildOp.PlaceWall)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.WallType > 0 && Main.wallDungeon[t.WallType])
                        return false;
                    if (t.WallType == act.TypeId)
                        return false;
                    if (t.WallType > 0)
                        WorldGen.KillWall(act.X, act.Y, false);

                    WorldGen.PlaceWall(act.X, act.Y, act.TypeId, true);
                    WorldGen.SquareWallFrame(act.X, act.Y, true);
                    return true;
                }

                if (act.Op == BuildOp.PlaceTorch)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.HasTile)
                        return false;
                    bool ok = WorldGen.PlaceTile(act.X, act.Y, TileID.Torches, true, false, -1, act.Style);
                    if (!ok && act.Style != 0)
                        ok = WorldGen.PlaceTile(act.X, act.Y, TileID.Torches, true, false, -1, 0);
                    return ok;
                }

                if (act.Op == BuildOp.PlaceObject)
                {
                    return TryPlaceObjectAtTopLeft(act.X, act.Y, act.TypeId, act.Style, act.Direction, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield);
                }

                if (act.Op == BuildOp.PlaceBuffItem)
                {
                    int buffItemId = act.Direction;
                    if (!proj.ReservedBuffItems.TryGetValue(buffItemId, out int rem) || rem <= 0)
                        return false;

                    int createTile = act.TypeId;
                    int placeStyle = act.Style;
                    try
                    {
                        Item sample = new Item();
                        sample.SetDefaults(buffItemId);
                        if (sample.createTile >= 0)
                        {
                            createTile = sample.createTile;
                            placeStyle = sample.placeStyle;
                        }
                    }
                    catch { }

                    bool placed = TryPlaceObjectAtTopLeft(act.X, act.Y, createTile, placeStyle, 1, false, enforceStationShield, enforceBossTriggerShield);
                    if (placed)
                    {
                        proj.ReservedBuffItems[buffItemId] = rem - 1;
                        return true;
                    }
                    return false;
                }

                if (act.Op == BuildOp.SlopeTile)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (!t.HasTile || !Main.tileSolid[t.TileType])
                        return false;
                    WorldGen.SlopeTile(act.X, act.Y, act.Direction, true);
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    return true;
                }

                if (act.Op == BuildOp.PlaceHoneyLiquid)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield))
                        return false;
                    int consumeItem = act.Direction;
                    if (consumeItem > 0)
                    {
                        if (!proj.ReservedBuffItems.TryGetValue(consumeItem, out int rem) || rem <= 0)
                            return false;
                        proj.ReservedBuffItems[consumeItem] = rem - 1;
                    }
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                        return false;
                    t.LiquidType = LiquidID.Honey;
                    t.LiquidAmount = 255;
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    return true;
                }

                if (act.Op == BuildOp.PlaceWaterLiquid)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield, msShieldRad))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                        return false;
                    t.LiquidType = LiquidID.Water;
                    t.LiquidAmount = 255;
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    return true;
                }

                if (act.Op == BuildOp.PaintTile)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield, msShieldRad))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (!t.HasTile)
                        return false;
                    WorldGen.paintTile(act.X, act.Y, (byte)act.TypeId, false);
                    return true;
                }

                if (act.Op == BuildOp.PaintWall)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield, msShieldRad))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (t.WallType == 0 || Main.wallDungeon[t.WallType])
                        return false;
                    WorldGen.paintWall(act.X, act.Y, (byte)act.TypeId, false);
                    return true;
                }

                if (act.Op == BuildOp.ActuateTile)
                {
                    if (IsTileProtectedAtRuntime(act.X, act.Y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield, msShieldRad))
                        return false;
                    Tile t = Framing.GetTileSafely(act.X, act.Y);
                    if (!t.HasTile)
                        return false;
                    t.IsActuated = true;
                    WorldGen.SquareTileFrame(act.X, act.Y, true);
                    return true;
                }
            }
            catch { }

            return false;
        }

        private static bool TryPlaceObjectAtTopLeft(int tlX, int tlY, int tileType, int style, int direction, bool allowBlueprintReplace, bool enforceStationShield = false, bool enforceBossTriggerShield = false)
        {
            try
            {
                TileObjectData tod = TileObjectData.GetTileData(tileType, style, 0);
                int w = tod != null ? tod.Width : 1;
                int h = tod != null ? tod.Height : 1;
                int ox = tlX + (tod != null ? tod.Origin.X : 0);
                int oy = tlY + (tod != null ? tod.Origin.Y : 0);

                // Protect existing chests / TileEntities / Magic Storage across the object's entire footprint
                for (int x = tlX; x < tlX + w; x++)
                {
                    for (int y = tlY; y < tlY + h; y++)
                    {
                        if (IsTileProtectedAtRuntime(x, y, allowBlueprintReplace, enforceStationShield, enforceBossTriggerShield))
                            return false;
                        Tile t = Framing.GetTileSafely(x, y);
                        if (t.HasTile)
                            WorldGen.KillTile(x, y, false, false, true);
                    }
                }

                if (tileType == TileID.ClosedDoor)
                {
                    // Terraria WorldGen.PlaceDoor expects middle tile y = tlY + 1 (solid at y-2 and y+2)
                    bool okDoor = WorldGen.PlaceDoor(tlX, tlY + 1, TileID.ClosedDoor, style);
                    if (!okDoor)
                        okDoor = WorldGen.PlaceObject(ox, oy, tileType, true, style, 0, -1, direction);
                    if (!okDoor && style != 0)
                        okDoor = WorldGen.PlaceDoor(tlX, tlY + 1, TileID.ClosedDoor, 0);
                    return okDoor;
                }

                bool ok = WorldGen.PlaceObject(ox, oy, tileType, true, style, 0, -1, direction);
                if (!ok && style != 0)
                {
                    int fbType = tileType == TileID.Tables2 ? TileID.Tables : tileType;
                    TileObjectData tod0 = TileObjectData.GetTileData(fbType, 0, 0);
                    int ox0 = tlX + (tod0 != null ? tod0.Origin.X : 0);
                    int oy0 = tlY + (tod0 != null ? tod0.Origin.Y : 0);
                    ok = WorldGen.PlaceObject(ox0, oy0, fbType, true, 0, 0, -1, direction);
                }
                return ok;
            }
            catch
            {
                return false;
            }
        }

        private static void AnimateBuilderSwing(GuildMember builder, Vector2 targetWorld, BuildOp op)
        {
            try
            {
                Player body = builder.Body;
                if (body == null || !body.active)
                    return;

                body.direction = (targetWorld.X >= body.Center.X) ? 1 : -1;
                body.itemAnimationMax = 12;
                body.itemAnimation = 12;

                // Play native dig/place sound & subtle Smoke dust when reasonably close to Kirito
                Player local = Main.LocalPlayer;
                if (local != null && local.active && Vector2.Distance(local.Center, targetWorld) <= 95f * 16f)
                {
                    if (op == BuildOp.SlopeTile)
                        SoundEngine.PlaySound(SoundID.Tink, targetWorld);
                    else
                        SoundEngine.PlaySound(SoundID.Dig, targetWorld);
                    for (int d = 0; d < 2; d++)
                    {
                        Dust dust = Dust.NewDustDirect(targetWorld - new Vector2(8f, 8f), 16, 16, DustID.Smoke, 0f, -0.4f, 120, default(Color), 0.75f);
                        dust.velocity *= 0.35f;
                    }
                }
            }
            catch { }
        }

        private void FinalizeActiveProject(ActiveBuildProject done, Player owner, GuildMember builder)
        {
            if (done != null)
                activeProjects.Remove(done);

            if (done == null)
                return;

            try
            {
                // Return any buff station items that couldn't be placed & deposit reclaimed demolition materials into Magic Storage!
                RefundUnusedBuffItems(done, owner);
                DepositReclaimedItems(done, owner);

                GuildWorldData data = GuildWorldData.Instance;

                if (done.Kind == "biome_town")
                {
                    BuiltTownRecord rec = data != null ? data.FindTown(done.BiomeKey) : null;
                    if (rec != null)
                        rec.Completed = true;

                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Architect] " + done.AssigneeName + " finished building the " + done.Title + "!",
                            BuildChatColor);
                    }

                    RelocateHappyNpcsToTown(owner, done.BiomeKey, null);
                    if (done.PlacePylon)
                        TryInstallTownPylon(owner, done.BiomeKey);
                    GuildPhotographerSystem.Instance?.OnBuildCompleted(done.Title, done.OriginX, done.OriginY);
                }
                else if (done.Kind == "hellbridge")
                {
                    if (data != null)
                    {
                        if (done.HellbridgeTargetEndX > data.HellbridgeLastX)
                            data.HellbridgeLastX = done.HellbridgeTargetEndX;

                        int fullTargetX = Math.Min(Main.maxTilesX - 180, Math.Max(120, Main.maxTilesX / 2 - 700) + 1380);
                        if (data.HellbridgeLastX >= fullTargetX)
                            data.HellbridgeDone = true;
                    }

                    if (ShowChatUpdates())
                    {
                        bool finishedAll = data != null && data.HellbridgeDone;
                        Main.NewText(
                            "[Architect] " + done.AssigneeName +
                            (finishedAll
                                ? " completed the full Expert-safe WoF Hellbridge across the Underworld!"
                                : (" finished a WoF Hellbridge stretch (reached X=" + done.HellbridgeTargetEndX + ")!")),
                            BuildChatColor);
                    }
                }
                else if (done.Kind == "surface_arena")
                {
                    if (data != null)
                    {
                        data.ArenaBuilt = true;
                        data.ArenaX = done.OriginX;
                        data.ArenaY = done.OriginY;
                    }

                    if (ShowChatUpdates())
                    {
                        Main.NewText(
                            "[Architect] " + done.AssigneeName + " finished the 150-tile 3-tier Surface Boss Arena!",
                            BuildChatColor);
                    }
                }

                if (done.OnComplete != null)
                {
                    try
                    {
                        done.OnComplete(owner, done.AssigneeName);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void DepositReclaimedItems(ActiveBuildProject proj, Player owner)
        {
            if (proj == null || proj.ReclaimedItems == null || proj.ReclaimedItems.Count == 0)
                return;
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                foreach (var kv in proj.ReclaimedItems)
                {
                    int remaining = kv.Value;
                    while (remaining > 0)
                    {
                        Item reclaimed = new Item();
                        reclaimed.SetDefaults(kv.Key);
                        if (reclaimed.IsAir)
                            break;
                        int batch = Math.Min(remaining, Math.Max(1, reclaimed.maxStack));
                        reclaimed.stack = batch;
                        remaining -= batch;
                        MagicStorageBridge.DepositOrDrop(heart, reclaimed, owner);
                    }
                }
                proj.ReclaimedItems.Clear();
            }
            catch { }
        }

        private static void RefundUnusedBuffItems(ActiveBuildProject proj, Player owner)
        {
            if (proj == null || proj.ReservedBuffItems == null || proj.ReservedBuffItems.Count == 0)
                return;
            try
            {
                TileEntity heart = MagicStorageBridge.FindStorageHeart();
                foreach (var kv in proj.ReservedBuffItems)
                {
                    int qty = kv.Value;
                    if (qty <= 0) continue;
                    Item refund = new Item();
                    refund.SetDefaults(kv.Key);
                    if (refund.IsAir) continue;
                    refund.stack = qty;
                    MagicStorageBridge.DepositOrDrop(heart, refund, owner);
                }
                proj.ReservedBuffItems.Clear();
            }
            catch { }
        }

        // =========================================================================
        // 8. BUILDER MEMBER SELECTION & UTILITIES
        // =========================================================================

        private GuildMember PickBuilderMember(Player owner, string requestedName, bool preferFortifier, ActiveBuildProject excludeProj = null)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members == null || members.Count == 0)
                return null;

            // 1. Explicit requested companion name (must not already be building another project, NPC-scouting, or Shimmer-scouting!)
            if (!string.IsNullOrWhiteSpace(requestedName))
            {
                string q = requestedName.Trim();
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    bool busyScout = (GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(m.SlotIndex)) ||
                                     (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex));
                    if (m.Body != null && m.Body.active && !m.Body.dead &&
                        !busyScout &&
                        !IsMemberAssignedToOtherProject(m, excludeProj) &&
                        (string.Equals(m.Name, q, StringComparison.OrdinalIgnoreCase) ||
                         m.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)))
                    {
                        RemoveHelperFromAllProjects(m.SlotIndex, m.StableId);
                        return m;
                    }
                }
            }

            // 2. Prefer unassigned hobby-matched companion (Asuna = "architect", Alice = "fortifier", then idle Argo/Leafa/others!)
            string primaryHobby = preferFortifier ? "fortifier" : "architect";
            string secondaryHobby = preferFortifier ? "architect" : "fortifier";

            GuildMember fallbackIdle = null;
            GuildMember fallbackHelper = null;
            GuildMember fallbackAnyFree = null;
            GuildMember secondary = null;

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m == null || m.Body == null || !m.Body.active || m.Body.dead)
                    continue;
                if (IsMemberAssignedToOtherProject(m, excludeProj))
                    continue;

                // NEVER pull the Dedicated NPC Finder away from rescuing missing NPCs!
                if (GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(m.SlotIndex))
                    continue;

                bool isCoopHelper = IsSlotAssignedToAnyProject(m.SlotIndex); // Primary builders already filtered above!
                bool busyOtherLifeSkill =
                    (GuildFishingSystem.Instance != null && GuildFishingSystem.Instance.IsMemberFishing(m.SlotIndex)) ||
                    (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex));

                if (!isCoopHelper && fallbackAnyFree == null)
                    fallbackAnyFree = m;
                if (!isCoopHelper && !busyOtherLifeSkill && fallbackIdle == null)
                    fallbackIdle = m;
                if (isCoopHelper && fallbackHelper == null)
                    fallbackHelper = m;

                MemberRecord rec = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(m) : null;
                string hobby = rec != null ? (rec.HobbyId ?? "") : "";
                if (!isCoopHelper && !busyOtherLifeSkill && string.Equals(hobby, primaryHobby, StringComparison.OrdinalIgnoreCase))
                    return m;
                if (!isCoopHelper && !busyOtherLifeSkill && secondary == null && string.Equals(hobby, secondaryHobby, StringComparison.OrdinalIgnoreCase))
                    secondary = m;
            }

            GuildMember chosen = secondary ?? fallbackIdle ?? fallbackHelper ?? fallbackAnyFree;
            if (chosen != null)
                RemoveHelperFromAllProjects(chosen.SlotIndex, chosen.StableId);
            return chosen;
        }

        private GuildMember ResolveAssignedBuilder(Player owner, ActiveBuildProject proj)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members == null || members.Count == 0)
                return null;

            // Match by StableId first (skip if claimed by NPC Finder or Shimmer Scout so zero triple-booking!)
            if (!string.IsNullOrEmpty(proj.AssigneeStableId))
            {
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    bool busyScout = (GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(m.SlotIndex)) ||
                                     (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex));
                    if (string.Equals(m.StableId, proj.AssigneeStableId, StringComparison.OrdinalIgnoreCase) &&
                        !busyScout &&
                        !IsMemberAssignedToOtherProject(m, proj))
                    {
                        return m;
                    }
                }
            }

            // Match by Name
            if (!string.IsNullOrEmpty(proj.AssigneeName))
            {
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    bool busyScout = (GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsMemberRescuing(m.SlotIndex)) ||
                                     (GuildShimmerSystem.Instance != null && GuildShimmerSystem.Instance.IsScouting(m.SlotIndex));
                    if (string.Equals(m.Name, proj.AssigneeName, StringComparison.OrdinalIgnoreCase) &&
                        !busyScout &&
                        !IsMemberAssignedToOtherProject(m, proj))
                    {
                        return m;
                    }
                }
            }

            // If original assignee was dismissed, hand off seamlessly to next available unassigned builder
            GuildMember replacement = PickBuilderMember(owner, "", proj.Kind != "biome_town", proj);
            if (replacement != null)
            {
                proj.AssigneeStableId = replacement.StableId;
                proj.AssigneeName = replacement.Name;
            }
            return replacement;
        }

        private static bool ShowChatUpdates()
        {
            var cfg = GuildAIConfig.Instance;
            return cfg == null || cfg.ShowGuildChatUpdates;
        }

        private static string FormatCoins(long copper)
        {
            long plat = copper / 1000000L; copper %= 1000000L;
            long gold = copper / 10000L; copper %= 10000L;
            long silv = copper / 100L; copper %= 100L;
            var parts = new List<string>();
            if (plat > 0) parts.Add(plat + "p");
            if (gold > 0) parts.Add(gold + "g");
            if (silv > 0) parts.Add(silv + "s");
            if (parts.Count == 0 || copper > 0) parts.Add(copper + "c");
            return string.Join(" ", parts);
        }
    }
}
