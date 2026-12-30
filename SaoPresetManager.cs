using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI15
{
    public static class SaoPresetManager
    {
        private class SaoCharDef
        {
            public string Name;
            public GuildClass Class;
            public GuildArchetype Archetype;
            public ReforgePersonality ReforgeStyle;
            public string HobbyId;
            public int SkinVariant; // FemaleCoat=7, FemaleDress=9, FemaleStarter=4, FemaleGangster=6
            public int Hair;
            public Color HairColor;
            public Color SkinColor;
            public Color EyeColor;
            public Color ShirtColor;
            public Color UnderShirtColor;
            public Color PantsColor;
            public Color ShoeColor;
            public string ModVanityMod;
            public string ModHead, ModBody, ModLegs;
            public int FallbackHead, FallbackBody, FallbackLegs;
            public int CapeId;
            public int DyeId;
        }

        // 7 Balanced SAO Phantoms + 2 Terramates (Asuna=Mage, Eugeo=Mage) + Kirito (Player Melee Tank) = 10-Player 2/2/2/2/2 Raid!
        private static readonly SaoCharDef[] PhantomPresets = new SaoCharDef[]
        {
            // 1. Alice (Integrity Bow-Knight — Ranger)
            new SaoCharDef
            {
                Name = "Alice",
                Class = GuildClass.Ranger,
                Archetype = GuildArchetype.BowKnight,
                ReforgeStyle = ReforgePersonality.HybridBruiser,
                HobbyId = "fortifier",
                SkinVariant = 9,
                Hair = 51,
                HairColor = new Color(248, 214, 92),
                SkinColor = new Color(255, 224, 198),
                EyeColor = new Color(70, 145, 235),
                ShirtColor = new Color(42, 72, 165),
                UnderShirtColor = new Color(245, 215, 95),
                PantsColor = new Color(235, 238, 248),
                ShoeColor = new Color(215, 175, 55),
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.GoldChainmail,
                FallbackLegs = ItemID.GoldGreaves,
                CapeId = ItemID.PrinceCape,
                DyeId = 0
            },
            // 2. Sinon (GGO Sniper — Ranger; official AnimeOverhaul Sinon if loaded)
            new SaoCharDef
            {
                Name = "Sinon",
                Class = GuildClass.Ranger,
                Archetype = GuildArchetype.GunSniper,
                ReforgeStyle = ReforgePersonality.GlassCannon,
                HobbyId = "recon_angler",
                SkinVariant = 6,
                Hair = 12,
                HairColor = new Color(75, 205, 225),
                SkinColor = new Color(252, 224, 204),
                EyeColor = new Color(55, 185, 210),
                ShirtColor = new Color(34, 62, 72),
                UnderShirtColor = new Color(238, 245, 248),
                PantsColor = new Color(28, 36, 44),
                ShoeColor = new Color(42, 52, 60),
                ModVanityMod = "AnimeOverhaul",
                ModHead = "SinonHead",
                ModBody = "Sinon",
                ModLegs = "SinonLegs",
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.FamiliarShirt,
                FallbackLegs = ItemID.FamiliarPants,
                CapeId = ItemID.WinterCape,
                DyeId = 0
            },
            // 3. Yuuki (Zekken / Absolute Sword — Speed Rogue)
            new SaoCharDef
            {
                Name = "Yuuki",
                Class = GuildClass.Rogue,
                Archetype = GuildArchetype.SpeedRogue,
                ReforgeStyle = ReforgePersonality.GlassCannon,
                HobbyId = "vanguard_farmer",
                SkinVariant = 7,
                Hair = 65,
                HairColor = new Color(118, 56, 168),
                SkinColor = new Color(252, 222, 200),
                EyeColor = new Color(195, 55, 110),
                ShirtColor = new Color(78, 32, 118),
                UnderShirtColor = new Color(210, 75, 145),
                PantsColor = new Color(36, 22, 52),
                ShoeColor = new Color(45, 28, 60),
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.FamiliarShirt,
                FallbackLegs = ItemID.FamiliarPants,
                CapeId = ItemID.HunterCloak,
                DyeId = 0
            },
            // 4. Silica (Dragon Tamer — Swarm Summoner)
            new SaoCharDef
            {
                Name = "Silica",
                Class = GuildClass.Summoner,
                Archetype = GuildArchetype.SwarmSummoner,
                ReforgeStyle = ReforgePersonality.GlassCannon,
                HobbyId = "cozy_angler",
                SkinVariant = 4,
                Hair = 36,
                HairColor = new Color(158, 102, 68),
                SkinColor = new Color(255, 224, 202),
                EyeColor = new Color(205, 72, 62),
                ShirtColor = new Color(195, 48, 56),
                UnderShirtColor = new Color(248, 245, 242),
                PantsColor = new Color(235, 232, 230),
                ShoeColor = new Color(115, 55, 45),
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.FamiliarShirt,
                FallbackLegs = ItemID.FamiliarPants,
                CapeId = 0,
                DyeId = 0
            },
            // 5. Yui (Navigation Pixie — Tactical Support Summoner)
            new SaoCharDef
            {
                Name = "Yui",
                Class = GuildClass.Summoner,
                Archetype = GuildArchetype.TacticalSummoner,
                ReforgeStyle = ReforgePersonality.TankSupport,
                HobbyId = "shimmer_analyst",
                SkinVariant = 9,
                Hair = 6,
                HairColor = new Color(24, 24, 34),
                SkinColor = new Color(255, 228, 208),
                EyeColor = new Color(40, 35, 55),
                ShirtColor = new Color(250, 246, 252),
                UnderShirtColor = new Color(255, 175, 205),
                PantsColor = new Color(255, 205, 225),
                ShoeColor = new Color(230, 145, 180),
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.FamiliarShirt,
                FallbackLegs = ItemID.FamiliarPants,
                CapeId = 0,
                DyeId = 0
            },
            // 6. Leafa (Sylph Swordsman — Melee Bruiser co-frontline with Kirito!)
            new SaoCharDef
            {
                Name = "Leafa",
                Class = GuildClass.Melee,
                Archetype = GuildArchetype.SylphBruiser,
                ReforgeStyle = ReforgePersonality.SpeedMelee,
                HobbyId = "storage_miner",
                SkinVariant = 7,
                Hair = 21,
                HairColor = new Color(245, 215, 95),
                SkinColor = new Color(255, 226, 202),
                EyeColor = new Color(55, 185, 95),
                ShirtColor = new Color(48, 175, 90),
                UnderShirtColor = new Color(245, 248, 245),
                PantsColor = new Color(240, 245, 240),
                ShoeColor = new Color(40, 130, 70),
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.FamiliarShirt,
                FallbackLegs = ItemID.FamiliarPants,
                CapeId = ItemID.MysteriousCape,
                DyeId = 0
            },
            // 7. Argo (Argo the Rat / Info Broker — Stealth Rogue & Aether Scout!)
            new SaoCharDef
            {
                Name = "Argo",
                Class = GuildClass.Rogue,
                Archetype = GuildArchetype.StealthRogue,
                ReforgeStyle = ReforgePersonality.StealthCrit,
                HobbyId = "aether_scout",
                SkinVariant = 6,
                Hair = 45,
                HairColor = new Color(188, 134, 62),
                SkinColor = new Color(255, 225, 198),
                EyeColor = new Color(175, 118, 42),
                ShirtColor = new Color(168, 128, 64),
                UnderShirtColor = new Color(62, 48, 38),
                PantsColor = new Color(54, 44, 38),
                ShoeColor = new Color(92, 62, 36),
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.FamiliarShirt,
                FallbackLegs = ItemID.FamiliarPants,
                CapeId = ItemID.CrimsonCloak,
                DyeId = 0
            },
            // 8. Klein (Fuurinkazan Leader — Melee Frontline & Fortifier)
            new SaoCharDef
            {
                Name = "Klein",
                Class = GuildClass.Melee,
                Archetype = GuildArchetype.SylphBruiser,
                ReforgeStyle = ReforgePersonality.HybridBruiser,
                HobbyId = "fortifier",
                SkinVariant = 0,
                Hair = 15,
                HairColor = new Color(185, 52, 42),
                SkinColor = new Color(252, 220, 194),
                EyeColor = new Color(95, 52, 34),
                ShirtColor = new Color(165, 34, 34),
                UnderShirtColor = new Color(45, 42, 48),
                PantsColor = new Color(40, 38, 46),
                ShoeColor = new Color(72, 48, 36),
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.FamiliarShirt,
                FallbackLegs = ItemID.FamiliarPants,
                CapeId = ItemID.RedCape,
                DyeId = 0
            },
            // 9. Lisbeth (Master Blacksmith — Battle Mage & Co-Architect)
            new SaoCharDef
            {
                Name = "Lisbeth",
                Class = GuildClass.Mage,
                Archetype = GuildArchetype.BattleMage,
                ReforgeStyle = ReforgePersonality.TankSupport,
                HobbyId = "architect",
                SkinVariant = 9,
                Hair = 29,
                HairColor = new Color(235, 138, 168),
                SkinColor = new Color(255, 226, 206),
                EyeColor = new Color(205, 92, 128),
                ShirtColor = new Color(205, 62, 108),
                UnderShirtColor = new Color(248, 242, 245),
                PantsColor = new Color(185, 48, 86),
                ShoeColor = new Color(115, 58, 52),
                FallbackHead = ItemID.FamiliarWig,
                FallbackBody = ItemID.FamiliarShirt,
                FallbackLegs = ItemID.FamiliarPants,
                CapeId = 0,
                DyeId = 0
            }
        };

        public static string ApplyFullSaoPreset(Player owner, bool applyAsunaVanity)
        {
            var members = CompanionBridge.GetAllActiveMembers(owner);
            if (members.Count == 0)
                return "No active guildmates summoned! Summon Asuna, Eugeo & your Phantoms first.";

            var summary = new List<string>();
            int phantomIdx = 0;

            foreach (GuildMember m in members)
            {
                if (m.IsTerramate)
                {
                    if (m.TerramateWho == 0)
                    {
                        if (!string.Equals(m.Name, "Asuna", StringComparison.Ordinal))
                            CompanionBridge.RenameMember(m, "Asuna");
                        MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                        if (rec != null)
                        {
                            rec.Class = GuildClass.Mage;
                            rec.Archetype = GuildArchetype.BurstCaster;
                            rec.ReforgeStyle = ReforgePersonality.HybridBruiser;
                            rec.HobbyId = "architect";
                        }
                        CompanionBridge.ApplyClassCombatStyle(m, GuildClass.Mage);
                        if (applyAsunaVanity)
                            TryApplyAnimeOverhaulToTerramate(m, "AsunaHead", "Asuna", "AsunaLegs");
                        summary.Add("Asuna=Mage");
                    }
                    else
                    {
                        if (!string.Equals(m.Name, "Eugeo", StringComparison.Ordinal))
                            CompanionBridge.RenameMember(m, "Eugeo");
                        MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                        if (rec != null)
                        {
                            rec.Class = GuildClass.Mage;
                            rec.Archetype = GuildArchetype.BattleMage;
                            rec.ReforgeStyle = ReforgePersonality.TankSupport;
                            rec.HobbyId = "angler";
                        }
                        CompanionBridge.ApplyClassCombatStyle(m, GuildClass.Mage);
                        summary.Add("Eugeo=Mage");
                    }
                }
                else
                {
                    SaoCharDef def = PhantomPresets[phantomIdx % PhantomPresets.Length];
                    phantomIdx++;

                    CompanionBridge.RenameMember(m, def.Name);
                    MemberRecord rec = GuildWorldData.Instance?.GetOrCreate(m);
                    if (rec != null)
                    {
                        rec.Class = def.Class;
                        rec.Archetype = def.Archetype;
                        rec.ReforgeStyle = def.ReforgeStyle;
                        rec.HobbyId = def.HobbyId;
                    }
                    if (!HasCustomVanityEquipped(m))
                        ApplyPhantomAppearanceAndVanity(m, def);
                    summary.Add(def.Name + "=" + def.Class);
                }
            }

            return string.Join(", ", summary);
        }

        private static bool HasCustomVanityEquipped(GuildMember m)
        {
            if (m == null || m.Body == null || m.Body.armor == null)
                return false;
            try
            {
                // Vanity armor slots are [10..12] (and vanity accessories [13..19]).
                // NEVER overwrite player-purchased modded / non-Familiar vanity outfits!
                for (int i = 10; i <= 12 && i < m.Body.armor.Length; i++)
                {
                    Item it = m.Body.armor[i];
                    if (it != null && !it.IsAir &&
                        it.type != ItemID.FamiliarWig &&
                        it.type != ItemID.FamiliarShirt &&
                        it.type != ItemID.FamiliarPants)
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void ApplyPhantomAppearanceAndVanity(GuildMember m, SaoCharDef def)
        {
            if (m == null || m.IsTerramate || m.RawProfile == null)
                return;

            try
            {
                Type profType = m.RawProfile.GetType();
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                PropertyInfo outfitProp = profType.GetProperty("Outfit", any);
                object outfit = outfitProp != null ? outfitProp.GetValue(m.RawProfile) : null;
                if (outfit != null)
                {
                    Type outfitType = outfit.GetType();
                    PropertyInfo pendingProp = outfitType.GetProperty("Pending", any);
                    if (pendingProp != null && pendingProp.CanWrite)
                        pendingProp.SetValue(outfit, false);
                    FieldInfo piecesField = outfitType.GetField("pieces", any);
                    Item[] pieces = piecesField != null ? piecesField.GetValue(outfit) as Item[] : null;
                    if (pieces != null)
                        Array.Clear(pieces, 0, pieces.Length);
                }

                profType.GetMethod("SetSkinVariant", any)?.Invoke(m.RawProfile, new object[] { def.SkinVariant });
                profType.GetMethod("SetHair", any)?.Invoke(m.RawProfile, new object[] { def.Hair });

                MethodInfo setCol = profType.GetMethod("SetAppearanceColor", any);
                Type colorEnum = profType.GetNestedType("AppearanceColor", any);
                if (setCol != null && colorEnum != null)
                {
                    setCol.Invoke(m.RawProfile, new object[] { Enum.ToObject(colorEnum, 0), def.HairColor });
                    setCol.Invoke(m.RawProfile, new object[] { Enum.ToObject(colorEnum, 1), def.SkinColor });
                    setCol.Invoke(m.RawProfile, new object[] { Enum.ToObject(colorEnum, 2), def.EyeColor });
                    setCol.Invoke(m.RawProfile, new object[] { Enum.ToObject(colorEnum, 3), def.ShirtColor });
                    setCol.Invoke(m.RawProfile, new object[] { Enum.ToObject(colorEnum, 4), def.UnderShirtColor });
                    setCol.Invoke(m.RawProfile, new object[] { Enum.ToObject(colorEnum, 5), def.PantsColor });
                    setCol.Invoke(m.RawProfile, new object[] { Enum.ToObject(colorEnum, 6), def.ShoeColor });
                }

                int headId = ResolveModOrFallback(def.ModVanityMod, def.ModHead, def.FallbackHead);
                int bodyId = ResolveModOrFallback(def.ModVanityMod, def.ModBody, def.FallbackBody);
                int legsId = ResolveModOrFallback(def.ModVanityMod, def.ModLegs, def.FallbackLegs);

                Item[] vanity = profType.GetProperty("Vanity", any)?.GetValue(m.RawProfile) as Item[];
                if (vanity != null && vanity.Length >= 3)
                {
                    vanity[0] = MakeItem(headId);
                    vanity[1] = MakeItem(bodyId);
                    vanity[2] = MakeItem(legsId);
                }

                bool usedModSet = !string.IsNullOrEmpty(def.ModVanityMod) && headId != def.FallbackHead;
                Item[] cape = profType.GetProperty("Cape", any)?.GetValue(m.RawProfile) as Item[];
                if (cape != null && cape.Length >= 1)
                    cape[0] = (!usedModSet && def.CapeId > 0) ? MakeItem(def.CapeId) : new Item();

                Item[] dyes = profType.GetProperty("Dyes", any)?.GetValue(m.RawProfile) as Item[];
                if (dyes != null && dyes.Length >= 3)
                {
                    dyes[0] = def.DyeId > 0 ? MakeItem(def.DyeId) : new Item();
                    dyes[1] = def.DyeId > 0 ? MakeItem(def.DyeId) : new Item();
                    dyes[2] = def.DyeId > 0 ? MakeItem(def.DyeId) : new Item();
                }

                CompanionBridge.SyncPhantomEquipment(m);
            }
            catch { }
        }

        private static void TryApplyAnimeOverhaulToTerramate(GuildMember m, string head, string body, string legs)
        {
            try
            {
                int h = ResolveModOrFallback("AnimeOverhaul", head, 0);
                int b = ResolveModOrFallback("AnimeOverhaul", body, 0);
                int l = ResolveModOrFallback("AnimeOverhaul", legs, 0);
                if (h <= 0 || b <= 0 || l <= 0)
                    return;

                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                Item[] eq = m.RawProfile.GetType().GetField("Equip", any)?.GetValue(m.RawProfile) as Item[];
                if (eq != null && eq.Length >= 13)
                {
                    eq[10] = MakeItem(h);
                    eq[11] = MakeItem(b);
                    eq[12] = MakeItem(l);
                    CompanionBridge.InvalidateTerramatePortrait(m.TerramateWho);
                }
            }
            catch { }
        }

        private static int ResolveModOrFallback(string modName, string itemName, int fallbackId)
        {
            if (!string.IsNullOrEmpty(modName) && !string.IsNullOrEmpty(itemName) &&
                ModLoader.TryGetMod(modName, out Mod mod) && mod.TryFind<ModItem>(itemName, out ModItem mi))
            {
                return mi.Type;
            }
            return fallbackId;
        }

        private static Item MakeItem(int id)
        {
            Item it = new Item();
            if (id > 0)
                it.SetDefaults(id);
            return it;
        }
    }
}
