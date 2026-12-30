using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.Map;
using Terraria.ModLoader;
using Terraria.UI;

namespace CalamityGuildAI12
{
    public class GuildOverlayUI : ModSystem
    {
        private static readonly Color RedTeamColor = new Color(255, 88, 88);
        private static readonly Color RedTeamDeadColor = new Color(180, 95, 95);
        private static readonly Color GoalSubColor = new Color(255, 200, 195);

        public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
        {
            if (Main.dedServ)
                return;

            int mpNamesIdx = layers.FindIndex(l => l.Name.Equals("Vanilla: MP Player Names"));
            if (mpNamesIdx == -1)
                mpNamesIdx = layers.FindIndex(l => l.Name.Equals("Vanilla: Entity Health Bars"));
            if (mpNamesIdx == -1)
                return;

            layers.Insert(mpNamesIdx + 1, new LegacyGameInterfaceLayer(
                "CalamityGuildAI: Overhead Names",
                delegate
                {
                    try { DrawOverheadNames(); } catch { }
                    return true;
                },
                InterfaceScaleType.Game));

            layers.Insert(mpNamesIdx + 2, new LegacyGameInterfaceLayer(
                "CalamityGuildAI: Offscreen Markers",
                delegate
                {
                    try { DrawOffscreenMarkers(); } catch { }
                    return true;
                },
                InterfaceScaleType.UI));
        }

        private static void DrawOverheadNames()
        {
            var cfg = GuildAIConfig.Instance;
            if (Main.gameMenu || Main.netMode != 0 || (cfg != null && !cfg.EnableRedTeamUI))
                return;

            var font = FontAssets.MouseText.Value;
            const float scale = 0.88f;

            for (int i = 0; i < Main.maxPlayers; i++)
            {
                if (!CompanionBridge.IsActiveCompanion(i, out Player p))
                    continue;
                if (CompanionBridge.IsTerramateBody(p))
                    continue;

                string label = p.dead ? p.name + " (KO)" : p.name;
                Color col = p.dead ? RedTeamDeadColor : RedTeamColor;
                Vector2 size = font.MeasureString(label) * scale;
                Vector2 screenPos = p.Top - Main.screenPosition + new Vector2(0f, -20f);

                if (screenPos.X < -120f || screenPos.X > Main.screenWidth + 120f ||
                    screenPos.Y < -120f || screenPos.Y > Main.screenHeight + 120f)
                    continue;

                Utils.DrawBorderString(Main.spriteBatch, label,
                    new Vector2(screenPos.X - size.X * 0.5f, screenPos.Y - size.Y * 0.5f),
                    col, scale);
            }
        }

        private static void DrawOffscreenMarkers()
        {
            var cfg = GuildAIConfig.Instance;
            if (Main.gameMenu || Main.netMode != 0 || Main.mapFullscreen || (cfg != null && !cfg.EnableRedTeamUI))
                return;

            Player me = Main.LocalPlayer;
            if (me == null || !me.active)
                return;

            var font = FontAssets.MouseText.Value;
            float uiW = Main.screenWidth / Main.UIScale;
            float uiH = Main.screenHeight / Main.UIScale;
            Vector2 center = new Vector2(uiW * 0.5f, uiH * 0.5f);
            const float padX = 76f;
            const float padY = 50f;
            const float scale = 0.8f;

            var placedEdges = new List<Vector2>();

            for (int i = 0; i < Main.maxPlayers; i++)
            {
                if (!CompanionBridge.IsActiveCompanion(i, out Player p) || p.dead)
                    continue;

                Vector2 worldToScreen = Vector2.Transform(p.Center - Main.screenPosition, Main.GameViewMatrix.ZoomMatrix) / Main.UIScale;
                bool onScreen = worldToScreen.X >= 16f && worldToScreen.X <= uiW - 16f &&
                                worldToScreen.Y >= 16f && worldToScreen.Y <= uiH - 16f;
                if (onScreen)
                    continue;

                Vector2 dir = worldToScreen - center;
                if (dir.LengthSquared() < 1f)
                    continue;

                float maxDx = center.X - padX;
                float maxDy = center.Y - padY;
                float tx = Math.Abs(dir.X) > 0.001f ? maxDx / Math.Abs(dir.X) : float.MaxValue;
                float ty = Math.Abs(dir.Y) > 0.001f ? maxDy / Math.Abs(dir.Y) : float.MaxValue;
                float t = Math.Min(tx, ty);
                Vector2 edge = center + dir * t;

                // P2 Polish: De-overlap markers heading in the same screen edge direction
                for (int pass = 0; pass < 4; pass++)
                {
                    foreach (Vector2 prev in placedEdges)
                    {
                        if (Math.Abs(edge.X - prev.X) < 76f && Math.Abs(edge.Y - prev.Y) < 34f)
                        {
                            edge.Y += (edge.Y <= center.Y) ? 34f : -34f;
                            edge.Y = MathHelper.Clamp(edge.Y, padY, uiH - padY);
                        }
                    }
                }
                placedEdges.Add(edge);

                int feet = (int)(Vector2.Distance(me.Center, p.Center) / 8f);
                string tag = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.GetGoalShortTag(p.name) : "";
                string line1 = p.name;
                string line2 = string.IsNullOrEmpty(tag) ? (feet + " ft") : (feet + " ft [" + tag + "]");

                Vector2 s1 = font.MeasureString(line1) * scale;
                Vector2 s2 = font.MeasureString(line2) * (scale * 0.88f);

                Texture2D px = TextureAssets.MagicPixel.Value;
                Rectangle border = new Rectangle((int)edge.X - 5, (int)edge.Y - 18, 10, 10);
                Rectangle inner = new Rectangle((int)edge.X - 3, (int)edge.Y - 16, 6, 6);
                Main.spriteBatch.Draw(px, border, Color.Black * 0.85f);
                Main.spriteBatch.Draw(px, inner, RedTeamColor);

                Utils.DrawBorderString(Main.spriteBatch, line1,
                    new Vector2(edge.X - s1.X * 0.5f, edge.Y - 4f),
                    RedTeamColor, scale);
                Utils.DrawBorderString(Main.spriteBatch, line2,
                    new Vector2(edge.X - s2.X * 0.5f, edge.Y + s1.Y - 6f),
                    GoalSubColor, scale * 0.88f);
            }
        }
    }

