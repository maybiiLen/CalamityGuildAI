using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.UI;

namespace CalamityGuildAI13
{
    public class BossSpectateSystem : ModSystem
    {
        public const int BossTargetSlot = -2;

        public static bool IsSpectating { get; private set; }
        public static int WatchedSlot { get; private set; } = -1;

        private static bool userToggledOff;
        private static bool liveWatchMode;
        private static int koHoldTicks;
        private static Vector2 camPos;
        private static bool hasCamPos;
        private static bool jumpRenderRequested;
        private static KeyboardState prevKeys;
        private static bool hasPrevKeys;

        private static readonly Stopwatch FrameWatch = Stopwatch.StartNew();
        private static double lastFrameSec;
        private static bool hasLastFrameSec;

        // Sleek dark-slate banner palette matching UnifiedPortraitBar
        private static readonly Color BannerBg = new Color(18, 24, 34, 228);
        private static readonly Color BannerBorder = new Color(88, 128, 168);
        private static readonly Color BannerBossBorder = new Color(215, 78, 88);
        private static readonly Color AccentTeammate = new Color(115, 215, 255);
        private static readonly Color AccentBoss = new Color(255, 88, 96);
        private static readonly Color HpTrack = new Color(10, 12, 16, 235);
        private static readonly Color HpLow = new Color(225, 65, 65);
        private static readonly Color HpHigh = new Color(75, 225, 125);
        private static readonly Color BadgeBgNormal = new Color(30, 40, 56, 235);
        private static readonly Color BadgeBgGold = new Color(72, 56, 18, 240);
        private static readonly Color BadgeTextNormal = new Color(220, 234, 250);
        private static readonly Color BadgeTextGold = new Color(255, 218, 72);
        private static readonly Color HintColor = new Color(168, 184, 206);

        public static bool IsSpectatable(Player p)
        {
            return p != null && p.active && !p.dead && !p.ghost && p.statLife > 0;
        }

        public static void SetTargetSlot(int slot)
        {
            try
            {
                if (Main.dedServ || Main.gameMenu || Main.netMode != 0)
                    return;

                GuildAIConfig cfg = GuildAIConfig.Instance;
                if (cfg != null && !cfg.EnableBossDeathSpectate)
                    return;

                bool valid = false;
                if (slot == BossTargetSlot)
                {
                    valid = FindActiveBoss() != null;
                }
                else if (slot >= 0 && slot < Main.maxPlayers && slot != Main.myPlayer)
                {
                    valid = IsSpectatable(Main.player[slot]);
                }

                if (!valid)
                    return;

                WatchedSlot = slot;
                koHoldTicks = 0;
                jumpRenderRequested = false;

                Player me = Main.LocalPlayer;
                if (me != null && me.active && (me.dead || liveWatchMode))
                {
                    if (!IsSpectating)
                    {
                        camPos = Main.screenPosition;
                        hasCamPos = true;
                        hasLastFrameSec = false;
                    }
                    IsSpectating = true;
                    userToggledOff = false;
                    PlaySwitchTick();
                }
            }
            catch { }
        }

        public static void ToggleLiveWatch()
        {
            try
            {
                if (Main.dedServ || Main.gameMenu || Main.netMode != 0)
                    return;

                Player me = Main.LocalPlayer;
                if (me == null || !me.active)
                    return;

                if (me.dead)
                {
                    ToggleSpectate();
                    return;
                }

                if (IsSpectating && liveWatchMode)
                {
                    ResetState();
                    PlaySwitchTick();
                    Main.NewText("[Spectate] Returned camera to " + me.name + ".", AccentTeammate);
                    return;
                }

                int target = FastBrainRoamAndRally.IsAiSummonedBossActive && FastBrainRoamAndRally.AiBossSummonerSlot >= 0 &&
                             IsSpectatable(Main.player[FastBrainRoamAndRally.AiBossSummonerSlot])
                    ? FastBrainRoamAndRally.AiBossSummonerSlot
                    : FindBestTargetSlot(me);

                if (target != -1)
                {
                    WatchedSlot = target;
                    liveWatchMode = true;
                    IsSpectating = true;
                    userToggledOff = false;
                    koHoldTicks = 0;
                    camPos = Main.screenPosition;
                    hasCamPos = true;
                    hasLastFrameSec = false;
                    jumpRenderRequested = false;
                    PlaySwitchTick();
                    Main.NewText("[Spectate] Live-watching guild squad! (Left/Right arrows or click portraits to switch, Space or /guild watch to exit)", AccentTeammate);
                }
            }
            catch { }
        }

