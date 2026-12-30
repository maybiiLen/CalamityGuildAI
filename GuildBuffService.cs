using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI17
{
    public static class GuildBuffService
    {
        private static bool modIdsResolved;
        private static int calZergPotionId;
        private static int calZenPotionId;
        private static readonly HashSet<int> ComboPotionIds = new HashSet<int>();

        private static readonly HashSet<int> ExcludedVanillaItems = new HashSet<int>
        {
            ItemID.GravitationPotion,
            ItemID.RecallPotion,
            ItemID.TeleportationPotion,
            ItemID.WormholePotion,
            ItemID.InvisibilityPotion,
            ItemID.BattlePotion,
            ItemID.CalmingPotion,
            ItemID.GenderChangePotion,
            ItemID.PotionOfReturn,
            ItemID.LovePotion,
            ItemID.StinkPotion,
            ItemID.RedPotion
        };

        private static readonly HashSet<int> UtilityBuffTypes = new HashSet<int>
        {
            BuffID.Mining,
            BuffID.Builder,
            BuffID.Fishing,
            BuffID.Crate,
            BuffID.Sonar,
            BuffID.Spelunker,
            BuffID.Shine,
            BuffID.Swiftness
        };

        private static void EnsureModIdsResolved()
        {
            if (modIdsResolved)
                return;
            modIdsResolved = true;

            try
            {
                calZergPotionId = CalamityProgressionDB.ResolveItemType("CalamityMod:ZergPotion");
                calZenPotionId = CalamityProgressionDB.ResolveItemType("CalamityMod:ZenPotion");

                ComboPotionIds.Clear();
                string[] comboKeys = new string[]
                {
                    "AlchemistNPCLite:UniversalCombination",
                    "AlchemistNPCLite:BattleCombination",
                    "AlchemistNPCLite:MageCombination",
                    "AlchemistNPCLite:RangerCombination",
                    "AlchemistNPCLite:SummonerCombination",
                    "AlchemistNPCLite:TankCombination",
                    "AlchemistNPCLite:CalamityCombination",
                    "AlchemistNPCLite:ExplorerCombination",
                    "AlchemistNPCLite:FishingCombination",
                    "AlchemistNPCLite:BuilderCombination",
                    "AlchemistNPCLite:UltimaCake"
                };
                for (int i = 0; i < comboKeys.Length; i++)
                {
                    int id = CalamityProgressionDB.ResolveItemType(comboKeys[i]);
                    if (id > 0)
                        ComboPotionIds.Add(id);
                }
            }
            catch { }
        }

        public static bool IsFoodItem(Item it)
        {
            if (it == null || it.IsAir || it.buffType <= 0)
                return false;
            return it.buffType < BuffID.Sets.IsFedState.Length && BuffID.Sets.IsFedState[it.buffType];
        }

        public static bool IsFlaskItem(Item it)
        {
            if (it == null || it.IsAir || it.buffType <= 0)
                return false;
            return it.buffType < BuffID.Sets.IsAFlaskBuff.Length && BuffID.Sets.IsAFlaskBuff[it.buffType];
        }

        public static bool IsUtilityBuffType(int buffType)
        {
            return buffType > 0 && UtilityBuffTypes.Contains(buffType);
        }

        public static bool IsSafeBuffPotionOrFood(Item it)
        {
            if (it == null || it.IsAir || it.stack <= 0 || it.favorited)
                return false;

            EnsureModIdsResolved();

            if (it.buffType <= 0 || it.buffTime <= 0)
                return false;

            // Explicit unsafe / nuisance / equipment exclusions
            if (it.potion || it.healLife > 0 || it.healMana > 0 || it.damage > 0 ||
                it.mountType >= 0 || it.createTile >= 0 || it.createWall > 0 ||
                it.accessory || it.vanity || it.headSlot >= 0 || it.bodySlot >= 0 || it.legSlot >= 0 ||
                it.ammo > 0 || it.fishingPole > 0 || it.bait > 0 || it.makeNPC > 0)
            {
                return false;
            }

            int bt = it.buffType;
            if (bt < Main.vanityPet.Length && Main.vanityPet[bt])
                return false;
            if (bt < Main.lightPet.Length && Main.lightPet[bt])
                return false;
            if (bt < Main.debuff.Length && Main.debuff[bt])
                return false;

            if (ExcludedVanillaItems.Contains(it.type))
                return false;
            if (calZergPotionId > 0 && it.type == calZergPotionId)
                return false;
            if (calZenPotionId > 0 && it.type == calZenPotionId)
                return false;

            return true;
        }

        public static int TryDrinkAllGuildCombatBuffs(Player owner, bool isBoss)
        {
            if (Main.dedServ || Main.netMode != 0 || owner == null || !owner.active)
                return 0;

            int total = 0;
            try
            {
                List<GuildMember> members = CompanionBridge.GetAllActiveMembers(owner);
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m == null || m.Body == null || !m.Body.active || m.Body.dead)
                        continue;
                    GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
                    total += TryDrinkCombatBuffs(m, cls, isBoss);
                }
            }
            catch { }
            return total;
        }

        public static int TryDrinkCombatBuffs(GuildMember m, GuildClass cls, bool isBoss)
        {
            if (Main.dedServ || Main.netMode != 0 || m == null || m.Body == null || !m.Body.active || m.Body.dead)
                return 0;

            EnsureModIdsResolved();

            Player body = m.Body;
            Item[] bag = CompanionBridge.GetMemberBagArray(m, out int startIdx, out int endIdx);
            if (bag == null || endIdx <= startIdx)
                return 0;

            // For Terramate, also scan hotbar [0..9] in addition to backpack [10..49]
            int scanStart = m.IsTerramate ? 0 : startIdx;
            int scanEnd = Math.Min(endIdx, bag.Length);

            int drunk = 0;
            bool dirty = false;

            try
            {
                bool hasFed = HasAnyBuffInSet(body, BuffID.Sets.IsFedState, 1800);
                bool hasFlask = HasAnyBuffInSet(body, BuffID.Sets.IsAFlaskBuff, 1800);
                bool classUsesFlask = cls == GuildClass.Melee || cls == GuildClass.Rogue || cls == GuildClass.Summoner;

                // 1. Pick best single Food item if not already well-fed (Exquisitely Stuffed > Plenty Satisfied > Well Fed)
                if (!hasFed && CountActiveBuffs(body) < Player.MaxBuffs)
                {
                    int bestFoodIdx = -1;
                    int bestFoodScore = -1;
                    for (int i = scanStart; i < scanEnd; i++)
                    {
                        Item it = bag[i];
                        if (!IsSafeBuffPotionOrFood(it) || !IsFoodItem(it))
                            continue;
                        int bt = it.buffType;
                        if (bt < body.buffImmune.Length && body.buffImmune[bt])
                            continue;
                        int score = ScoreFoodTier(bt, it.buffTime);
                        if (score > bestFoodScore)
                        {
                            bestFoodScore = score;
                            bestFoodIdx = i;
                        }
                    }

                    if (bestFoodIdx >= 0 && ConsumeAndApplyBuff(m, bag, bestFoodIdx, body))
                    {
                        hasFed = true;
                        drunk++;
                        dirty = true;
                    }
                }

                // 2. Pass A: Combination potions first (so AlchemistNPCLite combos take priority during bosses)
                if (isBoss)
                {
                    for (int i = scanStart; i < scanEnd; i++)
                    {
                        if (CountActiveBuffs(body) >= Player.MaxBuffs)
                            break;
                        Item it = bag[i];
                        if (!IsSafeBuffPotionOrFood(it) || !ComboPotionIds.Contains(it.type))
                            continue;
                        int bt = it.buffType;
                        if (bt < body.buffImmune.Length && body.buffImmune[bt])
                            continue;
                        if (HasBuffLongerThan(body, bt, 1800))
                            continue;

                        if (ConsumeAndApplyBuff(m, bag, i, body))
                        {
                            drunk++;
                            dirty = true;
                        }
                    }
                }

                // 3. Pass B: Best single Flask (only in boss combat, only for Melee / Rogue / Summoner whips!)
                if (isBoss && classUsesFlask && !hasFlask && CountActiveBuffs(body) < Player.MaxBuffs)
                {
                    int bestFlaskIdx = -1;
                    int bestFlaskScore = -1;
                    for (int i = scanStart; i < scanEnd; i++)
                    {
                        Item it = bag[i];
                        if (!IsSafeBuffPotionOrFood(it) || !IsFlaskItem(it))
                            continue;
                        int bt = it.buffType;
                        if (bt < body.buffImmune.Length && body.buffImmune[bt])
                            continue;
                        int score = ScoreFlaskItem(it);
                        if (score > bestFlaskScore)
                        {
                            bestFlaskScore = score;
                            bestFlaskIdx = i;
                        }
                    }

                    if (bestFlaskIdx >= 0 && ConsumeAndApplyBuff(m, bag, bestFlaskIdx, body))
                    {
                        hasFlask = true;
                        drunk++;
                        dirty = true;
                    }
                }

                // 4. Pass C: Remaining safe combat or utility buff potions
                for (int i = scanStart; i < scanEnd; i++)
                {
                    if (CountActiveBuffs(body) >= Player.MaxBuffs)
                        break;

                    Item it = bag[i];
                    if (!IsSafeBuffPotionOrFood(it))
                        continue;

                    if (IsFoodItem(it) || IsFlaskItem(it))
                        continue;

                    int bt = it.buffType;
                    if (!isBoss && !IsUtilityBuffType(bt))
                        continue;

                    if (bt < body.buffImmune.Length && body.buffImmune[bt])
                        continue;

                    if (HasBuffLongerThan(body, bt, 1800))
                        continue;

                    if (ConsumeAndApplyBuff(m, bag, i, body))
                    {
                        drunk++;
                        dirty = true;
                    }
                }

                if (dirty)
                    CompanionBridge.SyncMemberBagToBody(m);
            }
            catch { }

            return drunk;
        }

        private static bool ConsumeAndApplyBuff(GuildMember m, Item[] bag, int idx, Player body)
        {
            Item it = bag[idx];
            if (it == null || it.IsAir || it.buffType <= 0)
                return false;

            int dur = Math.Max(600, it.buffTime);
            body.AddBuff(it.buffType, dur, true);

            if (it.consumable)
            {
                it.stack--;
                if (it.stack <= 0)
                {
                    bag[idx] = new Item();
                    int bodySlot = m.IsTerramate ? idx : (10 + idx);
                    if (bodySlot >= 0 && bodySlot < body.inventory.Length)
                        body.inventory[bodySlot] = bag[idx];
                }
            }
            return true;
        }

        private static int ScoreFoodTier(int buffType, int buffTime)
        {
            int tier = 1;
            if (buffType == BuffID.WellFed3) tier = 3;
            else if (buffType == BuffID.WellFed2) tier = 2;
            else if (buffType == BuffID.WellFed) tier = 1;
            return tier * 1000000 + Math.Min(buffTime, 999999);
        }

        private static int ScoreFlaskItem(Item it)
        {
            if (it.type == ItemID.FlaskofIchor) return 100;
            if (it.type == ItemID.FlaskofVenom) return 90;
            if (it.type == ItemID.FlaskofCursedFlames) return 85;
            if (it.type == ItemID.FlaskofNanites) return 75;
            if (it.type == ItemID.FlaskofFire) return 65;
            if (it.type == ItemID.FlaskofPoison) return 55;
            if (it.type == ItemID.FlaskofGold) return 40;
            if (it.type == ItemID.FlaskofParty) return 25;
            // Calamity flasks (Crumbling, Brimstone, etc.) rank strongly by rarity
            return 70 + Math.Max(0, it.rare) * 5;
        }

        private static bool HasAnyBuffInSet(Player body, bool[] set, int minTicks)
        {
            if (body == null || set == null || body.buffType == null || body.buffTime == null)
                return false;
            int max = Math.Min(Player.MaxBuffs, Math.Min(body.buffType.Length, body.buffTime.Length));
            for (int b = 0; b < max; b++)
            {
                int bt = body.buffType[b];
                if (bt > 0 && bt < set.Length && set[bt] && body.buffTime[b] > minTicks)
                    return true;
            }
            return false;
        }

        private static bool HasBuffLongerThan(Player body, int buffType, int minTicks)
        {
            int idx = body.FindBuffIndex(buffType);
            return idx >= 0 && idx < body.buffTime.Length && body.buffTime[idx] > minTicks;
        }

        private static int CountActiveBuffs(Player body)
        {
            if (body == null || body.buffType == null)
                return Player.MaxBuffs;
            int cnt = 0;
            int max = Math.Min(Player.MaxBuffs, body.buffType.Length);
            for (int i = 0; i < max; i++)
            {
                if (body.buffType[i] > 0)
                    cnt++;
            }
            return cnt;
        }
    }
}
