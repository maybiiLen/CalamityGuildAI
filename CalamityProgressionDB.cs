using System;
using System.Collections.Generic;
using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI11
{
    public enum GuildStage
    {
        EarlyPreHM = 0,
        PostScourge = 1,
        PostEvil = 2,
        PostQueenBee = 3,
        PostSkeletron = 4,
        PostSlimeGod = 5,
        EarlyHardmode = 6,
        PostCryogenOrMech = 7,
        PostAllMechs = 8,
        PostPlantera = 9,
        PostGolem = 10,
        PostMoonLord = 11,
        PostProvidence = 12,
        PostDoG = 13,
        Endgame = 14
    }

    public enum AccCategory
    {
        ClassCore,
        Wings,
        Boots,
        Defense,
        Universal
    }

    public class TieredItem
    {
        public string Key;
        public int ItemType;
        public int Score;
        public GuildStage MinStage;
        public string RoleHint;
        public AccCategory AccCat;
    }

    public class ClassCatalog
    {
        public readonly List<TieredItem> Helmets = new List<TieredItem>();
        public readonly List<TieredItem> Chestplates = new List<TieredItem>();
        public readonly List<TieredItem> Leggings = new List<TieredItem>();
        public readonly List<TieredItem> Weapons = new List<TieredItem>();
        public readonly List<TieredItem> Accessories = new List<TieredItem>();
        public readonly Dictionary<int, TieredItem> ScoreByType = new Dictionary<int, TieredItem>();
    }

    public class BiomeDrop
    {
        public string ItemKey;
        public int MinCount;
        public int MaxCount;
        public float Chance;
        public int MinPickPower;
        public GuildStage MinStage;
    }

    public class GuildGoalDef
    {
        public string Id;
        public string DisplayName;
        public string ShortTag;
        public GuildStage MinStage;
        public GuildStage MaxRecommendedStage;
        public int MinPickPower;
        public List<BiomeDrop> Drops = new List<BiomeDrop>();
    }

    public static partial class CalamityProgressionDB
    {
        private static readonly Dictionary<GuildClass, ClassCatalog> Catalogs = new Dictionary<GuildClass, ClassCatalog>();
        public static readonly List<TieredItem> Minions = new List<TieredItem>();
        public static readonly List<TieredItem> Sentries = new List<TieredItem>();
        public static readonly List<TieredItem> Pickaxes = new List<TieredItem>();
        public static readonly List<TieredItem> SharedAccessories = new List<TieredItem>();
        public static readonly List<int> HealingPotionOrder = new List<int>();
        public static readonly List<int> ManaPotionOrder = new List<int>();
        public static readonly List<int> ArrowOrder = new List<int>();
        public static readonly List<int> BulletOrder = new List<int>();
        public static readonly HashSet<int> CswaGripTypes = new HashSet<int>();
        public static readonly List<GuildGoalDef> Goals = new List<GuildGoalDef>();

        private static readonly Dictionary<int, TieredItem> GlobalScoreLookup = new Dictionary<int, TieredItem>();
        private static readonly Dictionary<string, int> NameToTypeCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Func<bool>> BossGetterCache = new Dictionary<string, Func<bool>>(StringComparer.Ordinal);
        private static Type downedBossSystemType;
        private static bool initialized;

        public static void Initialize()
        {
            if (initialized)
                return;
            initialized = true;

            Catalogs.Clear();
            foreach (GuildClass cls in Enum.GetValues(typeof(GuildClass)))
                Catalogs[cls] = new ClassCatalog();

            Minions.Clear(); Sentries.Clear(); Pickaxes.Clear(); SharedAccessories.Clear();
            HealingPotionOrder.Clear(); ManaPotionOrder.Clear(); ArrowOrder.Clear(); BulletOrder.Clear();
            CswaGripTypes.Clear();
            Goals.Clear(); GlobalScoreLookup.Clear(); NameToTypeCache.Clear(); BossGetterCache.Clear();

            if (ModLoader.TryGetMod("CalamityMod", out Mod cal) && cal.Code != null)
                downedBossSystemType = cal.Code.GetType("CalamityMod.DownedBossSystem");

            PopulateSummonerCatalog();
            PopulateMultiClassCatalogs(); // From GeneratedMultiClassDB.cs (781 Calamity/Vanilla items + 55 shared accs)
            PopulateModpackCatalogs();    // From GeneratedModpackDB.cs (210 Vanilla NPC, Calamity NPC, CSWA, Clamity & CalamityHunt items!)
            PopulateWikiBiSCatalogs();    // From GeneratedWikiBiSDB.cs (+332 official calamitymod.wiki.gg ClassSetups items & 34 armor sets!)
            PopulateCswaGripSet();
            MergeSharedAccessoriesIntoAllClasses();
            PopulatePickaxes();
            PopulatePotionsAndAmmo();
            PopulateGoals();
        }

        private static void PopulateCswaGripSet()
        {
            string[] grips = new string[]
            {
                "CalamitySimpleWhipAddon:LeatherGrip",
                "CalamitySimpleWhipAddon:SilkGrip",
                "CalamitySimpleWhipAddon:RubberGrip",
                "CalamitySimpleWhipAddon:NecromanticGrip",
                "CalamitySimpleWhipAddon:EmperorsGrip"
            };
            foreach (string g in grips)
            {
                int id = ResolveItemType(g);
                if (id > 0) CswaGripTypes.Add(id);
            }
        }

        public static bool IsCswaGrip(int itemType)
        {
            return itemType > 0 && CswaGripTypes.Contains(itemType);
        }

        public static bool TryGetGlobalTierInfo(int itemType, out TieredItem info)
        {
            Initialize();
            return GlobalScoreLookup.TryGetValue(itemType, out info);
        }

        public static void Reset()
        {
            initialized = false;
        }

        public static ClassCatalog GetCatalog(GuildClass cls)
        {
            Initialize();
            return Catalogs.TryGetValue(cls, out ClassCatalog cat) ? cat : Catalogs[GuildClass.Summoner];
        }

        public static int ResolveItemType(string key)
        {
            if (string.IsNullOrEmpty(key))
                return 0;
            if (NameToTypeCache.TryGetValue(key, out int cached))
                return cached;

            int resolved = 0;
            int colon = key.IndexOf(':');
            if (colon > 0)
            {
                string modName = key.Substring(0, colon);
                string itemName = key.Substring(colon + 1);
                if (modName.Equals("Terraria", StringComparison.OrdinalIgnoreCase))
                {
                    if (ItemID.Search.TryGetId(itemName, out int vid))
                        resolved = vid;
                }
                else if (ModLoader.TryGetMod(modName, out Mod mod) && mod.TryFind<ModItem>(itemName, out ModItem mi))
                {
                    resolved = mi.Type;
                }
            }
            else if (ItemID.Search.TryGetId(key, out int vid))
            {
                resolved = vid;
            }

            NameToTypeCache[key] = resolved;
            return resolved;
        }

        private static void AddClassItem(GuildClass cls, string slot, string key, int score, GuildStage stage, string role = "")
        {
            int type = ResolveItemType(key);
            if (type <= 0)
                return;
            ClassCatalog cat = Catalogs[cls];
            if (cat.ScoreByType.ContainsKey(type))
                return;
            var entry = new TieredItem { Key = key, ItemType = type, Score = score, MinStage = stage, RoleHint = role, AccCat = AccCategory.ClassCore };
            if (slot == "Helmet") cat.Helmets.Add(entry);
            else if (slot == "Chestplate") cat.Chestplates.Add(entry);
            else if (slot == "Leggings") cat.Leggings.Add(entry);
            else if (slot == "Weapon") cat.Weapons.Add(entry);
            cat.ScoreByType[type] = entry;
            if (!GlobalScoreLookup.ContainsKey(type))
                GlobalScoreLookup[type] = entry;
        }

        private static void AddClassAcc(GuildClass cls, string key, int score, GuildStage stage, AccCategory accCat = AccCategory.ClassCore)
        {
            int type = ResolveItemType(key);
            if (type <= 0)
                return;
            ClassCatalog cat = Catalogs[cls];
            if (cat.ScoreByType.ContainsKey(type))
                return;
            var entry = new TieredItem { Key = key, ItemType = type, Score = score, MinStage = stage, RoleHint = "", AccCat = accCat };
            cat.Accessories.Add(entry);
            cat.ScoreByType[type] = entry;
            if (!GlobalScoreLookup.ContainsKey(type))
                GlobalScoreLookup[type] = entry;
        }

        private static void AddSharedAcc(string key, int score, GuildStage stage, AccCategory accCat)
        {
            int type = ResolveItemType(key);
            if (type <= 0)
                return;
            foreach (TieredItem ex in SharedAccessories)
                if (ex.ItemType == type)
                    return;
            var entry = new TieredItem { Key = key, ItemType = type, Score = score, MinStage = stage, RoleHint = "", AccCat = accCat };
            SharedAccessories.Add(entry);
            GlobalScoreLookup[type] = entry;
        }

        private static void MergeSharedAccessoriesIntoAllClasses()
        {
            foreach (var kv in Catalogs)
            {
                ClassCatalog cat = kv.Value;
                foreach (TieredItem sh in SharedAccessories)
                {
                    if (!cat.ScoreByType.ContainsKey(sh.ItemType))
                    {
                        cat.Accessories.Add(sh);
                        cat.ScoreByType[sh.ItemType] = sh;
                    }
                }
            }
        }

        private static void AddGlobal(List<TieredItem> list, string key, int score, GuildStage stage, string role = "")
        {
            int type = ResolveItemType(key);
            if (type <= 0)
                return;
            var entry = new TieredItem { Key = key, ItemType = type, Score = score, MinStage = stage, RoleHint = role, AccCat = AccCategory.ClassCore };
            list.Add(entry);
            GlobalScoreLookup[type] = entry;
            Catalogs[GuildClass.Summoner].ScoreByType[type] = entry;
        }

        public static bool TryGetTierInfo(GuildClass cls, int itemType, out TieredItem info)
        {
            Initialize();
            if (Catalogs.TryGetValue(cls, out ClassCatalog cat) && cat.ScoreByType.TryGetValue(itemType, out info))
                return true;
            return GlobalScoreLookup.TryGetValue(itemType, out info);
        }

        public static bool IsItemForClass(GuildClass cls, int itemType)
        {
            Initialize();
            return Catalogs.TryGetValue(cls, out ClassCatalog cat) && cat.ScoreByType.ContainsKey(itemType);
        }

        public static bool GetCalamityDowned(string memberName)
        {
            if (downedBossSystemType == null || string.IsNullOrEmpty(memberName))
                return false;
            try
            {
                if (!BossGetterCache.TryGetValue(memberName, out Func<bool> getter))
                {
                    BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                    PropertyInfo prop = downedBossSystemType.GetProperty(memberName, flags);
                    if (prop != null && prop.PropertyType == typeof(bool) && prop.GetMethod != null)
                    {
                        getter = () => (bool)prop.GetValue(null);
                    }
                    else
                    {
                        FieldInfo f = downedBossSystemType.GetField(memberName, flags)
                            ?? downedBossSystemType.GetField("_" + memberName, flags);
                        if (f != null && f.FieldType == typeof(bool))
                            getter = () => (bool)f.GetValue(null);
                        else
                            getter = () => false;
                    }
                    BossGetterCache[memberName] = getter;
                }
                return getter();
            }
            catch { }
            return false;
        }

        public static GuildStage GetCurrentStage()
        {
            if (GetCalamityDowned("downedYharon") || GetCalamityDowned("downedExoMechs") || GetCalamityDowned("downedCalamitas"))
                return GuildStage.Endgame;
            if (GetCalamityDowned("downedDoG") || GetCalamityDowned("downedPolterghast"))
                return GuildStage.PostDoG;
            if (GetCalamityDowned("downedProvidence"))
                return GuildStage.PostProvidence;
            if (NPC.downedMoonlord)
                return GuildStage.PostMoonLord;
            if (NPC.downedGolemBoss)
                return GuildStage.PostGolem;
            if (NPC.downedPlantBoss)
                return GuildStage.PostPlantera;
            if (NPC.downedMechBoss1 && NPC.downedMechBoss2 && NPC.downedMechBoss3)
                return GuildStage.PostAllMechs;
            if (GetCalamityDowned("downedCryogen") || NPC.downedMechBossAny)
                return GuildStage.PostCryogenOrMech;
            if (Main.hardMode)
                return GuildStage.EarlyHardmode;
            if (GetCalamityDowned("downedSlimeGod"))
                return GuildStage.PostSlimeGod;
            if (NPC.downedBoss3)
                return GuildStage.PostSkeletron;
            if (NPC.downedQueenBee)
                return GuildStage.PostQueenBee;
            if (NPC.downedBoss2 || GetCalamityDowned("downedHiveMind") || GetCalamityDowned("downedPerforator"))
                return GuildStage.PostEvil;
            if (GetCalamityDowned("downedDesertScourge") || NPC.downedBoss1)
                return GuildStage.PostScourge;
            return GuildStage.EarlyPreHM;
        }

        public static string GetStageSummary()
        {
            GuildStage st = GetCurrentStage();
            return st.ToString() +
                " (Hardmode=" + Main.hardMode +
                ", Scourge=" + GetCalamityDowned("downedDesertScourge") +
                ", EoW/BoC=" + NPC.downedBoss2 +
                ", Hive/Perf=" + (GetCalamityDowned("downedHiveMind") || GetCalamityDowned("downedPerforator")) +
                ", QueenBee=" + NPC.downedQueenBee +
                ", Skeletron=" + NPC.downedBoss3 +
                ", SlimeGod=" + GetCalamityDowned("downedSlimeGod") +
                ", Mechs=" + (NPC.downedMechBoss1 && NPC.downedMechBoss2 && NPC.downedMechBoss3) +
                ", Plantera=" + NPC.downedPlantBoss +
                ", MoonLord=" + NPC.downedMoonlord + ")";
        }

        private static void PopulateSummonerCatalog()
        {
            // Summoner Helmets
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:WulfrumHat", 10, GuildStage.EarlyPreHM);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:VictideHeadSummon", 20, GuildStage.PostScourge);
            AddClassItem(GuildClass.Summoner, "Helmet", "Terraria:BeeHeadgear", 35, GuildStage.PostQueenBee);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:AerospecHeadSummon", 34, GuildStage.PostEvil);
            AddClassItem(GuildClass.Summoner, "Helmet", "Terraria:ObsidianHelm", 44, GuildStage.PostSkeletron);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:StatigelHeadSummon", 50, GuildStage.PostSlimeGod);
            AddClassItem(GuildClass.Summoner, "Helmet", "Terraria:SpiderMask", 60, GuildStage.EarlyHardmode);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:MolluskShellmet", 62, GuildStage.EarlyHardmode);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:DaedalusHeadSummon", 70, GuildStage.PostCryogenOrMech);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:FathomSwarmerVisage", 75, GuildStage.PostCryogenOrMech);
            AddClassItem(GuildClass.Summoner, "Helmet", "Terraria:HallowedHood", 82, GuildStage.PostAllMechs);
            AddClassItem(GuildClass.Summoner, "Helmet", "Terraria:TikiMask", 90, GuildStage.PostPlantera);
            AddClassItem(GuildClass.Summoner, "Helmet", "Terraria:SpookyHelmet", 98, GuildStage.PostPlantera);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:PlaguebringerVisor", 104, GuildStage.PostGolem);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:HydrothermicHeadSummon", 108, GuildStage.PostGolem);
            AddClassItem(GuildClass.Summoner, "Helmet", "Terraria:StardustHelmet", 125, GuildStage.PostMoonLord);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:TarragonHeadSummon", 140, GuildStage.PostProvidence);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:BloodflareHeadSummon", 155, GuildStage.PostDoG);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:SilvaHeadSummon", 170, GuildStage.PostDoG);
            AddClassItem(GuildClass.Summoner, "Helmet", "CalamityMod:AuricTeslaHeadSummon", 200, GuildStage.Endgame);

            // Summoner Chestplates
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:WulfrumJacket", 10, GuildStage.EarlyPreHM);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:VictideBreastplate", 20, GuildStage.PostScourge);
            AddClassItem(GuildClass.Summoner, "Chestplate", "Terraria:BeeBreastplate", 35, GuildStage.PostQueenBee);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:AerospecBreastplate", 34, GuildStage.PostEvil);
            AddClassItem(GuildClass.Summoner, "Chestplate", "Terraria:ObsidianShirt", 44, GuildStage.PostSkeletron);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:StatigelArmor", 50, GuildStage.PostSlimeGod);
            AddClassItem(GuildClass.Summoner, "Chestplate", "Terraria:SpiderBreastplate", 60, GuildStage.EarlyHardmode);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:MolluskShellplate", 62, GuildStage.EarlyHardmode);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:DaedalusBreastplate", 70, GuildStage.PostCryogenOrMech);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:FathomSwarmerBreastplate", 75, GuildStage.PostCryogenOrMech);
            AddClassItem(GuildClass.Summoner, "Chestplate", "Terraria:HallowedPlateMail", 82, GuildStage.PostAllMechs);
            AddClassItem(GuildClass.Summoner, "Chestplate", "Terraria:TikiShirt", 90, GuildStage.PostPlantera);
            AddClassItem(GuildClass.Summoner, "Chestplate", "Terraria:SpookyBreastplate", 98, GuildStage.PostPlantera);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:PlaguebringerCarapace", 104, GuildStage.PostGolem);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:HydrothermicArmor", 108, GuildStage.PostGolem);
            AddClassItem(GuildClass.Summoner, "Chestplate", "Terraria:StardustBreastplate", 125, GuildStage.PostMoonLord);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:TarragonBreastplate", 140, GuildStage.PostProvidence);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:BloodflareBodyArmor", 155, GuildStage.PostDoG);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:SilvaArmor", 170, GuildStage.PostDoG);
            AddClassItem(GuildClass.Summoner, "Chestplate", "CalamityMod:AuricTeslaBodyArmor", 200, GuildStage.Endgame);

            // Summoner Leggings
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:WulfrumOveralls", 10, GuildStage.EarlyPreHM);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:VictideGreaves", 20, GuildStage.PostScourge);
            AddClassItem(GuildClass.Summoner, "Leggings", "Terraria:BeeGreaves", 35, GuildStage.PostQueenBee);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:AerospecLeggings", 34, GuildStage.PostEvil);
            AddClassItem(GuildClass.Summoner, "Leggings", "Terraria:ObsidianPants", 44, GuildStage.PostSkeletron);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:StatigelGreaves", 50, GuildStage.PostSlimeGod);
            AddClassItem(GuildClass.Summoner, "Leggings", "Terraria:SpiderGreaves", 60, GuildStage.EarlyHardmode);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:MolluskShelleggings", 62, GuildStage.EarlyHardmode);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:DaedalusLeggings", 70, GuildStage.PostCryogenOrMech);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:FathomSwarmerBoots", 75, GuildStage.PostCryogenOrMech);
            AddClassItem(GuildClass.Summoner, "Leggings", "Terraria:HallowedGreaves", 82, GuildStage.PostAllMechs);
            AddClassItem(GuildClass.Summoner, "Leggings", "Terraria:TikiPants", 90, GuildStage.PostPlantera);
            AddClassItem(GuildClass.Summoner, "Leggings", "Terraria:SpookyLeggings", 98, GuildStage.PostPlantera);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:PlaguebringerPistons", 104, GuildStage.PostGolem);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:HydrothermicSubligar", 108, GuildStage.PostGolem);
            AddClassItem(GuildClass.Summoner, "Leggings", "Terraria:StardustLeggings", 125, GuildStage.PostMoonLord);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:TarragonLeggings", 140, GuildStage.PostProvidence);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:BloodflareCuisses", 155, GuildStage.PostDoG);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:SilvaLeggings", 170, GuildStage.PostDoG);
            AddClassItem(GuildClass.Summoner, "Leggings", "CalamityMod:AuricTeslaCuisses", 200, GuildStage.Endgame);

            // Summoner Primary Weapons (Whips)
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:BlandWhip", 10, GuildStage.EarlyPreHM);
            AddClassItem(GuildClass.Summoner, "Weapon", "CalamitySimpleWhipAddon:RapierWhip", 15, GuildStage.EarlyPreHM);
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:ThornWhip", 30, GuildStage.PostScourge);
            AddClassItem(GuildClass.Summoner, "Weapon", "CalamitySimpleWhipAddon:LayeredPain", 34, GuildStage.PostEvil);
            AddClassItem(GuildClass.Summoner, "Weapon", "CalamitySimpleWhipAddon:BreezePiercer", 38, GuildStage.PostEvil);
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:BoneWhip", 48, GuildStage.PostSkeletron);
            AddClassItem(GuildClass.Summoner, "Weapon", "CalamitySimpleWhipAddon:Gelxyribose", 55, GuildStage.PostSlimeGod);
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:FireWhip", 66, GuildStage.EarlyHardmode);
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:CoolWhip", 72, GuildStage.EarlyHardmode);
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:SwordWhip", 84, GuildStage.PostAllMechs);
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:ScytheWhip", 98, GuildStage.PostPlantera);
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:MaceWhip", 102, GuildStage.PostPlantera);
            AddClassItem(GuildClass.Summoner, "Weapon", "Terraria:RainbowWhip", 118, GuildStage.PostGolem);
            AddClassItem(GuildClass.Summoner, "Weapon", "CalamitySimpleWhipAddon:CrackoftheUniverse", 174, GuildStage.PostDoG);
            AddClassItem(GuildClass.Summoner, "Weapon", "CalamitySimpleWhipAddon:Milkyway", 208, GuildStage.Endgame);
            AddClassItem(GuildClass.Summoner, "Weapon", "CalamitySimpleWhipAddon:AurelianSanctum", 216, GuildStage.Endgame);

            // Summoner Core Accessories
            AddClassAcc(GuildClass.Summoner, "CalamityMod:WulfrumBattery", 15, GuildStage.EarlyPreHM);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:FungalClump", 28, GuildStage.PostScourge);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:VoltaicJelly", 36, GuildStage.PostScourge);
            AddClassAcc(GuildClass.Summoner, "Terraria:PygmyNecklace", 42, GuildStage.PostQueenBee);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:SpiritGlyph", 46, GuildStage.PostSkeletron);
            AddClassAcc(GuildClass.Summoner, "Terraria:SummonerEmblem", 62, GuildStage.EarlyHardmode);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:JellyChargedBattery", 70, GuildStage.PostCryogenOrMech);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:NuclearFuelRod", 74, GuildStage.PostCryogenOrMech);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:HallowedRune", 76, GuildStage.PostAllMechs);
            AddClassAcc(GuildClass.Summoner, "Terraria:HerculesBeetle", 85, GuildStage.PostPlantera);
            AddClassAcc(GuildClass.Summoner, "Terraria:NecromanticScroll", 92, GuildStage.PostPlantera);
            AddClassAcc(GuildClass.Summoner, "Terraria:PapyrusScarab", 100, GuildStage.PostPlantera);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:StatisBlessing", 108, GuildStage.PostGolem);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:StarTaintedGenerator", 115, GuildStage.PostGolem);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:StatisCurse", 128, GuildStage.PostMoonLord);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:ProfanedSoulArtifact", 142, GuildStage.PostProvidence);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:PhantomicArtifact", 160, GuildStage.PostDoG);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:Nucleogenesis", 165, GuildStage.PostDoG);
            AddClassAcc(GuildClass.Summoner, "CalamityMod:DarkSunRing", 172, GuildStage.PostDoG);

            // Summoner Minion Staffs
            AddGlobal(Minions, "CalamityMod:WulfrumController", 12, GuildStage.EarlyPreHM, "Main");
            AddGlobal(Minions, "CalamityMod:BelladonnaSpiritStaff", 16, GuildStage.EarlyPreHM, "DoT");
            AddGlobal(Minions, "CalamityMod:StormjawStaff", 20, GuildStage.PostScourge, "DoT");
            AddGlobal(Minions, "CalamityMod:BrittleStarStaff", 24, GuildStage.PostScourge, "Main");
            AddGlobal(Minions, "Terraria:HornetStaff", 32, GuildStage.PostQueenBee, "DoT");
            AddGlobal(Minions, "CalamityMod:DankStaff", 38, GuildStage.PostEvil, "DoT");
            AddGlobal(Minions, "CalamityMod:VileFeeder", 42, GuildStage.PostEvil, "Swarm");
            AddGlobal(Minions, "CalamityMod:FleshOfInfidelity", 42, GuildStage.PostEvil, "Swarm");
            AddGlobal(Minions, "Terraria:ImpStaff", 44, GuildStage.PostEvil, "Main");
            AddGlobal(Minions, "CalamityMod:HerringStaff", 52, GuildStage.PostSkeletron, "Swarm");
            AddGlobal(Minions, "CalamityMod:SlimePuppetStaff", 54, GuildStage.PostSlimeGod, "Main");
            AddGlobal(Minions, "Terraria:SpiderStaff", 62, GuildStage.EarlyHardmode, "DoT");
            AddGlobal(Minions, "CalamityMod:BlackHawkRemote", 65, GuildStage.EarlyHardmode, "Main");
            AddGlobal(Minions, "CalamityMod:AncientIceChunk", 72, GuildStage.PostCryogenOrMech, "Main");
            AddGlobal(Minions, "CalamityMod:ShellfishStaff", 74, GuildStage.PostCryogenOrMech, "DoT");
            AddGlobal(Minions, "Terraria:SanguineStaff", 78, GuildStage.PostCryogenOrMech, "Swarm");
            AddGlobal(Minions, "Terraria:Smolstar", 80, GuildStage.PostCryogenOrMech, "Swarm");
            AddGlobal(Minions, "Terraria:OpticStaff", 84, GuildStage.PostAllMechs, "Main");
            AddGlobal(Minions, "CalamityMod:DormantBrimseeker", 86, GuildStage.PostAllMechs, "DoT");
            AddGlobal(Minions, "CalamityMod:EntropysVigil", 92, GuildStage.PostAllMechs, "Main");
            AddGlobal(Minions, "CalamityMod:PlantationStaff", 100, GuildStage.PostPlantera, "Swarm");
            AddGlobal(Minions, "Terraria:RavenStaff", 104, GuildStage.PostPlantera, "Main");
            AddGlobal(Minions, "CalamityMod:ResurrectionButterfly", 112, GuildStage.PostGolem, "Main");
            AddGlobal(Minions, "CalamityMod:TacticalPlagueEngine", 116, GuildStage.PostGolem, "DoT");
            AddGlobal(Minions, "Terraria:StardustCellStaff", 128, GuildStage.PostMoonLord, "DoT");
            AddGlobal(Minions, "Terraria:StardustDragonStaff", 130, GuildStage.PostMoonLord, "Main");
            AddGlobal(Minions, "CalamityMod:FlowersOfMortality", 142, GuildStage.PostProvidence, "DoT");
            AddGlobal(Minions, "CalamityMod:DazzlingStabberStaff", 146, GuildStage.PostProvidence, "Main");
            AddGlobal(Minions, "CalamityMod:Sirius", 156, GuildStage.PostDoG, "Main");
            AddGlobal(Minions, "CalamityMod:CalamarisLament", 160, GuildStage.PostDoG, "Swarm");
            AddGlobal(Minions, "CalamityMod:CosmicViperEngine", 172, GuildStage.PostDoG, "Main");
            AddGlobal(Minions, "CalamityMod:CorvidHarbringerStaff", 174, GuildStage.PostDoG, "Swarm");
            AddGlobal(Minions, "CalamityMod:YharonsKindleStaff", 190, GuildStage.Endgame, "Main");
            AddGlobal(Minions, "CalamityMod:MidnightSunBeacon", 192, GuildStage.Endgame, "DoT");
            AddGlobal(Minions, "CalamityMod:AresExoskeleton", 205, GuildStage.Endgame, "Main");
            AddGlobal(Minions, "CalamityMod:MirrorofKalandra", 210, GuildStage.Endgame, "Swarm");
            AddGlobal(Minions, "CalamityMod:Endogenesis", 220, GuildStage.Endgame, "Main");

            // Summoner Sentries
            AddGlobal(Sentries, "CalamityMod:RustyBeaconPrototype", 20, GuildStage.PostScourge);
            AddGlobal(Sentries, "CalamityMod:PolypLauncher", 26, GuildStage.PostScourge);
            AddGlobal(Sentries, "Terraria:HoundiusShootius", 30, GuildStage.PostEvil);
            AddGlobal(Sentries, "Terraria:DD2BallistraTowerT1Popper", 38, GuildStage.PostEvil);
            AddGlobal(Sentries, "Terraria:QueenSpiderStaff", 60, GuildStage.EarlyHardmode);
            AddGlobal(Sentries, "Terraria:StaffoftheFrostHydra", 98, GuildStage.PostPlantera);
            AddGlobal(Sentries, "CalamityMod:HivePod", 110, GuildStage.PostGolem);
            AddGlobal(Sentries, "CalamityMod:SpikecragStaff", 125, GuildStage.PostMoonLord);
            AddGlobal(Sentries, "CalamityMod:DreadmineStaff", 150, GuildStage.PostDoG);
            AddGlobal(Sentries, "CalamityMod:CadaverousCarrion", 168, GuildStage.PostDoG);
            AddGlobal(Sentries, "CalamityMod:AtlasMunitionsBeacon", 190, GuildStage.Endgame);
            AddGlobal(Sentries, "CalamityMod:EndoHydraStaff", 210, GuildStage.Endgame);
        }

        private static void PopulatePickaxes()
        {
            AddGlobal(Pickaxes, "Terraria:CopperPickaxe", 35, GuildStage.EarlyPreHM);
            AddGlobal(Pickaxes, "Terraria:IronPickaxe", 40, GuildStage.EarlyPreHM);
            AddGlobal(Pickaxes, "Terraria:GoldPickaxe", 55, GuildStage.EarlyPreHM);
            AddGlobal(Pickaxes, "Terraria:PlatinumPickaxe", 59, GuildStage.EarlyPreHM);
            AddGlobal(Pickaxes, "Terraria:NightmarePickaxe", 65, GuildStage.PostEvil);
            AddGlobal(Pickaxes, "Terraria:DeathbringerPickaxe", 70, GuildStage.PostEvil);
            AddGlobal(Pickaxes, "CalamityMod:SkyfringePickaxe", 75, GuildStage.PostEvil);
            AddGlobal(Pickaxes, "Terraria:MoltenPickaxe", 100, GuildStage.PostEvil);
            AddGlobal(Pickaxes, "Terraria:CobaltPickaxe", 110, GuildStage.EarlyHardmode);
            AddGlobal(Pickaxes, "Terraria:PalladiumPickaxe", 130, GuildStage.EarlyHardmode);
            AddGlobal(Pickaxes, "Terraria:MythrilPickaxe", 150, GuildStage.EarlyHardmode);
            AddGlobal(Pickaxes, "Terraria:OrichalcumPickaxe", 165, GuildStage.EarlyHardmode);
            AddGlobal(Pickaxes, "Terraria:AdamantitePickaxe", 180, GuildStage.EarlyHardmode);
            AddGlobal(Pickaxes, "Terraria:TitaniumPickaxe", 190, GuildStage.EarlyHardmode);
            AddGlobal(Pickaxes, "Terraria:PickaxeAxe", 200, GuildStage.PostAllMechs);
            AddGlobal(Pickaxes, "Terraria:Picksaw", 210, GuildStage.PostGolem);
            AddGlobal(Pickaxes, "CalamityMod:AstralPickaxe", 215, GuildStage.PostGolem);
            AddGlobal(Pickaxes, "CalamityMod:BlossomPickaxe", 275, GuildStage.PostProvidence);
            AddGlobal(Pickaxes, "CalamityMod:GenesisPickaxe", 300, GuildStage.Endgame);
        }

        private static void AddIdIfValid(List<int> list, string key)
        {
            int id = ResolveItemType(key);
            if (id > 0) list.Add(id);
        }

        private static void PopulatePotionsAndAmmo()
        {
            AddIdIfValid(HealingPotionOrder, "CalamityMod:OmegaHealingPotion");
            AddIdIfValid(HealingPotionOrder, "CalamityMod:SupremeHealingPotion");
            AddIdIfValid(HealingPotionOrder, "CalamityHunt:SupremeRestorationPotion");
            AddIdIfValid(HealingPotionOrder, "Terraria:SuperHealingPotion");
            AddIdIfValid(HealingPotionOrder, "Terraria:GreaterHealingPotion");
            AddIdIfValid(HealingPotionOrder, "Terraria:HealingPotion");
            AddIdIfValid(HealingPotionOrder, "Terraria:LesserHealingPotion");

            AddIdIfValid(ManaPotionOrder, "CalamityMod:SupremeManaPotion");
            AddIdIfValid(ManaPotionOrder, "Terraria:SuperManaPotion");
            AddIdIfValid(ManaPotionOrder, "Terraria:GreaterManaPotion");
            AddIdIfValid(ManaPotionOrder, "Terraria:ManaPotion");
            AddIdIfValid(ManaPotionOrder, "Terraria:LesserManaPotion");

            AddIdIfValid(ArrowOrder, "Terraria:EndlessQuiver");
            AddIdIfValid(ArrowOrder, "Terraria:HolyArrow");
            AddIdIfValid(ArrowOrder, "Terraria:IchorArrow");
            AddIdIfValid(ArrowOrder, "Terraria:CursedArrow");
            AddIdIfValid(ArrowOrder, "Terraria:HellfireArrow");
            AddIdIfValid(ArrowOrder, "Terraria:JestersArrow");
            AddIdIfValid(ArrowOrder, "Terraria:FrostburnArrow");
            AddIdIfValid(ArrowOrder, "Terraria:FlamingArrow");
            AddIdIfValid(ArrowOrder, "Terraria:WoodenArrow");

            AddIdIfValid(BulletOrder, "Terraria:EndlessMusketPouch");
            AddIdIfValid(BulletOrder, "Terraria:ChlorophyteBullet");
            AddIdIfValid(BulletOrder, "Terraria:IchorBullet");
            AddIdIfValid(BulletOrder, "Terraria:CursedBullet");
            AddIdIfValid(BulletOrder, "Terraria:CrystalBullet");
            AddIdIfValid(BulletOrder, "Terraria:HighVelocityBullet");
            AddIdIfValid(BulletOrder, "Terraria:MeteorShot");
            AddIdIfValid(BulletOrder, "Terraria:SilverBullet");
            AddIdIfValid(BulletOrder, "Terraria:TungstenBullet");
            AddIdIfValid(BulletOrder, "Terraria:MusketBall");
        }

        private static GuildGoalDef MakeGoal(string id, string name, string tag, GuildStage minSt, GuildStage maxSt, int pick, params BiomeDrop[] drops)
        {
            var g = new GuildGoalDef
            {
                Id = id, DisplayName = name, ShortTag = tag,
                MinStage = minSt, MaxRecommendedStage = maxSt, MinPickPower = pick
            };
            g.Drops.AddRange(drops);
            return g;
        }

        private static BiomeDrop Drop(string key, int min, int max, float chance, int pick = 0, GuildStage st = GuildStage.EarlyPreHM)
        {
            return new BiomeDrop { ItemKey = key, MinCount = min, MaxCount = max, Chance = chance, MinPickPower = pick, MinStage = st };
        }

        private static void PopulateGoals()
        {
            Goals.Add(MakeGoal("forest_forage", "Foraging Forest & Ores", "Forest", GuildStage.EarlyPreHM, GuildStage.PostSlimeGod, 0,
                Drop("Terraria:Wood", 8, 20, 0.70f),
                Drop("Terraria:Daybloom", 1, 3, 0.45f),
                Drop("Terraria:FallenStar", 1, 3, 0.40f),
                Drop("Terraria:IronOre", 4, 10, 0.45f),
                Drop("Terraria:GoldOre", 3, 8, 0.35f),
                Drop("Terraria:TatteredCloth", 1, 2, 0.30f),
                Drop("CalamityMod:WulfrumMetalScrap", 2, 5, 0.45f)));

            Goals.Add(MakeGoal("jungle_hunt", "Hunting Underground Jungle", "Jungle", GuildStage.EarlyPreHM, GuildStage.PostSlimeGod, 0,
                Drop("Terraria:JungleSpores", 2, 5, 0.65f),
                Drop("Terraria:Stinger", 2, 4, 0.65f),
                Drop("Terraria:Vine", 1, 2, 0.40f),
                Drop("Terraria:Moonglow", 1, 3, 0.35f),
                Drop("Terraria:BeeWax", 2, 5, 0.40f, 0, GuildStage.PostQueenBee)));

            Goals.Add(MakeGoal("sunken_sea", "Diving Sunken Sea", "Sunken Sea", GuildStage.PostScourge, GuildStage.PostCryogenOrMech, 0,
                Drop("CalamityMod:PearlShard", 3, 7, 0.70f),
                Drop("CalamityMod:SeaPrism", 2, 5, 0.55f, 55),
                Drop("CalamityMod:SeaRemains", 2, 4, 0.50f),
                Drop("CalamityMod:VoltaicJelly", 1, 1, 0.14f),
                Drop("CalamityMod:MolluskHusk", 1, 3, 0.45f, 0, GuildStage.EarlyHardmode)));

            Goals.Add(MakeGoal("evil_cavern", "Raiding Evil Caverns", "Evil", GuildStage.PostScourge, GuildStage.PostSlimeGod, 0,
                Drop("Terraria:RottenChunk", 3, 6, 0.55f),
                Drop("Terraria:DemoniteOre", 4, 10, 0.50f, 55),
                Drop("Terraria:ShadowScale", 2, 5, 0.45f, 0, GuildStage.PostEvil),
                Drop("Terraria:Deathweed", 1, 3, 0.40f)));

            Goals.Add(MakeGoal("sky_aerialite", "Mining Sky Aerialite", "Sky", GuildStage.PostEvil, GuildStage.EarlyHardmode, 65,
                Drop("CalamityMod:AerialiteOre", 5, 12, 0.75f, 65),
                Drop("Terraria:Feather", 2, 4, 0.60f),
                Drop("Terraria:SunplateBlock", 4, 10, 0.50f),
                Drop("Terraria:RainCloud", 3, 7, 0.50f),
                Drop("Terraria:SoulofFlight", 2, 5, 0.45f, 0, GuildStage.EarlyHardmode)));

            Goals.Add(MakeGoal("underworld_hellstone", "Mining Underworld Hellstone", "Hell", GuildStage.PostEvil, GuildStage.EarlyHardmode, 65,
                Drop("Terraria:Hellstone", 6, 14, 0.75f, 65),
                Drop("Terraria:Obsidian", 4, 9, 0.65f, 65),
                Drop("Terraria:Fireblossom", 1, 3, 0.40f),
                Drop("CalamityMod:EssenceofHavoc", 1, 3, 0.45f, 0, GuildStage.EarlyHardmode)));

            Goals.Add(MakeGoal("dungeon_raid", "Clearing Dungeon Bones", "Dungeon", GuildStage.PostSkeletron, GuildStage.PostPlantera, 0,
                Drop("Terraria:Bone", 8, 18, 0.80f),
                Drop("Terraria:Cobweb", 10, 22, 0.55f),
                Drop("CalamityMod:AncientBoneDust", 2, 4, 0.45f),
                Drop("Terraria:Ectoplasm", 2, 5, 0.55f, 0, GuildStage.PostPlantera)));

            Goals.Add(MakeGoal("hardmode_ores", "Mining Hardmode Ores", "HM Ores", GuildStage.EarlyHardmode, GuildStage.PostAllMechs, 100,
                Drop("Terraria:CobaltOre", 6, 14, 0.55f, 100),
                Drop("Terraria:MythrilOre", 5, 12, 0.55f, 110),
                Drop("Terraria:AdamantiteOre", 5, 10, 0.50f, 150),
                Drop("Terraria:SpiderFang", 2, 5, 0.55f),
                Drop("Terraria:SoulofNight", 2, 5, 0.50f)));

            Goals.Add(MakeGoal("hallow_farm", "Farming The Hallow", "Hallow", GuildStage.EarlyHardmode, GuildStage.PostPlantera, 0,
                Drop("Terraria:CrystalShard", 4, 9, 0.70f),
                Drop("Terraria:PixieDust", 4, 10, 0.70f),
                Drop("Terraria:SoulofLight", 2, 5, 0.60f),
                Drop("Terraria:UnicornHorn", 1, 2, 0.40f),
                Drop("CalamityMod:EssenceofSunlight", 1, 3, 0.45f),
                Drop("Terraria:HallowedBar", 2, 5, 0.40f, 0, GuildStage.PostAllMechs)));

            Goals.Add(MakeGoal("cryonic_snow", "Mining Cryonic Snow", "Tundra", GuildStage.PostCryogenOrMech, GuildStage.PostPlantera, 150,
                Drop("CalamityMod:CryonicOre", 6, 14, 0.75f, 150),
                Drop("CalamityMod:EssenceofEleum", 2, 4, 0.60f),
                Drop("Terraria:FrostCore", 1, 1, 0.20f)));

            Goals.Add(MakeGoal("hardmode_jungle", "Mining Chlorophyte & Perennial", "HM Jungle", GuildStage.PostAllMechs, GuildStage.PostMoonLord, 200,
                Drop("Terraria:ChlorophyteOre", 6, 14, 0.70f, 200),
                Drop("CalamityMod:PerennialOre", 5, 12, 0.65f, 200, GuildStage.PostPlantera),
                Drop("CalamityMod:LivingShard", 1, 3, 0.45f, 0, GuildStage.PostPlantera),
                Drop("CalamityMod:PlagueCellCanister", 2, 5, 0.50f, 0, GuildStage.PostGolem),
                Drop("Terraria:LifeFruit", 1, 1, 0.25f, 0, GuildStage.PostAllMechs)));

            Goals.Add(MakeGoal("abyss_dive", "Exploring The Abyss", "Abyss", GuildStage.PostCryogenOrMech, GuildStage.Endgame, 100,
                Drop("CalamityMod:DepthCells", 2, 5, 0.60f),
                Drop("CalamityMod:Lumenyl", 2, 5, 0.60f),
                Drop("CalamityMod:ScoriaOre", 5, 12, 0.65f, 200, GuildStage.PostGolem),
                Drop("CalamityMod:ReaperTooth", 1, 2, 0.30f, 0, GuildStage.PostMoonLord)));

            Goals.Add(MakeGoal("astral_infection", "Scouting Astral Infection", "Astral", GuildStage.EarlyHardmode, GuildStage.PostMoonLord, 100,
                Drop("CalamityMod:StarblightSoot", 4, 9, 0.75f),
                Drop("CalamityMod:AstralOre", 5, 12, 0.65f, 200, GuildStage.PostGolem)));

            Goals.Add(MakeGoal("post_ml_farm", "Endgame Calamity Expedition", "Endgame", GuildStage.PostMoonLord, GuildStage.Endgame, 210,
                Drop("CalamityMod:UnholyEssence", 3, 7, 0.70f),
                Drop("CalamityMod:Bloodstone", 3, 7, 0.60f, 0, GuildStage.PostProvidence),
                Drop("CalamityMod:UelibloomOre", 6, 14, 0.65f, 210, GuildStage.PostProvidence),
                Drop("CalamityMod:Necroplasm", 3, 6, 0.60f, 0, GuildStage.PostDoG),
                Drop("CalamityMod:AuricOre", 4, 10, 0.60f, 275, GuildStage.Endgame)));
        }

        public static string ResolveBiomeDropKey(string rawKey)
        {
            if (WorldGen.crimson)
            {
                if (rawKey == "Terraria:RottenChunk") return "Terraria:Vertebrae";
                if (rawKey == "Terraria:DemoniteOre") return "Terraria:CrimtaneOre";
                if (rawKey == "Terraria:ShadowScale") return "Terraria:TissueSample";
            }
            return rawKey;
        }

        public static List<GuildGoalDef> GetValidGoals(GuildStage stage, int pickPower)
        {
            var result = new List<GuildGoalDef>();
            foreach (GuildGoalDef g in Goals)
            {
                if (stage >= g.MinStage && pickPower >= g.MinPickPower)
                    result.Add(g);
            }
            if (result.Count == 0 && Goals.Count > 0)
                result.Add(Goals[0]);
            return result;
        }

        public static GuildGoalDef GetGoalById(string id)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            foreach (GuildGoalDef g in Goals)
            {
                if (g.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    return g;
            }
            return null;
        }
    }
}