    public class GuildMapLayer : ModMapLayer
    {
        private static readonly Color RedTeamColor = new Color(255, 80, 80);
        private static readonly Color WormholeChatColor = new Color(120, 210, 255);
        private static ulong lastTeleportTick;
        private Asset<Texture2D> redTeamIconAsset;

        public override void Load()
        {
            if (!Main.dedServ)
                redTeamIconAsset = ModContent.Request<Texture2D>(Mod.Name + "/RedTeamIcon");
        }

        public override void Unload()
        {
            redTeamIconAsset = null;
        }

        public static bool TryWormholeToCompanion(Player me, Player target)
        {
            if (me == null || !me.active || me.dead || target == null || !target.active || target.dead)
                return false;

            var cfg = GuildAIConfig.Instance;
            if (cfg != null && cfg.RequireWormholePotion)
            {
                int potSlot = -1;
                for (int i = 0; i < 58; i++)
                {
                    if (me.inventory[i] != null && !me.inventory[i].IsAir && me.inventory[i].type == ItemID.WormholePotion && me.inventory[i].stack > 0)
                    {
                        potSlot = i;
                        break;
                    }
                }
                if (potSlot < 0)
                {
                    Main.NewText("[Guild] Need a Wormhole Potion to teleport to " + target.name + "! (Or disable 'Require Wormhole Potion' in Mod Config)", new Color(255, 165, 110));
                    return false;
                }
                me.inventory[potSlot].stack--;
                if (me.inventory[potSlot].stack <= 0)
                    me.inventory[potSlot].TurnToAir();
            }

            Vector2 safePos = WorldBiomeLocator.FindSafeTeleportPos(target);
            Main.mapFullscreen = false;
            me.Teleport(safePos, TeleportationStyleID.TeleportationPotion);
            me.velocity = Vector2.Zero;
            me.fallStart = (int)(me.position.Y / 16f);
            SoundEngine.PlaySound(SoundID.Item6, me.Center);

            for (int d = 0; d < 24; d++)
            {
                Dust dust = Dust.NewDustDirect(me.position, me.width, me.height, DustID.MagicMirror, 0f, 0f, 120, default(Color), 1.4f);
                dust.noGravity = true;
                dust.velocity *= 2.0f;
            }

            string goal = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.GetGoalDisplayName("", target.name) : "Exploring";
            Main.NewText("[Guild] Wormholed to " + target.name + " (" + goal + ")!", WormholeChatColor);
            lastTeleportTick = Main.GameUpdateCount;
            return true;
        }

        public override void Draw(ref MapOverlayDrawContext context, ref string text)
        {
            try
            {
                var cfg = GuildAIConfig.Instance;
                if (Main.gameMenu || Main.netMode != 0)
                    return;

                bool drawIcons = cfg == null || cfg.EnableRedTeamUI;
                bool allowTp = (cfg == null || cfg.EnableMapClickTeleport) && Main.mapFullscreen;
                if (!drawIcons && !allowTp)
                    return;

                if (redTeamIconAsset == null || !redTeamIconAsset.IsLoaded)
                    return;
                Texture2D icon = redTeamIconAsset.Value;

                bool clicked = allowTp && Main.mouseLeft && Main.mouseLeftRelease && (Main.GameUpdateCount - lastTeleportTick > 15);
                bool didTeleport = false;

                for (int i = 0; i < Main.maxPlayers; i++)
                {
                    if (!CompanionBridge.IsActiveCompanion(i, out Player p) || p.dead)
                        continue;

                    bool isTerramate = CompanionBridge.IsTerramateBody(p);
                    Color drawCol = (drawIcons && !isTerramate) ? RedTeamColor : Color.Transparent;
                    float scale = isTerramate ? 1.8f : 1.15f;

                    var result = context.Draw(
                        icon,
                        p.Center / 16f,
                        drawCol,
                        new SpriteFrame(1, 1),
                        scale,
                        scale * 1.15f,
                        Alignment.Center);

                    if (result.IsMouseOver)
                    {
                        string goal = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.GetGoalDisplayName("", p.name) : "Scouting";
                        string tpHint = allowTp ? " [Click to TP]" : "";
                        text = p.name + " (" + p.statLife + "/" + p.statLifeMax2 + ") - " + goal + tpHint;

                        if (clicked && !didTeleport)
                        {
                            didTeleport = TryWormholeToCompanion(Main.LocalPlayer, p);
                            Main.mouseLeftRelease = false;
                        }
                    }
                }
            }
            catch { }
        }
    }
}
