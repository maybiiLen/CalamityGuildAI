using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace CalamityGuildAI13
{
    public class CalamityRipperSystem : ModSystem
    {
        private struct MemberAccessor
        {
            public FieldInfo Field;
            public PropertyInfo Prop;

            public bool IsValid => Field != null || Prop != null;

            public object GetValue(object instance)
            {
                try
                {
                    if (Field != null)
                        return Field.GetValue(Field.IsStatic ? null : instance);
                    if (Prop != null && Prop.GetMethod != null)
                        return Prop.GetValue(Prop.GetMethod.IsStatic ? null : instance);
                }
                catch { }
                return null;
            }

            public void SetValue(object instance, object value)
            {
                try
                {
                    if (Field != null && !Field.IsInitOnly && !Field.IsLiteral)
                    {
                        Field.SetValue(Field.IsStatic ? null : instance, value);
                    }
                    else if (Prop != null && Prop.SetMethod != null)
                    {
                        Prop.SetValue(Prop.SetMethod.IsStatic ? null : instance, value);
                    }
                }
                catch { }
            }

            public float GetFloat(object instance, float fallback)
            {
                object v = GetValue(instance);
                if (v == null) return fallback;
                try { return Convert.ToSingle(v); } catch { return fallback; }
            }

            public int GetInt(object instance, int fallback)
            {
                object v = GetValue(instance);
                if (v == null) return fallback;
                try { return Convert.ToInt32(v); } catch { return fallback; }
            }

            public bool GetBool(object instance, bool fallback)
            {
                object v = GetValue(instance);
                if (v == null) return fallback;
                try { return Convert.ToBoolean(v); } catch { return fallback; }
            }
        }

        private struct RipperSnapshot
        {
            public float RagePct;
            public bool RageActive;
            public float AdrenPct;
            public bool AdrenActive;
            public bool HasData;
        }

        private struct UpgradeDef
        {
            public byte Bit;
            public string ItemKey;
            public string Label;
            public int AccessorIndex;
        }

        private static readonly Color UpgradeChatColor = new Color(255, 220, 120);

        private static readonly UpgradeDef[] RipperUpgrades = new UpgradeDef[]
        {
            new UpgradeDef { Bit = 1 << 0, ItemKey = "CalamityMod:MushroomPlasmaRoot",    Label = "Rage Upgrade I",        AccessorIndex = 0 },
            new UpgradeDef { Bit = 1 << 1, ItemKey = "CalamityMod:InfernalBlood",         Label = "Rage Upgrade II",       AccessorIndex = 1 },
            new UpgradeDef { Bit = 1 << 2, ItemKey = "CalamityMod:RedLightningContainer", Label = "Rage Upgrade III",      AccessorIndex = 2 },
            new UpgradeDef { Bit = 1 << 3, ItemKey = "CalamityMod:ElectrolyteGelPack",    Label = "Adrenaline Upgrade I",  AccessorIndex = 3 },
            new UpgradeDef { Bit = 1 << 4, ItemKey = "CalamityMod:StarlightFuelCell",     Label = "Adrenaline Upgrade II", AccessorIndex = 4 },
            new UpgradeDef { Bit = 1 << 5, ItemKey = "CalamityMod:Ectoheart",             Label = "Adrenaline Upgrade III", AccessorIndex = 5 }
        };

        private static bool resolved;
        private static bool calamityAvailable;
        private static Type calPlayerType;

        private static MemberAccessor rageAcc;
        private static MemberAccessor rageMaxAcc;
        private static MemberAccessor rageActiveAcc;
        private static MemberAccessor adrenAcc;
        private static MemberAccessor adrenMaxAcc;
        private static MemberAccessor adrenActiveAcc;
        private static MemberAccessor adrenDurAcc;
        private static MemberAccessor adrenPauseAcc;
        private static MemberAccessor rageSoundAcc;
        private static MemberAccessor adrenSoundAcc;
        private static MemberAccessor rageEnabledAcc;
        private static MemberAccessor adrenEnabledAcc;
        private static readonly MemberAccessor[] BoostAccessors = new MemberAccessor[6];

        private static int rageModeBuffType;
        private static int adrenModeBuffType;
        private static int adrenDustType;

        private static readonly Dictionary<int, RipperSnapshot> CachedStates = new Dictionary<int, RipperSnapshot>();
        private static readonly Dictionary<int, uint> SlotCooldownUntil = new Dictionary<int, uint>();
        private static readonly Dictionary<int, int> LastObservedHp = new Dictionary<int, int>();
        private static uint globalCooldownUntil;
        private static int cacheTick;

        public override void Unload()
        {
            resolved = false;
            calamityAvailable = false;
            calPlayerType = null;
            rageModeBuffType = 0;
            adrenModeBuffType = 0;
            adrenDustType = 0;
            CachedStates.Clear();
            SlotCooldownUntil.Clear();
            LastObservedHp.Clear();
            globalCooldownUntil = 0u;
            cacheTick = 0;
        }

        public override void OnWorldUnload()
        {
            CachedStates.Clear();
            SlotCooldownUntil.Clear();
            LastObservedHp.Clear();
            globalCooldownUntil = 0u;
            cacheTick = 0;
        }

        private static void EnsureResolved()
        {
            if (resolved)
                return;
            resolved = true;
            calamityAvailable = false;

            try
            {
                if (!ModLoader.TryGetMod("CalamityMod", out Mod cal) || cal.Code == null)
                    return;

                calPlayerType = cal.Code.GetType("CalamityMod.CalPlayer.CalamityPlayer");
                if (calPlayerType == null)
                    return;

                rageAcc = FindMember(calPlayerType, "rage");
                rageMaxAcc = FindMember(calPlayerType, "rageMax");
                rageActiveAcc = FindMember(calPlayerType, "rageModeActive");
                adrenAcc = FindMember(calPlayerType, "adrenaline");
                adrenMaxAcc = FindMember(calPlayerType, "adrenalineMax");
                adrenActiveAcc = FindMember(calPlayerType, "adrenalineModeActive");
                adrenDurAcc = FindMember(calPlayerType, "AdrenalineDuration");
                adrenPauseAcc = FindMember(calPlayerType, "adrenalinePauseTimer");
                rageSoundAcc = FindMember(calPlayerType, "RageActivationSound");
                adrenSoundAcc = FindMember(calPlayerType, "AdrenalineActivationSound");
                rageEnabledAcc = FindMember(calPlayerType, "RageEnabled");
                adrenEnabledAcc = FindMember(calPlayerType, "AdrenalineEnabled");

                BoostAccessors[0] = FindMember(calPlayerType, "rageBoostOne");
                BoostAccessors[1] = FindMember(calPlayerType, "rageBoostTwo");
                BoostAccessors[2] = FindMember(calPlayerType, "rageBoostThree");
                BoostAccessors[3] = FindMember(calPlayerType, "adrenalineBoostOne");
                BoostAccessors[4] = FindMember(calPlayerType, "adrenalineBoostTwo");
                BoostAccessors[5] = FindMember(calPlayerType, "adrenalineBoostThree");

                if (cal.TryFind<ModBuff>("RageMode", out ModBuff rb))
                    rageModeBuffType = rb.Type;
                if (cal.TryFind<ModBuff>("AdrenalineMode", out ModBuff ab))
                    adrenModeBuffType = ab.Type;
                if (cal.TryFind<ModDust>("AdrenDust", out ModDust ad))
                    adrenDustType = ad.Type;

                calamityAvailable = rageAcc.IsValid || adrenAcc.IsValid;
            }
            catch
            {
                calamityAvailable = false;
            }
        }

        private static MemberAccessor FindMember(Type t, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            try
            {
                FieldInfo f = t.GetField(name, flags);
                PropertyInfo p = f == null ? t.GetProperty(name, flags) : null;
                return new MemberAccessor { Field = f, Prop = p };
            }
            catch
            {
                return default(MemberAccessor);
            }
        }

        private static ModPlayer FindCalamityPlayer(Player player)
        {
            if (player == null || calPlayerType == null)
                return null;
            try
            {
                foreach (ModPlayer mp in player.ModPlayers)
                {
                    if (mp != null && calPlayerType.IsInstanceOfType(mp))
                        return mp;
                }
            }
            catch { }
            return null;
        }

        public static bool TryGetRipperState(int slotIndex, out float ragePct, out bool rageActive, out float adrenPct, out bool adrenActive)
        {
            ragePct = 0f;
            rageActive = false;
            adrenPct = 0f;
            adrenActive = false;

            if (!calamityAvailable)
                return false;

            if (CachedStates.TryGetValue(slotIndex, out RipperSnapshot snap) && snap.HasData)
            {
                ragePct = snap.RagePct;
                rageActive = snap.RageActive;
                adrenPct = snap.AdrenPct;
                adrenActive = snap.AdrenActive;
                return true;
            }
            return false;
        }

        public override void PostUpdateEverything()
        {
            try
            {
                if (Main.dedServ || Main.gameMenu || Main.netMode != 0)
                    return;

                GuildAIConfig cfg = GuildAIConfig.Instance;
                if (cfg != null && !cfg.EnableCalamityRippers)
                {
                    if (CachedStates.Count > 0)
                        CachedStates.Clear();
                    return;
                }

                EnsureResolved();
                if (!calamityAvailable)
                    return;

                Player me = Main.LocalPlayer;
                if (me == null || !me.active)
                    return;

                bool bossActive = FastBrainRoamAndRally.IsBossCombatActive();
                bool refreshCache = (++cacheTick >= 6);
                if (refreshCache)
                    cacheTick = 0;

                if (!bossActive && !refreshCache)
                    return;

                List<GuildMember> members = CompanionBridge.GetAllActiveMembers(me);
                if (refreshCache)
                    CachedStates.Clear();

                uint now = Main.GameUpdateCount;

                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    Player body = m.Body;
                    if (body == null || !body.active || body.dead)
                    {
                        LastObservedHp.Remove(m.SlotIndex);
                        if (body != null)
                        {
                            ModPlayer deadCal = FindCalamityPlayer(body);
                            if (deadCal != null)
                            {
                                if (adrenAcc.IsValid) adrenAcc.SetValue(deadCal, 0f);
                                if (rageAcc.IsValid) rageAcc.SetValue(deadCal, 0f);
                            }
                        }
                        continue;
                    }

                    ModPlayer calPlayer = FindCalamityPlayer(body);
                    if (calPlayer == null)
                        continue;

                    // Re-apply persisted Ripper upgrade flags (survives respawns & reloads)
                    MemberRecord rec = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(m) : null;
                    if (rec != null && rec.RipperUpgradesMask != 0)
                        ApplyUpgradeMask(calPlayer, rec.RipperUpgradesMask);

                    bool rageEnabled = rageEnabledAcc.GetBool(calPlayer, false);
                    bool adrenEnabled = adrenEnabledAcc.GetBool(calPlayer, false);

                    float rage = rageAcc.GetFloat(calPlayer, 0f);
                    float rageMax = rageMaxAcc.GetFloat(calPlayer, 0f);
                    bool rageActive = rageActiveAcc.GetBool(calPlayer, false);

                    float adren = adrenAcc.GetFloat(calPlayer, 0f);
                    float adrenMax = adrenMaxAcc.GetFloat(calPlayer, 0f);
                    bool adrenActive = adrenActiveAcc.GetBool(calPlayer, false);

                    // v4.0.1 Authentic Calamity Adrenaline Hurt-Reset Fix:
                    // MoreAIPlayer.ApplyFallbackCompanionHurt directly mutates statLife bypassing Player.Hurt/OnHurt,
                    // so CalamityPlayer.LoseAdrenalineOnHurt never ran on Phantoms! Detect ANY real HP drop and wipe Adrenaline + pause charge!
                    bool tookHit = LastObservedHp.TryGetValue(m.SlotIndex, out int prevHp) && body.statLife < prevHp - 1;
                    LastObservedHp[m.SlotIndex] = body.statLife;
                    bool stateChanged = false;

                    if (tookHit && adrenEnabled)
                    {
                        if (!adrenActive && adren > 0f && adrenAcc.IsValid)
                        {
                            adrenAcc.SetValue(calPlayer, 0f);
                            adren = 0f;
                            stateChanged = true;
                        }
                        if (adrenPauseAcc.IsValid)
                        {
                            int curPause = adrenPauseAcc.GetInt(calPlayer, 0);
                            if (curPause < 120)
                                adrenPauseAcc.SetValue(calPlayer, 120); // Authentic 2s post-hit Adrenaline pause
                        }
                    }

                    bool triggeredNow = false;
                    if (bossActive)
                    {
                        bool slotReady = !SlotCooldownUntil.TryGetValue(m.SlotIndex, out uint nextSlot) || now >= nextSlot;
                        bool canTrigger = now >= globalCooldownUntil && slotReady;

                        if (canTrigger && rageModeBuffType > 0 && rageEnabled && rageMax > 0.001f &&
                            rage >= rageMax && !rageActive && !body.HasBuff(rageModeBuffType))
                        {
                            body.AddBuff(rageModeBuffType, 2, true);
                            PlayRipperSound(rageSoundAcc, calPlayer, body.Center, 0.55f);
                            SpawnRageDustBurst(body);
                            CombatText.NewText(body.Hitbox, new Color(255, 70, 70), "RAGE!", true);
                            rageActive = true;
                            globalCooldownUntil = now + 12u;
                            SlotCooldownUntil[m.SlotIndex] = now + 60u;
                            canTrigger = false;
                            triggeredNow = true;
                        }

                        if (canTrigger && !tookHit && adrenModeBuffType > 0 && adrenEnabled && adrenMax > 0.001f &&
                            adren >= adrenMax && !adrenActive && !body.HasBuff(adrenModeBuffType))
                        {
                            int adrenDur = adrenDurAcc.GetInt(calPlayer, 300);
                            body.AddBuff(adrenModeBuffType, Math.Max(60, adrenDur), true);
                            PlayRipperSound(adrenSoundAcc, calPlayer, body.Center, 0.6f);
                            SpawnAdrenalineLightningDust(body);
                            CombatText.NewText(body.Hitbox, new Color(80, 235, 255), "ADRENALINE!", true);
                            adrenActive = true;
                            globalCooldownUntil = now + 12u;
                            SlotCooldownUntil[m.SlotIndex] = now + 60u;
                            triggeredNow = true;
                        }
                    }

                    if (refreshCache || triggeredNow || stateChanged)
                    {
                        float rPct = (rageEnabled && rageMax > 0.001f) ? MathHelper.Clamp(rage / rageMax, 0f, 1f) : 0f;
                        float aPct = (adrenEnabled && adrenMax > 0.001f) ? MathHelper.Clamp(adren / adrenMax, 0f, 1f) : 0f;
                        CachedStates[m.SlotIndex] = new RipperSnapshot
                        {
                            RagePct = rPct,
                            RageActive = rageActive,
                            AdrenPct = aPct,
                            AdrenActive = adrenActive,
                            HasData = rageEnabled || adrenEnabled
                        };
                    }
                }
            }
            catch { }
        }

        public static int TryConsumeRipperUpgrades(GuildMember m, TileEntity heart, GuildAIConfig cfg)
        {
            if (Main.dedServ || Main.netMode != 0 || m == null || m.Body == null || !m.Body.active || heart == null)
                return 0;
            if (cfg != null && !cfg.EnableCalamityRippers)
                return 0;

            EnsureResolved();
            if (!calamityAvailable)
                return 0;

            int used = 0;
            try
            {
                ModPlayer bodyCal = FindCalamityPlayer(m.Body);
                if (bodyCal == null)
                    return 0;

                ModPlayer ownerCal = m.Owner != null ? FindCalamityPlayer(m.Owner) : null;
                MemberRecord rec = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(m) : null;
                Dictionary<int, int> counts = MagicStorageBridge.GetUnfavoritedItemCounts(heart);
                bool guard = cfg == null || cfg.KiritoFirstCrystalGuard;

                for (int i = 0; i < RipperUpgrades.Length; i++)
                {
                    UpgradeDef def = RipperUpgrades[i];
                    MemberAccessor acc = BoostAccessors[def.AccessorIndex];
                    if (!acc.IsValid)
                        continue;

                    bool alreadyOnBody = acc.GetBool(bodyCal, false);
                    bool alreadyPersisted = rec != null && (rec.RipperUpgradesMask & def.Bit) != 0;
                    if (alreadyOnBody || alreadyPersisted)
                    {
                        if (rec != null && !alreadyPersisted)
                            rec.RipperUpgradesMask |= def.Bit;
                        if (!alreadyOnBody)
                            acc.SetValue(bodyCal, true);
                        continue;
                    }

                    int itemType = CalamityProgressionDB.ResolveItemType(def.ItemKey);
                    if (itemType <= 0)
                        continue;
                    if (!counts.TryGetValue(itemType, out int avail) || avail <= 0)
                        continue;

                    // Kirito-first guard: leave at least 1 unfavorited copy in Magic Storage until Kirito has consumed his!
                    bool kiritoHas = ownerCal != null && acc.GetBool(ownerCal, false);
                    int minStock = (guard && !kiritoHas) ? 2 : 1;
                    if (avail < minStock)
                        continue;

                    Item taken = MagicStorageBridge.WithdrawExact(heart, itemType, 1);
                    if (taken == null || taken.IsAir)
                        continue;

                    acc.SetValue(bodyCal, true);
                    if (rec != null)
                    {
                        rec.RipperUpgradesMask |= def.Bit;
                        rec.CrystalsUsed++;
                    }
                    counts[itemType] = Math.Max(0, avail - 1);
                    used++;

                    if (cfg == null || cfg.ShowGuildChatUpdates)
                    {
                        Main.NewText("[Guild] " + m.Name + " consumed " + taken.Name + " from Magic Storage (" + def.Label + ")!", UpgradeChatColor);
                    }
                }
            }
            catch { }

            return used;
        }

        private static void ApplyUpgradeMask(ModPlayer calPlayer, byte mask)
        {
            for (int i = 0; i < RipperUpgrades.Length; i++)
            {
                UpgradeDef def = RipperUpgrades[i];
                if ((mask & def.Bit) == 0)
                    continue;
                MemberAccessor acc = BoostAccessors[def.AccessorIndex];
                if (acc.IsValid && !acc.GetBool(calPlayer, false))
                    acc.SetValue(calPlayer, true);
            }
        }

        private static void PlayRipperSound(MemberAccessor soundAcc, ModPlayer calPlayer, Vector2 pos, float volume)
        {
            try
            {
                object obj = soundAcc.GetValue(calPlayer);
                if (obj is SoundStyle style)
                {
                    style.Volume = volume;
                    SoundEngine.PlaySound(style, pos);
                }
            }
            catch { }
        }

        private static void SpawnRageDustBurst(Player body)
        {
            try
            {
                for (int i = 0; i < 36; i++)
                {
                    float angle = MathHelper.TwoPi * i / 36f + Main.rand.NextFloat(-0.06f, 0.06f);
                    float speed = Main.rand.NextFloat(3.5f, 8.5f);
                    Vector2 vel = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)) * speed;
                    float scale = Main.rand.NextFloat(1.0f, 1.9f);
                    Dust d = Dust.NewDustPerfect(body.Center, 235, vel, 0, default(Color), scale);
                    d.noGravity = true;
                }
            }
            catch { }
        }

        private static void SpawnAdrenalineLightningDust(Player body)
        {
            try
            {
                int dustType = adrenDustType > 0 ? adrenDustType : 131;
                Vector2 p0 = body.Center + new Vector2(0f, -90f);
                Vector2 p1 = body.Center + new Vector2(-36f, 18f);
                Vector2 p2 = body.Center + new Vector2(36f, -18f);
                Vector2 p3 = body.Center + new Vector2(0f, 90f);

                SpawnBoltSegment(p0, p1, 10, dustType);
                SpawnBoltSegment(p1, p2, 10, dustType);
                SpawnBoltSegment(p2, p3, 10, dustType);
            }
            catch { }
        }

        private static void SpawnBoltSegment(Vector2 start, Vector2 end, int count, int dustType)
        {
            for (int i = 0; i < count; i++)
            {
                float t = count > 1 ? (float)i / (count - 1) : 0.5f;
                Vector2 pos = Vector2.Lerp(start, end, t);
                Vector2 vel = Main.rand.NextVector2Circular(1.4f, 1.4f);
                Dust d = Dust.NewDustPerfect(pos, dustType, vel, 0, default(Color), Main.rand.NextFloat(1.1f, 1.65f));
                d.noGravity = true;
            }
        }
    }
}