        public static void ToggleSpectate()
        {
            try
            {
                if (Main.dedServ || Main.gameMenu || Main.netMode != 0)
                    return;

                GuildAIConfig cfg = GuildAIConfig.Instance;
                if (cfg != null && !cfg.EnableBossDeathSpectate)
                {
                    ResetState();
                    return;
                }

                Player me = Main.LocalPlayer;
                if (me == null || !me.active)
                    return;

                if (!me.dead)
                {
                    ToggleLiveWatch();
                    return;
                }

                if (IsSpectating)
                {
                    IsSpectating = false;
                    userToggledOff = true;
                    koHoldTicks = 0;
                    hasCamPos = false;
                    jumpRenderRequested = false;
                    PlaySwitchTick();
                    return;
                }

                int target = IsSlotCurrentlyValid(WatchedSlot) ? WatchedSlot : FindBestTargetSlot(me);
                if (target != -1)
                {
                    WatchedSlot = target;
                    IsSpectating = true;
                    userToggledOff = false;
                    koHoldTicks = 0;
                    camPos = Main.screenPosition;
                    hasCamPos = true;
                    hasLastFrameSec = false;
                    jumpRenderRequested = false;
                    PlaySwitchTick();
                }
            }
            catch { }
        }

        public override void Unload()
        {
            ResetState();
        }

        public override void OnWorldUnload()
        {
            ResetState();
        }

        private static void ResetState()
        {
            IsSpectating = false;
            liveWatchMode = false;
            WatchedSlot = -1;
            userToggledOff = false;
            koHoldTicks = 0;
            hasCamPos = false;
            jumpRenderRequested = false;
            hasPrevKeys = false;
            hasLastFrameSec = false;
        }

