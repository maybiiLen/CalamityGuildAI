using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI18
{
    public class UnifiedPortraitBar : ModSystem
    {
        private const int TileSize = 54;
        private const int TileGap = 6;
        private const int QuickBtnHeight = 20;
        private const int QuickBtnGap = 5;

        // Exact MoreAIPlayer quick bar palette
        private static readonly Color BgNormal = new Color(24, 31, 42, 220);
        private static readonly Color BgHover = new Color(56, 72, 90, 235);
        private static readonly Color BorderNormal = new Color(76, 94, 116);
        private static readonly Color BorderHover = new Color(145, 215, 255);
        private static readonly Color BorderOpen = new Color(100, 255, 170);
        private static readonly Color BorderActive = new Color(120, 215, 255);
        private static readonly Color BorderSpectate = new Color(255, 220, 95);
        private static readonly Color HpTrack = new Color(10, 12, 16, 230);
        private static readonly Color HpLow = new Color(220, 65, 65);
        private static readonly Color HpHigh = new Color(75, 220, 120);
        private static readonly Color RageBarColor = new Color(245, 65, 65);
        private static readonly Color AdrenBarColor = new Color(75, 225, 255);
        private static readonly Color KoOverlay = new Color(38, 10, 14, 175);
        private static readonly Color KoTextCol = new Color(255, 110, 110);

        private delegate void OrigDrawQuickBar();
        private delegate void OrigDrawQuickPreviews(object listObj);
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

        private static readonly Item BlankHeldItem = new Item();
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

        // v4.0.2 Ultra-Clean Passive-First 6-Button Strip (Gear, Deposit, Reforge & Sell run 100% passively!)
        private static readonly QuickBtnDef[] QuickButtons = new QuickBtnDef[]
        {
            new QuickBtnDef { Id = "auto",     Label = "Auto",     Width = 46, Accent = new Color(115, 230, 255), Tooltip = "Full Living World Auto Mode — explore, build towns/pylons, fish, scout Shimmer, gear, deposit, reforge & auto-sell passively (/guild auto)" },
            new QuickBtnDef { Id = "follow",   Label = "Follow",   Width = 50, Accent = new Color(145, 245, 175), Tooltip = "Recall all 9 guildmates to combat-follow Kirito (/guild follow)" },
            new QuickBtnDef { Id = "rally",    Label = "Rally",    Width = 44, Accent = new Color(255, 120, 120), Tooltip = "Warp all 9 guildmates straight to Kirito in Combat Follow (/guild rally)" },
            new QuickBtnDef { Id = "watch",    Label = "Watch",    Width = 50, Accent = new Color(195, 155, 255), Tooltip = "Live-Spectate your AI guild building, fishing, or soloing remote bosses! Click any portrait or use Left/Right arrows to switch, Space or Watch to return (/guild watch)" },
            new QuickBtnDef { Id = "autofarm", Label = "AutoFarm", Width = 64, Accent = new Color(255, 205, 95),  Tooltip = "Toggle remote biome Gold-Farm Boss Summons when guild bank runs low (/guild autofarm)" },
            new QuickBtnDef { Id = "paths",    Label = "Paths",    Width = 48, Accent = new Color(80, 240, 255),  Tooltip = "Toggle live in-world Dijkstra MicroPath, Macro Portals & Kinematic MPC trajectory visualizer" }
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
                    Mod.Logger.Info("CalamityGuildAI18: Hooked MoreAIPlayer QuickAccessBar for Unified 9-Portrait Bar + Minimal Action Strip.");
                }

                // Wrap MoreAIPlayer's DrawQuickPreviews in full-bright mode so Phantoms NEVER turn pitch-black underground!
                MethodInfo drawPreviews = panelType.GetMethod("DrawQuickPreviews", any);
                if (drawPreviews != null && drawPreviews.GetParameters().Length == 1)
                {
                    MonoModHooks.Add(drawPreviews, (Action<OrigDrawQuickPreviews, object>)DetourDrawQuickPreviews);
                    Mod.Logger.Info("CalamityGuildAI18: Hooked MoreAIPlayer DrawQuickPreviews for full-bright underground portraits.");
                }
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI18: QuickAccessBar hook skipped: " + ex.Message);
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
                Type sidebarType = asm.GetType("AICompanion.Common.UI.CompanionSidebar");
                tmateUiSysType = asm.GetType("AICompanion.Common.Systems.CompanionUISystem");

                if (cpType != null)
                {
                    tmateOfMethod = cpType.GetMethod("Of", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(Player), typeof(int) }, null);
                    tmateSummonedField = cpType.GetField("Summoned", any);
                    tmateRespawnTimerField = cpType.GetField("RespawnTimer", any);
                    tmateNameField = cpType.GetField("CompanionName", any);
                }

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

                    Mod.Logger.Info("CalamityGuildAI18: Hooked Terramate CompanionSidebar into Unified Full-Bright 9-Portrait Bar.");
                }
            }
            catch (Exception ex)
            {
                Mod.Logger.Warn("CalamityGuildAI18: Terramate sidebar hook skipped: " + ex.Message);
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

        // Forces LegacyPlayerRenderer.DrawPlayerFull to render at full-bright white (matching Character Select) even when Kirito is in pitch-black caves!
        private static void DetourDrawQuickPreviews(OrigDrawQuickPreviews orig, object listObj)
        {
            if (!IsUnifiedEnabled())
            {
                orig(listObj);
                return;
            }
            bool prevMenu = Main.gameMenu;
            try
            {
                Main.gameMenu = true;
                orig(listObj);
            }
            finally
            {
                Main.gameMenu = prevMenu;
            }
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

                var cfg = GuildAIConfig.Instance;
                bool isDragging = quickDraggingField != null && (bool)quickDraggingField.GetValue(null);
                bool wheelOpen = wheelActiveProp != null && (bool)wheelActiveProp.GetValue(null);
                bool allowInput = !isDragging && !wheelOpen;
                bool bossCombat = FastBrainRoamAndRally.IsBossCombatActive();
                bool canSpectate = (me.dead || BossSpectateSystem.IsSpectating) && (cfg == null || cfg.EnableBossDeathSpectate);
                Point mousePt = Main.MouseScreen.ToPoint();

                // 1. Inspect MoreAIPlayer's drawn Phantom tiles (supports multi-row safely!)
                bool hasAnchor = false;
                int barMinX = int.MaxValue;
                int barMaxX = int.MinValue;
                int barBottom = 18 + TileSize;
                Rectangle anchorRightmost = default(Rectangle);
                Rectangle anchorLeftmost = default(Rectangle);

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
                            anchorLeftmost = r;
                            anchorRightmost = r;
                            barMinX = r.X;
                            barMaxX = r.Right;
                            barBottom = r.Bottom;
                            hasAnchor = true;
                        }
                        else
                        {
                            if (r.X < barMinX) barMinX = r.X;
                            if (r.Right > barMaxX) barMaxX = r.Right;
                            if (r.Bottom > barBottom) barBottom = r.Bottom;
                            if (r.Y == anchorRightmost.Y && r.Right > anchorRightmost.Right) anchorRightmost = r;
                            else if (r.Y > anchorRightmost.Y) anchorRightmost = r;
                            if (r.Y == anchorLeftmost.Y && r.X < anchorLeftmost.X) anchorLeftmost = r;
                        }

                        if (tupleInstField != null && instEntityProp != null)
                        {
                            object inst = tupleInstField.GetValue(entry);
                            Player phantomBody = inst != null ? instEntityProp.GetValue(inst) as Player : null;

                            if (phantomBody != null)
                            {
                                if (bossCombat && !phantomBody.dead)
                                    DrawRipperPips(r, phantomBody.whoAmI);

                                if (canSpectate && BossSpectateSystem.IsSpectating && BossSpectateSystem.WatchedSlot == phantomBody.whoAmI)
                                    DrawSpectateHighlight(r);

                                if (phantomBody.dead)
                                {
                                    int revTicks = instReviveTicksField != null ? (int)instReviveTicksField.GetValue(inst)
                                                 : (instReviveTicksProp != null ? (int)instReviveTicksProp.GetValue(inst) : 0);
                                    DrawKoOverlay(r, revTicks);
                                }
                                else if (allowInput && phantomBody.active && r.Contains(mousePt))
                                {
                                    if (canSpectate)
                                    {
                                        me.mouseInterface = true;
                                        Main.instance.MouseText(phantomBody.name + " (" + phantomBody.statLife + "/" + phantomBody.statLifeMax2 + ")\nClick to Spectate!");
                                        if ((Main.mouseLeft && Main.mouseLeftRelease) || (Main.mouseRight && Main.mouseRightRelease))
                                        {
                                            Main.mouseLeftRelease = false;
                                            Main.mouseRightRelease = false;
                                            BossSpectateSystem.SetTargetSlot(phantomBody.whoAmI);
                                            SoundEngine.PlaySound(SoundID.MenuTick);
                                        }
                                    }
                                    else if (Main.mouseRight && Main.mouseRightRelease)
                                    {
                                        me.mouseInterface = true;
                                        Main.mouseRightRelease = false;
                                        GuildMapLayer.TryWormholeToCompanion(me, phantomBody);
                                    }
                                }
                            }
                        }
                    }
                }

                // 2. Collect summoned Terramate companions dynamically (zero hardcoded 254/253!)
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

                        Player body = CompanionBridge.GetTerramateActiveBody(who);
                        bool summoned = tmateSummonedField != null && (bool)tmateSummonedField.GetValue(cp);
                        bool bodyAlive = body != null && body.active && !body.dead && body.statLife > 0;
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

                if (activeCount > 0)
                {
                    if (hasAnchor)
                    {
                        startY = anchorRightmost.Y;
                        int rightX = anchorRightmost.Right + TileGap;
                        if (rightX + terramateTotalW <= uiW - 8f)
                            startX = rightX;
                        else
                            startX = Math.Max(8, anchorLeftmost.X - TileGap - terramateTotalW);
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
                        bool dead = isKo[idx];
                        string nm = displayNames[idx];

                        Rectangle tile = new Rectangle(startX + idx * (TileSize + TileGap), startY, TileSize, TileSize);
                        bool hovered = allowInput && tile.Contains(mousePt);
                        bool isOpenForThis = panelOpen && panelSelected == who;
                        bool isWatched = canSpectate && !dead && body != null && BossSpectateSystem.IsSpectating && BossSpectateSystem.WatchedSlot == body.whoAmI;

                        Color bg = hovered ? BgHover : BgNormal;
                        Color border = isWatched ? BorderSpectate : (isOpenForThis ? BorderOpen : (hovered ? BorderHover : BorderNormal));
                        int borderThick = (isWatched || isOpenForThis) ? 3 : 2;

                        DrawRect(tile, bg);
                        DrawBorder(tile, border, borderThick);

                        // UNIFIED FULL-BRIGHT STANDING SPRITE — identical style, scale & brightness to all 7 Phantoms!
                        if (body != null)
                            DrawUnifiedStandingSprite(body, tile);

                        if (bossCombat && !dead && body != null)
                            DrawRipperPips(tile, body.whoAmI);

                        if (isWatched)
                            DrawSpectateBadge(tile);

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
                            GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetOrCreate(stableId, nm).Class : GuildClass.Mage;
                            string tip;
                            if (dead)
                            {
                                int secs = (int)Math.Ceiling(Math.Max(0, koTicks[idx]) / 60f);
                                tip = nm + " [" + cls + "] (KO — respawning in " + secs + "s)\nLeft-click: Panel";
                            }
                            else if (canSpectate && body != null)
                            {
                                tip = nm + " [" + cls + "] (" + body.statLife + "/" + body.statLifeMax2 + ")\nClick to Spectate!";
                            }
                            else
                            {
                                string goal = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.GetGoalDisplayName(stableId, nm) : "Auto";
                                int feet = body != null ? (int)(Vector2.Distance(me.Center, body.Center) / 8f) : 0;
                                tip = nm + " [" + cls + "] (" + body.statLife + "/" + body.statLifeMax2 + ") - " + goal + " (" + feet + " ft)\nLeft-click: Panel | Right-click: Teleport";
                            }
                            Main.instance.MouseText(tip);

                            if (canSpectate && !dead && body != null && ((Main.mouseLeft && Main.mouseLeftRelease) || (Main.mouseRight && Main.mouseRightRelease)))
                            {
                                Main.mouseLeftRelease = false;
                                Main.mouseRightRelease = false;
                                BossSpectateSystem.SetTargetSlot(body.whoAmI);
                                SoundEngine.PlaySound(SoundID.MenuTick);
                            }
                            else if (Main.mouseLeft && Main.mouseLeftRelease)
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

                // 3. Minimal 4-Button Action Strip ([Auto] [Follow] [Rally] [AutoFarm]) centered beneath all 9 portraits!
                if ((cfg == null || cfg.ShowQuickCommandBar) && !isDragging && !wheelOpen && barMinX < barMaxX)
                {
                    DrawQuickCommandStrip(me, barMinX, barMaxX, barBottom + 4, (int)uiW, mousePt);
                }
            }
            catch { }
        }

        // Renders Terramate companions with the EXACT same full-body standing portrait style & full-bright lighting as MoreAIPlayer Phantoms!
        private static void DrawUnifiedStandingSprite(Player body, Rectangle tile)
        {
            if (body == null)
                return;

            bool prevMenu = Main.gameMenu;
            int prevDir = body.direction;
            int prevItemAnim = body.itemAnimation;
            int prevSelected = body.selectedItem;
            Item savedHeld = null;
            Vector2 prevVel = body.velocity;
            float prevGfx = body.gfxOffY;
            float prevFullRot = body.fullRotation;
            Rectangle prevBodyFrame = body.bodyFrame;
            Rectangle prevLegFrame = body.legFrame;
            bool hadMount = body.mount != null && body.mount.Active;
            int savedMountType = hadMount ? body.mount.Type : -1;

            try
            {
                Main.gameMenu = true;
                body.direction = 1;
                body.itemAnimation = 0;
                body.velocity = Vector2.Zero;
                body.gfxOffY = 0f;
                body.fullRotation = 0f;
                body.bodyFrame = new Rectangle(0, 0, 40, 56);
                body.legFrame = new Rectangle(0, 0, 40, 56);
                if (body.inventory != null && prevSelected >= 0 && prevSelected < body.inventory.Length)
                {
                    savedHeld = body.inventory[prevSelected];
                    body.inventory[prevSelected] = BlankHeldItem;
                }
                if (hadMount)
                    body.mount._active = false;

                // Convert UI-scaled tile coordinates cleanly to screen coordinates for PlayerRenderer
                float scale = 0.82f;
                Vector2 uiCenter = new Vector2(tile.X + tile.Width * 0.5f - 10f * scale, tile.Y + tile.Height * 0.5f - 20f * scale);
                Vector2 screenPos = uiCenter * Main.UIScale;

                Main.spriteBatch.End();
                Main.spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, Main.Rasterizer, null, Main.UIScaleMatrix);
                Main.PlayerRenderer.DrawPlayer(Main.Camera, body, screenPos / Main.UIScale + Main.screenPosition, 0f, Vector2.Zero, 0f, scale);
                Main.spriteBatch.End();
                Main.spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, Main.Rasterizer, null, Main.UIScaleMatrix);
            }
            catch
            {
                try
                {
                    Main.spriteBatch.End();
                    Main.spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, Main.Rasterizer, null, Main.UIScaleMatrix);
                }
                catch { }
            }
            finally
            {
                if (hadMount && body.mount != null && savedMountType >= 0)
                    body.mount._active = true;
                if (savedHeld != null && body.inventory != null && prevSelected >= 0 && prevSelected < body.inventory.Length)
                    body.inventory[prevSelected] = savedHeld;
                body.direction = prevDir;
                body.itemAnimation = prevItemAnim;
                body.velocity = prevVel;
                body.gfxOffY = prevGfx;
                body.fullRotation = prevFullRot;
                body.bodyFrame = prevBodyFrame;
                body.legFrame = prevLegFrame;
                Main.gameMenu = prevMenu;
            }
        }

        private static void DrawRipperPips(Rectangle tile, int slotIndex)
        {
            if (!CalamityRipperSystem.TryGetRipperState(slotIndex, out float ragePct, out bool rageAct, out float adrenPct, out bool adrenAct))
                return;

            int barY = tile.Bottom - 10;
            int halfW = (tile.Width - 10) / 2;
            if (halfW <= 2) return;

            Rectangle rageBg = new Rectangle(tile.X + 4, barY, halfW, 2);
            Rectangle adrenBg = new Rectangle(tile.X + 6 + halfW, barY, halfW, 2);
            DrawRect(rageBg, HpTrack);
            DrawRect(adrenBg, HpTrack);

            int rW = (int)Math.Round(halfW * MathHelper.Clamp(ragePct, 0f, 1f));
            int aW = (int)Math.Round(halfW * MathHelper.Clamp(adrenPct, 0f, 1f));
            float pulse = 0.72f + 0.28f * (float)Math.Sin(Main.GameUpdateCount * 0.25f);

            if (rW > 0)
                DrawRect(new Rectangle(rageBg.X, rageBg.Y, rW, 2), rageAct ? Color.Lerp(RageBarColor, Color.White, pulse * 0.5f) : RageBarColor);
            if (aW > 0)
                DrawRect(new Rectangle(adrenBg.X, adrenBg.Y, aW, 2), adrenAct ? Color.Lerp(AdrenBarColor, Color.White, pulse * 0.5f) : AdrenBarColor);
        }

        private static void DrawSpectateHighlight(Rectangle tile)
        {
            DrawBorder(tile, BorderSpectate, 3);
            DrawSpectateBadge(tile);
        }

        private static void DrawSpectateBadge(Rectangle tile)
        {
            DrawRect(new Rectangle(tile.X + 3, tile.Y + 3, 24, 11), new Color(20, 24, 34, 210));
            Utils.DrawBorderString(Main.spriteBatch, "CAM", new Vector2(tile.X + 5, tile.Y + 2), BorderSpectate, 0.52f);
        }

        private static void DrawQuickCommandStrip(Player me, int barMinX, int barMaxX, int stripY, int uiW, Point mousePt)
        {
            int totalW = 0;
            for (int i = 0; i < QuickButtons.Length; i++)
                totalW += QuickButtons[i].Width + (i > 0 ? QuickBtnGap : 0);

            int centerX = (barMinX + barMaxX) / 2;
            int curX = Math.Clamp(centerX - totalW / 2, 8, Math.Max(8, uiW - totalW - 8));

            bool autoActive = (GuildWorldData.Instance != null && GuildWorldData.Instance.SquadExploreActive) ||
                              (FastBrainRoamAndRally.Instance != null && FastBrainRoamAndRally.Instance.IsAnyMemberExploring(me));
            bool autoFarmOn = GuildWorldData.Instance == null || GuildWorldData.Instance.AutoFarmEnabled;
            bool farmPending = GuildEconomySystem.Instance != null && GuildEconomySystem.Instance.IsFarmBossPending;
            bool pathsOn = GuildPathVisualizer.Enabled;

            var font = FontAssets.MouseText.Value;
            const float textScale = 0.66f;
            int hoveredBtn = -1;

            for (int i = 0; i < QuickButtons.Length; i++)
            {
                QuickBtnDef btn = QuickButtons[i];
                Rectangle r = new Rectangle(curX, stripY, btn.Width, QuickBtnHeight);
                curX += btn.Width + QuickBtnGap;

                bool hovered = r.Contains(mousePt);
                bool watchActive = BossSpectateSystem.IsSpectating;
                bool activeHighlight = (btn.Id == "auto" && autoActive) ||
                                       (btn.Id == "follow" && !autoActive) ||
                                       (btn.Id == "watch" && watchActive) ||
                                       (btn.Id == "autofarm" && autoFarmOn) ||
                                       (btn.Id == "paths" && pathsOn);

                Color bg = hovered ? BgHover : BgNormal;
                Color border = hovered ? BorderHover : (activeHighlight ? (btn.Id == "watch" ? BorderSpectate : BorderActive) : BorderNormal);
                if (btn.Id == "paths" && pathsOn)
                {
                    bg = hovered ? new Color(34, 92, 114, 238) : new Color(18, 66, 86, 232);
                    border = new Color(90, 240, 255);
                }
                else if (btn.Id == "autofarm" && farmPending)
                {
                    float pulse = 0.5f + 0.5f * (float)Math.Sin(Main.GameUpdateCount * 0.25f);
                    border = Color.Lerp(new Color(255, 165, 65), Color.White, pulse * 0.5f);
                }

                DrawRect(r, bg);
                DrawBorder(r, border, 1);

                Color accent = btn.Accent;
                if ((btn.Id == "autofarm" && !autoFarmOn) || (btn.Id == "paths" && !pathsOn))
                    accent = new Color(110, 118, 130);
                float accentAlpha = hovered ? 0.95f : (btn.Id == "paths" && pathsOn ? 1.0f : 0.7f);
                DrawRect(new Rectangle(r.X + 2, r.Y + 1, r.Width - 4, 2), accent * accentAlpha);

                string label = btn.Label;
                if (btn.Id == "autofarm" && farmPending && GuildEconomySystem.Instance != null)
                    label = "Farm " + GuildEconomySystem.Instance.PendingFarmSecondsLeft + "s";

                Vector2 sz = font.MeasureString(label) * textScale;
                Vector2 pos = new Vector2(r.Center.X - sz.X * 0.5f, r.Center.Y - sz.Y * 0.5f + 2f);
                Color textCol = hovered ? Color.White : new Color(215, 228, 245);
                if ((btn.Id == "autofarm" && !autoFarmOn) || (btn.Id == "paths" && !pathsOn))
                    textCol = new Color(145, 152, 165);
                else if (btn.Id == "paths" && pathsOn)
                    textCol = hovered ? Color.White : new Color(150, 248, 255);

                Utils.DrawBorderString(Main.spriteBatch, label, pos, textCol, textScale);

                if (hovered)
                {
                    hoveredBtn = i;
                    me.mouseInterface = true;
                    string tip = btn.Tooltip;
                    if (btn.Id == "autofarm")
                    {
                        if (farmPending && GuildEconomySystem.Instance != null)
                            tip = "Pending Gold-Farm Boss: " + GuildEconomySystem.Instance.PendingFarmBossName + " in " + GuildEconomySystem.Instance.PendingFarmSecondsLeft + "s!\nClick to CANCEL & pause AutoFarm.";
                        else
                            tip += "\nStatus: " + (autoFarmOn ? "ON (Active)" : "OFF (Paused)");
                    }
                    else if (btn.Id == "paths")
                    {
                        tip += "\nStatus: " + (pathsOn ? "ON (Live Overlay Active)" : "OFF");
                    }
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
            if (id == "auto")
            {
                int n = FastBrainRoamAndRally.Instance != null ? FastBrainRoamAndRally.Instance.SetAllExploring(me) : 0;
                Main.NewText("[Guild] Auto Mode ON — " + n + " guildmates living, building, fishing, gearing & exploring autonomously!", new Color(135, 225, 255));
                if (AntigravityBridge.Instance == null || !AntigravityBridge.Instance.IsAntigravityOverrideActive)
                    SlowBrainDirector.Instance?.TriggerSlowBrainCycle(me, "Kirito activated Auto Mode — guild heading out on world projects!", false);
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
                    Main.NewText("[Guild] Rallied squad to " + me.name + " in Combat Follow! (Click [Auto] to resume Living World mode)", new Color(255, 130, 130));
                }
            }
            else if (id == "watch")
            {
                BossSpectateSystem.ToggleSpectate();
            }
            else if (id == "autofarm")
            {
                if (GuildEconomySystem.Instance != null)
                {
                    bool nowOn = GuildEconomySystem.Instance.ToggleAutoFarm();
                    Main.NewText("[AutoFarm] Smart Gold-Farm Boss Summons: " + (nowOn ? "ON" : "OFF (Paused)"), nowOn ? new Color(255, 215, 100) : new Color(180, 190, 205));
                }
            }
            else if (id == "paths")
            {
                GuildPathVisualizer.Toggle();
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
