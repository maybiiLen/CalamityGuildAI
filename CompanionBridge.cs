using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI15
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
        private static PropertyInfo moreNetProp;
        private static PropertyInfo moreRodProp;
        private static PropertyInfo moreHookProp;
        private static PropertyInfo moreMountProp;
        private static FieldInfo moreHiddenAccField;
        private static MethodInfo moreCountActiveOwnedBy;

        // Terramate reflection
        private static Type tmatePlayerType;
        private static MethodInfo tmateOfMethod;
        private static MethodInfo tmateEquipUnlockedMethod;
        private static MethodInfo tmatePortraitInvalidate;
        private static MethodInfo tmateRefreshBagMethod;
        private static MethodInfo tmateActiveBodyOfMethod;
        private static MethodInfo tmateIsBodyMethod;
        private static MethodInfo tmateSlotOfMethod;
        private static MethodInfo tmateWhoOfSlotMethod;
        private static FieldInfo tmateEquipField;
        private static FieldInfo tmateInvField;
        private static FieldInfo tmateMiscField;
        private static FieldInfo tmateMountOrderField;
        private static FieldInfo tmateAutoMountField;
        private static FieldInfo tmateSummonField;
        private static FieldInfo tmateNameField;
        private static FieldInfo tmateStyleField;
        private static Type tmateStyleEnumType;
        private static FieldInfo tmateLifeCrystalsField;
        private static FieldInfo tmateLifeFruitsField;
        private static FieldInfo tmateManaCrystalsField;
        private static FieldInfo tmateExtraAccField;

        // PalicoCompanion reflection (slot reservation + DPS naming)
        private static FieldInfo palicoLeasesField;
        private static PropertyInfo palicoCatNameProp;
        private static FieldInfo palicoCatNameField;

        // Hookable kit retention filter registered by PlayerKitManager (v4.0)
        public static Func<GuildMember, GuildClass, Item, Dictionary<int, int>, bool> KitRetentionFilter;

        private static readonly string[] RoleCycle = new string[] { "Main", "DoT", "Swarm", "Main", "DoT", "Swarm", "Main", "DoT", "Swarm" };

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
                    {
                        moreGetBySlot = moreEntitySysType.GetMethod("GetBySlot", any);
                        moreCountActiveOwnedBy = moreEntitySysType.GetMethod("CountActiveOwnedBy", any);
                    }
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
                        moreNetProp = profType.GetProperty("Net", any);
                        moreRodProp = profType.GetProperty("Rod", any);
                        moreHookProp = profType.GetProperty("Hook", any);
                        moreMountProp = profType.GetProperty("Mount", any);
                        moreHiddenAccField = profType.GetField("hiddenAccessories", any);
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
                    {
                        tmateRefreshBagMethod = bodySysType.GetMethod("RefreshBag", any);
                        tmateActiveBodyOfMethod = bodySysType.GetMethod("ActiveBodyOf", any, null, new Type[] { typeof(int) }, null);
                        tmateIsBodyMethod = bodySysType.GetMethod("IsBody", any, null, new Type[] { typeof(Player) }, null);
                    }
                    Type ctxType = asm.GetType("AICompanion.Common.Body.CompanionCtx");
                    if (ctxType != null)
                    {
                        tmateSlotOfMethod = ctxType.GetMethod("SlotOf", any, null, new Type[] { typeof(int) }, null);
                        tmateWhoOfSlotMethod = ctxType.GetMethod("WhoOfSlot", any, null, new Type[] { typeof(int) }, null);
                    }

                    if (tmatePlayerType != null)
                    {
                        tmateOfMethod = tmatePlayerType.GetMethod("Of", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(Player), typeof(int) }, null);
                        tmateEquipUnlockedMethod = tmatePlayerType.GetMethod("EquipSlotUnlocked", any);
                        tmateEquipField = tmatePlayerType.GetField("Equip", any);
                        tmateInvField = tmatePlayerType.GetField("Inventory", any);
                        tmateMiscField = tmatePlayerType.GetField("Misc", any);
                        tmateMountOrderField = tmatePlayerType.GetField("MountOrder", any);
                        tmateAutoMountField = tmatePlayerType.GetField("AutoMount", any);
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

            try
            {
                if (ModLoader.TryGetMod("PalicoCompanion", out Mod palico) && palico.Code != null)
                {
                    Type slotsType = palico.Code.GetType("PalicoCompanion.Systems.CompanionActorSlots");
                    if (slotsType != null)
                        palicoLeasesField = slotsType.GetField("leases", any);
                }
            }
            catch { }
        }

        public static int GetTerramateBodySlot(int who)
        {
            EnsureResolved();
            try
            {
                if (tmateActiveBodyOfMethod != null)
                {
                    Player b = tmateActiveBodyOfMethod.Invoke(null, new object[] { who }) as Player;
                    if (b != null) return b.whoAmI;
                }
                if (tmateSlotOfMethod != null)
                {
                    int s = (int)tmateSlotOfMethod.Invoke(null, new object[] { who });
                    if (s >= 0 && s < Main.maxPlayers) return s;
                }
            }
            catch { }
            return who == 0 ? 254 : 253;
        }

        public static Player GetTerramateActiveBody(int who)
        {
            EnsureResolved();
            try
            {
                if (tmateActiveBodyOfMethod != null)
                {
                    Player b = tmateActiveBodyOfMethod.Invoke(null, new object[] { who }) as Player;
                    if (b != null && b.active) return b;
                }
            }
            catch { }
            int slot = GetTerramateBodySlot(who);
            return (slot >= 0 && slot < Main.maxPlayers && Main.player[slot] != null && Main.player[slot].active && IsTerramateBody(Main.player[slot]))
                ? Main.player[slot] : null;
        }

        public static bool IsTerramateBody(Player p)
        {
            EnsureResolved();
            if (p == null) return false;
            try
            {
                if (tmateIsBodyMethod != null)
                    return (bool)tmateIsBodyMethod.Invoke(null, new object[] { p });
            }
            catch { }
            return IsTerramateSlot(p.whoAmI);
        }

        public static bool IsTerramateSlot(int index)
        {
            EnsureResolved();
            if (!ModLoader.HasMod("AICompanion"))
                return false;
            try
            {
                if (tmateWhoOfSlotMethod != null)
                    return (int)tmateWhoOfSlotMethod.Invoke(null, new object[] { index }) >= 0;
            }
            catch { }
            return index == 254 || index == 253;
        }

        public static bool IsPalicoLeasedSlot(int slot)
        {
            return TryGetPalicoSlotName(slot, out _);
        }

        public static bool TryGetPalicoSlotName(int slot, out string name)
        {
            name = "";
            EnsureResolved();
            if (palicoLeasesField == null || slot < 0 || slot >= Main.maxPlayers)
                return false;
            try
            {
                Array arr = palicoLeasesField.GetValue(null) as Array;
                if (arr == null || slot >= arr.Length)
                    return false;
                object weakRef = arr.GetValue(slot);
                if (weakRef == null)
                    return false;
                MethodInfo tryGet = weakRef.GetType().GetMethod("TryGetTarget");
                if (tryGet == null)
                    return false;
                object[] args = new object[] { null };
                bool ok = (bool)tryGet.Invoke(weakRef, args);
                if (!ok || args[0] == null)
                    return false;

                object target = args[0];
                // Verify target is alive/active if it exposes Active/active
                PropertyInfo actP = target.GetType().GetProperty("Active") ?? target.GetType().GetProperty("IsActive");
                if (actP != null && actP.PropertyType == typeof(bool) && !(bool)actP.GetValue(target))
                    return false;

                if (palicoCatNameProp == null && palicoCatNameField == null)
                {
                    BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                    palicoCatNameProp = target.GetType().GetProperty("CatName", any) ?? target.GetType().GetProperty("Name", any);
                    palicoCatNameField = target.GetType().GetField("CatName", any) ?? target.GetType().GetField("Name", any);
                }
                string n = palicoCatNameProp != null ? (palicoCatNameProp.GetValue(target) as string)
                         : (palicoCatNameField != null ? (palicoCatNameField.GetValue(target) as string) : null);
                name = !string.IsNullOrWhiteSpace(n) ? n : "Palico";
                return true;
            }
            catch { return false; }
        }

        public static int CountActiveOwnedPhantoms(int ownerSlot)
        {
            EnsureResolved();
            try
            {
                if (moreCountActiveOwnedBy != null)
                    return (int)moreCountActiveOwnedBy.Invoke(null, new object[] { ownerSlot });
            }
            catch { }
            return 0;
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

            // 1. Terramate companions (dynamically resolved via CompanionBodySystem.ActiveBodyOf!)
            if (tmateOfMethod != null)
            {
                for (int who = 0; who < 2; who++)
                {
                    Player body = GetTerramateActiveBody(who);
                    if (body == null || !body.active)
                        continue;
                    try
                    {
                        object cp = tmateOfMethod.Invoke(null, new object[] { owner, who });
                        if (cp != null)
                        {
                            string nm = !string.IsNullOrWhiteSpace(body.name) ? body.name : (who == 0 ? "Asuna" : "Eugeo");
                            list.Add(new GuildMember
                            {
                                Name = nm,
                                SlotIndex = body.whoAmI,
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

            // 2. MoreAIPlayer Phantom Companions (ordered stably by ProfileId, immune to Terramate slot squatting!)
            if (moreGetBySlot != null && moreTryGetContext != null)
            {
                var phantoms = new List<GuildMember>();
                for (int slot = Main.maxPlayers - 1; slot >= 0; slot--)
                {
                    if (slot == Main.myPlayer || !IsActiveCompanion(slot, out Player body))
                        continue;
                    if (IsTerramateBody(body))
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

        private static readonly HashSet<string> AccessoriesUnhiddenOnce = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void EnsureAccessoriesVisible(GuildMember m)
        {
            EnsureResolved();
            if (m == null)
                return;
            try
            {
                // Run only once per companion so manual user [Hide] clicks (e.g. protecting expensive anime vanity!) are NEVER overwritten!
                bool firstPass = !string.IsNullOrEmpty(m.StableId) && AccessoriesUnhiddenOnce.Add(m.StableId);
                bool changed = false;
                if (firstPass && !m.IsTerramate && m.RawProfile != null && moreHiddenAccField != null)
                {
                    int curMask = (int)moreHiddenAccField.GetValue(m.RawProfile);
                    if (curMask != 0)
                    {
                        moreHiddenAccField.SetValue(m.RawProfile, 0);
                        changed = true;
                    }
                }
                if (m.Body != null)
                {
                    if (firstPass && m.Body.hideVisibleAccessory != null)
                    {
                        for (int i = 0; i < m.Body.hideVisibleAccessory.Length; i++)
                        {
                            if (m.Body.hideVisibleAccessory[i])
                                m.Body.hideVisibleAccessory[i] = false;
                        }
                    }
                    // Always keep Pets / Light Pets / Mounts / Hooks visible (never clashes with armor vanity!)
                    for (int i = 0; i < 5; i++)
                        m.Body.hideMisc[i] = false;
                }
                if (changed)
                    SyncPhantomEquipment(m);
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
                Player body = GetTerramateActiveBody(who);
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

        // v4.0.2 Deterministic Instant-Sell during Companion Bag Offload (sells obsolete gear & excess duplicates instead of dumping junk!)
        private static bool TryAutoSellIncomingSlot(Player owner, TileEntity heart, Item it, GuildSquadGearSnapshot snap, Dictionary<int, int> counts, ref long soldCopper, ref int soldItems)
        {
            if (it == null || it.IsAir || it.favorited || it.stack <= 0 || snap == null || counts == null)
                return false;
            int existing = counts.TryGetValue(it.type, out int ec) ? ec : 0;
            ItemValuationResult val = GuildItemValuation.Evaluate(it, snap, existing, true);
            if (val.ShouldSell && val.UnitSellCopper > 0L)
            {
                soldCopper += val.UnitSellCopper * it.stack;
                soldItems++;
                return true;
            }
            counts[it.type] = existing + it.stack;
            return false;
        }

        // v3.1 Smart Continuous Bag Offload + Sort + v4.0.2 Instant Obsolete-Gear Selling for BOTH Terramate & Phantoms!
        public static int TryOffloadMemberBag(GuildMember m, GuildClass cls, TileEntity heart)
        {
            if (m == null || m.RawProfile == null || heart == null)
                return 0;

            var cfg = GuildAIConfig.Instance;
            bool autoSell = cfg == null || cfg.AutoSellObsoleteGear;
            GuildSquadGearSnapshot snap = autoSell && m.Owner != null ? GuildItemValuation.BuildSquadSnapshot(m.Owner) : null;
            Dictionary<int, int> counts = autoSell ? MagicStorageBridge.GetUnfavoritedItemCounts(heart) : null;
            long soldCopper = 0L;
            int soldItems = 0;

            int offloaded = m.IsTerramate
                ? OffloadTerramateBag(m, cls, heart, snap, counts, ref soldCopper, ref soldItems)
                : OffloadPhantomBag(m, cls, heart, snap, counts, ref soldCopper, ref soldItems);

            if (soldCopper > 0L && m.Owner != null)
            {
                MagicStorageBridge.DepositCopperCoins(heart, soldCopper, m.Owner);
                if (soldCopper >= 5000L && (cfg == null || cfg.ShowGuildChatUpdates))
                {
                    string vendor = snap != null ? snap.HappiestVendorName : "Merchant";
                    Main.NewText(
                        "[Economy] " + m.Name + " sold " + soldItems + " obsolete/excess loot items to " + vendor +
                        " for +" + ReforgeManager.FormatCopper(soldCopper) + "!",
                        new Color(255, 225, 115));
                }
            }

            return offloaded;
        }

        private static int OffloadTerramateBag(GuildMember m, GuildClass cls, TileEntity heart, GuildSquadGearSnapshot snap, Dictionary<int, int> counts, ref long soldCopper, ref int soldItems)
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
                var kitQuotas = new Dictionary<int, int>();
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

                    // v4.0 Real Player Kit protection (unified with PlayerKitManager — zero ping-pong!)
                    if (KitRetentionFilter != null && KitRetentionFilter(m, cls, it, kitQuotas))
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

                    // v4.0.2 Deterministic Auto-Sell: sell obsolete gear & excess duplicates straight for gold!
                    if (snap != null && TryAutoSellIncomingSlot(m.Owner, heart, it, snap, counts, ref soldCopper, ref soldItems))
                    {
                        inv[i] = new Item();
                        if (m.Body != null && i < m.Body.inventory.Length) m.Body.inventory[i] = inv[i];
                        offloaded++;
                        continue;
                    }

                    // Offload EVERYTHING else (ores, mats, blocks, useful gear/mats, extra potions, Fallen Stars!)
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

        private static int OffloadPhantomBag(GuildMember m, GuildClass cls, TileEntity heart, GuildSquadGearSnapshot snap, Dictionary<int, int> counts, ref long soldCopper, ref int soldItems)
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
                var kitQuotas = new Dictionary<int, int>();
                if (bp != null)
                {
                    for (int i = 0; i < bp.Length; i++)
                    {
                        Item it = bp[i];
                        if (it == null || it.IsAir || it.favorited || it.stack <= 0)
                            continue;
                        if (it.bait > 0 || it.type == ItemID.DontHurtCrittersBook || it.type == ItemID.DontHurtNatureBook || it.type == ItemID.DontHurtComboBook)
                            continue;
                        if (KitRetentionFilter != null && KitRetentionFilter(m, cls, it, kitQuotas))
                            continue;

                        // v4.0.2 Deterministic Auto-Sell: sell obsolete gear & excess duplicates straight for gold!
                        if (snap != null && TryAutoSellIncomingSlot(m.Owner, heart, it, snap, counts, ref soldCopper, ref soldItems))
                        {
                            bp[i] = new Item();
                            if (m.Body != null && 10 + i < m.Body.inventory.Length) m.Body.inventory[10 + i] = bp[i];
                            offloaded++;
                            continue;
                        }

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

        // === v4.0 Multi-Weapon, Misc Equip (Pet/LightPet/Mount/Hook), Rod/Net & Unified Bag Accessors ===

        public static Item GetSecondaryWeapon(GuildMember m)
        {
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv != null && inv.Length > 1 && inv[1] != null && !inv[1].IsAir && inv[1].pick <= 0 && inv[1].axe <= 0 && inv[1].hammer <= 0 && inv[1].damage > 0)
                        return inv[1];
                    return null;
                }
                Item[] hb = moreHotbarProp.GetValue(m.RawProfile) as Item[];
                return hb != null && hb.Length > 1 ? hb[1] : null;
            }
            catch { return null; }
        }

        public static Item SetSecondaryWeapon(GuildMember m, Item newItem)
        {
            Item old = null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv != null && inv.Length > 4)
                    {
                        int slot = -1;
                        if (inv[1] == null || inv[1].IsAir || (inv[1].damage > 0 && inv[1].pick <= 0 && inv[1].axe <= 0 && inv[1].hammer <= 0))
                            slot = 1;
                        else if (inv[3] == null || inv[3].IsAir)
                            slot = 3;
                        else if (inv[4] == null || inv[4].IsAir)
                            slot = 4;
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
                    if (hb != null && hb.Length > 1)
                    {
                        old = hb[1];
                        hb[1] = newItem;
                        SyncPhantomEquipment(m);
                    }
                }
            }
            catch { }
            return old;
        }

        public static Item GetMiscEquip(GuildMember m, int miscSlot) // 0=Pet, 1=LightPet, 2=Minecart, 3=Mount, 4=Hook
        {
            EnsureResolved();
            if (m == null || miscSlot < 0 || miscSlot > 4)
                return null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] misc = tmateMiscField != null ? tmateMiscField.GetValue(m.RawProfile) as Item[] : null;
                    return misc != null && miscSlot < misc.Length ? misc[miscSlot] : null;
                }
                if (miscSlot == 3 && moreMountProp != null)
                {
                    Item[] arr = moreMountProp.GetValue(m.RawProfile) as Item[];
                    return arr != null && arr.Length > 0 ? arr[0] : null;
                }
                if (miscSlot == 4 && moreHookProp != null)
                {
                    Item[] arr = moreHookProp.GetValue(m.RawProfile) as Item[];
                    return arr != null && arr.Length > 0 ? arr[0] : null;
                }
                if (miscSlot == 0 || miscSlot == 1)
                {
                    MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                    int tid = rec != null ? (miscSlot == 0 ? rec.PetItemType : rec.LightPetItemType) : 0;
                    if (tid > 0)
                    {
                        Item it = new Item();
                        it.SetDefaults(tid);
                        return it;
                    }
                }
            }
            catch { }
            return null;
        }

        public static Item SetMiscEquip(GuildMember m, int miscSlot, Item newItem)
        {
            EnsureResolved();
            Item old = null;
            if (m == null || miscSlot < 0 || miscSlot > 4)
                return null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] misc = tmateMiscField != null ? tmateMiscField.GetValue(m.RawProfile) as Item[] : null;
                    if (misc != null && miscSlot < misc.Length)
                    {
                        old = misc[miscSlot];
                        misc[miscSlot] = newItem ?? new Item();
                        if (m.Body != null && miscSlot < m.Body.miscEquips.Length)
                        {
                            m.Body.miscEquips[miscSlot] = misc[miscSlot];
                            m.Body.hideMisc[miscSlot] = false;
                        }
                    }
                }
                else
                {
                    if (miscSlot == 3 && moreMountProp != null)
                    {
                        Item[] arr = moreMountProp.GetValue(m.RawProfile) as Item[];
                        if (arr != null && arr.Length > 0)
                        {
                            old = arr[0];
                            arr[0] = newItem ?? new Item();
                            SyncPhantomEquipment(m);
                        }
                    }
                    else if (miscSlot == 4 && moreHookProp != null)
                    {
                        Item[] arr = moreHookProp.GetValue(m.RawProfile) as Item[];
                        if (arr != null && arr.Length > 0)
                        {
                            old = arr[0];
                            arr[0] = newItem ?? new Item();
                            SyncPhantomEquipment(m);
                        }
                    }
                    else if (miscSlot == 0 || miscSlot == 1)
                    {
                        MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                        if (rec != null)
                        {
                            int prevId = miscSlot == 0 ? rec.PetItemType : rec.LightPetItemType;
                            if (prevId > 0)
                            {
                                old = new Item();
                                old.SetDefaults(prevId);
                            }
                            int nextId = (newItem != null && !newItem.IsAir) ? newItem.type : 0;
                            if (miscSlot == 0) rec.PetItemType = nextId;
                            else rec.LightPetItemType = nextId;
                            if (m.Body != null && miscSlot < m.Body.miscEquips.Length)
                            {
                                m.Body.miscEquips[miscSlot] = newItem ?? new Item();
                                m.Body.hideMisc[miscSlot] = false;
                            }
                        }
                    }
                }
            }
            catch { }
            return old;
        }

        public static Item GetFishingRod(GuildMember m)
        {
            EnsureResolved();
            if (m == null) return null;
            try
            {
                if (!m.IsTerramate && moreRodProp != null)
                {
                    Item[] arr = moreRodProp.GetValue(m.RawProfile) as Item[];
                    if (arr != null && arr.Length > 0 && arr[0] != null && !arr[0].IsAir)
                        return arr[0];
                }
                Item[] bag = GetMemberBagArray(m, out int start, out int end);
                if (bag != null)
                {
                    for (int i = start; i < end && i < bag.Length; i++)
                        if (bag[i] != null && !bag[i].IsAir && bag[i].fishingPole > 0)
                            return bag[i];
                }
            }
            catch { }
            return null;
        }

        public static Item SetFishingRod(GuildMember m, Item newRod)
        {
            EnsureResolved();
            if (m == null || newRod == null || newRod.IsAir) return null;
            try
            {
                if (!m.IsTerramate && moreRodProp != null)
                {
                    Item[] arr = moreRodProp.GetValue(m.RawProfile) as Item[];
                    if (arr != null && arr.Length > 0)
                    {
                        Item old = arr[0];
                        arr[0] = newRod;
                        SyncPhantomEquipment(m);
                        return old;
                    }
                }
                else
                {
                    Item[] inv = tmateInvField.GetValue(m.RawProfile) as Item[];
                    if (inv != null)
                    {
                        for (int i = 10; i < Math.Min(50, inv.Length); i++)
                        {
                            if (inv[i] != null && !inv[i].IsAir && inv[i].fishingPole > 0)
                            {
                                Item old = inv[i];
                                inv[i] = newRod;
                                if (m.Body != null && i < m.Body.inventory.Length) m.Body.inventory[i] = newRod;
                                return old;
                            }
                        }
                        TryAddMemberBagItem(m, newRod);
                        return null;
                    }
                }
            }
            catch { }
            return null;
        }

        public static void SetTerramateMountOrder(GuildMember m, int order) // 0=Auto, 1=ForceMount, 2=ForceDismount
        {
            EnsureResolved();
            if (m == null || !m.IsTerramate || m.RawProfile == null || tmateMountOrderField == null)
                return;
            try { tmateMountOrderField.SetValue(m.RawProfile, order); } catch { }
        }

        public static Item[] GetMemberBagArray(GuildMember m, out int startIdx, out int endIdx)
        {
            EnsureResolved();
            startIdx = 0; endIdx = 0;
            if (m == null || m.RawProfile == null) return null;
            try
            {
                if (m.IsTerramate)
                {
                    Item[] inv = tmateInvField != null ? tmateInvField.GetValue(m.RawProfile) as Item[] : null;
                    if (inv != null) { startIdx = 10; endIdx = Math.Min(50, inv.Length); return inv; }
                }
                else
                {
                    Item[] bp = moreBackpackProp != null ? moreBackpackProp.GetValue(m.RawProfile) as Item[] : null;
                    if (bp != null) { startIdx = 0; endIdx = bp.Length; return bp; }
                }
            }
            catch { }
            return null;
        }

        public static int CountMemberBagItem(GuildMember m, int itemType)
        {
            if (m == null || itemType <= 0) return 0;
            Item[] bag = GetMemberBagArray(m, out int s, out int e);
            if (bag == null) return 0;
            int total = 0;
            for (int i = s; i < e && i < bag.Length; i++)
            {
                if (bag[i] != null && !bag[i].IsAir && bag[i].type == itemType)
                    total += bag[i].stack;
            }
            return total;
        }

        public static bool TryAddMemberBagItem(GuildMember m, Item item)
        {
            if (m == null || item == null || item.IsAir || item.stack <= 0)
                return false;
            if (m.IsTerramate)
                return TryAddTerramateBackpackItem(m, item);

            try
            {
                Item[] bp = moreBackpackProp != null ? moreBackpackProp.GetValue(m.RawProfile) as Item[] : null;
                if (bp == null) return false;
                for (int i = 0; i < bp.Length; i++)
                {
                    if (bp[i] != null && !bp[i].IsAir && bp[i].type == item.type && bp[i].prefix == item.prefix && bp[i].stack < bp[i].maxStack)
                    {
                        int add = Math.Min(item.stack, bp[i].maxStack - bp[i].stack);
                        bp[i].stack += add;
                        item.stack -= add;
                        if (m.Body != null && 10 + i < m.Body.inventory.Length) m.Body.inventory[10 + i] = bp[i];
                        if (item.stack <= 0) { SyncPhantomEquipment(m); return true; }
                    }
                }
                for (int i = 0; i < bp.Length; i++)
                {
                    if (bp[i] == null || bp[i].IsAir)
                    {
                        bp[i] = item;
                        if (m.Body != null && 10 + i < m.Body.inventory.Length) m.Body.inventory[10 + i] = item;
                        SyncPhantomEquipment(m);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static void SyncMemberBagToBody(GuildMember m)
        {
            if (m == null || m.Body == null) return;
            try
            {
                if (m.IsTerramate)
                {
                    if (tmateRefreshBagMethod != null)
                        tmateRefreshBagMethod.Invoke(null, new object[] { m.Body, m.RawProfile });
                }
                else
                {
                    SyncPhantomEquipment(m);
                }
            }
            catch { }
        }
    }

    // === v4.0 Cross-Mod Slot Guard & Free 10-Player Phantom Raid Slots ===
    public class CompanionSlotGuardSystem : ModSystem
    {
        private delegate bool OrigIsReservedSlot(int slot);
        private delegate void OrigResetEffects(object modPlayer);
        private delegate bool OrigEntitySummon(Player owner, object profile, Vector2 pos);
        private delegate bool OrigApiSummon(Player owner, int profileId, Vector2 pos);
        private delegate bool OrigSquadSummon(Player owner, object profile);
        private delegate bool OrigSquadSummonSelected(Player owner);

        public override void PostSetupContent()
        {
            if (Main.dedServ)
                return;

            try
            {
                if (!ModLoader.TryGetMod("MoreAIPlayer", out Mod moreAi) || moreAi.Code == null)
                    return;

                Assembly asm = moreAi.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                // 1. Reserve Terramate & Palico slots so Phantoms NEVER steal slot 253 during Eugeo KO!
                Type apiType = asm.GetType("MoreAIPlayer.API.CompanionApi");
                if (apiType != null)
                {
                    MethodInfo isRes = apiType.GetMethod("IsReservedSlot", any, null, new Type[] { typeof(int) }, null);
                    if (isRes != null)
                    {
                        MonoModHooks.Add(isRes, (Func<OrigIsReservedSlot, int, bool>)DetourIsReservedSlot);
                        Mod.Logger.Info("CalamityGuildAI15: Hooked MoreAIPlayer.CompanionApi.IsReservedSlot (zero Terramate/Palico slot collision!).");
                    }

                    MethodInfo apiSummon = apiType.GetMethod("Summon", any, null, new Type[] { typeof(Player), typeof(int), typeof(Vector2) }, null);
                    if (apiSummon != null)
                        MonoModHooks.Add(apiSummon, (Func<OrigApiSummon, Player, int, Vector2, bool>)DetourApiSummon);
                }

                // 2. Free 10-Player Phantom Raid Slots (stops 7 Phantoms from consuming Kirito's minion slots!)
                Type compPlayerType = asm.GetType("MoreAIPlayer.Companion.CompanionPlayer");
                if (compPlayerType != null)
                {
                    MethodInfo resetFx = compPlayerType.GetMethod("ResetEffects", any, null, Type.EmptyTypes, null);
                    if (resetFx != null)
                    {
                        MonoModHooks.Add(resetFx, (Action<OrigResetEffects, object>)DetourResetEffects);
                        Mod.Logger.Info("CalamityGuildAI15: Hooked MoreAIPlayer.CompanionPlayer.ResetEffects (FreePhantomRaidSlots active!).");
                    }
                }

                Type entSysType = asm.GetType("MoreAIPlayer.Companion.CompanionEntitySystem");
                Type profType = asm.GetType("MoreAIPlayer.Companion.CompanionProfile");
                if (entSysType != null && profType != null)
                {
                    MethodInfo entSummon = entSysType.GetMethod("Summon", any, null, new Type[] { typeof(Player), profType, typeof(Vector2) }, null);
                    if (entSummon != null)
                        MonoModHooks.Add(entSummon, (Func<OrigEntitySummon, Player, object, Vector2, bool>)DetourEntitySummon);
                }

                // Dynamically find CompanionSquad if present in any namespace
                foreach (Type t in asm.GetTypes())
                {
                    if (t.Name != "CompanionSquad") continue;
                    if (profType != null)
                    {
                        MethodInfo s1 = t.GetMethod("Summon", any, null, new Type[] { typeof(Player), profType }, null);
                        if (s1 != null)
                            MonoModHooks.Add(s1, (Func<OrigSquadSummon, Player, object, bool>)DetourSquadSummon);
                    }
                    MethodInfo s2 = t.GetMethod("SummonSelected", any, null, new Type[] { typeof(Player) }, null);
                    if (s2 != null)
                        MonoModHooks.Add(s2, (Func<OrigSquadSummonSelected, Player, bool>)DetourSquadSummonSelected);
                }
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI15: CompanionSlotGuardSystem hook skipped: " + ex.Message);
            }
        }

        private static bool IsFreeRaidSlotsActive()
        {
            var cfg = GuildAIConfig.Instance;
            return Main.netMode == 0 && (cfg == null || cfg.FreePhantomRaidSlots);
        }

        private static int GetMaxRaidPhantoms()
        {
            var cfg = GuildAIConfig.Instance;
            return cfg != null ? Math.Clamp(cfg.MaxRaidPhantoms, 4, 12) : 9;
        }

        private static bool DetourIsReservedSlot(OrigIsReservedSlot orig, int slot)
        {
            if (orig(slot))
                return true;
            if (Main.netMode == 0)
            {
                if (CompanionBridge.IsTerramateSlot(slot))
                    return true;
                if (CompanionBridge.IsPalicoLeasedSlot(slot))
                    return true;
            }
            return false;
        }

        private static void DetourResetEffects(OrigResetEffects orig, object modPlayerObj)
        {
            orig(modPlayerObj);
            if (!IsFreeRaidSlotsActive() || !(modPlayerObj is ModPlayer mp))
                return;
            try
            {
                Player owner = mp.Player;
                if (owner == null || owner.whoAmI != Main.myPlayer)
                    return;
                int owned = CompanionBridge.CountActiveOwnedPhantoms(owner.whoAmI);
                if (owned > 0)
                {
                    int freeCount = Math.Min(owned, GetMaxRaidPhantoms());
                    owner.slotsMinions = Math.Max(0f, owner.slotsMinions - freeCount);
                }
            }
            catch { }
        }

        private static bool RunWithTempMinionCap(Player owner, Func<bool> call)
        {
            if (!IsFreeRaidSlotsActive() || owner == null || owner.whoAmI != Main.myPlayer)
                return call();
            int owned = CompanionBridge.CountActiveOwnedPhantoms(owner.whoAmI);
            if (owned >= GetMaxRaidPhantoms())
                return call();

            int savedMax = owner.maxMinions;
            float savedSlots = owner.slotsMinions;
            try
            {
                if (owner.slotsMinions + 1f > owner.maxMinions)
                    owner.maxMinions = (int)Math.Ceiling(owner.slotsMinions) + 2;
                return call();
            }
            finally
            {
                owner.maxMinions = savedMax;
                owner.slotsMinions = savedSlots;
            }
        }

        private static bool DetourEntitySummon(OrigEntitySummon orig, Player owner, object profile, Vector2 pos)
        {
            return RunWithTempMinionCap(owner, () => orig(owner, profile, pos));
        }

        private static bool DetourApiSummon(OrigApiSummon orig, Player owner, int profileId, Vector2 pos)
        {
            return RunWithTempMinionCap(owner, () => orig(owner, profileId, pos));
        }

        private static bool DetourSquadSummon(OrigSquadSummon orig, Player owner, object profile)
        {
            return RunWithTempMinionCap(owner, () => orig(owner, profile));
        }

        private static bool DetourSquadSummonSelected(OrigSquadSummonSelected orig, Player owner)
        {
            return RunWithTempMinionCap(owner, () => orig(owner));
        }
    }
}