        public override void PostUpdateEverything()
        {
            try
            {
                if (Main.dedServ || Main.gameMenu || Main.netMode != 0 || Main.LocalPlayer == null || !Main.LocalPlayer.active)
                {
                    ResetState();
                    return;
                }

                GuildAIConfig cfg = GuildAIConfig.Instance;
                if (cfg != null && !cfg.EnableBossDeathSpectate)
                {
                    ResetState();
                    return;
                }

                Player me = Main.LocalPlayer;
                if (!me.dead && !liveWatchMode)
                {
                    ResetState();
                    return;
                }

                if (me.dead && liveWatchMode)
                    liveWatchMode = false;

                if (me.dead && !IsSpectating && !userToggledOff && (cfg == null || cfg.AutoSpectateOnBossDeath) && FastBrainRoamAndRally.IsBossCombatActive())
                {
                    int best = FindBestTargetSlot(me);
                    if (best != -1)
                    {
                        WatchedSlot = best;
                        IsSpectating = true;
                        koHoldTicks = 0;
                        camPos = Main.screenPosition;
                        hasCamPos = true;
                        hasLastFrameSec = false;
                        jumpRenderRequested = false;
                    }
                }

                KeyboardState curKeys = Keyboard.GetState();
                if (hasPrevKeys && !Main.drawingPlayerChat && !Main.blockInput && !Main.mapFullscreen)
                {
                    bool spaceEdge = curKeys.IsKeyDown(Keys.Space) && !prevKeys.IsKeyDown(Keys.Space);
                    bool prevEdge = (me.dead && curKeys.IsKeyDown(Keys.A) && !prevKeys.IsKeyDown(Keys.A)) ||
                                    (curKeys.IsKeyDown(Keys.Left) && !prevKeys.IsKeyDown(Keys.Left));
                    bool nextEdge = (me.dead && curKeys.IsKeyDown(Keys.D) && !prevKeys.IsKeyDown(Keys.D)) ||
                                    (curKeys.IsKeyDown(Keys.Right) && !prevKeys.IsKeyDown(Keys.Right));

                    if (spaceEdge)
                    {
                        ToggleSpectate();
                    }
                    else if (IsSpectating && prevEdge)
                    {
                        CycleTarget(me, -1);
                    }
                    else if (IsSpectating && nextEdge)
                    {
                        CycleTarget(me, 1);
                    }
                }
                prevKeys = curKeys;
                hasPrevKeys = true;

                // Target KO failover (24-tick smooth hold on KO before switching)
                if (IsSpectating)
                {
                    if (WatchedSlot == BossTargetSlot)
                    {
                        if (FindActiveBoss() == null)
                        {
                            int nextSlot = FindBestTargetSlot(me);
                            if (nextSlot != -1)
                            {
                                WatchedSlot = nextSlot;
                                koHoldTicks = 0;
                                jumpRenderRequested = false;
                            }
                            else
                            {
                                IsSpectating = false;
                                WatchedSlot = -1;
                                hasCamPos = false;
                            }
                        }
                    }
                    else
                    {
                        bool alive = WatchedSlot >= 0 && WatchedSlot < Main.maxPlayers && IsSpectatable(Main.player[WatchedSlot]);
                        if (alive)
                        {
                            koHoldTicks = 0;
                        }
                        else
                        {
                            koHoldTicks++;
                            if (koHoldTicks >= 24)
                            {
                                koHoldTicks = 0;
                                int nextSlot = FindBestTargetSlot(me);
                                if (nextSlot != -1)
                                {
                                    WatchedSlot = nextSlot;
                                    jumpRenderRequested = false;
                                }
                                else
                                {
                                    IsSpectating = false;
                                    WatchedSlot = -1;
                                    hasCamPos = false;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public override void ModifyScreenPosition()
        {
            try
            {
                if (Main.dedServ || Main.gameMenu || Main.netMode != 0 || !IsSpectating)
                    return;

                Player me = Main.LocalPlayer;
                if (me == null || !me.active || (!me.dead && !liveWatchMode))
                    return;

                Vector2 targetCenter;
                bool hasTarget = TryGetWatchedWorldCenter(out targetCenter);
                if (!hasTarget && !hasCamPos)
                    return;

                if (!hasCamPos)
                {
                    camPos = Main.screenPosition;
                    hasCamPos = true;
                }

                Vector2 desired = hasTarget
                    ? (targetCenter - new Vector2(Main.screenWidth * 0.5f, Main.screenHeight * 0.5f))
                    : camPos;

                float maxWorldX = Math.Max(0f, Main.maxTilesX * 16f - Main.screenWidth);
                float maxWorldY = Math.Max(0f, Main.maxTilesY * 16f - Main.screenHeight);
                desired.X = MathHelper.Clamp(desired.X, 0f, maxWorldX);
                desired.Y = MathHelper.Clamp(desired.Y, 0f, maxWorldY);

                // HighFPSSupport-safe real-time delta via Stopwatch
                double nowSec = FrameWatch.Elapsed.TotalSeconds;
                float dt = hasLastFrameSec ? (float)(nowSec - lastFrameSec) : (1f / 60f);
                lastFrameSec = nowSec;
                hasLastFrameSec = true;
                dt = Math.Clamp(dt, 0.0001f, 0.05f);

                GuildAIConfig cfg = GuildAIConfig.Instance;
                float smooth = cfg != null ? Math.Clamp(cfg.SpectateCameraSmoothness, 4, 25) : 10f;
                float alpha = 1f - (float)Math.Exp(-smooth * dt);

                float dist = Vector2.Distance(camPos, desired);
                if (dist > Main.screenWidth * 0.6f)
                {
                    if (!jumpRenderRequested)
                    {
                        Main.renderNow = true;
                        jumpRenderRequested = true;
                    }
                }
                else if (dist < Main.screenWidth * 0.35f)
                {
                    jumpRenderRequested = false;
                }

                camPos = Vector2.Lerp(camPos, desired, alpha);

                // Preserve Calamity / Infernum screen shake cleanly without permanent drift
                Vector2 vanillaBase = new Vector2(
                    me.position.X + me.width * 0.5f - Main.screenWidth * 0.5f,
                    me.position.Y + me.height - 21f - Main.screenHeight * 0.5f + me.gfxOffY);
                Vector2 priorOffset = Main.screenPosition - vanillaBase;
                Vector2 finalScreen = camPos;
                if (priorOffset.LengthSquared() <= 96f * 96f)
                    finalScreen += priorOffset;

                Main.screenPosition = finalScreen;
            }
            catch { }
        }

        public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
        {
            if (Main.dedServ || Main.gameMenu || Main.netMode != 0 || layers == null)
                return;

            Player me = Main.LocalPlayer;
            if (!IsSpectating || me == null || !me.active || (!me.dead && !liveWatchMode))
                return;

            GuildAIConfig cfg = GuildAIConfig.Instance;
            if (me.dead && (cfg == null || cfg.HideDeathTextWhileSpectating))
            {
                int deathIdx = layers.FindIndex(l => l.Name.Equals("Vanilla: Death Text"));
                if (deathIdx != -1)
                    layers[deathIdx].Active = false;
            }

            int mouseTextIdx = layers.FindIndex(l => l.Name.Equals("Vanilla: Mouse Text"));
            if (mouseTextIdx != -1)
            {
                layers.Insert(mouseTextIdx, new LegacyGameInterfaceLayer(
                    "CalamityGuildAI13: BossSpectateBanner",
                    delegate
                    {
                        try { DrawSpectateBanner(); } catch { }
                        return true;
                    },
                    InterfaceScaleType.UI));
            }
        }

        private static void DrawSpectateBanner()
        {
            if (!IsSpectating || Main.hideUI || Main.mapFullscreen)
                return;

            Player me = Main.LocalPlayer;
            if (me == null || !me.active || (!me.dead && !liveWatchMode))
                return;

            List<GuildMember> members = CompanionBridge.GetAllActiveMembers(me);
            int totalCount = members.Count;
            int aliveCount = 0;
            GuildMember watchedMember = null;
            for (int i = 0; i < members.Count; i++)
            {
                if (IsSpectatable(members[i].Body))
                    aliveCount++;
                if (members[i].SlotIndex == WatchedSlot)
                    watchedMember = members[i];
            }

            bool watchingBoss = WatchedSlot == BossTargetSlot;
            string titleLine;
            float hpPct = 0f;

            if (watchingBoss)
            {
                NPC boss = FindActiveBoss();
                string bossName = boss != null && !string.IsNullOrWhiteSpace(boss.GivenOrTypeName) ? boss.GivenOrTypeName : "Boss";
                int hp = boss != null ? Math.Max(0, boss.life) : 0;
                int maxHp = boss != null ? Math.Max(1, boss.lifeMax) : 1;
                hpPct = MathHelper.Clamp((float)hp / maxHp, 0f, 1f);
                titleLine = "SPECTATING: " + bossName + " [BOSS]  |  HP " + hp + "/" + maxHp + "  |  " + aliveCount + "/" + totalCount + " Alive";
            }
            else
            {
                Player target = (WatchedSlot >= 0 && WatchedSlot < Main.maxPlayers) ? Main.player[WatchedSlot] : null;
                string name = watchedMember != null ? watchedMember.Name : (target != null && !string.IsNullOrWhiteSpace(target.name) ? target.name : "Guildmate");
                GuildClass cls = GuildClass.Summoner;
                if (GuildWorldData.Instance != null)
                {
                    if (watchedMember != null)
                        cls = GuildWorldData.Instance.GetClass(watchedMember);
                    else
                        cls = GuildWorldData.InferDefaultSaoClass(name, "");
                }

                int hp = (target != null && IsSpectatable(target)) ? Math.Max(0, target.statLife) : 0;
                int maxHp = target != null ? Math.Max(1, target.statLifeMax2) : 1;
                hpPct = MathHelper.Clamp((float)hp / maxHp, 0f, 1f);

                string heldName = "Unarmed";
                if (target != null && target.HeldItem != null && !target.HeldItem.IsAir && !string.IsNullOrWhiteSpace(target.HeldItem.Name))
                {
                    heldName = target.HeldItem.Name;
                    if (heldName.Length > 24)
                        heldName = heldName.Substring(0, 22) + "..";
                }

                titleLine = "SPECTATING: " + name + " [" + cls + "]  |  HP " + hp + "/" + maxHp + "  |  " + heldName + "  |  " + aliveCount + "/" + totalCount + " Alive";
            }

            int respawnSec = (int)Math.Ceiling(Math.Max(0, me.respawnTimer) / 60f);
            bool respawnSoon = respawnSec <= 5;
            string badgeText = "RESPAWN: " + respawnSec + "s";
            const string hintLine = "[A/D or Left/Right] Switch   [Click Portrait] Focus   [Space] Toggle Cam";

            var font = FontAssets.MouseText.Value;
            float titleScale = 0.78f;
            const float badgeScale = 0.78f;
            const float hintScale = 0.66f;

            Vector2 titleSize = font.MeasureString(titleLine) * titleScale;
            Vector2 badgeSize = font.MeasureString(badgeText) * badgeScale;
            Vector2 hintSize = font.MeasureString(hintLine) * hintScale;

            float uiW = Main.screenWidth / Main.UIScale;
            float uiH = Main.screenHeight / Main.UIScale;

            int badgeW = (int)Math.Ceiling(badgeSize.X) + 16;
            int badgeH = 22;
            int minRowW = (int)Math.Ceiling(titleSize.X) + badgeW + 34;
            int maxBannerW = Math.Max(460, (int)uiW - 32);
            int bannerW = Math.Clamp(Math.Max(minRowW, (int)Math.Ceiling(hintSize.X) + 28), 460, maxBannerW);
            float availTitleW = bannerW - badgeW - 34f;
            if (titleSize.X > availTitleW && availTitleW > 120f)
                titleScale *= (availTitleW / titleSize.X);
            const int bannerH = 60;

            int x = (int)(uiW * 0.5f - bannerW * 0.5f);
            int y = (int)Math.Clamp(uiH - 118f - bannerH * 0.5f, 16f, Math.Max(16f, uiH - bannerH - 16f));
            Rectangle box = new Rectangle(x, y, bannerW, bannerH);

            Color borderCol = watchingBoss ? BannerBossBorder : BannerBorder;
            Color accentCol = watchingBoss ? AccentBoss : AccentTeammate;

            DrawRect(box, BannerBg);
            DrawBorder(box, borderCol, 2);
            DrawRect(new Rectangle(box.X + 2, box.Y + 2, box.Width - 4, 2), accentCol * 0.85f);

            // Title text (left)
            Vector2 titlePos = new Vector2(box.X + 12f, box.Y + 8f);
            Utils.DrawBorderString(Main.spriteBatch, titleLine, titlePos, Color.White, titleScale);

            // Right-side respawn badge (turns gold when <= 5s!)
            Rectangle badgeRect = new Rectangle(box.Right - badgeW - 10, box.Y + 6, badgeW, badgeH);
            DrawRect(badgeRect, respawnSoon ? BadgeBgGold : BadgeBgNormal);
            DrawBorder(badgeRect, respawnSoon ? BadgeTextGold : borderCol, 1);
            Vector2 badgePos = new Vector2(
                badgeRect.Center.X - badgeSize.X * 0.5f,
                badgeRect.Center.Y - badgeSize.Y * 0.5f + 2f);
            Utils.DrawBorderString(Main.spriteBatch, badgeText, badgePos, respawnSoon ? BadgeTextGold : BadgeTextNormal, badgeScale);

            // Thin colored HP bar
            Rectangle hpBg = new Rectangle(box.X + 12, box.Y + 32, box.Width - 24, 5);
            DrawRect(hpBg, HpTrack);
            int fillW = (int)Math.Round(hpBg.Width * hpPct);
            if (fillW > 0)
            {
                Color hpCol = watchingBoss ? AccentBoss : Color.Lerp(HpLow, HpHigh, hpPct);
                DrawRect(new Rectangle(hpBg.X, hpBg.Y, fillW, hpBg.Height), hpCol);
            }

            // Subtle hint line
            Vector2 hintPos = new Vector2(box.Center.X - hintSize.X * 0.5f, box.Y + 41f);
            Utils.DrawBorderString(Main.spriteBatch, hintLine, hintPos, HintColor, hintScale);
        }

        private static bool TryGetWatchedWorldCenter(out Vector2 center)
        {
            center = Vector2.Zero;
            if (WatchedSlot == BossTargetSlot)
            {
                NPC boss = FindActiveBoss();
                if (boss != null)
                {
                    center = boss.Center;
                    return true;
                }
                return false;
            }
            if (WatchedSlot >= 0 && WatchedSlot < Main.maxPlayers)
            {
                Player p = Main.player[WatchedSlot];
                if (IsSpectatable(p))
                {
                    center = p.Center;
                    return true;
                }
            }
            return false;
        }

        private static bool IsSlotCurrentlyValid(int slot)
        {
            if (slot == BossTargetSlot)
                return FindActiveBoss() != null;
            return slot >= 0 && slot < Main.maxPlayers && slot != Main.myPlayer && IsSpectatable(Main.player[slot]);
        }

        private static void CycleTarget(Player me, int delta)
        {
            var cycle = new List<int>();
            List<GuildMember> members = CompanionBridge.GetAllActiveMembers(me);
            for (int i = 0; i < members.Count; i++)
            {
                if (IsSpectatable(members[i].Body) && !cycle.Contains(members[i].SlotIndex))
                    cycle.Add(members[i].SlotIndex);
            }

            if (FindActiveBoss() != null)
                cycle.Add(BossTargetSlot);

            if (cycle.Count == 0)
            {
                IsSpectating = false;
                WatchedSlot = -1;
                hasCamPos = false;
                return;
            }

            int curIdx = cycle.IndexOf(WatchedSlot);
            int nextIdx;
            if (curIdx < 0)
                nextIdx = delta >= 0 ? 0 : (cycle.Count - 1);
            else
                nextIdx = (curIdx + delta + cycle.Count) % cycle.Count;

            WatchedSlot = cycle[nextIdx];
            koHoldTicks = 0;
            jumpRenderRequested = false;
            PlaySwitchTick();
        }

        private static int FindBestTargetSlot(Player me)
        {
            NPC boss = FindActiveBoss();
            List<GuildMember> members = CompanionBridge.GetAllActiveMembers(me);

            int bestSlot = -1;
            float bestDist = float.MaxValue;
            float bestHpPct = -1f;

            for (int i = 0; i < members.Count; i++)
            {
                Player p = members[i].Body;
                if (!IsSpectatable(p))
                    continue;

                float hpPct = (float)p.statLife / Math.Max(1, p.statLifeMax2);
                if (boss != null)
                {
                    float dist = Vector2.Distance(p.Center, boss.Center);
                    bool clearlyCloser = dist + 48f < bestDist;
                    bool tiedDistBetterHp = Math.Abs(dist - bestDist) <= 48f && hpPct > bestHpPct;
                    if (bestSlot == -1 || clearlyCloser || tiedDistBetterHp)
                    {
                        bestSlot = members[i].SlotIndex;
                        bestDist = dist;
                        bestHpPct = hpPct;
                    }
                }
                else
                {
                    float dist = Vector2.Distance(p.Center, me.Center);
                    if (bestSlot == -1 || hpPct > bestHpPct + 0.02f || (Math.Abs(hpPct - bestHpPct) <= 0.02f && dist < bestDist))
                    {
                        bestSlot = members[i].SlotIndex;
                        bestDist = dist;
                        bestHpPct = hpPct;
                    }
                }
            }

            if (bestSlot != -1)
                return bestSlot;

            return boss != null ? BossTargetSlot : -1;
        }

        private static NPC FindActiveBoss()
        {
            NPC best = null;
            int bestPriority = -1;
            int bestLifeMax = -1;

            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active || n.life <= 0)
                    continue;

                int prio = -1;
                if (n.boss)
                    prio = 3;
                else if (n.GetBossHeadTextureIndex() >= 0)
                    prio = 2;
                else if (n.type == NPCID.EaterofWorldsHead)
                    prio = 2;
                else if (n.type > NPCID.EaterofWorldsHead && n.type <= NPCID.EaterofWorldsTail)
                    prio = 1;

                if (prio < 0)
                    continue;

                if (prio > bestPriority || (prio == bestPriority && n.lifeMax > bestLifeMax))
                {
                    bestPriority = prio;
                    bestLifeMax = n.lifeMax;
                    best = n;
                }
            }
            return best;
        }

        private static void PlaySwitchTick()
        {
            try
            {
                SoundStyle tick = SoundID.MenuTick;
                tick.Volume = 0.35f;
                tick.Pitch = 0.15f;
                SoundEngine.PlaySound(tick);
            }
            catch { }
        }

        private static void DrawRect(Rectangle r, Color c)
        {
            Main.spriteBatch.Draw(TextureAssets.MagicPixel.Value, r, c);
        }

        private static void DrawBorder(Rectangle r, Color c, int t)
        {
            Texture2D px = TextureAssets.MagicPixel.Value;
            Main.spriteBatch.Draw(px, new Rectangle(r.X, r.Y, r.Width, t), c);
            Main.spriteBatch.Draw(px, new Rectangle(r.X, r.Bottom - t, r.Width, t), c);
            Main.spriteBatch.Draw(px, new Rectangle(r.X, r.Y, t, r.Height), c);
            Main.spriteBatch.Draw(px, new Rectangle(r.Right - t, r.Y, t, r.Height), c);
        }
    }
}
