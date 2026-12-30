using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace CalamityGuildAI20
{
    public enum GuildClass
    {
        Summoner = 0,
        Melee = 1,
        Ranger = 2,
        Mage = 3,
        Rogue = 4
    }

    public enum GuildArchetype
    {
        Balanced = 0,
        BurstCaster = 1,      // Asuna (Spellbooks / burst tomes)
        BattleMage = 2,       // Eugeo (Staves / magic guns / sustain)
        BowKnight = 3,        // Alice (Bows / repeaters)
        GunSniper = 4,        // Sinon (Guns / blasters / launchers)
        SpeedRogue = 5,       // Yuuki (Fast darts / daggers / spam)
        StealthRogue = 6,     // Argo (Javelins / bombs / stealth strikes)
        SwarmSummoner = 7,    // Silica (Aggressive whips + fast flyers)
        TacticalSummoner = 8, // Yui (Support whips + sentries + tanky minions)
        SylphBruiser = 9      // Leafa (Fast swords / yoyos / boomerangs)
    }

    public enum ReforgePersonality
    {
        Balanced = 0,
        GlassCannon = 1,   // Menacing / Lucky
        HybridBruiser = 2, // Warding + Menacing / Lucky
        TankSupport = 3,   // Warding / Arcane / Dauntless
        StealthCrit = 4,   // Silent / Lucky / Quick
        SpeedMelee = 5     // Violent / Menacing
    }

    public class MemberRecord
    {
        public string StableId;
        public string LastName;
        public GuildClass Class = GuildClass.Summoner;
        public GuildArchetype Archetype = GuildArchetype.Balanced;
        public ReforgePersonality ReforgeStyle = ReforgePersonality.Balanced;
        public string GoalId = "";
        public string HobbyId = "";
        public int MatsGathered;
        public int GearUpgrades;
        public int ItemsCrafted;
        public int CrystalsUsed;
        public int ItemsReforged;
        public int PetItemType;
        public int LightPetItemType;
        public byte ShimmerUpgradesMask; // bit 0=AegisCrystal, 1=ArcaneCrystal, 2=AegisFruit, 3=Ambrosia, 4=GummyWorm, 5=GalaxyPearl
        public byte RipperUpgradesMask;  // bit 0..2=rageBoost1..3, 3..5=adrenBoost1..3
        public int FishCaught;
        public int CratesCaught;
        public int TilesBuilt;
    }

    public class BuiltTownRecord
    {
        public string BiomeKey = "";
        public int OriginX;
        public int OriginY;
        public int PylonX;
        public int PylonY;
        public bool Completed;
        public bool PylonPlaced;
        public List<int> RoomCentersX = new List<int>();
        public List<int> RoomCentersY = new List<int>();
        public List<int> AssignedNpcTypes = new List<int>();
    }

    public class GuildWorldData : ModSystem
    {
        public static GuildWorldData Instance { get; private set; }

        public int BossKills;
        public bool SquadExploreActive = true;
        public bool AutoFarmEnabled = true;

        // World-level Living World persistence
        public bool AetherFound;
        public bool AetherScouted;
        public int AetherX;
        public int AetherY;
        public bool HellbridgeDone;
        public int HellbridgeLastX;
        public int HellbridgeY;
        public bool ArenaBuilt;
        public int ArenaX;
        public int ArenaY;

        public readonly Dictionary<string, MemberRecord> Records = new Dictionary<string, MemberRecord>(StringComparer.OrdinalIgnoreCase);
        public readonly List<BuiltTownRecord> BuiltTowns = new List<BuiltTownRecord>();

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
            Records.Clear();
            BuiltTowns.Clear();
            BossKills = 0;
            SquadExploreActive = true;
            AutoFarmEnabled = true;
            AetherFound = false;
            AetherScouted = false;
            AetherX = 0;
            AetherY = 0;
            HellbridgeDone = false;
            HellbridgeLastX = 0;
            HellbridgeY = 0;
            ArenaBuilt = false;
            ArenaX = 0;
            ArenaY = 0;
        }

        public MemberRecord GetOrCreate(GuildMember m)
        {
            if (m == null)
                return null;
            return GetOrCreate(m.StableId, m.Name);
        }

        public MemberRecord GetOrCreate(string stableId, string name = "")
        {
            if (string.IsNullOrEmpty(stableId))
                return null;
            if (!Records.TryGetValue(stableId, out MemberRecord rec))
            {
                GuildClass defCls = InferDefaultSaoClass(name, stableId);
                rec = new MemberRecord
                {
                    StableId = stableId,
                    LastName = name ?? "",
                    Class = defCls,
                    Archetype = InferDefaultArchetype(name, stableId, defCls),
                    ReforgeStyle = InferDefaultReforgeStyle(name, stableId, defCls),
                    HobbyId = InferDefaultHobby(name, stableId)
                };
                Records[stableId] = rec;
            }
            if (!string.IsNullOrWhiteSpace(name))
                rec.LastName = name;
            if (rec.Archetype == GuildArchetype.Balanced)
                rec.Archetype = InferDefaultArchetype(rec.LastName, rec.StableId, rec.Class);
            if (rec.ReforgeStyle == ReforgePersonality.Balanced)
                rec.ReforgeStyle = InferDefaultReforgeStyle(rec.LastName, rec.StableId, rec.Class);
            if (string.IsNullOrEmpty(rec.HobbyId))
                rec.HobbyId = InferDefaultHobby(rec.LastName, rec.StableId);
            return rec;
        }

        public static GuildClass InferDefaultSaoClass(string name, string stableId = "")
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            if (n.StartsWith("asuna") || n == "eugeo" || n == "lisbeth" || n == "bunny") return GuildClass.Mage;
            if (n == "leafa" || n == "bew" || n == "klein" || n == "fizban" || n == "agil") return GuildClass.Melee;
            if (n == "sinon" || n == "alice") return GuildClass.Ranger;
            if (n == "yuuki" || n == "argo" || n == "petra") return GuildClass.Rogue;
            if (n == "silica" || n == "yui") return GuildClass.Summoner;

            if (stableId == "tmate:0" || stableId == "tmate:1" || stableId == "phantom:8") return GuildClass.Mage;
            if (stableId == "phantom:0" || stableId == "phantom:1") return GuildClass.Ranger;
            if (stableId == "phantom:2" || stableId == "phantom:6") return GuildClass.Rogue;
            if (stableId == "phantom:5" || stableId == "phantom:7") return GuildClass.Melee;
            return GuildClass.Summoner;
        }

        public static GuildArchetype InferDefaultArchetype(string name, string stableId, GuildClass cls)
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            if (n.StartsWith("asuna") || stableId == "tmate:0") return GuildArchetype.BurstCaster;
            if (n == "eugeo" || n == "lisbeth" || n == "bunny" || stableId == "tmate:1" || stableId == "phantom:8") return GuildArchetype.BattleMage;
            if (n == "alice" || stableId == "phantom:0") return GuildArchetype.BowKnight;
            if (n == "sinon" || stableId == "phantom:1") return GuildArchetype.GunSniper;
            if (n == "yuuki" || stableId == "phantom:2") return GuildArchetype.SpeedRogue;
            if (n == "silica" || stableId == "phantom:3") return GuildArchetype.SwarmSummoner;
            if (n == "yui" || stableId == "phantom:4") return GuildArchetype.TacticalSummoner;
            if (n == "leafa" || n == "bew" || n == "klein" || n == "fizban" || stableId == "phantom:5" || stableId == "phantom:7") return GuildArchetype.SylphBruiser;
            if (n == "argo" || n == "petra" || stableId == "phantom:6") return GuildArchetype.StealthRogue;

            switch (cls)
            {
                case GuildClass.Melee: return GuildArchetype.SylphBruiser;
                case GuildClass.Mage: return GuildArchetype.BurstCaster;
                case GuildClass.Ranger: return GuildArchetype.GunSniper;
                case GuildClass.Rogue: return GuildArchetype.SpeedRogue;
                default: return GuildArchetype.SwarmSummoner;
            }
        }

        public static ReforgePersonality InferDefaultReforgeStyle(string name, string stableId, GuildClass cls)
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            if (n.StartsWith("asuna") || n == "alice" || stableId == "tmate:0" || stableId == "phantom:0")
                return ReforgePersonality.HybridBruiser;
            if (n == "eugeo" || n == "yui" || stableId == "tmate:1" || stableId == "phantom:4")
                return ReforgePersonality.TankSupport;
            if (n == "sinon" || n == "yuuki" || n == "silica" || stableId == "phantom:1" || stableId == "phantom:2" || stableId == "phantom:3")
                return ReforgePersonality.GlassCannon;
            if (n == "leafa" || n == "bew" || stableId == "phantom:5")
                return ReforgePersonality.SpeedMelee;
            if (n == "argo" || n == "petra" || stableId == "phantom:6")
                return ReforgePersonality.StealthCrit;

            if (cls == GuildClass.Melee) return ReforgePersonality.SpeedMelee;
            if (cls == GuildClass.Rogue) return ReforgePersonality.StealthCrit;
            return ReforgePersonality.Balanced;
        }

        public static string InferDefaultHobby(string name, string stableId)
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            if (n.StartsWith("asuna") || stableId == "tmate:0") return "architect";
            if (n == "eugeo" || stableId == "tmate:1") return "angler";
            if (n == "alice" || stableId == "phantom:0") return "fortifier";
            if (n == "sinon" || stableId == "phantom:1") return "npc_scout";
            if (n == "yuuki" || stableId == "phantom:2") return "vanguard_farmer";
            if (n == "silica" || stableId == "phantom:3") return "cozy_angler";
            if (n == "yui" || stableId == "phantom:4") return "shimmer_analyst";
            if (n == "leafa" || n == "bew" || stableId == "phantom:5") return "storage_miner";
            if (n == "argo" || n == "petra" || stableId == "phantom:6") return "aether_scout";
            if (n == "klein" || n == "fizban" || stableId == "phantom:7") return "fortifier";
            if (n == "lisbeth" || n == "bunny" || stableId == "phantom:8") return "architect";
            return "explorer";
        }

        public BuiltTownRecord FindTown(string biomeKey)
        {
            if (string.IsNullOrWhiteSpace(biomeKey))
                return null;
            for (int i = 0; i < BuiltTowns.Count; i++)
                if (string.Equals(BuiltTowns[i].BiomeKey, biomeKey, StringComparison.OrdinalIgnoreCase))
                    return BuiltTowns[i];
            return null;
        }

        public BuiltTownRecord GetOrCreateTown(string biomeKey)
        {
            BuiltTownRecord existing = FindTown(biomeKey);
            if (existing != null)
                return existing;
            var created = new BuiltTownRecord { BiomeKey = biomeKey ?? "" };
            BuiltTowns.Add(created);
            return created;
        }

        public bool HasCompletedTown(string biomeKey)
        {
            BuiltTownRecord t = FindTown(biomeKey);
            return t != null && t.Completed;
        }

        public GuildClass GetClass(GuildMember m)
        {
            MemberRecord rec = GetOrCreate(m);
            return rec != null ? rec.Class : GuildClass.Summoner;
        }

        public void SetClass(GuildMember m, GuildClass cls)
        {
            MemberRecord rec = GetOrCreate(m);
            if (rec != null)
                rec.Class = cls;
        }

        public string GetGoalId(GuildMember m)
        {
            MemberRecord rec = GetOrCreate(m);
            return rec != null ? rec.GoalId : "";
        }

        public void SetGoalId(GuildMember m, string goalId)
        {
            MemberRecord rec = GetOrCreate(m);
            if (rec != null)
                rec.GoalId = goalId ?? "";
        }

        public static bool TryParseClass(string raw, out GuildClass cls)
        {
            cls = GuildClass.Summoner;
            if (string.IsNullOrWhiteSpace(raw))
                return false;
            string s = raw.Trim().ToLowerInvariant();
            if (s == "summoner" || s == "summon" || s == "sum") { cls = GuildClass.Summoner; return true; }
            if (s == "melee" || s == "warrior" || s == "tank" || s == "sword") { cls = GuildClass.Melee; return true; }
            if (s == "ranger" || s == "ranged" || s == "sniper" || s == "gun" || s == "bow") { cls = GuildClass.Ranger; return true; }
            if (s == "mage" || s == "magic" || s == "caster" || s == "wizard") { cls = GuildClass.Mage; return true; }
            if (s == "rogue" || s == "stealth" || s == "throw" || s == "throwing" || s == "assassin") { cls = GuildClass.Rogue; return true; }
            return false;
        }

        public override void SaveWorldData(TagCompound tag)
        {
            tag["Version"] = 4;
            tag["BossKills"] = BossKills;
            tag["SquadExplore"] = SquadExploreActive;
            tag["AutoFarm"] = AutoFarmEnabled;
            tag["AetherFound"] = AetherFound;
            tag["AetherScouted"] = AetherScouted;
            tag["AetherX"] = AetherX;
            tag["AetherY"] = AetherY;
            tag["HellbridgeDone"] = HellbridgeDone;
            tag["HellbridgeLastX"] = HellbridgeLastX;
            tag["HellbridgeY"] = HellbridgeY;
            tag["ArenaBuilt"] = ArenaBuilt;
            tag["ArenaX"] = ArenaX;
            tag["ArenaY"] = ArenaY;

            var list = new List<TagCompound>();
            foreach (var kv in Records)
            {
                MemberRecord r = kv.Value;
                list.Add(new TagCompound
                {
                    ["Id"] = r.StableId ?? kv.Key,
                    ["LastName"] = r.LastName ?? "",
                    ["Class"] = r.Class.ToString(),
                    ["Archetype"] = (int)r.Archetype,
                    ["ReforgeStyle"] = (int)r.ReforgeStyle,
                    ["GoalId"] = r.GoalId ?? "",
                    ["HobbyId"] = r.HobbyId ?? "",
                    ["Mats"] = r.MatsGathered,
                    ["Upgrades"] = r.GearUpgrades,
                    ["Crafts"] = r.ItemsCrafted,
                    ["Crystals"] = r.CrystalsUsed,
                    ["Reforged"] = r.ItemsReforged,
                    ["PetType"] = r.PetItemType,
                    ["LightPetType"] = r.LightPetItemType,
                    ["ShimmerMask"] = r.ShimmerUpgradesMask,
                    ["RipperMask"] = r.RipperUpgradesMask,
                    ["Fish"] = r.FishCaught,
                    ["Crates"] = r.CratesCaught,
                    ["Built"] = r.TilesBuilt
                });
            }
            tag["Members"] = list;

            var towns = new List<TagCompound>();
            for (int i = 0; i < BuiltTowns.Count; i++)
            {
                BuiltTownRecord t = BuiltTowns[i];
                towns.Add(new TagCompound
                {
                    ["Biome"] = t.BiomeKey ?? "",
                    ["OX"] = t.OriginX,
                    ["OY"] = t.OriginY,
                    ["PX"] = t.PylonX,
                    ["PY"] = t.PylonY,
                    ["Done"] = t.Completed,
                    ["Pylon"] = t.PylonPlaced,
                    ["RX"] = t.RoomCentersX,
                    ["RY"] = t.RoomCentersY,
                    ["Npcs"] = t.AssignedNpcTypes
                });
            }
            tag["Towns"] = towns;
            SaveJsonMirror();
        }

        public override void LoadWorldData(TagCompound tag)
        {
            ResetState();
            if (tag == null || !tag.ContainsKey("Version"))
            {
                if (TryLoadJsonMirror())
                    return;
            }
            BossKills = tag.ContainsKey("BossKills") ? tag.GetInt("BossKills") : 0;
            SquadExploreActive = !tag.ContainsKey("SquadExplore") || tag.GetBool("SquadExplore");
            AutoFarmEnabled = !tag.ContainsKey("AutoFarm") || tag.GetBool("AutoFarm");
            AetherFound = tag.ContainsKey("AetherFound") && tag.GetBool("AetherFound");
            AetherScouted = tag.ContainsKey("AetherScouted") && tag.GetBool("AetherScouted");
            AetherX = tag.ContainsKey("AetherX") ? tag.GetInt("AetherX") : 0;
            AetherY = tag.ContainsKey("AetherY") ? tag.GetInt("AetherY") : 0;
            HellbridgeDone = tag.ContainsKey("HellbridgeDone") && tag.GetBool("HellbridgeDone");
            HellbridgeLastX = tag.ContainsKey("HellbridgeLastX") ? tag.GetInt("HellbridgeLastX") : 0;
            HellbridgeY = tag.ContainsKey("HellbridgeY") ? tag.GetInt("HellbridgeY") : 0;
            ArenaBuilt = tag.ContainsKey("ArenaBuilt") && tag.GetBool("ArenaBuilt");
            ArenaX = tag.ContainsKey("ArenaX") ? tag.GetInt("ArenaX") : 0;
            ArenaY = tag.ContainsKey("ArenaY") ? tag.GetInt("ArenaY") : 0;

            if (tag.ContainsKey("Members"))
            {
                try
                {
                    var list = tag.GetList<TagCompound>("Members");
                    foreach (TagCompound mt in list)
                    {
                        string id = mt.ContainsKey("Id") ? mt.GetString("Id") : "";
                        if (string.IsNullOrEmpty(id))
                            continue;
                        var r = new MemberRecord
                        {
                            StableId = id,
                            LastName = mt.ContainsKey("LastName") ? mt.GetString("LastName") : "",
                            GoalId = mt.ContainsKey("GoalId") ? mt.GetString("GoalId") : "",
                            HobbyId = mt.ContainsKey("HobbyId") ? mt.GetString("HobbyId") : "",
                            MatsGathered = mt.ContainsKey("Mats") ? mt.GetInt("Mats") : 0,
                            GearUpgrades = mt.ContainsKey("Upgrades") ? mt.GetInt("Upgrades") : 0,
                            ItemsCrafted = mt.ContainsKey("Crafts") ? mt.GetInt("Crafts") : 0,
                            CrystalsUsed = mt.ContainsKey("Crystals") ? mt.GetInt("Crystals") : 0,
                            ItemsReforged = mt.ContainsKey("Reforged") ? mt.GetInt("Reforged") : 0,
                            PetItemType = mt.ContainsKey("PetType") ? mt.GetInt("PetType") : 0,
                            LightPetItemType = mt.ContainsKey("LightPetType") ? mt.GetInt("LightPetType") : 0,
                            ShimmerUpgradesMask = mt.ContainsKey("ShimmerMask") ? mt.GetByte("ShimmerMask") : (byte)0,
                            RipperUpgradesMask = mt.ContainsKey("RipperMask") ? mt.GetByte("RipperMask") : (byte)0,
                            FishCaught = mt.ContainsKey("Fish") ? mt.GetInt("Fish") : 0,
                            CratesCaught = mt.ContainsKey("Crates") ? mt.GetInt("Crates") : 0,
                            TilesBuilt = mt.ContainsKey("Built") ? mt.GetInt("Built") : 0
                        };
                        if (mt.ContainsKey("Class") && TryParseClass(mt.GetString("Class"), out GuildClass parsed))
                            r.Class = parsed;
                        else
                            r.Class = InferDefaultSaoClass(r.LastName, id);

                        if (mt.ContainsKey("Archetype"))
                            r.Archetype = (GuildArchetype)mt.GetInt("Archetype");
                        else
                            r.Archetype = InferDefaultArchetype(r.LastName, id, r.Class);

                        if (mt.ContainsKey("ReforgeStyle"))
                            r.ReforgeStyle = (ReforgePersonality)mt.GetInt("ReforgeStyle");
                        else
                            r.ReforgeStyle = InferDefaultReforgeStyle(r.LastName, id, r.Class);

                        if (string.IsNullOrEmpty(r.HobbyId))
                            r.HobbyId = InferDefaultHobby(r.LastName, id);

                        Records[id] = r;
                    }
                }
                catch { }
            }

            if (tag.ContainsKey("Towns"))
            {
                try
                {
                    var towns = tag.GetList<TagCompound>("Towns");
                    foreach (TagCompound tt in towns)
                    {
                        var rec = new BuiltTownRecord
                        {
                            BiomeKey = tt.ContainsKey("Biome") ? tt.GetString("Biome") : "",
                            OriginX = tt.ContainsKey("OX") ? tt.GetInt("OX") : 0,
                            OriginY = tt.ContainsKey("OY") ? tt.GetInt("OY") : 0,
                            PylonX = tt.ContainsKey("PX") ? tt.GetInt("PX") : 0,
                            PylonY = tt.ContainsKey("PY") ? tt.GetInt("PY") : 0,
                            Completed = tt.ContainsKey("Done") && tt.GetBool("Done"),
                            PylonPlaced = tt.ContainsKey("Pylon") && tt.GetBool("Pylon")
                        };
                        if (tt.ContainsKey("RX")) rec.RoomCentersX.AddRange(tt.GetList<int>("RX"));
                        if (tt.ContainsKey("RY")) rec.RoomCentersY.AddRange(tt.GetList<int>("RY"));
                        if (tt.ContainsKey("Npcs")) rec.AssignedNpcTypes.AddRange(tt.GetList<int>("Npcs"));
                        if (!string.IsNullOrEmpty(rec.BiomeKey))
                            BuiltTowns.Add(rec);
                    }
                }
                catch { }
            }
        }

        private sealed class WorldCacheDto
        {
            public int BossKills { get; set; }
            public bool SquadExploreActive { get; set; } = true;
            public bool AutoFarmEnabled { get; set; } = true;
            public bool AetherFound { get; set; }
            public bool AetherScouted { get; set; }
            public int AetherX { get; set; }
            public int AetherY { get; set; }
            public bool HellbridgeDone { get; set; }
            public int HellbridgeLastX { get; set; }
            public int HellbridgeY { get; set; }
            public bool ArenaBuilt { get; set; }
            public int ArenaX { get; set; }
            public int ArenaY { get; set; }
            public List<MemberCacheDto> Members { get; set; } = new List<MemberCacheDto>();
            public List<TownCacheDto> Towns { get; set; } = new List<TownCacheDto>();
        }

        private sealed class MemberCacheDto
        {
            public string StableId { get; set; } = "";
            public string LastName { get; set; } = "";
            public string Class { get; set; } = "";
            public int Archetype { get; set; }
            public int ReforgeStyle { get; set; }
            public string GoalId { get; set; } = "";
            public string HobbyId { get; set; } = "";
            public int MatsGathered { get; set; }
            public int GearUpgrades { get; set; }
            public int ItemsCrafted { get; set; }
            public int CrystalsUsed { get; set; }
            public int ItemsReforged { get; set; }
            public int PetItemType { get; set; }
            public int LightPetItemType { get; set; }
            public byte ShimmerUpgradesMask { get; set; }
            public byte RipperUpgradesMask { get; set; }
            public int FishCaught { get; set; }
            public int CratesCaught { get; set; }
            public int TilesBuilt { get; set; }
        }

        private sealed class TownCacheDto
        {
            public string BiomeKey { get; set; } = "";
            public int OriginX { get; set; }
            public int OriginY { get; set; }
            public int PylonX { get; set; }
            public int PylonY { get; set; }
            public bool Completed { get; set; }
            public bool PylonPlaced { get; set; }
            public List<int> RoomCentersX { get; set; } = new List<int>();
            public List<int> RoomCentersY { get; set; } = new List<int>();
            public List<int> AssignedNpcTypes { get; set; } = new List<int>();
        }

        private static string GetJsonMirrorPath()
        {
            string wname = string.IsNullOrWhiteSpace(Main.worldName) ? "default" : Main.worldName.Trim();
            char[] bad = Path.GetInvalidFileNameChars();
            for (int i = 0; i < bad.Length; i++)
                wname = wname.Replace(bad[i], '_');
            wname = wname.Replace(' ', '_');
            string dir = Path.Combine(Main.SavePath, "CalamityGuildBridge");
            return Path.Combine(dir, "world_cache_" + wname + ".json");
        }

        public void SaveJsonMirror()
        {
            try
            {
                string path = GetJsonMirrorPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var dto = new WorldCacheDto
                {
                    BossKills = BossKills,
                    SquadExploreActive = SquadExploreActive,
                    AutoFarmEnabled = AutoFarmEnabled,
                    AetherFound = AetherFound,
                    AetherScouted = AetherScouted,
                    AetherX = AetherX,
                    AetherY = AetherY,
                    HellbridgeDone = HellbridgeDone,
                    HellbridgeLastX = HellbridgeLastX,
                    HellbridgeY = HellbridgeY,
                    ArenaBuilt = ArenaBuilt,
                    ArenaX = ArenaX,
                    ArenaY = ArenaY
                };

                foreach (var kv in Records)
                {
                    MemberRecord r = kv.Value;
                    dto.Members.Add(new MemberCacheDto
                    {
                        StableId = r.StableId ?? kv.Key,
                        LastName = r.LastName ?? "",
                        Class = r.Class.ToString(),
                        Archetype = (int)r.Archetype,
                        ReforgeStyle = (int)r.ReforgeStyle,
                        GoalId = r.GoalId ?? "",
                        HobbyId = r.HobbyId ?? "",
                        MatsGathered = r.MatsGathered,
                        GearUpgrades = r.GearUpgrades,
                        ItemsCrafted = r.ItemsCrafted,
                        CrystalsUsed = r.CrystalsUsed,
                        ItemsReforged = r.ItemsReforged,
                        PetItemType = r.PetItemType,
                        LightPetItemType = r.LightPetItemType,
                        ShimmerUpgradesMask = r.ShimmerUpgradesMask,
                        RipperUpgradesMask = r.RipperUpgradesMask,
                        FishCaught = r.FishCaught,
                        CratesCaught = r.CratesCaught,
                        TilesBuilt = r.TilesBuilt
                    });
                }

                for (int i = 0; i < BuiltTowns.Count; i++)
                {
                    BuiltTownRecord t = BuiltTowns[i];
                    dto.Towns.Add(new TownCacheDto
                    {
                        BiomeKey = t.BiomeKey ?? "",
                        OriginX = t.OriginX,
                        OriginY = t.OriginY,
                        PylonX = t.PylonX,
                        PylonY = t.PylonY,
                        Completed = t.Completed,
                        PylonPlaced = t.PylonPlaced,
                        RoomCentersX = new List<int>(t.RoomCentersX),
                        RoomCentersY = new List<int>(t.RoomCentersY),
                        AssignedNpcTypes = new List<int>(t.AssignedNpcTypes)
                    });
                }

                string json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json);
            }
            catch { }
        }

        private bool TryLoadJsonMirror()
        {
            try
            {
                string path = GetJsonMirrorPath();
                if (!File.Exists(path))
                    return false;
                string json = File.ReadAllText(path);
                WorldCacheDto dto = JsonSerializer.Deserialize<WorldCacheDto>(json);
                if (dto == null)
                    return false;

                BossKills = dto.BossKills;
                SquadExploreActive = dto.SquadExploreActive;
                AutoFarmEnabled = dto.AutoFarmEnabled;
                AetherFound = dto.AetherFound;
                AetherScouted = dto.AetherScouted;
                AetherX = dto.AetherX;
                AetherY = dto.AetherY;
                HellbridgeDone = dto.HellbridgeDone;
                HellbridgeLastX = dto.HellbridgeLastX;
                HellbridgeY = dto.HellbridgeY;
                ArenaBuilt = dto.ArenaBuilt;
                ArenaX = dto.ArenaX;
                ArenaY = dto.ArenaY;

                if (dto.Members != null)
                {
                    for (int i = 0; i < dto.Members.Count; i++)
                    {
                        MemberCacheDto m = dto.Members[i];
                        if (m == null || string.IsNullOrEmpty(m.StableId))
                            continue;
                        var r = new MemberRecord
                        {
                            StableId = m.StableId,
                            LastName = m.LastName ?? "",
                            GoalId = m.GoalId ?? "",
                            HobbyId = m.HobbyId ?? "",
                            MatsGathered = m.MatsGathered,
                            GearUpgrades = m.GearUpgrades,
                            ItemsCrafted = m.ItemsCrafted,
                            CrystalsUsed = m.CrystalsUsed,
                            ItemsReforged = m.ItemsReforged,
                            PetItemType = m.PetItemType,
                            LightPetItemType = m.LightPetItemType,
                            ShimmerUpgradesMask = m.ShimmerUpgradesMask,
                            RipperUpgradesMask = m.RipperUpgradesMask,
                            FishCaught = m.FishCaught,
                            CratesCaught = m.CratesCaught,
                            TilesBuilt = m.TilesBuilt
                        };
                        if (TryParseClass(m.Class, out GuildClass parsed))
                            r.Class = parsed;
                        else
                            r.Class = InferDefaultSaoClass(r.LastName, r.StableId);
                        r.Archetype = m.Archetype > 0 ? (GuildArchetype)m.Archetype : InferDefaultArchetype(r.LastName, r.StableId, r.Class);
                        r.ReforgeStyle = m.ReforgeStyle > 0 ? (ReforgePersonality)m.ReforgeStyle : InferDefaultReforgeStyle(r.LastName, r.StableId, r.Class);
                        if (string.IsNullOrEmpty(r.HobbyId))
                            r.HobbyId = InferDefaultHobby(r.LastName, r.StableId);
                        Records[r.StableId] = r;
                    }
                }

                if (dto.Towns != null)
                {
                    for (int i = 0; i < dto.Towns.Count; i++)
                    {
                        TownCacheDto t = dto.Towns[i];
                        if (t == null || string.IsNullOrEmpty(t.BiomeKey))
                            continue;
                        var rec = new BuiltTownRecord
                        {
                            BiomeKey = t.BiomeKey,
                            OriginX = t.OriginX,
                            OriginY = t.OriginY,
                            PylonX = t.PylonX,
                            PylonY = t.PylonY,
                            Completed = t.Completed,
                            PylonPlaced = t.PylonPlaced
                        };
                        if (t.RoomCentersX != null) rec.RoomCentersX.AddRange(t.RoomCentersX);
                        if (t.RoomCentersY != null) rec.RoomCentersY.AddRange(t.RoomCentersY);
                        if (t.AssignedNpcTypes != null) rec.AssignedNpcTypes.AddRange(t.AssignedNpcTypes);
                        BuiltTowns.Add(rec);
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
