using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI11
{
    public static class ReforgeManager
    {
        private static readonly Color ReforgeChatColor = new Color(255, 195, 95);

        private static bool prefixesResolved;
        private static int calFlawless = -1;
        private static int calLethal = -1;
        private static int calVicious = -1;
        private static int calSilent = -1;
        private static int calDauntless = -1;
        private static int calInvigorating = -1;
        private static int calFriendly = -1;

        private static void EnsurePrefixesResolved()
        {
            if (prefixesResolved)
                return;
            prefixesResolved = true;

            try
            {
                if (ModLoader.TryGetMod("CalamityMod", out Mod cal))
                {
                    calFlawless = FindPrefix(cal, "Flawless");
                    calLethal = FindPrefix(cal, "Lethal");
                    calVicious = FindPrefix(cal, "Vicious");
                    calSilent = FindPrefix(cal, "Silent");
                    calDauntless = FindPrefix(cal, "Dauntless");
                    calInvigorating = FindPrefix(cal, "Invigorating");
                    calFriendly = FindPrefix(cal, "Friendly");
                }
            }
            catch { }
        }

        private static int FindPrefix(Mod mod, string name)
        {
            try
            {
                if (mod != null && mod.TryFind<ModPrefix>(name, out ModPrefix mp))
                    return mp.Type;
            }
            catch { }
            return -1;
        }

        public static void Reset()
        {
            prefixesResolved = false;
        }

        public static bool IsArmorPiece(Item item)
        {
            return item != null && !item.IsAir && (item.headSlot >= 0 || item.bodySlot >= 0 || item.legSlot >= 0);
        }

        public static bool IsReforgeableGear(Item item)
        {
            if (item == null || item.IsAir || item.stack != 1 || item.favorited || item.vanity)
                return false;

            bool isArmor = IsArmorPiece(item);
            if (isArmor && !ModLoader.HasMod("ArmorReforge"))
                return false;

            try
            {
                Item probe = item.Clone();
                if (isArmor && !probe.accessory)
                    probe.accessory = true;
                return probe.Prefix(-3) && ItemLoader.CanReforge(probe);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsTopPrefix(Item item, GuildClass cls, bool isArmorOrAccessory)
        {
            return IsTopPrefix(item, cls, ReforgePersonality.Balanced, isArmorOrAccessory);
        }

        // v4.0 Per-Character Reforge Personalities: Sinon/Yuuki/Silica chase Menacing/Lucky, Eugeo/Yui chase Warding/Arcane, Argo chases Silent/Lucky, Leafa chases Violent/Menacing!
        public static bool IsTopPrefix(Item item, GuildClass cls, ReforgePersonality style, bool isArmorOrAccessory)
        {
            EnsurePrefixesResolved();
            if (item == null || item.IsAir || item.prefix <= 0)
                return false;

            int p = item.prefix;

            if (isArmorOrAccessory)
            {
                switch (style)
                {
                    case ReforgePersonality.GlassCannon:
                        if (p == PrefixID.Menacing || p == PrefixID.Lucky) return true;
                        if (cls == GuildClass.Rogue && calSilent > 0 && p == calSilent) return true;
                        if (cls == GuildClass.Summoner && calFriendly > 0 && p == calFriendly) return true;
                        return false;

                    case ReforgePersonality.TankSupport:
                        if (p == PrefixID.Warding) return true;
                        if (cls == GuildClass.Mage && p == PrefixID.Arcane) return true;
                        if ((calDauntless > 0 && p == calDauntless) || (calInvigorating > 0 && p == calInvigorating)) return true;
                        if (cls == GuildClass.Summoner && calFriendly > 0 && p == calFriendly) return true;
                        return false;

                    case ReforgePersonality.StealthCrit:
                        if (calSilent > 0 && p == calSilent) return true;
                        if (p == PrefixID.Lucky || p == PrefixID.Quick2 || p == PrefixID.Menacing) return true;
                        return false;

                    case ReforgePersonality.SpeedMelee:
                        if (p == PrefixID.Violent || p == PrefixID.Menacing || p == PrefixID.Lucky || p == PrefixID.Quick2) return true;
                        return false;

                    case ReforgePersonality.HybridBruiser:
                        if (p == PrefixID.Warding || p == PrefixID.Menacing || p == PrefixID.Lucky) return true;
                        if ((calDauntless > 0 && p == calDauntless) || (calInvigorating > 0 && p == calInvigorating)) return true;
                        return false;

                    default:
                        if (p == PrefixID.Warding || p == PrefixID.Menacing || p == PrefixID.Lucky) return true;
                        if (cls == GuildClass.Melee && p == PrefixID.Violent) return true;
                        if (cls == GuildClass.Mage && p == PrefixID.Arcane) return true;
                        if (cls == GuildClass.Rogue && calSilent > 0 && p == calSilent) return true;
                        if ((calDauntless > 0 && p == calDauntless) || (calInvigorating > 0 && p == calInvigorating)) return true;
                        if (cls == GuildClass.Summoner && calFriendly > 0 && p == calFriendly) return true;
                        return false;
                }
            }

            // Weapons
            if (cls == GuildClass.Rogue)
            {
                if (calFlawless > 0 && p == calFlawless) return true;
                if ((calLethal > 0 && p == calLethal) || (calVicious > 0 && p == calVicious)) return true;
            }

            if (item.CountsAsClass(DamageClass.Summon))
            {
                if (item.CountsAsClass(DamageClass.SummonMeleeSpeed))
                {
                    if (p == PrefixID.Legendary) return true;
                    if (!item.CanApplyPrefix(PrefixID.Legendary) && (p == PrefixID.Godly || p == PrefixID.Demonic)) return true;
                    return false;
                }
                return p == PrefixID.Ruthless || p == PrefixID.Mythical || p == PrefixID.Godly;
            }

            if (item.CountsAsClass(DamageClass.Melee))
            {
                if (p == PrefixID.Legendary || p == PrefixID.Legendary2) return true;
                if (!item.CanApplyPrefix(PrefixID.Legendary) && !item.CanApplyPrefix(PrefixID.Legendary2) &&
                    (p == PrefixID.Godly || p == PrefixID.Demonic || p == PrefixID.Ruthless))
                    return true;
                return false;
            }

            if (item.CountsAsClass(DamageClass.Ranged))
            {
                if (p == PrefixID.Unreal) return true;
                if (!item.CanApplyPrefix(PrefixID.Unreal) && (p == PrefixID.Godly || p == PrefixID.Demonic || p == PrefixID.Deadly2))
                    return true;
                return false;
            }

            if (item.CountsAsClass(DamageClass.Magic))
            {
                if (p == PrefixID.Mythical) return true;
                if (!item.CanApplyPrefix(PrefixID.Mythical) && (p == PrefixID.Masterful || p == PrefixID.Godly || p == PrefixID.Demonic))
                    return true;
                return false;
            }

            return p == PrefixID.Legendary || p == PrefixID.Unreal || p == PrefixID.Mythical || p == PrefixID.Godly || p == PrefixID.Ruthless ||
                   (calFlawless > 0 && p == calFlawless);
        }

        public static int GetGoblinReforgeCost(Item item, Player owner)
        {
            try
            {
                Item probe = item.Clone();
                bool isArmor = IsArmorPiece(probe);
                if (isArmor && ModLoader.HasMod("ArmorReforge") && !probe.accessory)
                    probe.accessory = true;

                int price = probe.value * probe.stack;
                bool canApplyDiscount = true;
                bool runVanilla = ItemLoader.ReforgePrice(probe, ref price, ref canApplyDiscount);

                if (isArmor && price < 2 && probe.value >= 2)
                {
                    price = probe.value * probe.stack;
                    canApplyDiscount = true;
                    runVanilla = ItemLoader.ReforgePrice(probe, ref price, ref canApplyDiscount);
                }

                if (runVanilla)
                {
                    if (canApplyDiscount && owner != null && owner.discountAvailable)
                        price = (int)((double)price * 0.8);

                    // v4.0: Evaluate Goblin Tinkerer at his actual home biome (0.75x in happy Cavern town!)
                    double adj = TownShopBridge.GetBestNpcPriceAdjustment(NPCID.GoblinTinkerer, owner);
                    price = (int)((double)price * adj);
                    price /= 3;
                }

                return Math.Max(1, price);
            }
            catch
            {
                return Math.Max(100, item != null ? item.value / 3 : 1000);
            }
        }

        public static bool TryReforgeCloneOnce(Item source, Player owner, out Item reforged)
        {
            reforged = null;
            if (!IsReforgeableGear(source))
                return false;

            Item work = source.Clone();
            bool isArmor = IsArmorPiece(work);
            if (isArmor && ModLoader.HasMod("ArmorReforge"))
                work.accessory = true;

            List<int> savedVoucherSlots = null;
            if (owner != null && owner.inventory != null)
            {
                for (int i = 0; i < owner.inventory.Length; i++)
                {
                    Item inv = owner.inventory[i];
                    if (inv != null && !inv.IsAir && inv.favorited && inv.ModItem != null &&
                        inv.ModItem.Mod != null && inv.ModItem.Mod.Name == "CalamityMod" &&
                        inv.ModItem.Name.EndsWith("Voucher", StringComparison.Ordinal))
                    {
                        if (savedVoucherSlots == null) savedVoucherSlots = new List<int>();
                        savedVoucherSlots.Add(i);
                        inv.favorited = false;
                    }
                }
            }

            bool preRan = false;
            bool ok = false;
            try
            {
                ItemLoader.PreReforge(work);
                preRan = true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (savedVoucherSlots != null)
                {
                    for (int k = 0; k < savedVoucherSlots.Count; k++)
                        owner.inventory[savedVoucherSlots[k]].favorited = true;
                }
            }

            try
            {
                work.ResetPrefix();
                if (isArmor && ModLoader.HasMod("ArmorReforge"))
                    work.accessory = true;
                ok = work.Prefix(-2);
            }
            catch
            {
                ok = false;
            }
            finally
            {
                if (preRan)
                {
                    try { ItemLoader.PostReforge(work); } catch { }
                }
            }

            if (!ok || work.IsAir)
                return false;

            work.favorited = false;
            reforged = work;
            return true;
        }

        public static int TryReforgeMember(GuildMember m, GuildClass cls, TileEntity heart, GuildAIConfig cfg, int maxRolls = 5)
        {
            if (m == null || m.Body == null || m.Body.dead || heart == null || !NPC.savedGoblin)
                return 0;

            long reserveCopper = (cfg != null ? Math.Max(0, cfg.GoldReserveForKirito) : 25) * 10000L;
            long availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
            if (availCopper <= reserveCopper)
                return 0;

            MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
            ReforgePersonality style = rec != null ? rec.ReforgeStyle : ReforgePersonality.Balanced;

            // Priority: 1. Primary Weapon, 2. Minion Staff, 3. Accessories, 4. Armor, 5. Secondary Weapon
            Item primary = CompanionBridge.GetPrimaryWeapon(m);
            if (NeedsReforge(primary, cls, style, false))
                return ReforgeSlot(m, primary, cls, style, false, heart, reserveCopper, maxRolls, cfg, it => CompanionBridge.SetPrimaryWeapon(m, it));

            if (cls == GuildClass.Summoner)
            {
                Item minion = CompanionBridge.GetMinionStaff(m);
                if (NeedsReforge(minion, cls, style, false))
                    return ReforgeSlot(m, minion, cls, style, false, heart, reserveCopper, maxRolls, cfg, it => CompanionBridge.SetMinionStaff(m, it));
            }

            var accs = CompanionBridge.GetUnlockedAccessories(m, out List<int> accSlots);
            for (int i = 0; i < accs.Count; i++)
            {
                if (NeedsReforge(accs[i], cls, style, true))
                {
                    int rawSlot = accSlots[i];
                    return ReforgeSlot(m, accs[i], cls, style, true, heart, reserveCopper, maxRolls, cfg, it => CompanionBridge.SetAccessory(m, rawSlot, it));
                }
            }

            if (ModLoader.HasMod("ArmorReforge"))
            {
                for (int s = 0; s < 3; s++)
                {
                    Item armor = CompanionBridge.GetArmor(m, s);
                    if (NeedsReforge(armor, cls, style, true))
                    {
                        int slotIdx = s;
                        return ReforgeSlot(m, armor, cls, style, true, heart, reserveCopper, maxRolls, cfg, it => CompanionBridge.SetArmor(m, slotIdx, it));
                    }
                }
            }

            Item secondary = CompanionBridge.GetSecondaryWeapon(m);
            if (NeedsReforge(secondary, cls, style, false))
                return ReforgeSlot(m, secondary, cls, style, false, heart, reserveCopper, maxRolls, cfg, it => CompanionBridge.SetSecondaryWeapon(m, it));

            return 0;
        }

        private static bool NeedsReforge(Item item, GuildClass cls, ReforgePersonality style, bool isArmorOrAcc)
        {
            return IsReforgeableGear(item) && !IsTopPrefix(item, cls, style, isArmorOrAcc);
        }

        private static int ReforgeSlot(
            GuildMember m, Item original, GuildClass cls, ReforgePersonality style, bool isArmorOrAcc,
            TileEntity heart, long reserveCopper, int maxRolls, GuildAIConfig cfg, Func<Item, Item> commitFn)
        {
            Item working = original.Clone();
            int origPrefix = original.prefix;
            int rolls = 0;
            long spentCopper = 0;

            Item bestItem = working.Clone();
            int bestRank = ScorePrefixQuality(bestItem, cls, style, isArmorOrAcc);

            for (int r = 0; r < maxRolls; r++)
            {
                int cost = GetGoblinReforgeCost(working, m.Owner);
                if (!MagicStorageBridge.TrySpendUnfavoritedCoins(heart, cost, reserveCopper, m.Owner))
                    break;

                spentCopper += cost;
                rolls++;

                if (!TryReforgeCloneOnce(working, m.Owner, out Item rolled))
                    break;

                working = rolled;
                int rank = ScorePrefixQuality(working, cls, style, isArmorOrAcc);
                if (rank > bestRank || (rank == bestRank && working.value > bestItem.value))
                {
                    bestRank = rank;
                    bestItem = working.Clone();
                }

                if (IsTopPrefix(working, cls, style, isArmorOrAcc))
                {
                    bestItem = working;
                    break;
                }
            }

            if (rolls == 0)
                return 0;

            Item toCommit = isArmorOrAcc ? bestItem : (ScorePrefixQuality(working, cls, style, false) >= bestRank ? working : bestItem);
            if (toCommit.prefix == origPrefix && !isArmorOrAcc)
                toCommit = working;

            commitFn(toCommit);

            MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
            if (rec != null)
                rec.ItemsReforged++;

            if (cfg == null || cfg.ShowGuildChatUpdates)
            {
                string hitTag = IsTopPrefix(toCommit, cls, style, isArmorOrAcc) ? (" [" + style + " TOP!]") : "";
                Main.NewText(
                    "[Reforge] " + m.Name + " reforged " + toCommit.AffixName() + hitTag +
                    " (" + rolls + (rolls == 1 ? " roll, " : " rolls, ") + FormatCopper(spentCopper) + ")",
                    ReforgeChatColor);
            }
            return 1;
        }

        private static int ScorePrefixQuality(Item item, GuildClass cls, ReforgePersonality style, bool isArmorOrAcc)
        {
            if (item == null || item.IsAir || item.prefix <= 0)
                return 0;
            if (IsTopPrefix(item, cls, style, isArmorOrAcc))
                return 100;
            if (isArmorOrAcc)
            {
                int p = item.prefix;
                if (style == ReforgePersonality.TankSupport)
                {
                    if (p == PrefixID.Armored || p == PrefixID.Arcane) return 75;
                    if (p == PrefixID.Guarding || p == PrefixID.Hard) return 55;
                    if (p == PrefixID.Menacing || p == PrefixID.Lucky) return 45;
                    return 20;
                }
                if (style == ReforgePersonality.GlassCannon || style == ReforgePersonality.StealthCrit || style == ReforgePersonality.SpeedMelee)
                {
                    if (p == PrefixID.Angry || p == PrefixID.Precise || p == PrefixID.Intrepid || p == PrefixID.Quick2 || p == PrefixID.Violent) return 75;
                    if (p == PrefixID.Spiked || p == PrefixID.Rash || p == PrefixID.Hasty2 || p == PrefixID.Warding) return 50;
                    return 20;
                }
                if (p == PrefixID.Armored || p == PrefixID.Angry || p == PrefixID.Precise || p == PrefixID.Intrepid || p == PrefixID.Quick2)
                    return 60;
                if (p == PrefixID.Guarding || p == PrefixID.Spiked || p == PrefixID.Rash || p == PrefixID.Hasty2)
                    return 40;
                return 20;
            }
            return item.value > 0 ? Math.Min(80, 20 + item.rare * 4) : 10;
        }

        public static string FormatCopper(long copper)
        {
            long plat = copper / 1000000L; copper %= 1000000L;
            long gold = copper / 10000L; copper %= 10000L;
            long silv = copper / 100L; copper %= 100L;
            var parts = new List<string>();
            if (plat > 0) parts.Add(plat + "p");
            if (gold > 0) parts.Add(gold + "g");
            if (silv > 0) parts.Add(silv + "s");
            if (copper > 0 || parts.Count == 0) parts.Add(copper + "c");
            return string.Join(" ", parts);
        }
    }
}
