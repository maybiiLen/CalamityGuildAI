using System;
using System.Collections.Generic;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI19
{
    public struct ItemValuationResult
    {
        public int ItemType;
        public string ItemName;
        public int KeepWeight;
        public int MaxKeepCopies;
        public bool NeverSell;
        public bool ShouldSell;
        public int SellCount;
        public long UnitSellCopper;
        public string Reason;
    }

    public sealed class GuildSquadGearSnapshot
    {
        public GuildStage CurrentStage;
        public float HappiestVendorMult = 1.0f;
        public string HappiestVendorName = "Merchant";
        public readonly Dictionary<GuildClass, int> MinWeaponScore = new Dictionary<GuildClass, int>();
        public readonly Dictionary<GuildClass, int> MinHelmetScore = new Dictionary<GuildClass, int>();
        public readonly Dictionary<GuildClass, int> MinChestScore = new Dictionary<GuildClass, int>();
        public readonly Dictionary<GuildClass, int> MinLegsScore = new Dictionary<GuildClass, int>();
        public readonly Dictionary<GuildClass, int> MinAccScore = new Dictionary<GuildClass, int>();
        public readonly Dictionary<GuildClass, int> MemberCountByClass = new Dictionary<GuildClass, int>();
        public int MinPickPower = 100;
        public int MinAxePower = 50;
        public int MinHammerPower = 50;
        public int MissingPetCount;
        public int MissingLightPetCount;
        public int MissingMountCount;
        public int MissingHookCount;
        public int TotalMembers;
    }

    /// <summary>
    /// Deterministic, recipe-graph-aware item keep-weight & sell valuation engine.
    /// Evaluates every item against live Main.recipe[] transitive upgrade chains (depth 4),
    /// CalamityProgressionDB / Wiki BiS / Modpack DB tiers, Shimmer locks, and live 10-player squad gear.
    /// </summary>
    public class GuildItemValuation : ModSystem
    {
        private static bool recipeIndexBuilt;
        private static readonly Dictionary<int, int> MaxCraftResultStage = new Dictionary<int, int>();
        private static readonly Dictionary<int, string> BestCraftResultName = new Dictionary<int, string>();
        private static readonly HashSet<int> ProtectedRecipeIngredients = new HashSet<int>();
        private static readonly HashSet<int> RipperUpgradeIds = new HashSet<int>();

        public override void PostAddRecipes()
        {
            BuildRecipeValuationIndex();
        }

        public override void Unload()
        {
            recipeIndexBuilt = false;
            MaxCraftResultStage.Clear();
            BestCraftResultName.Clear();
            ProtectedRecipeIngredients.Clear();
            RipperUpgradeIds.Clear();
        }

        public static void EnsureIndexBuilt()
        {
            if (!recipeIndexBuilt)
                BuildRecipeValuationIndex();
        }

        public static void BuildRecipeValuationIndex()
        {
            recipeIndexBuilt = true;
            MaxCraftResultStage.Clear();
            BestCraftResultName.Clear();
            ProtectedRecipeIngredients.Clear();
            RipperUpgradeIds.Clear();

            try
            {
                CalamityProgressionDB.Initialize();

                string[] rippers = new string[]
                {
                    "CalamityMod:MushroomPlasmaRoot",
                    "CalamityMod:InfernalBlood",
                    "CalamityMod:RedLightningContainer",
                    "CalamityMod:ElectrolyteGelPack",
                    "CalamityMod:StarlightFuelCell",
                    "CalamityMod:Ectoheart"
                };
                for (int i = 0; i < rippers.Length; i++)
                {
                    int id = CalamityProgressionDB.ResolveItemType(rippers[i]);
                    if (id > 0) RipperUpgradeIds.Add(id);
                }

                if (Main.recipe == null)
                    return;

                // Pass 0: seed each recipe result's own direct stage
                var activeRecipes = new List<Recipe>(Math.Max(16, Recipe.numRecipes));
                for (int r = 0; r < Recipe.numRecipes && r < Main.recipe.Length; r++)
                {
                    Recipe rec = Main.recipe[r];
                    if (rec == null || rec.Disabled || rec.createItem == null || rec.createItem.IsAir)
                        continue;
                    if (rec.requiredItem == null || rec.requiredItem.Count == 0)
                        continue;
                    activeRecipes.Add(rec);

                    int resType = rec.createItem.type;
                    int resStage = EstimateItemStage(rec.createItem);
                    bool resSpecial = IsProtectedCraftResult(rec.createItem);

                    for (int k = 0; k < rec.requiredItem.Count; k++)
                    {
                        Item ing = rec.requiredItem[k];
                        if (ing == null || ing.IsAir || ing.type <= 0)
                            continue;
                        if (resSpecial)
                            ProtectedRecipeIngredients.Add(ing.type);
                        if (!MaxCraftResultStage.TryGetValue(ing.type, out int cur) || resStage > cur)
                        {
                            MaxCraftResultStage[ing.type] = resStage;
                            BestCraftResultName[ing.type] = rec.createItem.Name;
                        }
                    }
                }

                // Passes 1..3: transitive propagation up to depth 4 (e.g. Hermes -> Spectre -> Lightning -> Frostspark -> Terraspark -> Tracers!)
                for (int pass = 0; pass < 3; pass++)
                {
                    bool changed = false;
                    for (int i = 0; i < activeRecipes.Count; i++)
                    {
                        Recipe rec = activeRecipes[i];
                        int resType = rec.createItem.type;
                        int resCeiling = EstimateItemStage(rec.createItem);
                        string resName = rec.createItem.Name;

                        if (MaxCraftResultStage.TryGetValue(resType, out int deeperStage) && deeperStage > resCeiling)
                        {
                            resCeiling = deeperStage;
                            if (BestCraftResultName.TryGetValue(resType, out string deeperName) && !string.IsNullOrEmpty(deeperName))
                                resName = deeperName;
                        }

                        bool resProt = ProtectedRecipeIngredients.Contains(resType);

                        for (int k = 0; k < rec.requiredItem.Count; k++)
                        {
                            Item ing = rec.requiredItem[k];
                            if (ing == null || ing.IsAir || ing.type <= 0)
                                continue;
                            if (resProt && ProtectedRecipeIngredients.Add(ing.type))
                                changed = true;
                            if (!MaxCraftResultStage.TryGetValue(ing.type, out int cur) || resCeiling > cur)
                            {
                                MaxCraftResultStage[ing.type] = resCeiling;
                                BestCraftResultName[ing.type] = resName;
                                changed = true;
                            }
                        }
                    }
                    if (!changed)
                        break;
                }
            }
            catch { }
        }

        private static bool IsProtectedCraftResult(Item res)
        {
            if (res == null || res.IsAir)
                return false;
            if (res.type < ItemID.Sets.SortingPriorityBossSpawns.Length && ItemID.Sets.SortingPriorityBossSpawns[res.type] >= 0)
                return true;
            if (res.potion || res.buffType > 0)
                return true;
            if (res.ModItem != null && res.ModItem.Mod != null &&
                string.Equals(res.ModItem.Mod.Name, "MagicStorage", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        public static GuildSquadGearSnapshot BuildSquadSnapshot(Player owner)
        {
            EnsureIndexBuilt();
            var snap = new GuildSquadGearSnapshot
            {
                CurrentStage = CalamityProgressionDB.GetCurrentStage()
            };

            // Determine happiest alive Town NPC for accurate sell payout
            try
            {
                TownShopSnapshot shopSnap = TownShopBridge.GetSnapshot(owner);
                if (shopSnap != null && shopSnap.Vendors != null && shopSnap.Vendors.Count > 0)
                {
                    AliveVendorInfo best = shopSnap.Vendors[0];
                    for (int i = 1; i < shopSnap.Vendors.Count; i++)
                    {
                        if (shopSnap.Vendors[i].PriceMult < best.PriceMult)
                            best = shopSnap.Vendors[i];
                    }
                    snap.HappiestVendorMult = Math.Clamp((float)best.PriceMult, 0.75f, 1.50f);
                    snap.HappiestVendorName = !string.IsNullOrEmpty(best.NpcName) ? best.NpcName : "Merchant";
                }
            }
            catch { }

            if (owner == null || !owner.active)
                return snap;

            int minPick = 9999;
            int minAxe = 9999;
            int minHammer = 9999;

            var members = CompanionBridge.GetAllActiveMembers(owner);
            snap.TotalMembers = members.Count + 1;

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Melee;
                snap.MemberCountByClass[cls] = (snap.MemberCountByClass.TryGetValue(cls, out int cnt) ? cnt : 0) + 1;

                ClassCatalog cat = CalamityProgressionDB.GetCatalog(cls);

                Item wpn = CompanionBridge.GetPrimaryWeapon(m);
                int wScore = ScoreItemForClass(wpn, cat, cls);
                UpdateMin(snap.MinWeaponScore, cls, wScore);

                Item helm = CompanionBridge.GetArmor(m, 0);
                Item chest = CompanionBridge.GetArmor(m, 1);
                Item legs = CompanionBridge.GetArmor(m, 2);
                UpdateMin(snap.MinHelmetScore, cls, ScoreItemForClass(helm, cat, cls));
                UpdateMin(snap.MinChestScore, cls, ScoreItemForClass(chest, cat, cls));
                UpdateMin(snap.MinLegsScore, cls, ScoreItemForClass(legs, cat, cls));

                int worstAcc = 9999;
                List<Item> accs = CompanionBridge.GetUnlockedAccessories(m, out _);
                for (int s = 0; s < accs.Count; s++)
                {
                    Item acc = accs[s];
                    int aScore = ScoreItemForClass(acc, cat, cls);
                    if (aScore < worstAcc)
                        worstAcc = aScore;
                }
                if (worstAcc < 9999)
                    UpdateMin(snap.MinAccScore, cls, worstAcc);

                int pk = CompanionBridge.GetPickaxePower(m);
                if (pk > 0 && pk < minPick) minPick = pk;

                Item mPet = CompanionBridge.GetMiscEquip(m, 0);
                if (mPet == null || mPet.IsAir) snap.MissingPetCount++;
                Item mLight = CompanionBridge.GetMiscEquip(m, 1);
                if (mLight == null || mLight.IsAir) snap.MissingLightPetCount++;
                Item mMount = CompanionBridge.GetMiscEquip(m, 3);
                if (mMount == null || mMount.IsAir) snap.MissingMountCount++;
                Item mHook = CompanionBridge.GetMiscEquip(m, 4);
                if (mHook == null || mHook.IsAir) snap.MissingHookCount++;
            }

            // Include Kirito as Melee leader baseline so we never sell upgrades Kirito himself might use!
            snap.MemberCountByClass[GuildClass.Melee] = (snap.MemberCountByClass.TryGetValue(GuildClass.Melee, out int mc) ? mc : 0) + 1;
            ClassCatalog meleeCat = CalamityProgressionDB.GetCatalog(GuildClass.Melee);
            if (owner.HeldItem != null && !owner.HeldItem.IsAir && owner.HeldItem.damage > 0)
                UpdateMin(snap.MinWeaponScore, GuildClass.Melee, ScoreItemForClass(owner.HeldItem, meleeCat, GuildClass.Melee));
            if (owner.armor != null && owner.armor.Length >= 3)
            {
                UpdateMin(snap.MinHelmetScore, GuildClass.Melee, ScoreItemForClass(owner.armor[0], meleeCat, GuildClass.Melee));
                UpdateMin(snap.MinChestScore, GuildClass.Melee, ScoreItemForClass(owner.armor[1], meleeCat, GuildClass.Melee));
                UpdateMin(snap.MinLegsScore, GuildClass.Melee, ScoreItemForClass(owner.armor[2], meleeCat, GuildClass.Melee));
            }

            if (minPick < 9999) snap.MinPickPower = minPick;
            if (minAxe < 9999) snap.MinAxePower = minAxe;
            if (minHammer < 9999) snap.MinHammerPower = minHammer;

            return snap;
        }

        private static void UpdateMin(Dictionary<GuildClass, int> dict, GuildClass cls, int val)
        {
            if (!dict.TryGetValue(cls, out int cur) || val < cur)
                dict[cls] = val;
        }

        private static int ScoreItemForClass(Item it, ClassCatalog cat, GuildClass cls)
        {
            if (it == null || it.IsAir)
                return 0;
            if (cat != null && cat.ScoreByType.TryGetValue(it.type, out TieredItem ti))
                return ti.Score;
            if (CalamityProgressionDB.TryGetGlobalTierInfo(it.type, out TieredItem gi))
                return gi.Score;
            if (it.damage > 0)
                return Math.Max(10, it.damage + Math.Max(0, it.rare) * 12);
            if (it.defense > 0)
                return Math.Max(10, it.defense * 5 + Math.Max(0, it.rare) * 10);
            if (it.accessory)
                return Math.Max(15, Math.Max(0, it.rare) * 14 + (it.expert ? 25 : 0));
            return 0;
        }

        public static long ComputeSellCopper(Item sample, float happiestVendorMult)
        {
            if (sample == null || sample.IsAir || sample.value <= 0)
                return 0L;
            // Vanilla/tML sell value = (value / 5) adjusted by vendor happiness (0.75x happy vendor pays +33% MORE!)
            float mult = Math.Clamp(happiestVendorMult, 0.75f, 1.50f);
            double raw = (sample.value / 5.0) / mult;
            return Math.Max(1L, (long)Math.Round(raw));
        }

        public static int EstimateItemStage(Item it)
        {
            if (it == null || it.IsAir)
                return 0;

            if (CalamityProgressionDB.TryGetGlobalTierInfo(it.type, out TieredItem gi))
                return (int)gi.MinStage;

            // Expert (-12) and Master (-13) rainbow/fiery rarities must NOT be lumped into rare <= 0!
            if (it.rare == ItemRarityID.Expert || it.rare == ItemRarityID.Master || it.expert)
            {
                if (it.value >= 500000) return (int)GuildStage.PostPlantera;
                if (it.value >= 250000) return (int)GuildStage.EarlyHardmode;
                if (it.value >= 120000) return (int)GuildStage.PostSkeletron;
                if (it.value >= 80000) return (int)GuildStage.PostQueenBee;
                return (int)GuildStage.PostEvil;
            }

            if (it.rare <= ItemRarityID.White) return (int)GuildStage.EarlyPreHM;
            if (it.rare == ItemRarityID.Blue) return (int)GuildStage.PostScourge;
            if (it.rare == ItemRarityID.Green) return (int)GuildStage.PostEvil;
            if (it.rare == ItemRarityID.Orange) return (int)GuildStage.PostSkeletron;
            if (it.rare == ItemRarityID.LightRed) return (int)GuildStage.EarlyHardmode;
            if (it.rare == ItemRarityID.Pink) return (int)GuildStage.PostCryogenOrMech;
            if (it.rare == ItemRarityID.LightPurple) return (int)GuildStage.PostAllMechs;
            if (it.rare == ItemRarityID.Lime) return (int)GuildStage.PostPlantera;
            if (it.rare == ItemRarityID.Yellow) return (int)GuildStage.PostGolem;
            if (it.rare == ItemRarityID.Cyan || it.rare == ItemRarityID.Red) return (int)GuildStage.PostMoonLord;
            if (it.rare == ItemRarityID.Purple) return (int)GuildStage.PostProvidence;
            return (int)GuildStage.PostDoG;
        }

        public static bool IsHardNeverSell(Item it, out string vetoReason)
        {
            vetoReason = "";
            if (it == null || it.IsAir)
            {
                vetoReason = "Air";
                return true;
            }
            if (it.favorited)
            {
                vetoReason = "Favorited";
                return true;
            }
            int type = it.type;

            if (it.IsACoin || it.ammo > 0 || it.bait > 0 || it.fishingPole > 0)
            {
                vetoReason = "Currency/Ammo/Fishing";
                return true;
            }
            if (it.value < 250) // < 2.5s base value (sell value < 50c)
            {
                vetoReason = "NoValue";
                return true;
            }

            // Boss bags, boss summons, crates
            if (ItemID.Sets.BossBag != null && type < ItemID.Sets.BossBag.Length && ItemID.Sets.BossBag[type])
            {
                vetoReason = "BossBag";
                return true;
            }
            if (ItemID.Sets.SortingPriorityBossSpawns != null && type < ItemID.Sets.SortingPriorityBossSpawns.Length &&
                ItemID.Sets.SortingPriorityBossSpawns[type] >= 0)
            {
                vetoReason = "BossSummon";
                return true;
            }
            if (ItemID.Sets.IsFishingCrate != null && type < ItemID.Sets.IsFishingCrate.Length && ItemID.Sets.IsFishingCrate[type])
            {
                vetoReason = "Crate";
                return true;
            }
            if (ItemID.Sets.IsFishingCrateHardmode != null && type < ItemID.Sets.IsFishingCrateHardmode.Length && ItemID.Sets.IsFishingCrateHardmode[type])
            {
                vetoReason = "HardmodeCrate";
                return true;
            }

            // Permanent upgrades, Shimmer inputs & Calamity Rippers
            if (type == ItemID.LifeCrystal || type == ItemID.ManaCrystal || type == ItemID.LifeFruit ||
                type == ItemID.AegisCrystal || type == ItemID.ArcaneCrystal || type == ItemID.AegisFruit ||
                type == ItemID.Ambrosia || type == ItemID.GummyWorm || type == ItemID.GalaxyPearl ||
                type == ItemID.DemonHeart || type == ItemID.PeddlersSatchel || type == ItemID.PeddlersHat ||
                type == ItemID.GoldWorm || type == ItemID.PinkPearl ||
                type == ItemID.RodofDiscord || type == ItemID.RodOfHarmony ||
                type == ItemID.Clentaminator || type == ItemID.Clentaminator2 ||
                type == ItemID.MagicMirror || type == ItemID.IceMirror || type == ItemID.CellPhone || type == ItemID.Shellphone ||
                type == ItemID.GoldenKey || type == ItemID.ShadowKey ||
                RipperUpgradeIds.Contains(type))
            {
                vetoReason = "Permanent/Utility";
                return true;
            }

            // Magic Storage mod items (storage units, upgrades, hearts, diamonds)
            if (it.ModItem != null && it.ModItem.Mod != null &&
                string.Equals(it.ModItem.Mod.Name, "MagicStorage", StringComparison.OrdinalIgnoreCase))
            {
                vetoReason = "MagicStorage";
                return true;
            }

            // Consumable potions, food & non-pet/non-mount buff items
            bool isPet = it.shoot > 0 && it.shoot < Main.projPet.Length && Main.projPet[it.shoot];
            bool isMount = it.mountType >= 0;
            bool isHook = it.shoot > 0 && it.shoot < Main.projHook.Length && Main.projHook[it.shoot];
            if ((it.potion || it.healLife > 0 || it.healMana > 0 || it.buffType > 0) && !isPet && !isMount)
            {
                vetoReason = "Consumable/Buff";
                return true;
            }

            // Stackable crafting materials, blocks, walls, stations, seeds, furniture (NEVER sell stackables except Banners/Trophies/Paintings!)
            bool isCollectibleTile = IsTrophyBannerOrPainting(it);
            if (it.maxStack > 1 && !isCollectibleTile)
            {
                vetoReason = it.material ? "StackableMaterial" : "StackableResource";
                return true;
            }

            if (it.createTile >= 0 && !isCollectibleTile)
            {
                vetoReason = "Placeable/Station";
                return true;
            }

            if (it.createWall >= 0)
            {
                vetoReason = "Wall";
                return true;
            }

            // Protected direct Shimmer transforms (e.g. Emblem swaps, Ankh components, rare transforms)
            if (ItemID.Sets.ShimmerTransformToItem != null && type < ItemID.Sets.ShimmerTransformToItem.Length &&
                ItemID.Sets.ShimmerTransformToItem[type] > 0 && it.maxStack == 1 && !it.vanity)
            {
                // Still allow selling EXCESS copies (> 2) of shimmerable items via caller's excess logic — so only veto if it's a unique utility
                // (handled via +80 KeepWeight + MaxKeepCopies = 2 below instead of infinite keep!)
            }

            return false;
        }

        private static bool IsTrophyBannerOrPainting(Item it)
        {
            if (it == null || it.IsAir)
                return false;
            if (it.createTile == TileID.Banners || it.createTile == TileID.Painting3X3 || it.createTile == TileID.Painting2X3 ||
                it.createTile == TileID.Painting3X2 || it.createTile == TileID.Painting6X4)
                return true;
            string nm = it.Name ?? "";
            return nm.IndexOf("Trophy", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   nm.IndexOf("Banner", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   nm.IndexOf("Relic", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsEquippableGear(Item it)
        {
            if (it == null || it.IsAir || it.maxStack > 1)
                return false;
            if (it.accessory || it.headSlot >= 0 || it.bodySlot >= 0 || it.legSlot >= 0)
                return true;
            if (it.damage > 0 && !it.consumable)
                return true;
            if (it.pick > 0 || it.axe > 0 || it.hammer > 0)
                return true;
            return false;
        }

        /// <summary>
        /// Deterministic KeepWeight & MaxKeepCopies calculation for any item given the current squad & storage count.
        /// existingCount = number of unfavorited copies ALREADY stored in Magic Storage (for incoming items)
        ///                 OR total unfavorited copies currently in Magic Storage (when running storage cleanup).
        /// incomingMode = true when evaluating 1 newly-dropped item before depositing into Magic Storage.
        /// </summary>
        public static ItemValuationResult Evaluate(Item it, GuildSquadGearSnapshot snap, int existingStorageCount, bool incomingMode)
        {
            EnsureIndexBuilt();
            var res = new ItemValuationResult
            {
                ItemType = it != null ? it.type : 0,
                ItemName = it != null ? it.Name : "",
                UnitSellCopper = it != null ? ComputeSellCopper(it, snap != null ? snap.HappiestVendorMult : 1f) : 0L
            };

            if (IsHardNeverSell(it, out string veto))
            {
                res.NeverSell = true;
                res.KeepWeight = 1000;
                res.MaxKeepCopies = int.MaxValue;
                res.ShouldSell = false;
                res.SellCount = 0;
                res.Reason = "PROTECTED:" + veto;
                return res;
            }

            int currentStage = snap != null ? (int)snap.CurrentStage : (int)CalamityProgressionDB.GetCurrentStage();
            int type = it.type;

            // 1. Collectibles (Vanity Masks/Outfits, Boss Trophies, Banners, Paintings, Pets, Light Pets, Mounts, Hooks)
            bool isVanityPet = it.shoot > 0 && it.buffType > 0 && it.buffType < Main.vanityPet.Length && Main.vanityPet[it.buffType];
            bool isLightPet = it.shoot > 0 && it.buffType > 0 && it.buffType < Main.lightPet.Length && Main.lightPet[it.buffType];
            bool isPet = isVanityPet || isLightPet || (it.shoot > 0 && it.shoot < Main.projPet.Length && Main.projPet[it.shoot]);
            bool isMount = it.mountType >= 0;
            bool isHook = it.shoot > 0 && it.shoot < Main.projHook.Length && Main.projHook[it.shoot];
            bool isTrophyOrBanner = IsTrophyBannerOrPainting(it);
            bool isVanity = it.vanity && !it.accessory && it.defense <= 0 && it.damage <= 0;

            if (isVanity || isTrophyOrBanner || isPet || isMount || isHook)
            {
                int maxKeep = 1;
                if (isLightPet)
                    maxKeep = Math.Max(2, (snap != null ? snap.MissingLightPetCount : 0) + 1);
                else if (isPet)
                    maxKeep = Math.Max(2, (snap != null ? snap.MissingPetCount : 0) + 1);
                else if (isMount)
                    maxKeep = Math.Max(2, (snap != null ? snap.MissingMountCount : 0) + 1);
                else if (isHook)
                    maxKeep = Math.Max(2, (snap != null ? snap.MissingHookCount : 0) + 1);

                res.KeepWeight = (isPet || isMount || isHook) && maxKeep > 2 ? 90 : 20;
                res.MaxKeepCopies = maxKeep;
                int excess = incomingMode
                    ? (existingStorageCount >= maxKeep ? 1 : 0)
                    : Math.Max(0, existingStorageCount - maxKeep);
                res.SellCount = excess;
                res.ShouldSell = excess > 0;
                res.Reason = excess > 0
                    ? ("DupCollectible(keep " + maxKeep + ")")
                    : ("KeepCollectible(" + existingStorageCount + "/" + maxKeep + ")");
                return res;
            }

            // 2. Non-equippable unknown misc items: keep safe by default
            if (!IsEquippableGear(it))
            {
                res.NeverSell = true;
                res.KeepWeight = 500;
                res.MaxKeepCopies = int.MaxValue;
                res.Reason = "MiscKeep";
                return res;
            }

            // 3. Deterministic 6-Factor Weight Calculation for Weapons, Armor, Accessories, Tools
            int weight = 0;
            var reasons = new List<string>(5);

            bool inDb = CalamityProgressionDB.TryGetGlobalTierInfo(type, out TieredItem dbInfo);
            int itemStage = EstimateItemStage(it);
            int stageGap = currentStage - itemStage;

            // Factor A: Progression Stage Delta
            if (stageGap <= 0) { weight += 55; reasons.Add("CurTier"); }
            else if (stageGap == 1) { weight += 25; reasons.Add("Gap1"); }
            else if (stageGap == 2) { weight -= 10; reasons.Add("Gap2"); }
            else if (stageGap == 3) { weight -= 45; reasons.Add("Gap3"); }
            else { weight -= 75; reasons.Add("Obsolete(Gap" + stageGap + ")"); }

            // Factor B: Official Wiki / Modpack BiS DB presence
            if (inDb)
            {
                if (stageGap <= 1) { weight += 30; reasons.Add("BiS"); }
                else if (stageGap == 2) { weight += 10; reasons.Add("OldBiS"); }
            }
            else
            {
                weight -= 25;
                reasons.Add("NonBiS");
            }

            // Factor C: Live 10-Player Squad Upgrade Need
            int squadWantCount = CountSquadUpgradeDemand(it, snap, out bool isToolObsolete);
            if (squadWantCount > 0)
            {
                weight += 65;
                reasons.Add("Upgrade(x" + squadWantCount + ")");
            }
            else if (isToolObsolete)
            {
                weight -= 60;
                reasons.Add("ObsoleteTool");
            }
            else
            {
                weight -= 35;
                reasons.Add("NoUpgrade");
            }

            // Factor D: Live Transitive Recipe Upgrade Chain (depth 4!)
            bool hasFutureRecipe = false;
            bool hasProtectedRecipe = ProtectedRecipeIngredients.Contains(type);
            if (MaxCraftResultStage.TryGetValue(type, out int craftCeiling))
            {
                if (hasProtectedRecipe || craftCeiling >= currentStage)
                {
                    hasFutureRecipe = true;
                    weight += 85;
                    string tgt = BestCraftResultName.TryGetValue(type, out string bn) ? bn : "Upgrade";
                    reasons.Add("Mat->" + tgt);
                }
                else if (craftCeiling == currentStage - 1)
                {
                    weight += 25;
                    reasons.Add("NearMat");
                }
            }

            // Factor E: Shimmer Transformable Gear (e.g. Emblem swaps, Ankh pieces)
            bool shimmerUseful = ItemID.Sets.ShimmerTransformToItem != null &&
                                 type < ItemID.Sets.ShimmerTransformToItem.Length &&
                                 ItemID.Sets.ShimmerTransformToItem[type] > 0;
            if (shimmerUseful)
            {
                weight += 70;
                reasons.Add("ShimmerMat");
            }

            // Factor F: Wings/Boots/Expert Utility Bonus
            if (inDb && (dbInfo.AccCat == AccCategory.Wings || dbInfo.AccCat == AccCategory.Boots) && stageGap <= 1)
            {
                weight += 30;
                reasons.Add("Mobility");
            }
            else if ((it.expert || it.rare == ItemRarityID.Expert) && stageGap <= 2)
            {
                weight += 15;
                reasons.Add("Expert");
            }

            res.KeepWeight = weight;

            // Deterministic Decision & MaxKeepCopies cap!
            int maxKeepGear;
            if (weight < 0)
            {
                // Strictly obsolete & nobody wants it & not a future crafting/shimmer material -> SELL ALL!
                maxKeepGear = 0;
            }
            else if (squadWantCount > 0)
            {
                maxKeepGear = Math.Clamp(Math.Max(2, squadWantCount), 2, 4);
            }
            else if (hasFutureRecipe || shimmerUseful)
            {
                // Keep 2 copies for Kirito + a guildmate to craft into future Hardmode/Endgame upgrades; sell excess #3..#9!
                maxKeepGear = 2;
            }
            else
            {
                // Useful/current gear nobody actively needs right now -> keep 1 spare, sell duplicates #2..#9!
                maxKeepGear = 1;
            }

            res.MaxKeepCopies = maxKeepGear;
            int toSell = incomingMode
                ? (existingStorageCount >= maxKeepGear ? 1 : 0)
                : Math.Max(0, existingStorageCount - maxKeepGear);

            res.SellCount = toSell;
            res.ShouldSell = toSell > 0;
            res.Reason = string.Join(",", reasons) + (maxKeepGear == 0 ? " -> SELL" : (" (keep " + maxKeepGear + ")"));
            return res;
        }

        private static int CountSquadUpgradeDemand(Item it, GuildSquadGearSnapshot snap, out bool isToolObsolete)
        {
            isToolObsolete = false;
            if (it == null || it.IsAir || snap == null)
                return 0;

            // Pickaxe / Axe / Hammer tool check
            if ((it.pick > 0 || it.axe > 0 || it.hammer > 0) && it.damage <= 40)
            {
                if (it.pick > 0 && it.pick <= snap.MinPickPower) { isToolObsolete = true; return 0; }
                if (it.pick > snap.MinPickPower) return 2;
                if (it.axe > 0 && it.axe <= snap.MinAxePower && it.pick <= 0) { isToolObsolete = true; return 0; }
                if (it.hammer > 0 && it.hammer <= snap.MinHammerPower && it.pick <= 0) { isToolObsolete = true; return 0; }
            }

            int want = 0;
            bool isArmor = it.headSlot >= 0 || it.bodySlot >= 0 || it.legSlot >= 0;
            bool isAcc = it.accessory;
            bool isWeapon = !isArmor && !isAcc && it.damage > 0;

            foreach (GuildClass cls in Enum.GetValues(typeof(GuildClass)))
            {
                if (!snap.MemberCountByClass.TryGetValue(cls, out int clsCount) || clsCount <= 0)
                    continue;

                ClassCatalog cat = CalamityProgressionDB.GetCatalog(cls);
                if (!CanClassUseItem(it, cat, cls))
                    continue;

                int score = ScoreItemForClass(it, cat, cls);
                int threshold = 0;

                if (isWeapon)
                    snap.MinWeaponScore.TryGetValue(cls, out threshold);
                else if (it.headSlot >= 0)
                    snap.MinHelmetScore.TryGetValue(cls, out threshold);
                else if (it.bodySlot >= 0)
                    snap.MinChestScore.TryGetValue(cls, out threshold);
                else if (it.legSlot >= 0)
                    snap.MinLegsScore.TryGetValue(cls, out threshold);
                else if (isAcc)
                    snap.MinAccScore.TryGetValue(cls, out threshold);

                // Keep if within 92% of or strictly better than the weakest member of that class
                if (threshold <= 0 || score >= (int)(threshold * 0.92f))
                    want += clsCount;
            }

            return want;
        }

        private static bool CanClassUseItem(Item it, ClassCatalog cat, GuildClass cls)
        {
            if (it == null || it.IsAir)
                return false;
            if (cat != null && cat.ScoreByType.ContainsKey(it.type))
                return true;
            if (it.accessory)
                return true;

            if (it.damage > 0 && it.headSlot < 0 && it.bodySlot < 0 && it.legSlot < 0)
            {
                if (it.DamageType == DamageClass.Melee || it.DamageType == DamageClass.MeleeNoSpeed)
                    return cls == GuildClass.Melee;
                if (it.DamageType == DamageClass.Ranged)
                    return cls == GuildClass.Ranger;
                if (it.DamageType == DamageClass.Magic)
                    return cls == GuildClass.Mage;
                if (it.DamageType == DamageClass.Summon || it.DamageType == DamageClass.SummonMeleeSpeed)
                    return cls == GuildClass.Summoner;
                if (it.DamageType != null && it.DamageType.Name != null &&
                    (it.DamageType.Name.IndexOf("Rogue", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     it.DamageType.Name.IndexOf("Throwing", StringComparison.OrdinalIgnoreCase) >= 0))
                    return cls == GuildClass.Rogue;
                return it.DamageType == DamageClass.Generic;
            }

            return false;
        }

        /// <summary>
        /// Prefix quality rank (higher = better to keep; lower = sell FIRST when trimming excess copies in storage).
        /// </summary>
        public static int GetPrefixKeepPriority(int prefix)
        {
            if (prefix <= 0) return 10;
            switch (prefix)
            {
                case PrefixID.Legendary:
                case PrefixID.Unreal:
                case PrefixID.Mythical:
                case PrefixID.Warding:
                case PrefixID.Menacing:
                case PrefixID.Lucky:
                    return 100;
                case PrefixID.Godly:
                case PrefixID.Demonic:
                case PrefixID.Ruthless:
                case PrefixID.Violent:
                case PrefixID.Quick:
                case PrefixID.Arcane:
                    return 80;
                case PrefixID.Broken:
                case PrefixID.Shoddy:
                case PrefixID.Damaged:
                case PrefixID.Weak:
                case PrefixID.Shameful:
                case PrefixID.Annoying:
                case PrefixID.Terrible:
                case PrefixID.Sluggish:
                case PrefixID.Tiny:
                    return 1;
                default:
                    return 40;
            }
        }
    }
}
