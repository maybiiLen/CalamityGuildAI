using System;
using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI9
{
    public class UnifiedPortraitBar : ModSystem
    {
        private const int TileSize = 54;
        private const int TileGap = 6;
        private const int QuickBtnHeight = 20;
        private const int QuickBtnGap = 4;

        // Exact MoreAIPlayer quick bar palette
        private static readonly Color BgNormal = new Color(24, 31, 42, 220);
        private static readonly Color BgHover = new Color(56, 72, 90, 235);
        private static readonly Color BorderNormal = new Color(76, 94, 116);
        private static readonly Color BorderHover = new Color(145, 215, 255);
        private static readonly Color BorderOpen = new Color(100, 255, 170);
        private static readonly Color BorderActive = new Color(120, 215, 255);
        private static readonly Color HpTrack = new Color(10, 12, 16, 230);
        private static readonly Color HpLow = new Color(220, 65, 65);
        private static readonly Color HpHigh = new Color(75, 220, 120);
        private static readonly Color KoOverlay = new Color(38, 10, 14, 175);
        private static readonly Color KoTextCol = new Color(255, 110, 110);

        private delegate void OrigDrawQuickBar();
        private delegate void OrigSidebarDraw(object sidebar, SpriteBatch sb);
        private delegate void OrigSidebarUpdate(object sidebar, GameTime gt);

        // MoreAIPlayer reflection
        private static FieldInfo quickPreviewDrawsField;
        private static FieldInfo quickDraggingField;
        private static PropertyInfo moreUiIsOpenProp;
        private static PropertyInfo wheelActiveProp;
        private static FieldInfo tupleRectField;
        private static FieldInfo tupleInstField;
        private static PropertyInfo instEntityProp;
        private static FieldInfo instReviveTicksField;
        private static PropertyInfo instReviveTicksProp;

        // Terramate reflection
        private static MethodInfo tmateOfMethod;
        private static MethodInfo tmatePortraitDraw;
        private static FieldInfo tmateSummonedField;
        private static FieldInfo tmateRespawnTimerField;
        private static FieldInfo tmateNameField;
        private static Type tmateUiSysType;
        private static PropertyInfo tmateIsOpenProp;
        private static PropertyInfo tmateSelectedProp;
        private static MethodInfo tmateSelectMethod;
        private static MethodInfo tmateOpenMethod;
        private static MethodInfo tmateCloseMethod;
        private static object tmateUiSysInstance;

        private static int lastHoveredWho = -1;
        private static int lastHoveredBtn = -1;

        private struct QuickBtnDef
        {
            public string Id;
            public string Label;
            public int Width;
            public Color Accent;
            public string Tooltip;
        }

        private static readonly QuickBtnDef[] QuickButtons = new QuickBtnDef[]
        {
            new QuickBtnDef { Id = "explore", Label = "Explore", Width = 54, Accent = new Color(115, 230, 255), Tooltip = "Send all 6 on Whole-World Biome Expeditions (/guild explore)" },
            new QuickBtnDef { Id = "follow",  Label = "Follow",  Width = 48, Accent = new Color(145, 245, 175), Tooltip = "Recall all 6 to combat-follow Kirito (/guild follow)" },
            new QuickBtnDef { Id = "rally",   Label = "Rally",   Width = 42, Accent = new Color(255, 120, 120), Tooltip = "Warp all 6 straight to Kirito now (/guild rally)" },
            new QuickBtnDef { Id = "gear",    Label = "Gear",    Width = 40, Accent = new Color(255, 220, 120), Tooltip = "Auto-equip, smelt, craft & consume crystals from Magic Storage (/guild gear)" },
            new QuickBtnDef { Id = "deposit", Label = "Deposit", Width = 54, Accent = new Color(195, 175, 255), Tooltip = "Deposit & sort all 6 guildmates' bags & coins into Magic Storage (/guild deposit)" },
            new QuickBtnDef { Id = "reforge", Label = "Reforge", Width = 54, Accent = new Color(255, 195, 95),  Tooltip = "Goblin Tinkerer auto-reforge weapons, accessories & armor (/guild reforge)" }
        };

        public override void PostSetupContent()
        {
            if (Main.dedServ)
                return;

            SetupMoreAIPlayerHook();
            SetupTerramateHooks();
        }

        private void SetupMoreAIPlayerHook()
        {
            try
            {
                if (!ModLoader.TryGetMod("MoreAIPlayer", out Mod moreAi) || moreAi.Code == null)
                    return;

                Assembly asm = moreAi.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                Type panelType = asm.GetType("MoreAIPlayer.Companion.UI.CompanionManagerPanel");
                Type instType = asm.GetType("MoreAIPlayer.Companion.CompanionInstance");
                Type uiSysType = asm.GetType("MoreAIPlayer.Companion.UI.CompanionUISystem");
                Type wheelType = asm.GetType("MoreAIPlayer.Companion.UI.PhantomCommandWheel");
                if (panelType == null)
                    return;

                quickPreviewDrawsField = panelType.GetField("QuickPreviewDraws", any);
                quickDraggingField = panelType.GetField("quickDragging", any);
                if (uiSysType != null)
                    moreUiIsOpenProp = uiSysType.GetProperty("IsOpen", any);
                if (wheelType != null)
                    wheelActiveProp = wheelType.GetProperty("Active", any) ?? wheelType.GetProperty("IsOpen", any);
                if (instType != null)
                {
                    instEntityProp = instType.GetProperty("Entity", any);
                    instReviveTicksField = instType.GetField("ReviveTicksLeft", any);
                    instReviveTicksProp = instType.GetProperty("ReviveTicksLeft", any);
                }

                MethodInfo drawCore = panelType.GetMethod("DrawQuickAccessBarCore", any);
                if (drawCore != null)
                {
                    MonoModHooks.Add(drawCore, (Action<OrigDrawQuickBar>)DetourDrawQuickBar);
                    Mod.Logger.Info("CalamityGuildAI9: Hooked MoreAIPlayer QuickAccessBar for Unified 6-Portrait Bar + Quick Buttons.");
                }
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI9: QuickAccessBar hook skipped: " + ex.Message);
            }
        }

        private void SetupTerramateHooks()
        {
            try
            {
                if (!ModLoader.TryGetMod("AICompanion", out Mod tmate) || tmate.Code == null)
                    return;

                Assembly asm = tmate.Code;
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                Type cpType = asm.GetType("AICompanion.Common.Players.CompanionPlayer");
                Type portraitType = asm.GetType("AICompanion.Common.UI.CompanionPortrait");
                Type sidebarType = asm.GetType("AICompanion.Common.UI.CompanionSidebar");
                tmateUiSysType = asm.GetType("AICompanion.Common.Systems.CompanionUISystem");

                if (cpType != null)
                {
                    tmateOfMethod = cpType.GetMethod("Of", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(Player), typeof(int) }, null);
                    tmateSummonedField = cpType.GetField("Summoned", any);
                    tmateRespawnTimerField = cpType.GetField("RespawnTimer", any);
                    tmateNameField = cpType.GetField("CompanionName", any);
                }
                if (portraitType != null)
                    tmatePortraitDraw = portraitType.GetMethod("Draw", BindingFlags.Public | BindingFlags.Static);

                if (tmateUiSysType != null)
                {
                    tmateIsOpenProp = tmateUiSysType.GetProperty("IsOpen", any);
                    tmateSelectedProp = tmateUiSysType.GetProperty("Selected", any);
                    tmateSelectMethod = tmateUiSysType.GetMethod("Select", any);
                    tmateOpenMethod = tmateUiSysType.GetMethod("Open", any);
                    tmateCloseMethod = tmateUiSysType.GetMethod("Close", any);
                }

                if (sidebarType != null)
                {
                    MethodInfo sbDraw = sidebarType.GetMethod("DrawSelf", any);
                    if (sbDraw != null)
                        MonoModHooks.Add(sbDraw, (Action<OrigSidebarDraw, object, SpriteBatch>)DetourSidebarDraw);

                    MethodInfo sbUpd = sidebarType.GetMethod("Update", any);
                    if (sbUpd != null)
                        MonoModHooks.Add(sbUpd, (Action<OrigSidebarUpdate, object, GameTime>)DetourSidebarUpdate);

                    Mod.Logger.Info("CalamityGuildAI9: Hooked Terramate CompanionSidebar into Unified 6-Portrait Bar.");
                }
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI9: Terramate sidebar hook skipped: " + ex.Message);
            }
        }

        private static bool IsUnifiedEnabled()
        {
            var cfg = GuildAIConfig.Instance;
            return cfg == null || cfg.EnableUnifiedPortraitBar;
        }

        private static object GetTerramateUISystem()
        {
            if (tmateUiSysInstance != null)
                return tmateUiSysInstance;
            if (tmateUiSysType == null)
                return null;
            try
            {
                MethodInfo getInst = typeof(ModContent).GetMethod("GetInstance", BindingFlags.Public | BindingFlags.Static);
                if (getInst != null)
                {
                    tmateUiSysInstance = getInst.MakeGenericMethod(tmateUiSysType).Invoke(null, null);
                    return tmateUiSysInstance;
                }
            }
            catch { }
            return null;
        }

        public override void Unload()
        {
            tmateUiSysInstance = null;
            lastHoveredWho = -1;
            lastHoveredBtn = -1;
        }

        private static void DetourSidebarDraw(OrigSidebarDraw orig, object sidebar, SpriteBatch sb)
        {
            if (IsUnifiedEnabled() && !Main.gameMenu)
                return;
            orig(sidebar, sb);
        }

        private static void DetourSidebarUpdate(OrigSidebarUpdate orig, object sidebar, GameTime gt)
        {
            if (IsUnifiedEnabled() && !Main.gameMenu)
                return;
            orig(sidebar, gt);
        }

        private static void DetourDrawQuickBar(OrigDrawQuickBar orig)
        {
            try
            {
                if (quickPreviewDrawsField != null && quickPreviewDrawsField.GetValue(null) is IList pre)
                    pre.Clear();
            }
            catch { }

            orig();

            try
            {
                if (!IsUnifiedEnabled() || Main.gameMenu || Main.hideUI || Main.mapFullscreen || Main.netMode != 0)
                    return;

                bool moreUiBlocksBar = moreUiIsOpenProp != null && (bool)moreUiIsOpenProp.GetValue(null) && Main.screenHeight < 990;
                if (moreUiBlocksBar)
                    return;

                Player me = Main.LocalPlayer;
                if (me == null || !me.active)
                    return;

                bool isDragging = quickDraggingField != null && (bool)quickDraggingField.GetValue(null);
                bool wheelOpen = wheelActiveProp != null && (bool)wheelActiveProp.GetValue(null);
                bool allowInput = !isDragging && !wheelOpen;
                Point mousePt = Main.MouseScreen.ToPoint();

                // 1. Inspect MoreAIPlayer's drawn Phantom tiles
                bool hasAnchor = false;
                Rectangle firstPhantomRect = default(Rectangle);
                Rectangle lastPhantomRect = default(Rectangle);

                if (quickPreviewDrawsField != null && quickPreviewDrawsField.GetValue(null) is IList draws && draws.Count > 0)
                {
                    for (int i = 0; i < draws.Count; i++)
                    {
                        object entry = draws[i];
                        if (entry == null) continue;
                        if (tupleRectField == null)
                        {
                            Type tt = entry.GetType();
                            tupleRectField = tt.GetField("Item1");
                            tupleInstField = tt.GetField("Item2");
                        }
                        if (tupleRectField == null) continue;
                        Rectangle r = (Rectangle)tupleRectField.GetValue(entry);
                        if (!hasAnchor)
                        {
                            firstPhantomRect = r;
                            lastPhantomRect = r;
                            hasAnchor = true;
                        }
                        else
                        {
                            if (r.X < firstPhantomRect.X) firstPhantomRect = r;
                            if (r.X > lastPhantomRect.X) lastPhantomRect = r;
                        }

                        if (tupleInstField != null && instEntityProp != null)
                        {
                            object inst = tupleInstField.GetValue(entry);
                            Player phantomBody = inst != null ? instEntityProp.GetValue(inst) as Player : null;

                            if (phantomBody != null && phantomBody.dead)
                            {
                                int revTicks = instReviveTicksField != null ? (int)instReviveTicksField.GetValue(inst)
                                             : (instReviveTicksProp != null ? (int)instReviveTicksProp.GetValue(inst) : 0);
                                DrawKoOverlay(r, revTicks);
                            }

                            if (allowInput && phantomBody != null && phantomBody.active && !phantomBody.dead &&
                                r.Contains(mousePt) && Main.mouseRight && Main.mouseRightRelease)
                            {
                                me.mouseInterface = true;
                                Main.mouseRightRelease = false;
                                GuildMapLayer.TryWormholeToCompanion(me, phantomBody);
                            }
                        }
                    }
                }

                // 2. Collect summoned Terramate companions (including KO/respawning ones so tiles NEVER vanish!)
                int[] activeWhos = new int[2];
                Player[] activeBodies = new Player[2];
                object[] activeCps = new object[2];
                bool[] isKo = new bool[2];
                int[] koTicks = new int[2];
                string[] displayNames = new string[2];
                int activeCount = 0;

                if (tmateOfMethod != null)
                {
                    for (int who = 0; who < 2; who++)
                    {
                        object cp = tmateOfMethod.Invoke(null, new object[] { me, who });
                        if (cp == null) continue;

                        int slot = who == 0 ? 254 : 253;
                        bool summoned = tmateSummonedField != null && (bool)tmateSummonedField.GetValue(cp);
                        bool bodyAlive = CompanionBridge.IsActiveCompanion(slot, out Player body) && !body.dead;
                        if (!summoned && !bodyAlive)
                            continue;

                        int respTicks = tmateRespawnTimerField != null ? (int)tmateRespawnTimerField.GetValue(cp) : 0;
                        string nm = (body != null && !string.IsNullOrWhiteSpace(body.name))
                            ? body.name
                            : (tmateNameField != null ? (tmateNameField.GetValue(cp) as string) : null);
                        if (string.IsNullOrWhiteSpace(nm))
                            nm = who == 0 ? "Asuna" : "Eugeo";

                        activeWhos[activeCount] = who;
                        activeBodies[activeCount] = body;
                        activeCps[activeCount] = cp;
                        isKo[activeCount] = !bodyAlive;
                        koTicks[activeCount] = respTicks;
                        displayNames[activeCount] = nm;
                        activeCount++;
                    }
                }

                if (!hasAnchor && activeCount == 0)
                {
                    lastHoveredWho = -1;
                    lastHoveredBtn = -1;
                    return;
                }

                float uiW = Main.screenWidth / Main.UIScale;
                int terramateTotalW = activeCount > 0 ? (activeCount * TileSize + (activeCount - 1) * TileGap) : 0;
                int startX = 0;
                int startY = 18;

                int barMinX = hasAnchor ? firstPhantomRect.X : int.MaxValue;
                int barMaxX = hasAnchor ? lastPhantomRect.Right : int.MinValue;
                int barBottom = hasAnchor ? lastPhantomRect.Bottom : 18 + TileSize;

                if (activeCount > 0)
                {
                    if (hasAnchor)
                    {
                        startY = lastPhantomRect.Y;
                        int rightX = lastPhantomRect.Right + TileGap;
                        if (rightX + terramateTotalW <= uiW - 8f)
                            startX = rightX;
                        else
                            startX = Math.Max(8, firstPhantomRect.X - TileGap - terramateTotalW);
                    }
                    else
                    {
                        startX = (int)(uiW * 0.5f - terramateTotalW * 0.5f);
                        startY = 18;
                    }

                    barMinX = Math.Min(barMinX, startX);
                    barMaxX = Math.Max(barMaxX, startX + terramateTotalW);
                    barBottom = Math.Max(barBottom, startY + TileSize);

                    bool panelOpen = tmateIsOpenProp != null && (bool)tmateIsOpenProp.GetValue(null);
                    int panelSelected = tmateSelectedProp != null ? (int)tmateSelectedProp.GetValue(null) : -1;
                    int hoveredNow = -1;

                    for (int idx = 0; idx < activeCount; idx++)
                    {
                        int who = activeWhos[idx];
                        Player body = activeBodies[idx];
                        object cp = activeCps[idx];
                        bool dead = isKo[idx];
                        string nm = displayNames[idx];

                        Rectangle tile = new Rectangle(startX + idx * (TileSize + TileGap), startY, TileSize, TileSize);
                        bool hovered = allowInput && tile.Contains(mousePt);
                        bool isOpenForThis = panelOpen && panelSelected == who;

                        Color bg = hovered ? BgHover : BgNormal;
                        Color border = isOpenForThis ? BorderOpen : (hovered ? BorderHover : BorderNormal);
                        int borderThick = isOpenForThis ? 3 : 2;

                        DrawRect(tile, bg);
                        DrawBorder(tile, border, borderThick);

                        if (tmatePortraitDraw != null)
                        {
                            Rectangle portraitArea = new Rectangle(tile.X + 4, tile.Y + 3, tile.Width - 8, tile.Height - 10);
                            tmatePortraitDraw.Invoke(null, new object[] { Main.spriteBatch, cp, portraitArea, true });
                        }

                        if (dead)
                            DrawKoOverlay(tile, koTicks[idx]);

                        float hpPct = 0f;
                        if (!dead && body != null)
                        {
                            int maxHp = Math.Max(1, body.statLifeMax2);
                            hpPct = MathHelper.Clamp((float)body.statLife / maxHp, 0f, 1f);
                        }
                        Rectangle hpBg = new Rectangle(tile.X + 4, tile.Bottom - 6, tile.Width - 8, 3);
                        Rectangle hpFill = new Rectangle(hpBg.X, hpBg.Y, (int)(hpBg.Width * hpPct), hpBg.Height);
                        DrawRect(hpBg, HpTrack);
                        if (hpFill.Width > 0)
                            DrawRect(hpFill, Color.Lerp(HpLow, HpHigh, hpPct));

                        if (hovered)
                        {
                            hoveredNow = who;
                            me.mouseInterface = true;

                            string stableId = "tmate:" + who;
                            GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(stableId, nm).Class : GuildClass.Summoner;
                            string tip;
                            if (dead)
                            {
                                int secs = (int)Math.Ceiling(Math.Max(0, koTicks[idx]) / 60f);
                                tip = nm + " [" + cls + "] (KO — respawning in " + secs + "s)\nLeft-click: Panel";
                            }
                            else
                            {
                                string goal = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.GetGoalDisplayName(stableId, nm) : "Exploring";
                                int feet = body != null ? (int)(Vector2.Distance(me.Center, body.Center) / 8f) : 0;
                                tip = nm + " [" + cls + "] (" + body.statLife + "/" + body.statLifeMax2 + ") - " + goal + " (" + feet + " ft)\nLeft-click: Panel | Right-click: Teleport";
                            }
                            Main.instance.MouseText(tip);

                            if (Main.mouseLeft && Main.mouseLeftRelease)
                            {
                                Main.mouseLeftRelease = false;
                                ToggleTerramatePanel(who, panelOpen, panelSelected);
                            }
                            else if (!dead && body != null && Main.mouseRight && Main.mouseRightRelease)
                            {
                                Main.mouseRightRelease = false;
                                GuildMapLayer.TryWormholeToCompanion(me, body);
                            }
                        }
                    }

                    if (hoveredNow >= 0 && hoveredNow != lastHoveredWho)
                    {
                        SoundStyle tick = SoundID.MenuTick;
                        tick.Volume = 0.32f;
                        tick.Pitch = 0.22f;
                        SoundEngine.PlaySound(tick);
                    }
                    lastHoveredWho = hoveredNow;
                }

                // 3. Quick-Action Micro Button Bar directly beneath the 6 portraits!
                var cfg = GuildAIConfig.Instance;
                if ((cfg == null || cfg.ShowQuickCommandBar) && !isDragging && !wheelOpen && barMinX < barMaxX)
                {
                    DrawQuickCommandStrip(me, barMinX, barMaxX, barBottom + 4, (int)uiW, mousePt);
                }
            }
            catch { }
        }

        private static void DrawQuickCommandStrip(Player me, int barMinX, int barMaxX, int stripY, int uiW, Point mousePt)
        {
            int totalW = 0;
            for (int i = 0; i < QuickButtons.Length; i++)
                totalW += QuickButtons[i].Width + (i > 0 ? QuickBtnGap : 0);

            int centerX = (barMinX + barMaxX) / 2;
            int curX = Math.Clamp(centerX - totalW / 2, 8, Math.Max(8, uiW - totalW - 8));

            bool anyExploring = FastBrainRoamAndRally.Instance != null && FastBrainRoamAndRally.Instance.IsAnyMemberExploring(me);
            var font = FontAssets.MouseText.Value;
            const float textScale = 0.66f;
            int hoveredBtn = -1;

            for (int i = 0; i < QuickButtons.Length; i++)
            {
                QuickBtnDef btn = QuickButtons[i];
                Rectangle r = new Rectangle(curX, stripY, btn.Width, QuickBtnHeight);
                curX += btn.Width + QuickBtnGap;

                bool hovered = r.Contains(mousePt);
                bool activeHighlight = (btn.Id == "explore" && anyExploring) || (btn.Id == "follow" && !anyExploring);

                Color bg = hovered ? BgHover : BgNormal;
                Color border = hovered ? BorderHover : (activeHighlight ? BorderActive : BorderNormal);

                DrawRect(r, bg);
                DrawBorder(r, border, 1);

                // Tiny 2px top accent bar in button's signature color
                DrawRect(new Rectangle(r.X + 2, r.Y + 1, r.Width - 4, 2), btn.Accent * (hovered ? 0.95f : 0.65f));

                Vector2 sz = font.MeasureString(btn.Label) * textScale;
                Vector2 pos = new Vector2(r.Center.X - sz.X * 0.5f, r.Center.Y - sz.Y * 0.5f + 2f);
                Color textCol = hovered ? Color.White : new Color(215, 228, 245);
                if (btn.Id == "reforge" && !NPC.savedGoblin)
                    textCol = new Color(145, 152, 165);

                Utils.DrawBorderString(Main.spriteBatch, btn.Label, pos, textCol, textScale);

                if (hovered)
                {
                    hoveredBtn = i;
                    me.mouseInterface = true;
                    string tip = btn.Tooltip;
                    if (btn.Id == "reforge" && !NPC.savedGoblin)
                        tip += "\n(Rescue the Goblin Tinkerer underground first!)";
                    Main.instance.MouseText(tip);

                    if (Main.mouseLeft && Main.mouseLeftRelease)
                    {
                        Main.mouseLeftRelease = false;
                        SoundEngine.PlaySound(SoundID.MenuTick);
                        ExecuteQuickButton(me, btn.Id);
                    }
                }
            }

            if (hoveredBtn >= 0 && hoveredBtn != lastHoveredBtn)
            {
                SoundStyle tick = SoundID.MenuTick;
                tick.Volume = 0.25f;
                tick.Pitch = 0.35f;
                SoundEngine.PlaySound(tick);
            }
            lastHoveredBtn = hoveredBtn;
        }

        private static void ExecuteQuickButton(Player me, string id)
        {
            if (id == "explore")
            {
                int n = FastBrainRoamAndRally.Instance != null ? FastBrainRoamAndRally.Instance.SetAllExploring(me) : 0;
                Main.NewText("[Guild] Unleashed " + n + " guildmates on Whole-World Biome Expeditions!", new Color(135, 225, 255));
                if (AntigravityBridge.Instance == null || !AntigravityBridge.Instance.IsAntigravityOverrideActive)
                    SlowBrainDirector.Instance?.TriggerSlowBrainCycle(me, "Kirito clicked Explore — guild spreading across the world!", false);
            }
            else if (id == "follow")
            {
                int n = FastBrainRoamAndRally.Instance != null ? FastBrainRoamAndRally.Instance.SetAllFollowing(me) : 0;
                Main.NewText("[Guild] Recalled " + n + " guildmates to combat-follow " + me.name + "!", new Color(145, 245, 175));
            }
            else if (id == "rally")
            {
                if (FastBrainRoamAndRally.Instance != null)
                {
                    FastBrainRoamAndRally.Instance.SetAllFollowing(me);
                    Main.NewText("[Guild] Rallied squad to " + me.name + " in Combat Follow! (Click [Explore] when ready to send them back out)", new Color(255, 130, 130));
                }
            }
            else if (id == "gear")
            {
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunAutoGearAll(me) : 0;
                Main.NewText("[Guild] Magic Storage gear/smelt/crystal pass complete (" + n + " upgrades equipped).", new Color(255, 220, 120));
            }
            else if (id == "deposit")
            {
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunDepositAllBags(me) : 0;
                Main.NewText("[Guild] Deposited & sorted " + n + " stacks from guild bags into Magic Storage!", new Color(195, 175, 255));
            }
            else if (id == "reforge")
            {
                if (!NPC.savedGoblin)
                {
                    Main.NewText("[Guild] Rescue the Goblin Tinkerer underground first before auto-reforging!", new Color(255, 165, 120));
                    return;
                }
                int n = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.RunReforgeAll(me) : 0;
                Main.NewText("[Guild] Goblin Tinkerer reforge pass complete (" + n + " pieces improved)!", new Color(255, 195, 95));
            }
            AntigravityBridge.Instance?.RequestImmediateExport();
        }

        private static void DrawKoOverlay(Rectangle tile, int respawnTicks)
        {
            DrawRect(new Rectangle(tile.X + 2, tile.Y + 2, tile.Width - 4, tile.Height - 8), KoOverlay);
            int secs = (int)Math.Ceiling(Math.Max(0, respawnTicks) / 60f);
            string label = secs > 0 ? ("KO " + secs + "s") : "KO";
            var font = FontAssets.MouseText.Value;
            const float sc = 0.72f;
            Vector2 sz = font.MeasureString(label) * sc;
            Utils.DrawBorderString(Main.spriteBatch, label,
                new Vector2(tile.Center.X - sz.X * 0.5f, tile.Center.Y - sz.Y * 0.5f - 2f),
                KoTextCol, sc);
        }

        private static void ToggleTerramatePanel(int who, bool panelOpen, int panelSelected)
        {
            try
            {
                object uiSys = GetTerramateUISystem();
                if (uiSys == null)
                    return;

                if (panelOpen && panelSelected == who)
                {
                    tmateCloseMethod?.Invoke(uiSys, null);
                }
                else
                {
                    tmateSelectMethod?.Invoke(null, new object[] { who });
                    if (!panelOpen)
                        tmateOpenMethod?.Invoke(uiSys, null);
                }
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
