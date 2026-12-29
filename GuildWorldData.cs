using System;
using System.Collections.Generic;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace CalamityGuildAI7
{
    public enum GuildClass
    {
        Summoner = 0,
        Melee = 1,
        Ranger = 2,
        Mage = 3,
        Rogue = 4
    }

    public class MemberRecord
    {
        public string StableId;
        public string LastName;
        public GuildClass Class = GuildClass.Summoner;
        public string GoalId = "";
        public int MatsGathered;
        public int GearUpgrades;
        public int ItemsCrafted;
        public int CrystalsUsed;
        public int ItemsReforged;
    }

    public class GuildWorldData : ModSystem
    {
        public static GuildWorldData Instance { get; private set; }

        public int BossKills;
        public bool SquadExploreActive = true;
        public readonly Dictionary<string, MemberRecord> Records = new Dictionary<string, MemberRecord>(StringComparer.OrdinalIgnoreCase);

        public override void Load()
        {
            Instance = this;
        }

        public override void Unload()
        {
            Instance = null;
            Records.Clear();
            BossKills = 0;
            SquadExploreActive = true;
        }

        public override void OnWorldLoad()
        {
            Records.Clear();
            BossKills = 0;
            SquadExploreActive = true;
        }

        public override void OnWorldUnload()
        {
            Records.Clear();
            BossKills = 0;
            SquadExploreActive = true;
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
                rec = new MemberRecord { StableId = stableId, LastName = name ?? "", Class = InferDefaultSaoClass(name) };
                Records[stableId] = rec;
            }
            if (!string.IsNullOrWhiteSpace(name))
                rec.LastName = name;
            return rec;
        }

        private static GuildClass InferDefaultSaoClass(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return GuildClass.Summoner;
            string n = name.Trim().ToLowerInvariant();
            if (n == "asuna" || n == "eugeo" || n == "leafa") return GuildClass.Mage;
            if (n == "sinon" || n == "alice") return GuildClass.Ranger;
            if (n == "yuuki") return GuildClass.Rogue;
            return GuildClass.Summoner; // Silica, Yui, etc.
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
            tag["Version"] = 2;
            tag["BossKills"] = BossKills;
            tag["SquadExplore"] = SquadExploreActive;
            var list = new List<TagCompound>();
            foreach (var kv in Records)
            {
                MemberRecord r = kv.Value;
                list.Add(new TagCompound
                {
                    ["Id"] = r.StableId ?? kv.Key,
                    ["LastName"] = r.LastName ?? "",
                    ["Class"] = r.Class.ToString(),
                    ["GoalId"] = r.GoalId ?? "",
                    ["Mats"] = r.MatsGathered,
                    ["Upgrades"] = r.GearUpgrades,
                    ["Crafts"] = r.ItemsCrafted,
                    ["Crystals"] = r.CrystalsUsed,
                    ["Reforged"] = r.ItemsReforged
                });
            }
            tag["Members"] = list;
        }

        public override void LoadWorldData(TagCompound tag)
        {
            Records.Clear();
            BossKills = tag.ContainsKey("BossKills") ? tag.GetInt("BossKills") : 0;
            SquadExploreActive = !tag.ContainsKey("SquadExplore") || tag.GetBool("SquadExplore");
            if (!tag.ContainsKey("Members"))
                return;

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
                        MatsGathered = mt.ContainsKey("Mats") ? mt.GetInt("Mats") : 0,
                        GearUpgrades = mt.ContainsKey("Upgrades") ? mt.GetInt("Upgrades") : 0,
                        ItemsCrafted = mt.ContainsKey("Crafts") ? mt.GetInt("Crafts") : 0,
                        CrystalsUsed = mt.ContainsKey("Crystals") ? mt.GetInt("Crystals") : 0,
                        ItemsReforged = mt.ContainsKey("Reforged") ? mt.GetInt("Reforged") : 0
                    };
                    if (mt.ContainsKey("Class") && TryParseClass(mt.GetString("Class"), out GuildClass parsed))
                        r.Class = parsed;
                    Records[id] = r;
                }
            }
            catch { }
        }
    }
}
