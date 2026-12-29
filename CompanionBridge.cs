using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI7
{
    public class GuildMember
    {
        public string Name;
        public int SlotIndex;
        public Player Owner;
        public Player Body;
        public bool IsTerramate;
        public int TerramateWho;        // 0 = Asuna (Aria), 1 = Eugeo (Bella)
        public int PhantomProfileId;
        public object RawProfile;       // Terramate CompanionPlayer or MoreAIPlayer CompanionProfile
        public object PhantomInstance;  // MoreAIPlayer CompanionInstance
        public string RoleHint;         // "Main", "DoT", "Swarm"
        public string StableId => IsTerramate ? ("tmate:" + TerramateWho) : ("phantom:" + PhantomProfileId);
    }

    public static class CompanionBridge
    {
        private static bool resolved;

        // MoreAIPlayer reflection
        private static Type moreEntitySysType;
        private static MethodInfo moreGetBySlot;
        private static MethodInfo moreTryGetContext;
        private static MethodInfo moreBindEquip;
        private static MethodInfo moreRefreshAppearance;
        private static MethodInfo moreApplyAppearance;
        private static MethodInfo moreRenameMethod;
        private static MethodInfo moreSlotRulesUnlocked;
        private static MethodInfo moreInvalidatePreview;
        private static PropertyInfo moreProfileIdProp;
        private static PropertyInfo moreProfileNameProp;
        private static PropertyInfo moreArmorProp;
        private static PropertyInfo moreAccProp;
        private static PropertyInfo moreHotbarProp;
        private static PropertyInfo moreBackpackProp;
        private static PropertyInfo moreAmmoProp;

        // Terramate reflection
        private static Type tmatePlayerType;
        private static MethodInfo tmateOfMethod;
        private static MethodInfo tmateEquipUnlockedMethod;
        private static MethodInfo tmatePortraitInvalidate;
        private static MethodInfo tmateRefreshBagMethod;
        private static FieldInfo tmateEquipField;
        private static FieldInfo tmateInvField;
        private static FieldInfo tmateSummonField;
        private static FieldInfo tmateNameField;
        private static FieldInfo tmateStyleField;
        private static Type tmateStyleEnumType;
        private static FieldInfo tmateLifeCrystalsField;
        private static FieldInfo tmateLifeFruitsField;
        private static FieldInfo tmateManaCrystalsField;
        private static FieldInfo tmateExtraAccField;

        private static readonly string[] RoleCycle = new string[] { "Main", "DoT", "Swarm", "Main", "DoT", "Swarm" };

        private static void EnsureResolved()
        {
            if (resolved)
                return;
            resolved = true;

            BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

            try
            {
                if (ModLoader.TryGetMod("MoreAIPlayer", out Mod moreAi) && moreAi.Code != null)
                {
                    Assembly asm = moreAi.Code;
                    moreEntitySysType = asm.GetType("MoreAIPlayer.Companion.CompanionEntitySystem");
                    Type instType = asm.GetType("MoreAIPlayer.Companion.CompanionInstance");
                    Type profType = asm.GetType("MoreAIPlayer.Companion.CompanionProfile");
                    Type slotRulesType = asm.GetType("MoreAIPlayer.Companion.CompanionSlotRules");
                    Type mgrPanelType = asm.GetType("MoreAIPlayer.Companion.UI.CompanionManagerPanel");

                    if (moreEntitySysType != null)
                        moreGetBySlot = moreEntitySysType.GetMethod("GetBySlot", any);
                    if (instType != null)
                    {
                        moreTryGetContext = instType.GetMethod("TryGetContext", any);
                        moreBindEquip = instType.GetMethod("BindEquipment", any);
                        moreRefreshAppearance = instType.GetMethod("RefreshEquipmentAppearance", any);
                    }
                    if (slotRulesType != null)
                        moreSlotRulesUnlocked = slotRulesType.GetMethod("UnlockedAccessorySlots", any, null, Type.EmptyTypes, null);
                    if (mgrPanelType != null)
                        moreInvalidatePreview = mgrPanelType.GetMethod("InvalidatePreview", any, null, new Type[] { typeof(int) }, null);
                    if (profType != null)
                    {
                        moreProfileIdProp = profType.GetProperty("Id", any);
                        moreProfileNameProp = profType.GetProperty("Name", any);
                        moreArmorProp = profType.GetProperty("Armor", any);
                        moreAccProp = profType.GetProperty("Accessories", any);
                        moreHotbarProp = profType.GetProperty("Hotbar", any);
                        moreBackpackProp = profType.GetProperty("Backpack", any);
                        moreAmmoProp = profType.GetProperty("Ammo", any);
                        moreRenameMethod = profType.GetMethod("Rename", any, null, new Type[] { typeof(string) }, null);
                        moreApplyAppearance = profType.GetMethod("ApplyAppearanceTo", any);
                    }
                }
            }
            catch { }

            try
            {
                if (ModLoader.TryGetMod("AICompanion", out Mod tmate) && tmate.Code != null)
                {
                    Assembly asm = tmate.Code;
                    tmatePlayerType = asm.GetType("AICompanion.Common.Players.CompanionPlayer");
                    tmateStyleEnumType = asm.GetType("AICompanion.Common.CombatStyle");
                    Type portraitType = asm.GetType("AICompanion.Common.UI.CompanionPortrait");
                    if (portraitType != null)
                        tmatePortraitInvalidate = portraitType.GetMethod("Invalidate", any, null, new Type[] { typeof(int) }, null);
                    Type bodySysType = asm.GetType("AICompanion.Common.Body.CompanionBodySystem");
                    if (bodySysType != null)
                        tmateRefreshBagMethod = bodySysType.GetMethod("RefreshBag", any);

                    if (tmatePlayerType != null)
                    {
                        tmateOfMethod = tmatePlayerType.GetMethod("Of", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(Player), typeof(int) }, null);
                        tmateEquipUnlockedMethod = tmatePlayerType.GetMethod("EquipSlotUnlocked", any);
                        tmateEquipField = tmatePlayerType.GetField("Equip", any);
                        tmateInvField = tmatePlayerType.GetField("Inventory", any);
                        tmateSummonField = tmatePlayerType.GetField("SummonItem", any);
                        tmateNameField = tmatePlayerType.GetField("CompanionName", any);
                        tmateStyleField = tmatePlayerType.GetField("Style", any);
                        tmateLifeCrystalsField = tmatePlayerType.GetField("LifeCrystals", any);
                        tmateLifeFruitsField = tmatePlayerType.GetField("LifeFruits", any);
                        tmateManaCrystalsField = tmatePlayerType.GetField("ManaCrystals", any);
                        tmateExtraAccField = tmatePlayerType.GetField("ExtraAccessory", any);
                    }
                }
            }
            catch { }
        }

        public static bool IsTerramateSlot(int index)
        {
            return ModLoader.HasMod("AICompanion") && (index == 254 || index == 253);
        }

        public static bool IsActiveCompanion(int index, out Player p)
        {
            p = null;
            if (index == Main.myPlayer || index < 0 || index >= Main.maxPlayers)
                return false;
            Player cand = Main.player[index];
            if (cand == null || !cand.active || string.IsNullOrWhiteSpace(cand.name))
                return false;
            p = cand;
            return true;
        }

        public static List<GuildMember> GetAllActiveMembers(Player owner)
        {
            EnsureResolved();
            var list = new List<GuildMember>();
            if (owner == null || !owner.active)
                return list;

            int roleIdx = 0;

            // 1. Terramate companions (slots 254 = Asuna/who 0, 253 = Eugeo/who 1)
            if (tmateOfMethod != null)
            {
                for (int who = 0; who < 2; who++)
                {
                    int slot = who == 0 ? 254 : 253;
                    if (!IsActiveCompanion(slot, out Player body))
                        continue;
                    try
                    {
                        object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                        if (cp != null)
                        {
                            list.Add(new GuildMember
                            {
                                Name = body.name,
                                SlotIndex = slot,
                                Owner = owner,
                                Body = body,
                                IsTerramate = true,
                                TerramateWho = who,
                                PhantomProfileId = -1,
                                RawProfile = cp,
                                RoleHint = who == 0 ? "Main" : "DoT"
                            });
                            roleIdx++;
                        }
                    }
                    catch { }
                }
            }

            // 2. MoreAIPlayer Phantom Companions (ordered stably by ProfileId so SAO presets map consistently!)
            if (moreGetBySlot != null && moreTryGetContext != null)
            {
                var phantoms = new List<GuildMember>();
                for (int slot = Main.maxPlayers - 1; slot >= 0; slot--)
                {
                    if (IsTerramateSlot(slot) || !IsActiveCompanion(slot, out Player body))
                        continue;
                    try
                    {
                        object inst = moreGetBySlot.Invoke(null, new object[] { slot });
                        if (inst == null)
                            continue;
                        object[] args = new object[] { null, null };
                        bool ok = (bool)moreTryGetContext.Invoke(inst, args);
                        object prof = args[1];
                        if (ok && prof != null)
                        {
                            int pid = moreProfileIdProp != null ? (int)moreProfileIdProp.GetValue(prof) : slot;
                            string pname = moreProfileNameProp != null ? (moreProfileNameProp.GetValue(prof) as string) : body.name;
                            phantoms.Add(new GuildMember
                            {
                                Name = string.IsNullOrWhiteSpace(pname) ? body.name : pname,
                                SlotIndex = slot,
                                Owner = owner,
                                Body = body,
                                IsTerramate = false,
                                TerramateWho = -1,
                                PhantomProfileId = pid,
                                RawProfile = prof,
                                PhantomInstance = inst,
                                RoleHint = RoleCycle[roleIdx % RoleCycle.Length]
                            });
                            roleIdx++;
                        }
                    }
                    catch { }
                }
                phantoms.Sort((a, b) => a.PhantomProfileId.CompareTo(b.PhantomProfileId));
                list.AddRange(phantoms);
            }

            return list;
        }

        public static void SyncPhantomEquipment(GuildMember m)
        {
            if (m == null || m.IsTerramate || m.PhantomInstance == null || m.RawProfile == null)
                return;
            try
            {
                if (moreBindEquip != null)
                    moreBindEquip.Invoke(m.PhantomInstance, new object[] { m.RawProfile });
                if (moreApplyAppearance != null && m.Body != null && m.Owner != null)
                    moreApplyAppearance.Invoke(m.RawProfile, new object[] { m.Body, m.Owner });
                if (moreRefreshAppearance != null && m.Owner != null)
                    moreRefreshAppearance.Invoke(m.PhantomInstance, new object[] { m.Owner, m.RawProfile });
                if (moreInvalidatePreview != null)
                    moreInvalidatePreview.Invoke(null, new object[] { m.SlotIndex });
            }
            catch { }
        }

        public static void InvalidateTerramatePortrait(int who)
        {
            try { tmatePortraitInvalidate?.Invoke(null, new object[] { who }); } catch { }
        }

        public static bool RenameMember(GuildMember m, string newName)
        {
            EnsureResolved();
            if (m == null || string.IsNullOrWhiteSpace(newName))
                return false;
            newName = newName.Trim();
            try
            {
                if (m.IsTerramate)
                {
                    if (tmateNameField != null)
                        tmateNameField.SetValue(m.RawProfile, newName);
                    if (m.Body != null)
                        m.Body.name = newName;
                    m.Name = newName;
                    InvalidateTerramatePortrait(m.TerramateWho);
                    return true;
                }
                else
                {
                    if (moreRenameMethod != null)
                        moreRenameMethod.Invoke(m.RawProfile, new object[] { newName });
                    if (m.Body != null)
                        m.Body.name = newName;
                    m.Name = newName;
                    SyncPhantomEquipment(m);
                    return true;
                }
            }
            catch { return false; }
        }

        public static void ApplyClassCombatStyle(GuildMember m, GuildClass cls)
        {
            EnsureResolved();
            if (m == null || !m.IsTerramate || tmateStyleField == null || tmateStyleEnumType == null)
                return;
            try
            {
                // AICompanion.Common.CombatStyle: Auto=0, Melee=1, Ranged=2 (boosts Magic & Ranger & Rogue by 1.6x!), Summon=3
                int styleVal = 0;
                if (cls == GuildClass.Melee) styleVal = 1;
                else if (cls == GuildClass.Ranger || cls == GuildClass.Mage || cls == GuildClass.Rogue) styleVal = 2;
                else if (cls == GuildClass.Summoner) styleVal = 3;
                tmateStyleField.SetValue(m.RawProfile, Enum.ToObject(tmateStyleEnumType, styleVal));
            }
            catch { }
        }

        public static Item GetArmor(GuildMember m, int slot) // 0=Head, 1=Body, 2=Legs
        {
            try
            {
                if (m.IsTerramate)
                {
                    Item[] eq = tmateEquipField.GetValue(m.RawProfile) as Item[];
                    return eq != null && slot < eq.Length ? eq[slot] : null;
                }
                Item[] ar = moreArmorProp.GetValue(m.RawProfile) as Item[];
                return ar != null && slot < ar.Length ? ar[slot] : null;
            }
            catch { return null; }
        }

        public static Item SetArmor(GuildMember m, int slot, Item newItem)
        {
            Item old = null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] eq = tmateEquipField.GetValue(m.RawProfile) as Item[];
                    if (eq != null && slot < eq.Length)
                    {
                        old = eq[slot];
                        eq[slot] = newItem;
                        if (m.Body != null && slot < m.Body.armor.Length)
                            m.Body.armor[slot] = newItem;
                        InvalidateTerramatePortrait(m.TerramateWho);
                    }
                }
                else
                {
                    Item[] ar = moreArmorProp.GetValue(m.RawProfile) as Item[];
                    if (ar != null && slot < ar.Length)
                    {
                        old = ar[slot];
                        ar[slot] = newItem;
                        SyncPhantomEquipment(m);
                    }
                }
            }
            catch { }
            return old;
        }

        // Primary weapon slot (Hotbar[0] for Phantoms, Inventory[0] for Terramate — Whips for Summoner, Class weapon for all others!)
        public static Item GetPrimaryWeapon(GuildMember m)
        {
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    return inv != null && inv.Length > 0 ? inv[0] : null;
                }
                Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                return hb != null && hb.Length > 0 ? hb[0] : null;
            }
            catch { return null; }
        }

        public static Item SetPrimaryWeapon(GuildMember m, Item newItem)
        {
            Item old = null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv != null && inv.Length > 0)
                    {
                        old = inv[0];
                        inv[0] = newItem;
                        if (m.Body != null) m.Body.inventory[0] = newItem;
                    }
                }
                else
                {
                    Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                    if (hb != null && hb.Length > 0)
                    {
                        old = hb[0];
                        hb[0] = newItem;
                        SyncPhantomEquipment(m);
                    }
                }
            }
            catch { }
            return old;
        }

        public static Item GetMinionStaff(GuildMember m)
        {
            try
            {
                if (m.IsTerramate)
                    return tmateSummonField.GetValue(m.RawProfile) as Item;
                Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                return hb != null && hb.Length > 3 ? hb[3] : null;
            }
            catch { return null; }
        }

        public static Item SetMinionStaff(GuildMember m, Item newItem)
        {
            Item old = null;
            try
            {
                if (m.IsTerramate)
                {
                    old = tmateSummonField.GetValue(m.RawProfile) as Item;
                    tmateSummonField.SetValue(m.RawProfile, newItem ?? new Item());
                }
                else
                {
                    Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                    if (hb != null && hb.Length > 3)
                    {
                        old = hb[3];
                        hb[3] = newItem ?? new Item();
                        SyncPhantomEquipment(m);
                    }
                }
            }
            catch { }
            return old;
        }

        public static Item GetSentryStaff(GuildMember m)
        {
            if (m.IsTerramate)
                return null;
            try
            {
                Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                return hb != null && hb.Length > 4 ? hb[4] : null;
            }
            catch { return null; }
        }

        public static Item SetSentryStaff(GuildMember m, Item newItem)
        {
            if (m.IsTerramate)
                return null;
            Item old = null;
            try
            {
                Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                if (hb != null && hb.Length > 4)
                {
                    old = hb[4];
                    hb[4] = newItem ?? new Item();
                    SyncPhantomEquipment(m);
                }
            }
            catch { }
            return old;
        }

        public static Item GetPickaxe(GuildMember m)
        {
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv != null)
                        for (int i = 1; i < Math.Min(9, inv.Length); i++)
                            if (inv[i] != null && !inv[i].IsAir && inv[i].pick > 0)
                                return inv[i];
                }
                else
                {
                    Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                    if (hb != null && hb.Length > 5 && hb[5] != null && !hb[5].IsAir)
                        return hb[5];
                }
            }
            catch { }
            return null;
        }

        public static int GetPickaxePower(GuildMember m)
        {
            int best = 35;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv != null)
                        for (int i = 0; i < Math.Min(10, inv.Length); i++)
                            if (inv[i] != null && !inv[i].IsAir && inv[i].pick > best)
                                best = inv[i].pick;
                }
                else
                {
                    Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                    if (hb != null && hb.Length > 5 && hb[5] != null && !hb[5].IsAir && hb[5].pick > best)
                        best = hb[5].pick;
                }
            }
            catch { }
            return best;
        }

        public static Item SetPickaxe(GuildMember m, Item newItem)
        {
            Item old = null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv != null)
                    {
                        int slot = -1;
                        for (int i = 1; i < Math.Min(9, inv.Length); i++)
                            if (inv[i] != null && !inv[i].IsAir && inv[i].pick > 0) { slot = i; break; }
                        if (slot == -1 && inv.Length > 5 && (inv[5] == null || inv[5].IsAir))
                            slot = 5;
                        if (slot == -1)
                            for (int i = 1; i < Math.Min(9, inv.Length); i++)
                                if (inv[i] == null || inv[i].IsAir) { slot = i; break; }
                        if (slot >= 0)
                        {
                            old = inv[slot];
                            inv[slot] = newItem;
                            if (m.Body != null) m.Body.inventory[slot] = newItem;
                        }
                    }
                }
                else
                {
                    Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                    if (hb != null && hb.Length > 5)
                    {
                        old = hb[5];
                        hb[5] = newItem;
                        SyncPhantomEquipment(m);
                    }
                }
            }
            catch { }
            return old;
        }

        public static List<Item> GetUnlockedAccessories(GuildMember m, out List<int> slotIndices)
        {
            var result = new List<Item>();
            slotIndices = new List<int>();
            try
            {
                if (m.IsTerramate)
                {
                    Item[] eq = tmateEquipField.GetValue(m.RawProfile) as Item[];
                    if (eq == null) return result;
                    for (int s = 3; s < 10 && s < eq.Length; s++)
                    {
                        bool unlocked = true;
                        if (tmateEquipUnlockedMethod != null)
                            unlocked = (bool)tmateEquipUnlockedMethod.Invoke(m.RawProfile, new object[] { s });
                        if (unlocked)
                        {
                            result.Add(eq[s]);
                            slotIndices.Add(s);
                        }
                    }
                }
                else
                {
                    Item[] acc = moreAccProp.GetValue(m.RawProfile) as Item[];
                    if (acc == null) return result;
                    int unlocked = 5;
                    if (moreSlotRulesUnlocked != null)
                        unlocked = (int)moreSlotRulesUnlocked.Invoke(null, null);
                    else
                        unlocked = 5 + (Main.expertMode && Main.hardMode ? 1 : 0) + (Main.masterMode ? 1 : 0);
                    int cap = Math.Min(acc.Length, Math.Clamp(unlocked, 5, 7));
                    for (int s = 0; s < cap; s++)
                    {
                        result.Add(acc[s]);
                        slotIndices.Add(s);
                    }
                }
            }
            catch { }
            return result;
        }

        public static Item SetAccessory(GuildMember m, int rawSlotIndex, Item newItem)
        {
            Item old = null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] eq = tmateEquipField.GetValue(m.RawProfile) as Item[];
                    if (eq != null && rawSlotIndex >= 3 && rawSlotIndex < eq.Length)
                    {
                        old = eq[rawSlotIndex];
                        eq[rawSlotIndex] = newItem;
                        if (m.Body != null && rawSlotIndex < m.Body.armor.Length)
                            m.Body.armor[rawSlotIndex] = newItem;
                    }
                }
                else
                {
                    Item[] acc = moreAccProp.GetValue(m.RawProfile) as Item[];
                    if (acc != null && rawSlotIndex >= 0 && rawSlotIndex < acc.Length)
                    {
                        old = acc[rawSlotIndex];
                        acc[rawSlotIndex] = newItem;
                        SyncPhantomEquipment(m);
                    }
                }
            }
            catch { }
            return old;
        }

        // Healing / Mana Potions & Ranger Ammo slots
        // Phantoms: Hotbar[8]=Heal, Hotbar[9]=Mana, Ammo[0]=Arrow/Bullet
        // Terramate: Dynamically locates Healing/Mana potion slot in Inventory[10..49] (sort-safe!) and Inventory[54]=Ammo
        private static int FindTerramatePotionSlot(Item[] inv, int kind)
        {
            if (inv == null || inv.Length < 50)
                return -1;
            int firstEmpty = -1;
            for (int i = 10; i < 50; i++)
            {
                Item it = inv[i];
                if (it == null || it.IsAir)
                {
                    if (firstEmpty == -1) firstEmpty = i;
                    continue;
                }
                if (kind == 0 && it.potion && it.healLife > 0)
                    return i;
                if (kind == 1 && it.healMana > 0 && it.consumable)
                    return i;
            }
            return firstEmpty;
        }

        public static Item GetPotionOrAmmo(GuildMember m, int kind) // 0=Heal, 1=Mana, 2=Ammo
        {
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv == null) return null;
                    int idx = kind == 2 ? 54 : FindTerramatePotionSlot(inv, kind);
                    return idx >= 0 && idx < inv.Length ? inv[idx] : null;
                }
                else
                {
                    if (kind == 2)
                    {
                        Item[] ammo = moreAmmoProp != null ? moreAmmoProp.GetValue(m.RawProfile) as Item[] : null;
                        return ammo != null && ammo.Length > 0 ? ammo[0] : null;
                    }
                    Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                    int idx = kind == 0 ? 8 : 9;
                    return hb != null && idx < hb.Length ? hb[idx] : null;
                }
            }
            catch { return null; }
        }

        public static Item SetPotionOrAmmo(GuildMember m, int kind, Item newItem)
        {
            Item old = null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv == null) return null;
                    int idx = kind == 2 ? 54 : FindTerramatePotionSlot(inv, kind);
                    if (idx >= 0 && idx < inv.Length)
                    {
                        old = inv[idx];
                        inv[idx] = newItem;
                        if (m.Body != null && idx < m.Body.inventory.Length)
                            m.Body.inventory[idx] = newItem;
                    }
                }
                else
                {
                    if (kind == 2)
                    {
                        Item[] ammo = moreAmmoProp != null ? moreAmmoProp.GetValue(m.RawProfile) as Item[] : null;
                        if (ammo != null && ammo.Length > 0)
                        {
                            old = ammo[0];
                            ammo[0] = newItem;
                            SyncPhantomEquipment(m);
                        }
                    }
                    else
                    {
                        Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                        int idx = kind == 0 ? 8 : 9;
                        if (hb != null && idx < hb.Length)
                        {
                            old = hb[idx];
                            hb[idx] = newItem;
                            SyncPhantomEquipment(m);
                        }
                    }
                }
            }
            catch { }
            return old;
        }

        // Terramate permanent vitals (LifeCrystals 0..15, LifeFruits 0..20, ManaCrystals 0..9, ExtraAccessory)
        public static bool GetTerramateVitals(GuildMember m, out int lc, out int lf, out int mc, out bool extraAcc)
        {
            lc = 15; lf = 20; mc = 9; extraAcc = true;
            if (m == null || !m.IsTerramate || m.RawProfile == null)
                return false;
            try
            {
                lc = tmateLifeCrystalsField != null ? (int)tmateLifeCrystalsField.GetValue(m.RawProfile) : 15;
                lf = tmateLifeFruitsField != null ? (int)tmateLifeFruitsField.GetValue(m.RawProfile) : 20;
                mc = tmateManaCrystalsField != null ? (int)tmateManaCrystalsField.GetValue(m.RawProfile) : 9;
                extraAcc = tmateExtraAccField != null && (bool)tmateExtraAccField.GetValue(m.RawProfile);
                return true;
            }
            catch { return false; }
        }

        public static bool TryIncrementTerramateVital(GuildMember m, string kind, out int newValue)
        {
            newValue = 0;
            if (m == null || !m.IsTerramate || m.RawProfile == null)
                return false;
            try
            {
                if (kind == "LifeCrystal" && tmateLifeCrystalsField != null)
                {
                    int cur = (int)tmateLifeCrystalsField.GetValue(m.RawProfile);
                    if (cur >= 15) return false;
                    newValue = cur + 1;
                    tmateLifeCrystalsField.SetValue(m.RawProfile, newValue);
                    if (m.Body != null) m.Body.statLife = Math.Min(m.Body.statLifeMax2 + 20, m.Body.statLife + 20);
                    return true;
                }
                if (kind == "LifeFruit" && tmateLifeFruitsField != null)
                {
                    int cur = (int)tmateLifeFruitsField.GetValue(m.RawProfile);
                    if (cur >= 20) return false;
                    newValue = cur + 1;
                    tmateLifeFruitsField.SetValue(m.RawProfile, newValue);
                    if (m.Body != null) m.Body.statLife = Math.Min(m.Body.statLifeMax2 + 5, m.Body.statLife + 5);
                    return true;
                }
                if (kind == "ManaCrystal" && tmateManaCrystalsField != null)
                {
                    int cur = (int)tmateManaCrystalsField.GetValue(m.RawProfile);
                    if (cur >= 9) return false;
                    newValue = cur + 1;
                    tmateManaCrystalsField.SetValue(m.RawProfile, newValue);
                    return true;
                }
                if (kind == "DemonHeart" && tmateExtraAccField != null)
                {
                    bool cur = (bool)tmateExtraAccField.GetValue(m.RawProfile);
                    if (cur) return false;
                    tmateExtraAccField.SetValue(m.RawProfile, true);
                    newValue = 1;
                    return true;
                }
            }
            catch { }
            return false;
        }

        // Consume LifeCrystal / ManaCrystal / LifeFruit / DemonHeart directly from Terramate's own backpack!
        public static int TryConsumeBackpackCrystals(GuildMember m, GuildAIConfig cfg)
        {
            if (m == null || !m.IsTerramate || m.RawProfile == null || tmateInvField == null)
                return 0;
            if (!GetTerramateVitals(m, out int lc, out int lf, out int mc, out bool extraAcc))
                return 0;

            int used = 0;
            try
            {
                Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                if (inv == null || inv.Length < 50)
                    return 0;

                MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                for (int i = 10; i < 50; i++)
                {
                    Item it = inv[i];
                    if (it == null || it.IsAir || it.favorited || it.stack <= 0)
                        continue;

                    while (it.type == ItemID.LifeCrystal && lc < 15 && it.stack > 0)
                    {
                        if (!TryIncrementTerramateVital(m, "LifeCrystal", out int nv)) break;
                        lc = nv; it.stack--; used++;
                        if (rec != null) rec.CrystalsUsed++;
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " used a Life Crystal from backpack (" + nv + "/15 -> " + (100 + nv * 20) + " HP)!", new Color(255, 220, 120));
                    }
                    while (it.type == ItemID.LifeFruit && lc >= 15 && lf < 20 && it.stack > 0)
                    {
                        if (!TryIncrementTerramateVital(m, "LifeFruit", out int nv)) break;
                        lf = nv; it.stack--; used++;
                        if (rec != null) rec.CrystalsUsed++;
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " ate a Life Fruit from backpack (" + nv + "/20 -> " + (400 + nv * 5) + " HP)!", new Color(255, 220, 120));
                    }
                    while (it.type == ItemID.ManaCrystal && mc < 9 && it.stack > 0)
                    {
                        if (!TryIncrementTerramateVital(m, "ManaCrystal", out int nv)) break;
                        mc = nv; it.stack--; used++;
                        if (rec != null) rec.CrystalsUsed++;
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " used a Mana Crystal from backpack (" + nv + "/9 -> " + (20 + nv * 20) + " Mana)!", new Color(255, 220, 120));
                    }
                    if (it.type == ItemID.DemonHeart && !extraAcc && Main.expertMode && m.Owner != null && m.Owner.extraAccessory && it.stack > 0)
                    {
                        if (TryIncrementTerramateVital(m, "DemonHeart", out _))
                        {
                            extraAcc = true; it.stack--; used++;
                            if (rec != null) rec.CrystalsUsed++;
                            if (cfg == null || cfg.ShowGuildChatUpdates)
                                Main.NewText("[Guild] " + m.Name + " consumed a Demon Heart from backpack (6th accessory slot unlocked)!", new Color(255, 220, 120));
                        }
                    }

                    if (it.stack <= 0)
                    {
                        inv[i] = new Item();
                        if (m.Body != null && i < m.Body.inventory.Length) m.Body.inventory[i] = new Item();
                    }
                }
                if (used > 0 && tmateRefreshBagMethod != null && m.Body != null)
                    tmateRefreshBagMethod.Invoke(null, new object[] { m.Body, m.RawProfile });
            }
            catch { }
            return used;
        }

        // Check if Terramate already holds at least minStack of itemType in backpack [10..49], or insert a fresh buff potion/UltimaCake cleanly!
        public static bool HasTerramateBackpackItem(GuildMember m, int itemType, int minStack)
        {
            if (m == null || !m.IsTerramate || m.RawProfile == null || tmateInvField == null || itemType <= 0)
                return false;
            try
            {
                Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                if (inv == null) return false;
                int total = 0;
                for (int i = 10; i < Math.Min(50, inv.Length); i++)
                {
                    if (inv[i] != null && !inv[i].IsAir && inv[i].type == itemType)
                        total += inv[i].stack;
                }
                return total >= minStack;
            }
            catch { return false; }
        }

        public static bool TryAddTerramateBackpackItem(GuildMember m, Item item)
        {
            if (m == null || !m.IsTerramate || m.RawProfile == null || tmateInvField == null || item == null || item.IsAir)
                return false;
            try
            {
                Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                if (inv == null || inv.Length < 50) return false;
                // First merge into an existing stack of same type
                for (int i = 10; i < 50; i++)
                {
                    if (inv[i] != null && !inv[i].IsAir && inv[i].type == item.type && inv[i].stack < inv[i].maxStack)
                    {
                        int add = Math.Min(item.stack, inv[i].maxStack - inv[i].stack);
                        inv[i].stack += add;
                        item.stack -= add;
                        if (m.Body != null && i < m.Body.inventory.Length) m.Body.inventory[i] = inv[i];
                        if (item.stack <= 0) return true;
                    }
                }
                // Otherwise put into first empty backpack slot
                for (int i = 10; i < 50; i++)
                {
                    if (inv[i] == null || inv[i].IsAir)
                    {
                        inv[i] = item;
                        if (m.Body != null && i < m.Body.inventory.Length) m.Body.inventory[i] = item;
                        if (m.Body != null && tmateRefreshBagMethod != null)
                            tmateRefreshBagMethod.Invoke(null, new object[] { m.Body, m.RawProfile });
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // Consume 1 matching item (e.g. a Terramate-awarded Boss Bag) from Terramate's backpack so BossLootManager never duplicates it!
        public static bool ConsumeOneTerramateBackpackItem(Player owner, int who, int itemType)
        {
            EnsureResolved();
            if (owner == null || tmateOfMethod == null || tmateInvField == null || itemType <= 0)
                return false;
            try
            {
                object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                if (cp == null) return false;
                Item[] inv = tmateInvField.GetValue(cp) as Item[];
                if (inv == null) return false;
                int slot = who == 0 ? 254 : 253;
                IsActiveCompanion(slot, out Player body);
                for (int i = 10; i < Math.Min(50, inv.Length); i++)
                {
                    Item it = inv[i];
                    if (it != null && !it.IsAir && !it.favorited && it.type == itemType && it.stack > 0)
                    {
                        it.stack--;
                        if (it.stack <= 0)
                        {
                            inv[i] = new Item();
                            if (body != null && i < body.inventory.Length) body.inventory[i] = inv[i];
                        }
                        if (body != null && tmateRefreshBagMethod != null)
                            tmateRefreshBagMethod.Invoke(null, new object[] { body, cp });
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // v3.1 Smart Continuous Bag Offload + Sort for BOTH Terramate & MoreAIPlayer Phantoms!
        // Offloads ores, mats, blocks, Treasure Bags, spare gear, coins ([50..53]), and off-class ammo (Fallen Stars, Gel, stray arrows!)
        public static int TryOffloadMemberBag(GuildMember m, GuildClass cls, TileEntity heart)
        {
            if (m == null || m.RawProfile == null || heart == null)
                return 0;

            return m.IsTerramate ? OffloadTerramateBag(m, cls, heart) : OffloadPhantomBag(m, cls, heart);
        }

        private static int OffloadTerramateBag(GuildMember m, GuildClass cls, TileEntity heart)
        {
            if (tmateInvField == null)
                return 0;
            try
            {
                Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                if (inv == null || inv.Length < 58)
                    return 0;

                // Gather hotbar weapon ammo needs & tools already in [0..9]
                var activeAmmo = new HashSet<int>();
                bool hasPickHotbar = false, hasAxeHotbar = false, hasHammerHotbar = false, hasTorchHotbar = false, usesMana = cls == GuildClass.Mage;
                if (cls == GuildClass.Ranger) { activeAmmo.Add(AmmoID.Arrow); activeAmmo.Add(AmmoID.Bullet); }
                for (int i = 0; i < 10; i++)
                {
                    Item h = inv[i];
                    if (h == null || h.IsAir) continue;
                    if (h.useAmmo > 0) activeAmmo.Add(h.useAmmo);
                    if (h.mana > 0) usesMana = true;
                    if (h.pick > 0) hasPickHotbar = true;
                    if (h.axe > 0) hasAxeHotbar = true;
                    if (h.hammer > 0) hasHammerHotbar = true;
                    if (h.createTile == TileID.Torches) hasTorchHotbar = true;
                }

                // Pick best single Heal & Mana potion indices in [10..49] to keep
                int keepHealIdx = -1, bestHealVal = 0;
                int keepManaIdx = -1, bestManaVal = 0;
                for (int i = 10; i < 50; i++)
                {
                    Item it = inv[i];
                    if (it == null || it.IsAir || it.stack <= 0) continue;
                    if (it.potion && it.healLife > bestHealVal) { bestHealVal = it.healLife; keepHealIdx = i; }
                    if (usesMana && it.healMana > bestManaVal && it.consumable) { bestManaVal = it.healMana; keepManaIdx = i; }
                }

                var keptBuffTypes = new HashSet<int>();
                bool keptTorch = hasTorchHotbar;
                bool keptPick = hasPickHotbar, keptAxe = hasAxeHotbar, keptHammer = hasHammerHotbar;
                int offloaded = 0;

                // 1. Backpack [10..49]
                for (int i = 10; i < 50; i++)
                {
                    Item it = inv[i];
                    if (it == null || it.IsAir || it.favorited || it.stack <= 0)
                        continue;

                    if (i == keepHealIdx || i == keepManaIdx)
                        continue;

                    // Keep 1 stack per active buff potion (Ironskin, Swiftness, Regen, etc.)
                    bool isBuffPotion = it.buffType > 0 && it.buffTime > 0 && !it.potion && it.damage <= 0 &&
                                        it.mountType == -1 && it.createTile == -1 && it.createWall <= 0 && !it.accessory;
                    if (isBuffPotion && keptBuffTypes.Add(it.buffType))
                        continue;

                    // Keep 1 stack of torches / missing basic tool if not in hotbar
                    if (!keptTorch && it.createTile == TileID.Torches) { keptTorch = true; continue; }
                    if (!keptPick && it.pick > 0) { keptPick = true; continue; }
                    if (!keptAxe && it.axe > 0) { keptAxe = true; continue; }
                    if (!keptHammer && it.hammer > 0) { keptHammer = true; continue; }

                    // If EnableGuildBossBags is active, open any unfavorited Boss Treasure Bags directly from Terramate's backpack instead of storing them unopened!
                    var cfg = GuildAIConfig.Instance;
                    if ((cfg == null || cfg.EnableGuildBossBags) && it.type > 0 && it.type < ItemID.Sets.BossBag.Length && ItemID.Sets.BossBag[it.type])
                    {
                        int bagId = it.type;
                        int qty = it.stack;
                        inv[i] = new Item();
                        if (m.Body != null && i < m.Body.inventory.Length) m.Body.inventory[i] = inv[i];
                        for (int b = 0; b < qty; b++)
                            BossLootManager.OpenBagForMember(m.Owner, m.Name, bagId, heart, cfg);
                        offloaded++;
                        continue;
                    }

                    // Offload EVERYTHING else (ores, mats, blocks, spare gear/weapons/accs, extra potions, Fallen Stars!)
                    if (DepositSlotToStorage(heart, inv, i, m.Body))
                        offloaded++;
                }

                // 2. Coins [50..53] -> deposit straight into Magic Storage to fund Goblin Tinkerer reforging!
                for (int i = 50; i < 54; i++)
                {
                    Item it = inv[i];
                    if (it == null || it.IsAir || it.favorited || it.stack <= 0)
                        continue;
                    if (it.IsACoin && DepositSlotToStorage(heart, inv, i, m.Body))
                        offloaded++;
                }

                // 3. Ammo [54..57] -> Terramate routes Fallen Stars, Gel & Sand here! Keep ONLY active weapon ammo!
                for (int i = 54; i < 58; i++)
                {
                    Item it = inv[i];
                    if (it == null || it.IsAir || it.favorited || it.stack <= 0)
                        continue;
                    bool isEndless = it.type == ItemID.EndlessQuiver || it.type == ItemID.EndlessMusketPouch;
                    bool keep = (it.ammo > 0 && activeAmmo.Contains(it.ammo)) || (cls == GuildClass.Ranger && isEndless);
                    if (!keep && DepositSlotToStorage(heart, inv, i, m.Body))
                        offloaded++;
                }

                // 4. Cleanly merge & sort remaining backpack [10..49] and sync back to body!
                SortTerramateBackpack(inv);
                if (m.Body != null)
                {
                    if (tmateRefreshBagMethod != null)
                        tmateRefreshBagMethod.Invoke(null, new object[] { m.Body, m.RawProfile });
                    else
                        for (int i = 10; i < 58 && i < m.Body.inventory.Length; i++) m.Body.inventory[i] = inv[i];
                }
                return offloaded;
            }
            catch { return 0; }
        }

        private static int OffloadPhantomBag(GuildMember m, GuildClass cls, TileEntity heart)
        {
            try
            {
                int offloaded = 0;
                var activeAmmo = new HashSet<int>();
                if (cls == GuildClass.Ranger) { activeAmmo.Add(AmmoID.Arrow); activeAmmo.Add(AmmoID.Bullet); }
                Item[] hb = moreHotbarProp != null ? moreHotbarProp.GetValue(m.RawProfile) as Item[] : null;
                if (hb != null)
                {
                    for (int i = 0; i < Math.Min(3, hb.Length); i++)
                        if (hb[i] != null && !hb[i].IsAir && hb[i].useAmmo > 0) activeAmmo.Add(hb[i].useAmmo);
                }

                // 1. Backpack[0..39] (weapons/tools/potions/net/rod all live outside Backpack on Phantoms!)
                Item[] bp = moreBackpackProp != null ? moreBackpackProp.GetValue(m.RawProfile) as Item[] : null;
                if (bp != null)
                {
                    for (int i = 0; i < bp.Length; i++)
                    {
                        Item it = bp[i];
                        if (it == null || it.IsAir || it.favorited || it.stack <= 0)
                            continue;
                        if (it.bait > 0 || it.type == ItemID.DontHurtCrittersBook || it.type == ItemID.DontHurtNatureBook || it.type == ItemID.DontHurtComboBook)
                            continue;

                        if (MagicStorageBridge.DepositItem(heart, it, out Item rem))
                        {
                            bp[i] = new Item();
                            if (m.Body != null && 10 + i < m.Body.inventory.Length) m.Body.inventory[10 + i] = bp[i];
                            offloaded++;
                        }
                        else if (rem != null && rem.stack < it.stack)
                        {
                            bp[i] = rem;
                            if (m.Body != null && 10 + i < m.Body.inventory.Length) m.Body.inventory[10 + i] = rem;
                            offloaded++;
                        }
                    }

                    // Compact empty gaps cleanly
                    int write = 0;
                    for (int r = 0; r < bp.Length; r++)
                    {
                        if (bp[r] != null && !bp[r].IsAir)
                        {
                            if (write != r) { bp[write] = bp[r]; bp[r] = new Item(); }
                            write++;
                        }
                    }
                }

                // 2. Ammo[0..5] -> offload stray off-class ammo (arrows/gel/Fallen Stars on non-Rangers)
                Item[] ammo = moreAmmoProp != null ? moreAmmoProp.GetValue(m.RawProfile) as Item[] : null;
                if (ammo != null)
                {
                    for (int i = 0; i < ammo.Length; i++)
                    {
                        Item it = ammo[i];
                        if (it == null || it.IsAir || it.favorited || it.stack <= 0)
                            continue;
                        bool isEndless = it.type == ItemID.EndlessQuiver || it.type == ItemID.EndlessMusketPouch;
                        bool keep = (it.ammo > 0 && activeAmmo.Contains(it.ammo)) || (cls == GuildClass.Ranger && isEndless);
                        if (!keep)
                        {
                            if (MagicStorageBridge.DepositItem(heart, it, out Item rem))
                            {
                                ammo[i] = new Item();
                                offloaded++;
                            }
                            else if (rem != null && rem.stack < it.stack)
                            {
                                ammo[i] = rem;
                                offloaded++;
                            }
                        }
                    }
                }

                if (offloaded > 0)
                    SyncPhantomEquipment(m);
                return offloaded;
            }
            catch { return 0; }
        }

        private static bool DepositSlotToStorage(TileEntity heart, Item[] inv, int idx, Player body)
        {
            Item it = inv[idx];
            if (MagicStorageBridge.DepositItem(heart, it, out Item rem))
            {
                inv[idx] = new Item();
                if (body != null && idx < body.inventory.Length) body.inventory[idx] = inv[idx];
                return true;
            }
            if (rem != null && rem.stack < it.stack)
            {
                inv[idx] = rem;
                if (body != null && idx < body.inventory.Length) body.inventory[idx] = rem;
                return true;
            }
            return false;
        }

        private static void SortTerramateBackpack(Item[] inv)
        {
            var kept = new List<Item>();
            for (int i = 10; i < 50; i++)
            {
                Item it = inv[i];
                if (it == null || it.IsAir || it.stack <= 0)
                    continue;

                // Merge into an existing compatible stack if possible
                bool merged = false;
                for (int k = 0; k < kept.Count; k++)
                {
                    Item dst = kept[k];
                    if (dst.type == it.type && dst.prefix == it.prefix && dst.stack < dst.maxStack && ItemLoader.CanStack(dst, it))
                    {
                        int add = Math.Min(it.stack, dst.maxStack - dst.stack);
                        dst.stack += add;
                        it.stack -= add;
                        if (it.stack <= 0) { merged = true; break; }
                    }
                }
                if (!merged && it.stack > 0)
                    kept.Add(it);
            }

            kept.Sort((a, b) =>
            {
                int ra = SortRank(a), rb = SortRank(b);
                if (ra != rb) return ra.CompareTo(rb);
                if (a.type != b.type) return a.type.CompareTo(b.type);
                return b.stack.CompareTo(a.stack);
            });

            for (int i = 10; i < 50; i++)
            {
                int idx = i - 10;
                inv[i] = idx < kept.Count ? kept[idx] : new Item();
            }
        }

        private static int SortRank(Item it)
        {
            if (it.potion && it.healLife > 0) return 0;
            if (it.healMana > 0 && it.consumable) return 1;
            if (it.buffType > 0 && it.buffTime > 0) return 2;
            if (it.pick > 0 || it.axe > 0 || it.hammer > 0) return 3;
            if (it.damage > 0 && it.useStyle != 0) return 4;
            if (it.accessory || it.headSlot >= 0 || it.bodySlot >= 0 || it.legSlot >= 0) return 5;
            if (it.createTile > -1 || it.createWall >= 0) return 7;
            return 6;
        }
    }
}
