using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI17
{
    public class PlayerKitManager : ModSystem
    {
        private static readonly Color KitChatColor = new Color(165, 235, 210);

        // Negative quota keys prevent any collision with positive ItemID values in keptByType
        private const int KeyTorch = -10;
        private const int KeyPlatform = -11;
        private const int KeyRope = -12;
        private const int KeyRecallMirror = -13;
        private const int KeyRecallPotion = -14;
        private const int KeyGlowstick = -15;
        private const int KeyBomb = -16;
        private const int KeyFishingPole = -20;
        private const int KeyBait = -21;
        private const int KeyBugNet = -22;
        private const int KeyPickaxe = -30;
        private const int KeyAxe = -31;
        private const int KeyHammer = -32;
        private const int KeyBackupWeapon = -33;
        private const int KeyBuffOffset = -100000;

        private static readonly Func<GuildMember, GuildClass, Item, Dictionary<int, int>, bool> RetentionCallback = ShouldKeepKitItem;
        private static readonly HashSet<int> BossDismountedTerramates = new HashSet<int>();
        private static bool bossWasActiveForMounts;
        private static int petMaintainTick;
        private static int mountCheckTick;

        public override void Load()
        {
            CompanionBridge.KitRetentionFilter = RetentionCallback;
        }

        public override void Unload()
        {
            if (CompanionBridge.KitRetentionFilter == RetentionCallback)
                CompanionBridge.KitRetentionFilter = null;
            BossDismountedTerramates.Clear();
            bossWasActiveForMounts = false;
            petMaintainTick = 0;
            mountCheckTick = 0;
        }

        public override void OnWorldUnload()
        {
            BossDismountedTerramates.Clear();
            bossWasActiveForMounts = false;
            petMaintainTick = 0;
            mountCheckTick = 0;
        }

        public override void PostUpdatePlayers()
        {
            try
            {
                if (Main.dedServ || Main.gameMenu || Main.netMode != 0)
                    return;

                Player me = Main.LocalPlayer;
                if (me == null || !me.active)
                    return;

                // 1. Dismount ground mounts during active boss combat (and restore auto-mount once fight ends!)
                bool bossActive = FastBrainRoamAndRally.IsBossCombatActive();
                if (bossActive)
                {
                    if (++mountCheckTick >= 10)
                    {
                        mountCheckTick = 0;
                        DismountGroundMountsForBoss(me);
                    }
                }
                else if (bossWasActiveForMounts)
                {
                    mountCheckTick = 0;
                    RestoreTerramateMountsAfterBoss(me);
                }
                bossWasActiveForMounts = bossActive;

                // 2. Phantom Pet, LightPet & Universal 1-Slot Bodyguard Minion runtime maintenance (every 30 ticks)
                GuildAIConfig cfg = GuildAIConfig.Instance;
                if ((cfg == null || cfg.EnableRealPlayerKits) && ++petMaintainTick >= 30)
                {
                    petMaintainTick = 0;
                    MaintainPhantomPets(me);
                    MaintainUniversalBodyguardMinions(me);
                }
            }
            catch { }
        }

        private static void MaintainPhantomPets(Player owner)
        {
            GuildWorldData data = GuildWorldData.Instance;
            if (data == null)
                return;

            List<GuildMember> members = CompanionBridge.GetAllActiveMembers(owner);
            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m == null || m.Body == null || !m.Body.active || m.Body.dead || m.Body.ghost)
                    continue;

                // v4.0.4 Un-hide Phantom & Terramate accessories + misc equips so Wings, Boots, Pets & Light Pets visibly render!
                CompanionBridge.EnsureAccessoriesVisible(m);

                if (m.IsTerramate)
                    continue;

                MemberRecord rec = data.GetOrCreate(m);
                if (rec == null)
                    continue;

                Player body = m.Body;
                MaintainSinglePhantomPetSlot(body, 0, rec.PetItemType);
                MaintainSinglePhantomPetSlot(body, 1, rec.LightPetItemType);
            }
        }

        private static void MaintainSinglePhantomPetSlot(Player body, int miscSlot, int itemType)
        {
            if (itemType <= 0 || miscSlot < 0 || miscSlot >= body.miscEquips.Length)
                return;

            try
            {
                Item cur = body.miscEquips[miscSlot];
                if (cur == null || cur.IsAir || cur.type != itemType)
                {
                    Item fresh = new Item();
                    fresh.SetDefaults(itemType);
                    if (fresh.IsAir)
                        return;
                    body.miscEquips[miscSlot] = fresh;
                    cur = fresh;
                }

                body.hideMisc[miscSlot] = false;

                if (cur.buffType > 0)
                    body.AddBuff(cur.buffType, 3600, true);

                if (cur.shoot > 0 && cur.shoot < body.ownedProjectileCounts.Length &&
                    body.ownedProjectileCounts[cur.shoot] <= 0 &&
                    !HasActiveOwnedProjectile(body.whoAmI, cur.shoot))
                {
                    Projectile.NewProjectile(
                        body.GetSource_Misc("GuildPet"),
                        body.Center,
                        Vector2.Zero,
                        cur.shoot,
                        0,
                        0f,
                        body.whoAmI);
                }
            }
            catch { }
        }

        private static bool HasActiveOwnedProjectile(int ownerWho, int projType)
        {
            for (int p = 0; p < Main.maxProjectiles; p++)
            {
                Projectile proj = Main.projectile[p];
                if (proj != null && proj.active && proj.owner == ownerWho && proj.type == projType)
                    return true;
            }
            return false;
        }

        // v5.0.4 Universal 1-Slot Bodyguard Minion: keeps 1 authentic free-slot minion active for every non-Summoner companion!
        private static void MaintainUniversalBodyguardMinions(Player owner)
        {
            GuildWorldData data = GuildWorldData.Instance;
            if (data == null)
                return;

            List<GuildMember> members = CompanionBridge.GetAllActiveMembers(owner);
            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m == null || m.Body == null || !m.Body.active || m.Body.dead || m.Body.ghost)
                    continue;

                GuildClass cls = data.GetClass(m);
                if (cls == GuildClass.Summoner)
                    continue; // Full Summoners already manage their full minion army natively!

                Item staff = CompanionBridge.GetMinionStaff(m);
                if (staff == null || staff.IsAir || staff.shoot <= 0)
                    continue;

                try
                {
                    Player body = m.Body;
                    if (staff.buffType > 0)
                        body.AddBuff(staff.buffType, 3600, true);

                    float usedSlots = 0f;
                    bool hasThisType = false;
                    for (int p = 0; p < Main.maxProjectiles; p++)
                    {
                        Projectile proj = Main.projectile[p];
                        if (proj == null || !proj.active || proj.owner != body.whoAmI)
                            continue;
                        if (proj.minion && proj.minionSlots > 0f)
                            usedSlots += proj.minionSlots;
                        if (proj.type == staff.shoot)
                            hasThisType = true;
                    }

                    int cap = Math.Max(1, body.maxMinions);
                    if (!hasThisType && usedSlots + 0.5f <= cap)
                    {
                        int dmg = Math.Max(1, body.GetWeaponDamage(staff));
                        float kb = body.GetWeaponKnockback(staff, staff.knockBack);
                        int pIdx = Projectile.NewProjectile(
                            body.GetSource_ItemUse(staff),
                            body.Center + new Vector2(0f, -18f),
                            Vector2.Zero,
                            staff.shoot,
                            dmg,
                            kb,
                            body.whoAmI);
                        if (pIdx >= 0 && pIdx < Main.maxProjectiles && Main.projectile[pIdx] != null)
                        {
                            Main.projectile[pIdx].originalDamage = staff.damage;
                        }
                    }
                }
                catch { }
            }
        }

        public static void DismountGroundMountsForBoss(Player owner)
        {
            if (Main.dedServ || Main.netMode != 0 || owner == null || !owner.active)
                return;

            try
            {
                List<GuildMember> members = CompanionBridge.GetAllActiveMembers(owner);
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m == null || m.Body == null || !m.Body.active || m.Body.dead)
                        continue;

                    Player body = m.Body;
                    bool shouldForceDismount = false;

                    if (body.mount != null && body.mount.Active)
                    {
                        if (IsGroundMountType(body.mount.Type))
                        {
                            body.mount.Dismount(body);
                            shouldForceDismount = true;
                        }
                    }

                    if (m.IsTerramate)
                    {
                        if (!shouldForceDismount)
                        {
                            Item eqMount = CompanionBridge.GetMiscEquip(m, 3);
                            if (eqMount != null && !eqMount.IsAir && eqMount.mountType >= 0 && IsGroundMountType(eqMount.mountType))
                                shouldForceDismount = true;
                        }
                        if (shouldForceDismount)
                        {
                            CompanionBridge.SetTerramateMountOrder(m, 2);
                            BossDismountedTerramates.Add(m.TerramateWho);
                        }
                    }
                }
            }
            catch { }
        }

        private static void RestoreTerramateMountsAfterBoss(Player owner)
        {
            if (BossDismountedTerramates.Count == 0)
                return;

            try
            {
                List<GuildMember> members = CompanionBridge.GetAllActiveMembers(owner);
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m != null && m.IsTerramate && BossDismountedTerramates.Contains(m.TerramateWho))
                        CompanionBridge.SetTerramateMountOrder(m, 0);
                }
            }
            catch { }
            BossDismountedTerramates.Clear();
        }

        private static bool IsGroundMountType(int mountType)
        {
            if (mountType < 0 || Mount.mounts == null || mountType >= Mount.mounts.Length)
                return false;
            if (mountType == MountID.Slime || mountType == MountID.QueenSlime)
                return false;
            Mount.MountData data = Mount.mounts[mountType];
            if (data == null)
                return false;
            return data.flightTimeMax <= 0 && !data.usesHover;
        }

        // Unified allowlist protecting Real Player Kits from CompanionBridge bag offload (zero ping-pong!)
        public static bool ShouldKeepKitItem(GuildMember m, GuildClass cls, Item it, Dictionary<int, int> keptByType)
        {
            if (it == null || it.IsAir || it.stack <= 0)
                return false;

            // v5.0.5 Preserve borrowed Touhou NPC invitation item held by our Dedicated NPC Finder!
            if (m != null && GuildNpcRescueSystem.Instance != null && GuildNpcRescueSystem.Instance.IsHoldingTouhouInviteItem(m.SlotIndex, it.type))
                return true;

            GuildAIConfig cfg = GuildAIConfig.Instance;
            if (cfg != null && !cfg.EnableRealPlayerKits)
                return false;

            // 1. Safe combat / utility buff potions & food: 1 stack per unique buffType, up to 10 potions each
            if (GuildBuffService.IsSafeBuffPotionOrFood(it))
            {
                int bKey = KeyBuffOffset - it.buffType;
                int prev = GetQuota(keptByType, bKey);
                if (prev == 0 || prev + it.stack <= 10)
                {
                    AddQuota(keptByType, bKey, Math.Max(1, it.stack));
                    return true;
                }
                return false;
            }

            // 2. Utility staples
            if (it.type == ItemID.Torch || it.createTile == TileID.Torches)
                return KeepUpTo(keptByType, KeyTorch, it.stack, 99);

            if (it.type == ItemID.WoodPlatform || it.createTile == TileID.Platforms)
                return KeepUpTo(keptByType, KeyPlatform, it.stack, 99);

            if (it.type == ItemID.Rope || it.type == ItemID.SilkRope || it.type == ItemID.VineRope || it.type == ItemID.WebRope)
                return KeepUpTo(keptByType, KeyRope, it.stack, 99);

            if (IsPermanentRecallItem(it.type))
                return KeepSingle(keptByType, KeyRecallMirror);

            if (it.type == ItemID.RecallPotion)
                return KeepUpTo(keptByType, KeyRecallPotion, it.stack, 5);

            if (it.type == ItemID.Glowstick || it.type == ItemID.StickyGlowstick || it.type == ItemID.SpelunkerGlowstick)
                return KeepUpTo(keptByType, KeyGlowstick, it.stack, 30);

            if (it.type == ItemID.Bomb || it.type == ItemID.StickyBomb)
                return KeepUpTo(keptByType, KeyBomb, it.stack, 20);

            // 3. Hobby tools & architect building blocks
            if (it.fishingPole > 0)
                return KeepSingle(keptByType, KeyFishingPole);

            if (it.bait > 0)
                return KeepUpTo(keptByType, KeyBait, it.stack, 99);

            if (it.type == ItemID.BugNet || it.type == ItemID.GoldenBugNet || it.type == ItemID.FireproofBugNet)
                return KeepSingle(keptByType, KeyBugNet);

            if (it.type == ItemID.Wood || it.type == ItemID.StoneBlock)
            {
                MemberRecord rec = (m != null && GuildWorldData.Instance != null) ? GuildWorldData.Instance.GetOrCreate(m) : null;
                string hobby = rec != null ? (rec.HobbyId ?? "") : "";
                if (hobby == "architect" || hobby == "fortifier")
                    return KeepUpTo(keptByType, it.type, it.stack, 99);
            }

            // 4. Secondary backup weapon / basic tools
            if (it.pick > 0)
                return KeepSingle(keptByType, KeyPickaxe);
            if (it.axe > 0)
                return KeepSingle(keptByType, KeyAxe);
            if (it.hammer > 0)
                return KeepSingle(keptByType, KeyHammer);

            if (IsClassBackupWeapon(it, cls))
                return KeepSingle(keptByType, KeyBackupWeapon);

            return false;
        }

        private static bool IsPermanentRecallItem(int itemType)
        {
            return itemType == ItemID.MagicMirror ||
                   itemType == ItemID.IceMirror ||
                   itemType == ItemID.CellPhone ||
                   itemType == ItemID.Shellphone ||
                   itemType == ItemID.ShellphoneSpawn;
        }

        private static bool IsClassBackupWeapon(Item it, GuildClass cls)
        {
            if (it.damage <= 0 || it.useStyle == 0 || it.ammo > 0 || it.consumable ||
                it.accessory || it.vanity || it.pick > 0 || it.axe > 0 || it.hammer > 0 ||
                it.headSlot >= 0 || it.bodySlot >= 0 || it.legSlot >= 0)
            {
                return false;
            }

            if (CalamityProgressionDB.IsItemForClass(cls, it.type))
                return true;

            switch (cls)
            {
                case GuildClass.Melee:
                    return it.CountsAsClass(DamageClass.Melee) && !it.CountsAsClass(DamageClass.SummonMeleeSpeed);
                case GuildClass.Ranger:
                    return it.CountsAsClass(DamageClass.Ranged);
                case GuildClass.Mage:
                    return it.CountsAsClass(DamageClass.Magic);
                case GuildClass.Summoner:
                    return it.CountsAsClass(DamageClass.Summon) || it.CountsAsClass(DamageClass.SummonMeleeSpeed);
                case GuildClass.Rogue:
                    return it.CountsAsClass(DamageClass.Throwing);
                default:
                    return false;
            }
        }

        private static int GetQuota(Dictionary<int, int> map, int key)
        {
            if (map == null) return 0;
            return map.TryGetValue(key, out int v) ? v : 0;
        }

        private static void AddQuota(Dictionary<int, int> map, int key, int delta)
        {
            if (map == null) return;
            map[key] = GetQuota(map, key) + delta;
        }

        private static bool KeepSingle(Dictionary<int, int> map, int key)
        {
            if (GetQuota(map, key) > 0)
                return false;
            AddQuota(map, key, 1);
            return true;
        }

        private static bool KeepUpTo(Dictionary<int, int> map, int key, int stack, int cap)
        {
            int prev = GetQuota(map, key);
            if (prev == 0)
            {
                // Keep the first stack cleanly if within cap (or if first stack alone is the only one carrying it)
                if (stack <= cap)
                {
                    AddQuota(map, key, stack);
                    return true;
                }
                return false;
            }
            if (prev + stack <= cap)
            {
                AddQuota(map, key, stack);
                return true;
            }
            return false;
        }

        public static int RestockMemberKit(GuildMember m, GuildClass cls, TileEntity heart, TownShopSnapshot shops, GuildAIConfig cfg)
        {
            if (Main.dedServ || Main.netMode != 0 || m == null || m.Body == null || !m.Body.active || heart == null)
                return 0;
            if (cfg != null && !cfg.EnableRealPlayerKits)
                return 0;

            int actions = 0;
            try
            {
                Dictionary<int, int> counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                long availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                long reserveCopper = (cfg != null ? Math.Max(0, cfg.GoldReserveForKirito) : 25) * 10000L;
                long maxUpgradeCopper = (cfg != null ? Math.Max(1, cfg.MaxGoldPerNpcUpgrade) : 150) * 10000L;
                bool allowShop = (cfg == null || cfg.EnableNpcShopAutoBuy) && shops != null;

                // 1. Utility staples (free from Magic Storage with generous Kirito reserves)
                actions += RestockUtilityStaples(m, heart, counts);

                // 2. Best Food & Class Combat Potions (free from Magic Storage first, then selective NPC buys)
                actions += RestockFoodAndCombatPotions(m, cls, heart, counts, shops, allowShop, ref availCopper, reserveCopper, maxUpgradeCopper, cfg);

                // 3. Grappling Hook, Distinct Pet, Light Pet & Mount (miscEquips[0..4])
                actions += RestockMiscEquips(m, heart, counts, shops, allowShop, ref availCopper, reserveCopper, maxUpgradeCopper, cfg);
            }
            catch { }

            return actions;
        }

        private static int RestockUtilityStaples(GuildMember m, TileEntity heart, Dictionary<int, int> counts)
        {
            int added = 0;

            // Torches, Wood Platforms, Rope, Bombs: ONLY pull if storage has >= 150!
            added += TopUpFreeStaple(m, ItemID.Torch, 50, 20, 150, heart, counts);
            added += TopUpFreeStaple(m, ItemID.WoodPlatform, 50, 20, 150, heart, counts);
            added += TopUpFreeStaple(m, ItemID.Rope, 50, 20, 150, heart, counts);

            // Glowsticks (prefer Spelunker > Sticky > Normal)
            int haveGlow = CompanionBridge.CountMemberBagItem(m, ItemID.SpelunkerGlowstick) +
                           CompanionBridge.CountMemberBagItem(m, ItemID.StickyGlowstick) +
                           CompanionBridge.CountMemberBagItem(m, ItemID.Glowstick);
            if (haveGlow < 8)
            {
                int[] glows = new int[] { ItemID.SpelunkerGlowstick, ItemID.StickyGlowstick, ItemID.Glowstick };
                for (int i = 0; i < glows.Length; i++)
                {
                    if (TopUpFreeStaple(m, glows[i], 20, 8, 120, heart, counts) > 0)
                    {
                        added++;
                        break;
                    }
                }
            }

            // Bombs (prefer Sticky > Normal, only if >= 150 in storage)
            int haveBomb = CompanionBridge.CountMemberBagItem(m, ItemID.StickyBomb) +
                           CompanionBridge.CountMemberBagItem(m, ItemID.Bomb);
            if (haveBomb < 4)
            {
                if (TopUpFreeStaple(m, ItemID.StickyBomb, 10, 4, 150, heart, counts) > 0 ||
                    TopUpFreeStaple(m, ItemID.Bomb, 10, 4, 150, heart, counts) > 0)
                {
                    added++;
                }
            }

            // Recall item: Mirror/IceMirror if spare in storage (>= 2), else RecallPotion up to 5 (if >= 15 in storage)
            if (!MemberHasPermanentRecall(m))
            {
                bool gotMirror = false;
                int[] mirrors = new int[] { ItemID.IceMirror, ItemID.MagicMirror };
                for (int i = 0; i < mirrors.Length; i++)
                {
                    int mid = mirrors[i];
                    if (counts.TryGetValue(mid, out int avail) && avail >= 2)
                    {
                        Item w = MagicStorageBridge.WithdrawExact(heart, mid, 1);
                        if (w != null && !w.IsAir)
                        {
                            counts[mid] = Math.Max(0, avail - 1);
                            if (CompanionBridge.TryAddMemberBagItem(m, w))
                            {
                                added++;
                                gotMirror = true;
                                break;
                            }
                            MagicStorageBridge.DepositOrDrop(heart, w, m.Owner);
                        }
                    }
                }
                if (!gotMirror)
                    added += TopUpFreeStaple(m, ItemID.RecallPotion, 5, 2, 15, heart, counts);
            }

            // Hobby gear: Architect Wood / Angler Rod+Bait / Spare Bug Net
            MemberRecord rec = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(m) : null;
            string hobby = rec != null ? (rec.HobbyId ?? "") : "";
            if (hobby == "architect" || hobby == "fortifier")
            {
                added += TopUpFreeStaple(m, ItemID.Wood, 99, 40, 300, heart, counts);
            }

            if (hobby.IndexOf("angler", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Item curRod = CompanionBridge.GetFishingRod(m);
                if (curRod == null || curRod.IsAir)
                {
                    int bestRod = FindBestStorageItem(counts, 2, it => it.fishingPole > 0, it => it.fishingPole);
                    if (bestRod > 0)
                    {
                        Item w = MagicStorageBridge.WithdrawExact(heart, bestRod, 1);
                        if (w != null && !w.IsAir)
                        {
                            counts[bestRod] = Math.Max(0, counts[bestRod] - 1);
                            Item old = CompanionBridge.SetFishingRod(m, w);
                            MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                            added++;
                        }
                    }
                }

                if (CountMemberBait(m) < 15)
                {
                    int bestBait = FindBestStorageItem(counts, 50, it => it.bait > 0, it => it.bait);
                    if (bestBait > 0 && counts.TryGetValue(bestBait, out int bAvail) && bAvail >= 50)
                    {
                        int take = Math.Min(25, bAvail - 30);
                        Item w = MagicStorageBridge.WithdrawExact(heart, bestBait, take);
                        if (w != null && !w.IsAir)
                        {
                            counts[bestBait] = Math.Max(0, bAvail - w.stack);
                            if (CompanionBridge.TryAddMemberBagItem(m, w)) added++;
                            else MagicStorageBridge.DepositOrDrop(heart, w, m.Owner);
                        }
                    }
                }
            }

            // Spare Bug Net (if storage has >= 2)
            if (!MemberHasBugNet(m))
            {
                int[] nets = new int[] { ItemID.FireproofBugNet, ItemID.GoldenBugNet, ItemID.BugNet };
                for (int i = 0; i < nets.Length; i++)
                {
                    int nid = nets[i];
                    if (counts.TryGetValue(nid, out int nAvail) && nAvail >= 2)
                    {
                        Item w = MagicStorageBridge.WithdrawExact(heart, nid, 1);
                        if (w != null && !w.IsAir)
                        {
                            counts[nid] = Math.Max(0, nAvail - 1);
                            if (CompanionBridge.TryAddMemberBagItem(m, w)) { added++; break; }
                            MagicStorageBridge.DepositOrDrop(heart, w, m.Owner);
                        }
                    }
                }
            }

            return added;
        }

        private static int TopUpFreeStaple(GuildMember m, int itemType, int targetStack, int minThreshold, int storageMinRequired,
            TileEntity heart, Dictionary<int, int> counts)
        {
            if (itemType <= 0 || !counts.TryGetValue(itemType, out int avail) || avail < storageMinRequired)
                return 0;

            int have = CountMemberAllSlots(m, itemType);
            if (have >= minThreshold)
                return 0;

            int reserve = Math.Max(10, storageMinRequired - targetStack);
            int spare = avail - reserve;
            if (spare <= 0)
                return 0;

            int take = Math.Min(targetStack - have, spare);
            if (take <= 0)
                return 0;

            Item w = MagicStorageBridge.WithdrawExact(heart, itemType, take);
            if (w == null || w.IsAir)
                return 0;

            counts[itemType] = Math.Max(0, avail - w.stack);
            if (CompanionBridge.TryAddMemberBagItem(m, w))
                return 1;

            MagicStorageBridge.DepositOrDrop(heart, w, m.Owner);
            return 0;
        }

        private static int RestockFoodAndCombatPotions(
            GuildMember m, GuildClass cls, TileEntity heart, Dictionary<int, int> counts,
            TownShopSnapshot shops, bool allowShop, ref long availCopper, long reserveCopper, long maxUpgradeCopper, GuildAIConfig cfg)
        {
            int actions = 0;

            // 1. Best Food (target 5, free from Magic Storage leaving >= 5 for Kirito)
            int haveFood = CountMemberFood(m);
            if (haveFood < 5)
            {
                int bestFoodType = FindBestStorageItem(
                    counts,
                    6,
                    it => GuildBuffService.IsSafeBuffPotionOrFood(it) && GuildBuffService.IsFoodItem(it),
                    it => ScoreFoodItem(it));

                if (bestFoodType > 0 && counts.TryGetValue(bestFoodType, out int fAvail) && fAvail > 5)
                {
                    int take = Math.Min(5 - haveFood, fAvail - 5);
                    if (take > 0)
                    {
                        Item w = MagicStorageBridge.WithdrawExact(heart, bestFoodType, take);
                        if (w != null && !w.IsAir)
                        {
                            counts[bestFoodType] = Math.Max(0, fAvail - w.stack);
                            if (CompanionBridge.TryAddMemberBagItem(m, w))
                            {
                                haveFood += w.stack;
                                actions++;
                            }
                            else
                            {
                                MagicStorageBridge.DepositOrDrop(heart, w, m.Owner);
                            }
                        }
                    }
                }
            }

            // 2. Hardmode AlchemistNPCLite Combinations (when mod installed)
            bool hasAlch = ModLoader.HasMod("AlchemistNPCLite");
            bool hasComboCoverage = false;
            var shopCoreCandidates = new List<int>();

            if (hasAlch && Main.hardMode)
            {
                int univId = CalamityProgressionDB.ResolveItemType("AlchemistNPCLite:UniversalCombination");
                int battleId = CalamityProgressionDB.ResolveItemType("AlchemistNPCLite:BattleCombination");
                string clsComboKey = cls == GuildClass.Mage ? "AlchemistNPCLite:MageCombination"
                                   : cls == GuildClass.Ranger ? "AlchemistNPCLite:RangerCombination"
                                   : cls == GuildClass.Summoner ? "AlchemistNPCLite:SummonerCombination"
                                   : "AlchemistNPCLite:TankCombination";
                int clsComboId = CalamityProgressionDB.ResolveItemType(clsComboKey);
                int calComboId = CalamityProgressionDB.ResolveItemType("AlchemistNPCLite:CalamityCombination");

                if (univId > 0)
                {
                    actions += TryPullPotionFree(m, univId, 3, 2, heart, counts);
                    if (CompanionBridge.CountMemberBagItem(m, univId) > 0)
                        hasComboCoverage = true;
                    else
                        shopCoreCandidates.Add(univId);
                }
                if (!hasComboCoverage)
                {
                    if (battleId > 0)
                    {
                        actions += TryPullPotionFree(m, battleId, 3, 2, heart, counts);
                        if (CompanionBridge.CountMemberBagItem(m, battleId) > 0)
                            hasComboCoverage = true;
                        else
                            shopCoreCandidates.Add(battleId);
                    }
                    if (clsComboId > 0)
                    {
                        actions += TryPullPotionFree(m, clsComboId, 3, 2, heart, counts);
                        if (CompanionBridge.CountMemberBagItem(m, clsComboId) == 0)
                            shopCoreCandidates.Add(clsComboId);
                    }
                }
                if (calComboId > 0)
                {
                    actions += TryPullPotionFree(m, calComboId, 3, 2, heart, counts);
                    if (CompanionBridge.CountMemberBagItem(m, calComboId) == 0)
                        shopCoreCandidates.Add(calComboId);
                }
            }

            // 3. Core + Class Combat Potions (target 5 each free from Magic Storage)
            var corePotions = new List<int>
            {
                ItemID.IronskinPotion,
                ItemID.RegenerationPotion,
                ItemID.SwiftnessPotion
            };

            switch (cls)
            {
                case GuildClass.Mage:
                    corePotions.Add(ItemID.MagicPowerPotion);
                    corePotions.Add(ItemID.ManaRegenerationPotion);
                    break;
                case GuildClass.Ranger:
                    corePotions.Add(ItemID.ArcheryPotion);
                    corePotions.Add(ItemID.AmmoReservationPotion);
                    break;
                case GuildClass.Rogue:
                    AddIfValid(corePotions, CalamityProgressionDB.ResolveItemType("CalamityMod:ShadowPotion"));
                    break;
                case GuildClass.Summoner:
                    corePotions.Add(ItemID.SummoningPotion);
                    AddIfValid(corePotions, CalamityProgressionDB.ResolveItemType("AlchemistNPCLite:BewitchingPotion"));
                    break;
                case GuildClass.Melee:
                    corePotions.Add(ItemID.TitanPotion);
                    break;
            }

            // Bonus free-only combat potions & flasks from Magic Storage
            var bonusFreePotions = new List<int>
            {
                ItemID.EndurancePotion,
                ItemID.LifeforcePotion,
                ItemID.WrathPotion,
                ItemID.RagePotion,
                ItemID.HeartreachPotion,
                ItemID.ThornsPotion,
                ItemID.InfernoPotion
            };
            AddIfValid(bonusFreePotions, CalamityProgressionDB.ResolveItemType("CalamityMod:YharimsStimulants"));
            AddIfValid(bonusFreePotions, CalamityProgressionDB.ResolveItemType("CalamityMod:TriumphPotion"));
            AddIfValid(bonusFreePotions, CalamityProgressionDB.ResolveItemType("CalamityMod:TeslaPotion"));
            AddIfValid(bonusFreePotions, CalamityProgressionDB.ResolveItemType("CalamityMod:SoaringPotion"));
            AddIfValid(bonusFreePotions, CalamityProgressionDB.ResolveItemType("CalamityMod:CadancePotion"));

            if (cls == GuildClass.Melee || cls == GuildClass.Rogue || cls == GuildClass.Summoner)
            {
                int[] flasks = new int[] { ItemID.FlaskofIchor, ItemID.FlaskofVenom, ItemID.FlaskofCursedFlames, ItemID.FlaskofFire, ItemID.FlaskofPoison };
                for (int i = 0; i < flasks.Length; i++)
                {
                    if (TryPullPotionFree(m, flasks[i], 3, 3, heart, counts) > 0)
                    {
                        actions++;
                        break;
                    }
                }
            }

            for (int i = 0; i < corePotions.Count; i++)
            {
                int pid = corePotions[i];
                actions += TryPullPotionFree(m, pid, 5, 5, heart, counts);
                if (!hasComboCoverage && CompanionBridge.CountMemberBagItem(m, pid) < 2)
                    shopCoreCandidates.Add(pid);
            }

            for (int i = 0; i < bonusFreePotions.Count; i++)
                actions += TryPullPotionFree(m, bonusFreePotions[i], 5, 5, heart, counts);

            // 4. Selective NPC Shop Auto-Buy (up to 3 missing core combat potions when > 5g above Kirito's reserve!)
            long minAfterBuy = reserveCopper + 50000L; // 5 Gold buffer above reserve
            if (allowShop && availCopper > minAfterBuy)
            {
                int shopBuys = 0;
                for (int i = 0; i < shopCoreCandidates.Count && shopBuys < 3; i++)
                {
                    int pid = shopCoreCandidates[i];
                    if (CompanionBridge.CountMemberBagItem(m, pid) >= 2)
                        continue;
                    if (!shops.CheapestByItem.TryGetValue(pid, out ShopOffer offer) || offer.CopperPrice <= 0L)
                        continue;

                    int buyQty = (Main.hardMode && hasAlch && offer.CopperPrice >= 50000L) ? 2 : 3;
                    long totalCost = offer.CopperPrice * buyQty;
                    if (totalCost > maxUpgradeCopper || availCopper - totalCost < minAfterBuy)
                        continue;

                    if (MagicStorageBridge.TrySpendUnfavoritedCoins(heart, totalCost, reserveCopper, m.Owner))
                    {
                        availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                        Item bought = new Item();
                        bought.SetDefaults(pid);
                        bought.stack = buyQty;
                        if (!bought.IsAir && CompanionBridge.TryAddMemberBagItem(m, bought))
                        {
                            shopBuys++;
                            actions++;
                            if (cfg == null || cfg.ShowGuildChatUpdates)
                            {
                                Main.NewText("[Guild] " + m.Name + " stocked " + buyQty + "x " + bought.Name + " from " + offer.NpcName + " (" + ReforgeManager.FormatCopper(totalCost) + ").", KitChatColor);
                            }
                        }
                        else
                        {
                            MagicStorageBridge.DepositOrDrop(heart, bought, m.Owner);
                        }
                    }
                }
            }

            return actions;
        }

        private static int TryPullPotionFree(GuildMember m, int itemType, int targetStack, int kiritoReserve, TileEntity heart, Dictionary<int, int> counts)
        {
            if (itemType <= 0 || !counts.TryGetValue(itemType, out int avail) || avail <= kiritoReserve)
                return 0;

            int have = CompanionBridge.CountMemberBagItem(m, itemType);
            if (have >= targetStack)
                return 0;

            int take = Math.Min(targetStack - have, avail - kiritoReserve);
            if (take <= 0)
                return 0;

            Item w = MagicStorageBridge.WithdrawExact(heart, itemType, take);
            if (w == null || w.IsAir)
                return 0;

            counts[itemType] = Math.Max(0, avail - w.stack);
            if (CompanionBridge.TryAddMemberBagItem(m, w))
                return 1;

            MagicStorageBridge.DepositOrDrop(heart, w, m.Owner);
            return 0;
        }

        private static int RestockMiscEquips(
            GuildMember m, TileEntity heart, Dictionary<int, int> counts,
            TownShopSnapshot shops, bool allowShop, ref long availCopper, long reserveCopper, long maxUpgradeCopper, GuildAIConfig cfg)
        {
            int changes = 0;

            // A. Grappling Hook (miscEquips[4])
            changes += TryUpgradeHook(m, heart, counts, shops, allowShop, ref availCopper, reserveCopper, maxUpgradeCopper, cfg);

            // B. Distinct Vanity Pet (miscEquips[0])
            changes += TryEquipDistinctPet(m, heart, counts, shops, allowShop, ref availCopper, reserveCopper, maxUpgradeCopper, cfg);

            // C. Light Pet (miscEquips[1])
            changes += TryUpgradeLightPet(m, heart, counts, shops, allowShop, ref availCopper, reserveCopper, maxUpgradeCopper, cfg);

            // D. Mount (miscEquips[3])
            changes += TryUpgradeMount(m, heart, counts, shops, allowShop, ref availCopper, reserveCopper, maxUpgradeCopper, cfg);

            return changes;
        }

        private static int TryUpgradeHook(
            GuildMember m, TileEntity heart, Dictionary<int, int> counts,
            TownShopSnapshot shops, bool allowShop, ref long availCopper, long reserveCopper, long maxUpgradeCopper, GuildAIConfig cfg)
        {
            Item cur = CompanionBridge.GetMiscEquip(m, 4);
            int curScore = ScoreHook(cur);
            bool ownerHasHook = OwnerHasMiscEquip(m.Owner, 4);

            int bestType = 0;
            int bestScore = curScore;

            foreach (var kv in counts)
            {
                if (kv.Value <= 0 || !ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || sample.IsAir)
                    continue;
                if (!IsGrapplingHook(sample))
                    continue;
                if (!ownerHasHook && kv.Value < 2)
                    continue;

                int sc = ScoreHook(sample);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestType = kv.Key;
                }
            }

            if (bestType > 0)
            {
                Item taken = MagicStorageBridge.WithdrawExact(heart, bestType, 1);
                if (taken != null && !taken.IsAir)
                {
                    counts[bestType] = Math.Max(0, counts[bestType] - 1);
                    Item old = CompanionBridge.SetMiscEquip(m, 4, taken);
                    MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] " + m.Name + " equipped grappling hook: " + taken.Name + "!", KitChatColor);
                    return 1;
                }
            }

            // 1. Dynamic recipe craft from Magic Storage when member has NO hook yet (Gem Hooks, Ivy Whip, Grappling Hook!)
            if (curScore == 0)
            {
                Item crafted = TryCraftMiscFromStorage(heart, counts, m.Owner, IsGrapplingHook, ScoreHook, null);
                if (crafted != null && !crafted.IsAir)
                {
                    Item old = CompanionBridge.SetMiscEquip(m, 4, crafted);
                    MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] " + m.Name + " crafted grappling hook: " + crafted.Name + "!", KitChatColor);
                    return 1;
                }
            }

            // 2. Scan ALL alive Town NPC shops when member has no hook at all (only +2g buffer above Kirito's reserve!)
            long hookBuffer = reserveCopper + 20000L;
            long hookCap = Math.Min(maxUpgradeCopper, 150000L);
            if (curScore == 0 && allowShop && availCopper > hookBuffer)
            {
                ShopOffer bestOffer = null;
                int bestShopScore = 0;
                foreach (var kv in shops.CheapestByItem)
                {
                    ShopOffer off = kv.Value;
                    if (off == null || off.CopperPrice <= 0L || off.CopperPrice > hookCap || availCopper - off.CopperPrice < hookBuffer)
                        continue;
                    if (!ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || !IsGrapplingHook(sample))
                        continue;
                    int sc = ScoreHook(sample);
                    if (bestOffer == null || sc > bestShopScore || (sc == bestShopScore && off.CopperPrice < bestOffer.CopperPrice))
                    {
                        bestOffer = off;
                        bestShopScore = sc;
                    }
                }
                if (bestOffer != null && MagicStorageBridge.TrySpendUnfavoritedCoins(heart, bestOffer.CopperPrice, reserveCopper, m.Owner))
                {
                    availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                    Item bought = new Item();
                    bought.SetDefaults(bestOffer.ItemType);
                    if (!bought.IsAir)
                    {
                        Item old = CompanionBridge.SetMiscEquip(m, 4, bought);
                        MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " bought " + bought.Name + " from " + bestOffer.NpcName + " (" + ReforgeManager.FormatCopper(bestOffer.CopperPrice) + ")!", KitChatColor);
                        return 1;
                    }
                }
            }

            return 0;
        }

        private static int TryEquipDistinctPet(
            GuildMember m, TileEntity heart, Dictionary<int, int> counts,
            TownShopSnapshot shops, bool allowShop, ref long availCopper, long reserveCopper, long maxUpgradeCopper, GuildAIConfig cfg)
        {
            Item cur = CompanionBridge.GetMiscEquip(m, 0);
            if (cur != null && !cur.IsAir && IsVanityPet(cur))
                return 0; // Already has a personal pet

            // Gather pets currently used by Kirito and other teammates (prefer distinct first, fall back to spares if needed!)
            var usedPets = new HashSet<int>();
            if (m.Owner != null && m.Owner.miscEquips != null && m.Owner.miscEquips.Length > 0 &&
                m.Owner.miscEquips[0] != null && !m.Owner.miscEquips[0].IsAir)
            {
                usedPets.Add(m.Owner.miscEquips[0].type);
            }

            List<GuildMember> all = CompanionBridge.GetAllActiveMembers(m.Owner);
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].StableId == m.StableId)
                    continue;
                Item otherPet = CompanionBridge.GetMiscEquip(all[i], 0);
                if (otherPet != null && !otherPet.IsAir)
                    usedPets.Add(otherPet.type);
            }

            bool ownerHasPet = OwnerHasMiscEquip(m.Owner, 0);

            // Pass 0: Prefer distinct pet not worn by anyone; Pass 1: Allow spare duplicate so NOBODY is left petless!
            for (int pass = 0; pass < 2; pass++)
            {
                bool requireUnique = (pass == 0);

                // A. Magic Storage pull
                int bestType = 0;
                int bestScore = -1;
                foreach (var kv in counts)
                {
                    if (kv.Value <= 0)
                        continue;
                    if (requireUnique && usedPets.Contains(kv.Key))
                        continue;
                    if (!ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || sample.IsAir)
                        continue;
                    if (!IsVanityPet(sample))
                        continue;
                    if (!ownerHasPet && kv.Value < 2)
                        continue;

                    int sc = ScoreVanityPet(sample);
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestType = kv.Key;
                    }
                }

                if (bestType > 0)
                {
                    Item taken = MagicStorageBridge.WithdrawExact(heart, bestType, 1);
                    if (taken != null && !taken.IsAir)
                    {
                        counts[bestType] = Math.Max(0, counts[bestType] - 1);
                        Item old = CompanionBridge.SetMiscEquip(m, 0, taken);
                        MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " adopted a pet companion: " + taken.Name + "!", KitChatColor);
                        return 1;
                    }
                }

                // B. Dynamic recipe craft from Magic Storage materials (0 gold!)
                Item crafted = TryCraftMiscFromStorage(heart, counts, m.Owner, IsVanityPet, ScoreVanityPet, requireUnique ? usedPets : null);
                if (crafted != null && !crafted.IsAir)
                {
                    Item old = CompanionBridge.SetMiscEquip(m, 0, crafted);
                    MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] " + m.Name + " crafted pet companion: " + crafted.Name + "!", KitChatColor);
                    return 1;
                }

                // C. Buy cheapest affordable pet from ANY alive Town NPC (+2g buffer above reserve, <=20g cap!)
                long petBuffer = reserveCopper + 20000L;
                long petCap = Math.Min(maxUpgradeCopper, 200000L);
                if (allowShop && availCopper > petBuffer)
                {
                    ShopOffer bestOffer = null;
                    foreach (var kv in shops.CheapestByItem)
                    {
                        if (requireUnique && usedPets.Contains(kv.Key))
                            continue;
                        ShopOffer off = kv.Value;
                        if (off == null || off.CopperPrice <= 0L || off.CopperPrice > petCap || availCopper - off.CopperPrice < petBuffer)
                            continue;
                        if (!ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || !IsVanityPet(sample))
                            continue;
                        if (bestOffer == null || off.CopperPrice < bestOffer.CopperPrice)
                            bestOffer = off;
                    }

                    if (bestOffer != null && MagicStorageBridge.TrySpendUnfavoritedCoins(heart, bestOffer.CopperPrice, reserveCopper, m.Owner))
                    {
                        availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                        Item bought = new Item();
                        bought.SetDefaults(bestOffer.ItemType);
                        if (!bought.IsAir)
                        {
                            Item old = CompanionBridge.SetMiscEquip(m, 0, bought);
                            MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                            if (cfg == null || cfg.ShowGuildChatUpdates)
                                Main.NewText("[Guild] " + m.Name + " adopted " + bought.Name + " from " + bestOffer.NpcName + " (" + ReforgeManager.FormatCopper(bestOffer.CopperPrice) + ")!", KitChatColor);
                            return 1;
                        }
                    }
                }
            }

            return 0;
        }

        private static int TryUpgradeLightPet(
            GuildMember m, TileEntity heart, Dictionary<int, int> counts,
            TownShopSnapshot shops, bool allowShop, ref long availCopper, long reserveCopper, long maxUpgradeCopper, GuildAIConfig cfg)
        {
            Item cur = CompanionBridge.GetMiscEquip(m, 1);
            int curScore = ScoreLightPet(cur);
            int ownerScore = (m.Owner != null && m.Owner.miscEquips != null && m.Owner.miscEquips.Length > 1)
                ? ScoreLightPet(m.Owner.miscEquips[1]) : 0;

            int bestType = 0;
            int bestScore = curScore;

            foreach (var kv in counts)
            {
                if (kv.Value <= 0 || !ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || sample.IsAir)
                    continue;
                if (!IsLightPet(sample))
                    continue;

                int sc = ScoreLightPet(sample);
                // Kirito-first courtesy: if candidate beats Kirito's light pet, require >= 2 in storage
                if (sc > ownerScore && kv.Value < 2)
                    continue;

                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestType = kv.Key;
                }
            }

            if (bestType > 0)
            {
                Item taken = MagicStorageBridge.WithdrawExact(heart, bestType, 1);
                if (taken != null && !taken.IsAir)
                {
                    counts[bestType] = Math.Max(0, counts[bestType] - 1);
                    Item old = CompanionBridge.SetMiscEquip(m, 1, taken);
                    MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] " + m.Name + " equipped light pet: " + taken.Name + "!", KitChatColor);
                    return 1;
                }
            }

            // Dynamic recipe craft from Magic Storage (e.g. Calamity Wulfrum / Vanilla Fairy Bell / modded light pets!)
            if (curScore == 0)
            {
                Item crafted = TryCraftMiscFromStorage(heart, counts, m.Owner, IsLightPet, ScoreLightPet, null);
                if (crafted != null && !crafted.IsAir)
                {
                    Item old = CompanionBridge.SetMiscEquip(m, 1, crafted);
                    MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] " + m.Name + " crafted light pet: " + crafted.Name + "!", KitChatColor);
                    return 1;
                }
            }

            // Scan ALL alive Town NPC shops for any affordable Light Pet (+2g buffer above reserve, <=20g cap!)
            long lightBuffer = reserveCopper + 20000L;
            long lightCap = Math.Min(maxUpgradeCopper, 200000L);
            if (curScore == 0 && allowShop && availCopper > lightBuffer)
            {
                ShopOffer bestOffer = null;
                int bestShopScore = 0;
                foreach (var kv in shops.CheapestByItem)
                {
                    ShopOffer off = kv.Value;
                    if (off == null || off.CopperPrice <= 0L || off.CopperPrice > lightCap || availCopper - off.CopperPrice < lightBuffer)
                        continue;
                    if (!ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || !IsLightPet(sample))
                        continue;
                    int sc = ScoreLightPet(sample);
                    if (bestOffer == null || sc > bestShopScore || (sc == bestShopScore && off.CopperPrice < bestOffer.CopperPrice))
                    {
                        bestOffer = off;
                        bestShopScore = sc;
                    }
                }
                if (bestOffer != null && MagicStorageBridge.TrySpendUnfavoritedCoins(heart, bestOffer.CopperPrice, reserveCopper, m.Owner))
                {
                    availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                    Item bought = new Item();
                    bought.SetDefaults(bestOffer.ItemType);
                    if (!bought.IsAir)
                    {
                        Item old = CompanionBridge.SetMiscEquip(m, 1, bought);
                        MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " bought " + bought.Name + " from " + bestOffer.NpcName + " (" + ReforgeManager.FormatCopper(bestOffer.CopperPrice) + ")!", KitChatColor);
                        return 1;
                    }
                }
            }

            return 0;
        }

        private static int TryUpgradeMount(
            GuildMember m, TileEntity heart, Dictionary<int, int> counts,
            TownShopSnapshot shops, bool allowShop, ref long availCopper, long reserveCopper, long maxUpgradeCopper, GuildAIConfig cfg)
        {
            Item cur = CompanionBridge.GetMiscEquip(m, 3);
            int curScore = ScoreMount(cur);
            int ownerScore = (m.Owner != null && m.Owner.miscEquips != null && m.Owner.miscEquips.Length > 3)
                ? ScoreMount(m.Owner.miscEquips[3]) : 0;

            int bestType = 0;
            int bestScore = curScore;

            foreach (var kv in counts)
            {
                if (kv.Value <= 0 || !ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || sample.IsAir)
                    continue;
                if (!IsEquippableMount(sample))
                    continue;

                int sc = ScoreMount(sample);
                if (sc > ownerScore && kv.Value < 2)
                    continue;

                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestType = kv.Key;
                }
            }

            if (bestType > 0)
            {
                Item taken = MagicStorageBridge.WithdrawExact(heart, bestType, 1);
                if (taken != null && !taken.IsAir)
                {
                    counts[bestType] = Math.Max(0, counts[bestType] - 1);
                    Item old = CompanionBridge.SetMiscEquip(m, 3, taken);
                    MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] " + m.Name + " equipped mount: " + taken.Name + "!", KitChatColor);
                    return 1;
                }
            }

            // Dynamic recipe craft from Magic Storage if member has no mount yet
            if (curScore == 0)
            {
                Item crafted = TryCraftMiscFromStorage(heart, counts, m.Owner, IsEquippableMount, ScoreMount, null);
                if (crafted != null && !crafted.IsAir)
                {
                    Item old = CompanionBridge.SetMiscEquip(m, 3, crafted);
                    MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                    if (cfg == null || cfg.ShowGuildChatUpdates)
                        Main.NewText("[Guild] " + m.Name + " crafted mount: " + crafted.Name + "!", KitChatColor);
                    return 1;
                }
            }

            // Scan ALL alive Town NPC shops for an affordable mount when member has NONE (+2g buffer, <=20g cap!)
            long mountBuffer = reserveCopper + 20000L;
            long mountCap = Math.Min(maxUpgradeCopper, 200000L);
            if (curScore == 0 && allowShop && availCopper > mountBuffer)
            {
                ShopOffer bestOffer = null;
                int bestShopScore = 0;
                foreach (var kv in shops.CheapestByItem)
                {
                    ShopOffer off = kv.Value;
                    if (off == null || off.CopperPrice <= 0L || off.CopperPrice > mountCap || availCopper - off.CopperPrice < mountBuffer)
                        continue;
                    if (!ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || !IsEquippableMount(sample))
                        continue;
                    int sc = ScoreMount(sample);
                    if (bestOffer == null || sc > bestShopScore || (sc == bestShopScore && off.CopperPrice < bestOffer.CopperPrice))
                    {
                        bestOffer = off;
                        bestShopScore = sc;
                    }
                }
                if (bestOffer != null && MagicStorageBridge.TrySpendUnfavoritedCoins(heart, bestOffer.CopperPrice, reserveCopper, m.Owner))
                {
                    availCopper = MagicStorageBridge.GetTotalUnfavoritedCopper(heart);
                    Item bought = new Item();
                    bought.SetDefaults(bestOffer.ItemType);
                    if (!bought.IsAir)
                    {
                        Item old = CompanionBridge.SetMiscEquip(m, 3, bought);
                        MagicStorageBridge.DepositOrDrop(heart, old, m.Owner);
                        if (cfg == null || cfg.ShowGuildChatUpdates)
                            Main.NewText("[Guild] " + m.Name + " bought " + bought.Name + " from " + bestOffer.NpcName + " (" + ReforgeManager.FormatCopper(bestOffer.CopperPrice) + ")!", KitChatColor);
                        return 1;
                    }
                }
            }

            return 0;
        }

        private static int ScoreVanityPet(Item sample)
        {
            if (sample == null || sample.IsAir)
                return 0;
            return Math.Max(1, sample.rare + 2) * 10 + (sample.value / 10000);
        }

        /// <summary>
        /// Dynamically scans live Main.recipe[] (Vanilla + Calamity + all installed mods) to craft a missing
        /// Grappling Hook, Pet, Light Pet, or Mount straight from spare Magic Storage materials (0 gold!).
        /// Never consumes equippable gear, boss bags, permanent upgrades, or last remaining material reserves.
        /// </summary>
        private static Item TryCraftMiscFromStorage(
            TileEntity heart, Dictionary<int, int> counts, Player owner,
            Func<Item, bool> predicate, Func<Item, int> scorer, HashSet<int> excludedResultTypes)
        {
            if (heart == null || counts == null || Main.recipe == null)
                return null;

            try
            {
                Recipe bestRecipe = null;
                int bestScore = int.MinValue;

                for (int r = 0; r < Recipe.numRecipes && r < Main.recipe.Length; r++)
                {
                    Recipe rec = Main.recipe[r];
                    if (rec == null || rec.Disabled || rec.createItem == null || rec.createItem.IsAir || rec.createItem.stack != 1)
                        continue;
                    if (rec.requiredItem == null || rec.requiredItem.Count == 0)
                        continue;
                    if (excludedResultTypes != null && excludedResultTypes.Contains(rec.createItem.type))
                        continue;
                    if (!predicate(rec.createItem))
                        continue;

                    // Verify every required ingredient is available in Magic Storage with healthy reserve left over
                    bool canCraft = true;
                    for (int k = 0; k < rec.requiredItem.Count; k++)
                    {
                        Item ing = rec.requiredItem[k];
                        if (ing == null || ing.IsAir || ing.type <= 0 || ing.stack <= 0)
                            continue;
                        // Never consume non-stackable gear/equips/rare uniques to craft a vanity/misc item
                        if (ing.maxStack == 1 && (ing.accessory || ing.damage > 0 || ing.defense > 0 || ing.pick > 0))
                        {
                            canCraft = false;
                            break;
                        }
                        if (!counts.TryGetValue(ing.type, out int avail))
                        {
                            canCraft = false;
                            break;
                        }
                        int reserve = ing.maxStack > 1 ? Math.Min(10, Math.Max(3, ing.stack)) : 1;
                        if (avail < ing.stack + reserve)
                        {
                            canCraft = false;
                            break;
                        }
                    }

                    if (!canCraft)
                        continue;

                    int sc = scorer(rec.createItem);
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestRecipe = rec;
                    }
                }

                if (bestRecipe == null)
                    return null;

                // Withdraw exact ingredients with atomic rollback if any single withdrawal fails
                var withdrawn = new List<Item>(bestRecipe.requiredItem.Count);
                for (int k = 0; k < bestRecipe.requiredItem.Count; k++)
                {
                    Item ing = bestRecipe.requiredItem[k];
                    if (ing == null || ing.IsAir || ing.type <= 0 || ing.stack <= 0)
                        continue;
                    Item w = MagicStorageBridge.WithdrawExact(heart, ing.type, ing.stack, preferUnprefixed: true);
                    if (w == null || w.IsAir || w.stack < ing.stack)
                    {
                        if (w != null && !w.IsAir)
                            MagicStorageBridge.DepositOrDrop(heart, w, owner);
                        for (int u = 0; u < withdrawn.Count; u++)
                            MagicStorageBridge.DepositOrDrop(heart, withdrawn[u], owner);
                        return null;
                    }
                    withdrawn.Add(w);
                }

                for (int u = 0; u < withdrawn.Count; u++)
                {
                    int t = withdrawn[u].type;
                    if (counts.TryGetValue(t, out int prev))
                        counts[t] = Math.Max(0, prev - withdrawn[u].stack);
                }

                Item created = new Item();
                created.SetDefaults(bestRecipe.createItem.type);
                created.stack = 1;
                return created.IsAir ? null : created;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsGrapplingHook(Item it)
        {
            return it != null && !it.IsAir && it.shoot > 0 && it.shoot < Main.projHook.Length && Main.projHook[it.shoot];
        }

        private static bool IsVanityPet(Item it)
        {
            return it != null && !it.IsAir && it.shoot > 0 && it.buffType > 0 &&
                   it.buffType < Main.vanityPet.Length && Main.vanityPet[it.buffType];
        }

        private static bool IsLightPet(Item it)
        {
            return it != null && !it.IsAir && it.shoot > 0 && it.buffType > 0 &&
                   it.buffType < Main.lightPet.Length && Main.lightPet[it.buffType];
        }

        private static bool IsEquippableMount(Item it)
        {
            if (it == null || it.IsAir || it.mountType < 0 || Mount.mounts == null || it.mountType >= Mount.mounts.Length)
                return false;
            if (it.mountType < MountID.Sets.Cart.Length && MountID.Sets.Cart[it.mountType])
                return false;
            return true;
        }

        private static int ScoreHook(Item it)
        {
            if (!IsGrapplingHook(it))
                return 0;
            if (it.type == ItemID.LunarHook) return 100;
            if (it.type == ItemID.QueenSlimeHook) return 95;
            if (it.type == ItemID.AntiGravityHook || it.type == ItemID.StaticHook) return 85;
            if (it.type == ItemID.SpookyHook || it.type == ItemID.ChristmasHook || it.type == ItemID.BatHook || it.type == ItemID.ThornHook) return 80;
            if (it.type == ItemID.DualHook || it.type == ItemID.TendonHook || it.type == ItemID.WormHook || it.type == ItemID.IlluminantHook) return 68;
            if (it.type == ItemID.IvyWhip || it.type == ItemID.WebSlinger || it.type == ItemID.DiamondHook || it.type == ItemID.RubyHook) return 52;
            if (it.type == ItemID.EmeraldHook || it.type == ItemID.SapphireHook || it.type == ItemID.TopazHook || it.type == ItemID.AmethystHook || it.type == ItemID.AmberHook || it.type == ItemID.SlimeHook) return 42;
            if (it.type == ItemID.GrapplingHook) return 28;
            if (it.type == ItemID.SquirrelHook) return 22;
            return 35 + Math.Max(0, it.rare) * 8 + Math.Min(15, it.value / 50000);
        }

        private static int ScoreLightPet(Item it)
        {
            if (!IsLightPet(it))
                return 0;
            if (it.type == ItemID.SuspiciousLookingTentacle) return 100;
            if (it.type == ItemID.FairyQueenPetItem) return 96;
            if (it.type == ItemID.PumpkingPetItem || it.type == ItemID.GolemPetItem) return 88;
            if (it.type == ItemID.WispinaBottle) return 82;
            if (it.type == ItemID.DD2PetGhost) return 75;
            if (it.type == ItemID.FairyBell) return 62;
            if (it.type == ItemID.MagicLantern) return 46;
            if (it.type == ItemID.CrimsonHeart || it.type == ItemID.ShadowOrb) return 35;
            return 45 + Math.Max(0, it.rare) * 6;
        }

        private static int ScoreMount(Item it)
        {
            if (!IsEquippableMount(it))
                return 0;

            int brimroseId = CalamityProgressionDB.ResolveItemType("CalamityMod:Brimrose");
            if (brimroseId > 0 && it.type == brimroseId) return 98;
            if (it.type == ItemID.WitchBroom) return 96;
            if (it.type == ItemID.CosmicCarKey) return 94;
            if (it.type == ItemID.ShrimpyTruffle) return 92;
            if (it.type == ItemID.DarkMageBookMountItem) return 82;
            if (it.type == ItemID.HoneyedGoggles) return 72;
            if (it.type == ItemID.QueenSlimeMountSaddle) return 64;
            if (it.type == ItemID.SlimySaddle) return 54;

            Mount.MountData data = Mount.mounts[it.mountType];
            if (data != null)
            {
                if (data.usesHover)
                    return 86 + Math.Min(12, Math.Max(0, it.rare));
                if (data.flightTimeMax >= 180)
                    return 82 + Math.Min(12, Math.Max(0, it.rare));
                if (data.flightTimeMax > 0)
                    return 68 + Math.Min(12, Math.Max(0, it.rare));
            }

            if (it.type == ItemID.BlessedApple || it.type == ItemID.AncientHorn) return 44;
            if (it.type == ItemID.MajesticHorseSaddle || it.type == ItemID.PaintedHorseSaddle || it.type == ItemID.DarkHorseSaddle) return 38;
            if (it.type == ItemID.FuzzyCarrot || it.type == ItemID.HardySaddle || it.type == ItemID.PogoStick) return 30;
            return 28 + Math.Max(0, it.rare) * 3;
        }

        private static int ScoreFoodItem(Item it)
        {
            int tier = 1;
            if (it.buffType == BuffID.WellFed3) tier = 3;
            else if (it.buffType == BuffID.WellFed2) tier = 2;
            return tier * 1000000 + Math.Min(it.buffTime, 999999);
        }

        private static int FindBestStorageItem(Dictionary<int, int> counts, int minStock, Func<Item, bool> predicate, Func<Item, int> scorer)
        {
            int bestType = 0;
            int bestScore = int.MinValue;

            foreach (var kv in counts)
            {
                if (kv.Value < minStock)
                    continue;
                if (!ContentSamples.ItemsByType.TryGetValue(kv.Key, out Item sample) || sample == null || sample.IsAir)
                    continue;
                if (!predicate(sample))
                    continue;

                int sc = scorer(sample);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestType = kv.Key;
                }
            }
            return bestType;
        }

        private static bool OwnerHasMiscEquip(Player owner, int slot)
        {
            return owner != null && owner.miscEquips != null && slot >= 0 && slot < owner.miscEquips.Length &&
                   owner.miscEquips[slot] != null && !owner.miscEquips[slot].IsAir;
        }

        private static int CountMemberAllSlots(GuildMember m, int itemType)
        {
            int total = CompanionBridge.CountMemberBagItem(m, itemType);
            if (m.IsTerramate && m.Body != null)
            {
                for (int i = 0; i < 10 && i < m.Body.inventory.Length; i++)
                {
                    Item it = m.Body.inventory[i];
                    if (it != null && !it.IsAir && it.type == itemType)
                        total += it.stack;
                }
            }
            return total;
        }

        private static bool MemberHasPermanentRecall(GuildMember m)
        {
            Item[] bag = CompanionBridge.GetMemberBagArray(m, out int s, out int e);
            if (bag != null)
            {
                int scanStart = m.IsTerramate ? 0 : s;
                for (int i = scanStart; i < e && i < bag.Length; i++)
                {
                    if (bag[i] != null && !bag[i].IsAir && IsPermanentRecallItem(bag[i].type))
                        return true;
                }
            }
            return false;
        }

        private static bool MemberHasBugNet(GuildMember m)
        {
            Item[] bag = CompanionBridge.GetMemberBagArray(m, out int s, out int e);
            if (bag != null)
            {
                int scanStart = m.IsTerramate ? 0 : s;
                for (int i = scanStart; i < e && i < bag.Length; i++)
                {
                    if (bag[i] != null && !bag[i].IsAir &&
                        (bag[i].type == ItemID.BugNet || bag[i].type == ItemID.GoldenBugNet || bag[i].type == ItemID.FireproofBugNet))
                        return true;
                }
            }
            return false;
        }

        private static int CountMemberFood(GuildMember m)
        {
            Item[] bag = CompanionBridge.GetMemberBagArray(m, out int s, out int e);
            if (bag == null) return 0;
            int total = 0;
            int scanStart = m.IsTerramate ? 0 : s;
            for (int i = scanStart; i < e && i < bag.Length; i++)
            {
                Item it = bag[i];
                if (it != null && !it.IsAir && GuildBuffService.IsFoodItem(it))
                    total += it.stack;
            }
            return total;
        }

        private static int CountMemberBait(GuildMember m)
        {
            Item[] bag = CompanionBridge.GetMemberBagArray(m, out int s, out int e);
            if (bag == null) return 0;
            int total = 0;
            for (int i = s; i < e && i < bag.Length; i++)
            {
                Item it = bag[i];
                if (it != null && !it.IsAir && it.bait > 0)
                    total += it.stack;
            }
            return total;
        }

        private static void AddIfValid(List<int> list, int itemType)
        {
            if (itemType > 0 && !list.Contains(itemType))
                list.Add(itemType);
        }
    }
}
